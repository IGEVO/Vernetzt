using Igevo.Vernetzt.Core.Configuration;
using Igevo.Vernetzt.Core.Enums;
using Igevo.Vernetzt.Core.Interfaces.Repositories;
using Igevo.Vernetzt.Core.Interfaces.Services;
using Igevo.Vernetzt.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Igevo.Vernetzt.Infrastructure.Services;

/// <summary>
/// Service that cleans up expired/used data from the database.
/// </summary>
public class DataCleanupService : IDataCleanupService
{
    private readonly VernetztDbContext _context;
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly IInvitationTokenRepository _invitationTokenRepository;
    private readonly IEmailRelayTokenRepository _emailRelayTokenRepository;
    private readonly IFileStorageService _fileStorage;
    private readonly AppSettings _appSettings;
    private readonly ILogger<DataCleanupService> _logger;

    public DataCleanupService(
        VernetztDbContext context,
        IAuditLogRepository auditLogRepository,
        IInvitationTokenRepository invitationTokenRepository,
        IEmailRelayTokenRepository emailRelayTokenRepository,
        IFileStorageService fileStorage,
        IOptions<AppSettings> appSettings,
        ILogger<DataCleanupService> logger)
    {
        _context = context;
        _auditLogRepository = auditLogRepository;
        _invitationTokenRepository = invitationTokenRepository;
        _emailRelayTokenRepository = emailRelayTokenRepository;
        _fileStorage = fileStorage;
        _appSettings = appSettings.Value;
        _logger = logger;
    }

    public async Task<DataCleanupResult> RunCleanupAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Starting data cleanup job...");

        var result = new DataCleanupResult();

        try
        {
            // 1. Clean up old audit logs
            var auditCutoff = DateTime.UtcNow.AddDays(-_appSettings.AuditLogRetentionDays);
            result.DeletedAuditLogs = await _auditLogRepository.DeleteOlderThanAsync(auditCutoff, cancellationToken);

            // 2. Clean up expired/used invitation tokens
            var tokenCutoff = DateTime.UtcNow.AddDays(-_appSettings.ExpiredTokenRetentionDays);
            result.DeletedInvitationTokens = await _invitationTokenRepository.DeleteExpiredAsync(tokenCutoff, cancellationToken);

            // 3. Clean up expired/used email relay tokens
            result.DeletedEmailRelayTokens = await _emailRelayTokenRepository.DeleteExpiredAsync(tokenCutoff, cancellationToken);

            // 4. Clean up redeemed login-link tokens once they would have expired anyway
            result.DeletedConsumedLoginTokens = await CleanupConsumedLoginTokensAsync(cancellationToken);

            // 5. Clean up revoked CardDAV app passwords (they are kept a while for the audit trail)
            result.DeletedCardDavTokens = await _context.CardDavTokens
                .Where(t => t.IsRevoked && t.RevokedAt != null && t.RevokedAt < tokenCutoff)
                .ExecuteDeleteAsync(cancellationToken);

            // 6. Delete past events with their images and documents once the retention period has passed
            result.DeletedPastEvents = await CleanupPastEventsAsync(cancellationToken);

            // 7. Delete images of finished social media posts, later the posts themselves
            result.DeletedSocialPosts = await CleanupSocialPostsAsync(cancellationToken);

            _logger.LogInformation(
                "Data cleanup completed. Deleted: AuditLogs={AuditLogs}, InvitationTokens={InvitationTokens}, " +
                "EmailRelayTokens={EmailRelayTokens}, ConsumedLoginTokens={ConsumedLoginTokens}, " +
                "CardDavTokens={CardDavTokens}, PastEvents={PastEvents}, SocialPosts={SocialPosts}, Total={Total}",
                result.DeletedAuditLogs, result.DeletedInvitationTokens,
                result.DeletedEmailRelayTokens, result.DeletedConsumedLoginTokens, result.DeletedCardDavTokens,
                result.DeletedPastEvents, result.DeletedSocialPosts, result.TotalDeleted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during data cleanup job");
            throw;
        }

        return result;
    }

    /// <summary>
    /// Events (and their media) whose end lies more than <see cref="AppSettings.PastEventRetentionDays"/> days
    /// in the past. Images and documents can show or name people, so they must not stay published indefinitely.
    /// </summary>
    private async Task<int> CleanupPastEventsAsync(CancellationToken cancellationToken)
    {
        if (_appSettings.PastEventRetentionDays <= 0)
        {
            return 0;
        }

        var cutoff = DateTime.UtcNow.AddDays(-_appSettings.PastEventRetentionDays);
        var expired = await _context.Events
            .Where(e => e.EndUtc < cutoff)
            .Select(e => new { e.Id, HasMedia = e.Media.Any() })
            .ToListAsync(cancellationToken);

        if (expired.Count == 0)
        {
            return 0;
        }

        var ids = expired.Select(e => e.Id).ToList();
        await _context.EventMediaItems.Where(m => ids.Contains(m.EventId)).ExecuteDeleteAsync(cancellationToken);
        var deleted = await _context.Events.Where(e => ids.Contains(e.Id)).ExecuteDeleteAsync(cancellationToken);

        foreach (var item in expired.Where(e => e.HasMedia))
        {
            try
            {
                await _fileStorage.DeleteDirectoryAsync($"event-media/{item.Id}", cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The database rows are gone and no later run finds these files again, so log the failure
                // for manual cleanup instead of failing the whole job.
                _logger.LogError(ex, "Could not delete media files of expired event {EventId}", item.Id);
            }
        }

        return deleted;
    }

    /// <summary>Days after which the rendered images of published and discarded social media posts are deleted.</summary>
    internal const int SocialPostImageRetentionDays = 30;

    /// <summary>
    /// Images of finished posts go first (they may show people); the posts follow with the retention period of past events.
    /// </summary>
    private async Task<int> CleanupSocialPostsAsync(CancellationToken cancellationToken)
    {
        var finished = _context.SocialPosts
            .Where(p => p.Status == SocialPostStatus.Published || p.Status == SocialPostStatus.Discarded || p.Status == SocialPostStatus.Deleted);

        var imageCutoff = DateTime.UtcNow.AddDays(-SocialPostImageRetentionDays);
        foreach (var post in await finished.Where(p => p.ImageCount > 0 && p.UpdatedAt < imageCutoff).ToListAsync(cancellationToken))
        {
            try
            {
                await _fileStorage.DeleteDirectoryAsync(post.ImageDirectory, cancellationToken);
                await _context.SocialPosts.Where(p => p.Id == post.Id)
                    .ExecuteUpdateAsync(p => p.SetProperty(x => x.ImageCount, 0), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The image count is unchanged, so the next run tries again.
                _logger.LogError(ex, "Could not delete images of social media post {PostId}", post.Id);
            }
        }

        if (_appSettings.PastEventRetentionDays <= 0)
        {
            return 0;
        }

        var cutoff = DateTime.UtcNow.AddDays(-_appSettings.PastEventRetentionDays);
        return await finished.Where(p => p.ImageCount == 0 && p.UpdatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<int> CleanupConsumedLoginTokensAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var expiredTokens = await _context.ConsumedLoginTokens
            .Where(t => t.ExpiresAt <= now)
            .ToListAsync(cancellationToken);

        if (expiredTokens.Count == 0)
            return 0;

        _context.ConsumedLoginTokens.RemoveRange(expiredTokens);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogDebug("Deleted {Count} expired consumed login tokens", expiredTokens.Count);
        return expiredTokens.Count;
    }
}
