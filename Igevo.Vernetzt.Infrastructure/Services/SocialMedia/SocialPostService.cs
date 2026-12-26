using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Igevo.Vernetzt.Core.Configuration;
using Igevo.Vernetzt.Core.DTOs.SocialMedia;
using Igevo.Vernetzt.Core.Entities;
using Igevo.Vernetzt.Core.Enums;
using Igevo.Vernetzt.Core.Interfaces.Repositories;
using Igevo.Vernetzt.Core.Interfaces.Services;
using Igevo.Vernetzt.Infrastructure.Data;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Igevo.Vernetzt.Infrastructure.Services.SocialMedia;

/// <inheritdoc />
public sealed partial class SocialPostService(
    VernetztDbContext context,
    SocialMediaSettingsService settingsService,
    IFileStorageService fileStorage,
    IAppSettingsService appSettings,
    IEmailService emailService,
    IAuditLogRepository auditLog,
    IOptions<AppSettings> options,
    TimeProvider timeProvider,
    ILogger<SocialPostService> logger) : ISocialPostService
{
    /// <summary>Instagram accepts at most 20 images per post.</summary>
    internal const int MaxImages = 20;
    private const int MaxListedPosts = 200;

    // shortcut: one process per installation; use row versions if Vernetzt ever runs with several instances.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    // ─── Reading ───────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<SocialPostSummaryDto>> GetListAsync(CancellationToken cancellationToken = default)
    {
        var posts = await context.SocialPosts.AsNoTracking().Include(p => p.Event)
            .Where(p => p.Status != SocialPostStatus.Deleted)
            .OrderByDescending(p => p.ScheduledAtUtc)
            .Take(MaxListedPosts)
            .ToListAsync(cancellationToken);
        return posts.Select(p => new SocialPostSummaryDto(
            p.Id, p.Kind, p.Status, GetTitle(p), p.ScheduledAtUtc, p.ImageCount, p.NeedsReview, GetVersion(p), p.PublishedAt)).ToList();
    }

    public async Task<SocialPostDto> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await MapAsync(await FindAsync(id, cancellationToken), cancellationToken);

    public async Task<Stream> GetImageAsync(Guid id, int index, CancellationToken cancellationToken = default)
    {
        var post = await FindAsync(id, cancellationToken);
        if (index < 0 || index >= post.ImageCount) throw new KeyNotFoundException();
        return await fileStorage.DownloadFileAsync(post.GetImagePath(index), cancellationToken);
    }

    public async Task<byte[]> GetArchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var post = await FindAsync(id, cancellationToken);
        using var buffer = new MemoryStream();
        await using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var i = 0; i < post.ImageCount; i++)
            {
                await using var source = await fileStorage.DownloadFileAsync(post.GetImagePath(i), cancellationToken);
                await using var target = await archive.CreateEntry($"{i + 1:00}.jpg", CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                await source.CopyToAsync(target, cancellationToken);
            }

            await using var text = await archive.CreateEntry("text.txt").OpenAsync(cancellationToken);
            await text.WriteAsync(Encoding.UTF8.GetBytes(post.Caption), cancellationToken);
        }

        return buffer.ToArray();
    }

    // ─── Changes by a person ───────────────────────────────────────────────

    public Task<SocialPostDto> CreateAsync(Guid userId, CreateSocialPostDto dto, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async () =>
        {
            if (dto.EventId.HasValue == dto.Month.HasValue)
                throw new InvalidOperationException("Bitte einen Termin oder einen Monat auswählen.");

            var setup = await settingsService.LoadAsync(cancellationToken);
            SocialPost post;
            if (dto.Month is { } day)
            {
                var month = new DateOnly(day.Year, day.Month, 1);
                await context.SocialPosts.Where(p => p.Month == month && p.Status == SocialPostStatus.Deleted).ExecuteDeleteAsync(cancellationToken);
                if (await context.SocialPosts.AnyAsync(p => p.Month == month, cancellationToken))
                    throw new InvalidOperationException("Für diesen Monat gibt es bereits einen Beitrag.");
                var planned = GetSchedule(month, setup.Settings.MonthlyLeadDays, setup.Settings);
                post = new SocialPost { Kind = SocialPostKind.MonthlyOverview, Month = month, ScheduledAtUtc = planned > Now ? planned : NextSlot(setup.Settings) };
            }
            else
            {
                post = new SocialPost { Kind = SocialPostKind.Event, EventId = dto.EventId, ScheduledAtUtc = NextSlot(setup.Settings), ScheduleEdited = true };
            }

            var content = await LoadContentAsync(post, cancellationToken);
            if (post.Kind == SocialPostKind.Event && content.Selected.Count == 0)
                throw new InvalidOperationException("Der Termin wurde nicht gefunden.");
            if (IsOver(post, content)) throw new InvalidOperationException("Der Termin oder Monat liegt bereits in der Vergangenheit.");

            context.SocialPosts.Add(post);
            await RefreshAsync(post, content, setup, cancellationToken);
            await LogAsync(post, AuditAction.Create, userId, "Created social media post", cancellationToken);
            return await MapAsync(post, cancellationToken);
        }, cancellationToken);

    public Task<SocialPostDto> UpdateAsync(Guid userId, Guid id, UpdateSocialPostDto dto, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async () =>
        {
            var post = await FindAsync(id, cancellationToken);
            EnsureStatus(post, SocialPostStatus.Draft, SocialPostStatus.Approved);

            var items = dto.Items.DistinctBy(i => i.EventId)
                .Select(i => new SocialPostItem(i.EventId, NullIfBlank(i.ShortTitle), NullIfBlank(i.ShortLocation))).ToList();
            if (post.Kind == SocialPostKind.Event)
            {
                post.Items = items.Where(i => i.EventId == post.EventId).ToList();
                post.ExcludedMediaIds = dto.ExcludedMediaIds.Distinct().ToList();
            }
            else
            {
                post.ItemsEdited |= !items.Select(i => i.EventId).ToHashSet().SetEquals(post.Items.Select(i => i.EventId));
                post.Items = items;
            }

            var scheduled = dto.ScheduledAtUtc.ToUniversalTime();
            if (scheduled != post.ScheduledAtUtc)
            {
                post.ScheduledAtUtc = scheduled;
                post.ScheduleEdited = true;
            }

            var caption = dto.Caption.ReplaceLineEndings("\n").Trim();
            // An empty text means "generate it again".
            if (caption.Length == 0) post.CaptionEdited = false;
            else if (caption != post.Caption) post.CaptionEdited = true;
            if (post.CaptionEdited) post.Caption = caption;

            ResetApproval(post);
            await RefreshAsync(post, await LoadContentAsync(post, cancellationToken), await settingsService.LoadAsync(cancellationToken), cancellationToken);
            // The person has just seen and saved the text.
            post.NeedsReview = false;
            await context.SaveChangesAsync(cancellationToken);
            await LogAsync(post, AuditAction.Update, userId, "Updated social media post", cancellationToken);
            return await MapAsync(post, cancellationToken);
        }, cancellationToken);

    public Task<SocialPostDto> ApproveAsync(Guid userId, Guid id, string version, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async () =>
        {
            var post = await FindAsync(id, cancellationToken);
            EnsureStatus(post, SocialPostStatus.Draft);

            var content = await LoadContentAsync(post, cancellationToken);
            await RefreshAsync(post, content, await settingsService.LoadAsync(cancellationToken), cancellationToken);
            if (GetVersion(post) != version)
                throw new InvalidOperationException("Der Beitrag hat sich inzwischen geändert. Bitte prüfe ihn noch einmal.");
            if (GetBlockingReasons(post, content) is [var reason, ..]) throw new InvalidOperationException(reason);

            post.Status = SocialPostStatus.Approved;
            post.ApprovedAt = Now;
            post.ApprovedById = userId;
            post.NeedsReview = false;
            await context.SaveChangesAsync(cancellationToken);
            await LogAsync(post, AuditAction.Update, userId, "Approved social media post", cancellationToken);
            return await MapAsync(post, cancellationToken);
        }, cancellationToken);

    public Task<SocialPostDto> ReopenAsync(Guid userId, Guid id, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async () =>
        {
            var post = await FindAsync(id, cancellationToken);
            EnsureStatus(post, SocialPostStatus.Approved, SocialPostStatus.Discarded);
            var content = await LoadContentAsync(post, cancellationToken);
            if (IsOver(post, content)) throw new InvalidOperationException("Der Termin oder Monat liegt bereits in der Vergangenheit.");
            ResetApproval(post);
            await RefreshAsync(post, content, await settingsService.LoadAsync(cancellationToken), cancellationToken);
            await LogAsync(post, AuditAction.Update, userId, "Reopened social media post", cancellationToken);
            return await MapAsync(post, cancellationToken);
        }, cancellationToken);

    public Task<SocialPostDto> DiscardAsync(Guid userId, Guid id, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async () =>
        {
            var post = await FindAsync(id, cancellationToken);
            EnsureStatus(post, SocialPostStatus.Draft, SocialPostStatus.Approved);
            ResetApproval(post);
            post.Status = SocialPostStatus.Discarded;
            await context.SaveChangesAsync(cancellationToken);
            await LogAsync(post, AuditAction.Update, userId, "Discarded social media post", cancellationToken);
            return await MapAsync(post, cancellationToken);
        }, cancellationToken);

    public Task DeleteAsync(Guid userId, Guid id, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async () =>
        {
            var post = await FindAsync(id, cancellationToken);
            EnsureStatus(post, SocialPostStatus.Discarded);
            await LogAsync(post, AuditAction.Delete, userId, "Deleted social media post", cancellationToken);
            await fileStorage.DeleteDirectoryAsync(post.ImageDirectory, cancellationToken);

            context.SocialPosts.Remove(post);
            if (post.LeadDays.HasValue || post.Month.HasValue)
            {
                context.SocialPosts.Add(new SocialPost
                {
                    Kind = post.Kind, Status = SocialPostStatus.Deleted, EventId = post.EventId, LeadDays = post.LeadDays,
                    Month = post.Month, ScheduledAtUtc = post.ScheduledAtUtc
                });
            }

            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public Task<SocialPostDto> MarkPublishedAsync(Guid userId, Guid id, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(async () =>
        {
            var post = await FindAsync(id, cancellationToken);
            EnsureStatus(post, SocialPostStatus.Approved);
            post.Status = SocialPostStatus.Published;
            post.PublishedAt = Now;
            await context.SaveChangesAsync(cancellationToken);
            await LogAsync(post, AuditAction.Update, userId, "Marked social media post as published", cancellationToken);
            return await MapAsync(post, cancellationToken);
        }, cancellationToken);

    // ─── Background job ────────────────────────────────────────────────────

    public async Task SyncAsync(CancellationToken cancellationToken = default)
    {
        var messages = await RunExclusiveAsync(async () =>
        {
            var setup = await settingsService.LoadAsync(cancellationToken);
            var result = new List<string>();
            await UpdateOpenPostsAsync(setup, result, cancellationToken);
            if (setup.Settings.Enabled) await CreateDueDraftsAsync(setup, result, cancellationToken);
            return result;
        }, cancellationToken);

        if (messages.Count > 0) await NotifyAsync(messages, cancellationToken);
    }

    private async Task UpdateOpenPostsAsync(Setup setup, List<string> messages, CancellationToken cancellationToken)
    {
        var posts = await context.SocialPosts
            .Where(p => p.Status == SocialPostStatus.Draft || p.Status == SocialPostStatus.Approved)
            .ToListAsync(cancellationToken);

        foreach (var post in posts)
        {
            try
            {
                var content = await LoadContentAsync(post, cancellationToken);
                if (post.Kind == SocialPostKind.Event &&
                    (content.Selected.Count == 0 || (post.LeadDays.HasValue && !content.Selected[0].IsHighlight)))
                {
                    // Event deleted or no longer a highlight. The row goes as well, so that the draft returns with the highlight.
                    context.SocialPosts.Remove(post);
                    await context.SaveChangesAsync(cancellationToken);
                    await fileStorage.DeleteDirectoryAsync(post.ImageDirectory, cancellationToken);
                    continue;
                }

                if (IsOver(post, content))
                {
                    // Approved posts stay visible: they may have been published by hand without being marked.
                    if (post.Status == SocialPostStatus.Approved) continue;
                    post.Status = SocialPostStatus.Discarded;
                    await context.SaveChangesAsync(cancellationToken);
                    continue;
                }

                var wasApproved = post.Status == SocialPostStatus.Approved;
                if (!post.ScheduleEdited && post is { Kind: SocialPostKind.Event, LeadDays: { } leadDays })
                    post.ScheduledAtUtc = GetSchedule(SocialText.Days(content.Selected[0]).First, leadDays, setup.Settings);
                await RefreshAsync(post, content, setup, cancellationToken);
                if (wasApproved && post.Status == SocialPostStatus.Draft)
                    messages.Add($"Freigabe aufgehoben, weil sich der Inhalt geändert hat: {GetTitle(post, content)}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One broken post must not block the others.
                logger.LogError(ex, "Could not update social media post {PostId}", post.Id);
                context.ChangeTracker.Clear();
            }
        }
    }

    private async Task CreateDueDraftsAsync(Setup setup, List<string> messages, CancellationToken cancellationToken)
    {
        var settings = setup.Settings;
        var candidates = new List<SocialPost>();
        bool IsDue(DateTime scheduled) => scheduled > Now && scheduled.AddDays(-settings.DraftDays) <= Now;

        if (settings.EventLeadDays.Count > 0)
        {
            var until = Now.AddDays(settings.EventLeadDays.Max() + settings.DraftDays + 1);
            var events = await context.Events.AsNoTracking()
                .Where(e => e.IsHighlight && e.StartUtc > Now && e.StartUtc < until).ToListAsync(cancellationToken);
            var existing = (await context.SocialPosts.Where(p => p.EventId != null && p.LeadDays != null)
                .Select(p => new { p.EventId, p.LeadDays }).ToListAsync(cancellationToken)).ToHashSet();
            candidates.AddRange(
                from e in events
                from lead in settings.EventLeadDays
                let scheduled = GetSchedule(SocialText.Days(e).First, lead, settings)
                where IsDue(scheduled) && !existing.Contains(new { EventId = (Guid?)e.Id, LeadDays = (int?)lead })
                select new SocialPost { Kind = SocialPostKind.Event, EventId = e.Id, LeadDays = lead, ScheduledAtUtc = scheduled });
        }

        if (settings.MonthlyEnabled)
        {
            var today = DateOnly.FromDateTime(SocialText.ToLocal(Now));
            // Lead time (28) and draft days (60) reach at most three months ahead.
            for (var offset = 1; offset <= 3; offset++)
            {
                var month = new DateOnly(today.Year, today.Month, 1).AddMonths(offset);
                var scheduled = GetSchedule(month, settings.MonthlyLeadDays, settings);
                if (IsDue(scheduled) && !await context.SocialPosts.AnyAsync(p => p.Month == month, cancellationToken))
                    candidates.Add(new SocialPost { Kind = SocialPostKind.MonthlyOverview, Month = month, ScheduledAtUtc = scheduled });
            }
        }

        foreach (var post in candidates)
        {
            try
            {
                var content = await LoadContentAsync(post, cancellationToken);
                // A month without highlights gets its draft as soon as there is one.
                if (content.Selected.Count == 0) continue;
                context.SocialPosts.Add(post);
                await RefreshAsync(post, content, setup, cancellationToken);
                messages.Add($"Neuer Entwurf: {GetTitle(post, content)}, geplant für {SocialText.ToLocal(post.ScheduledAtUtc):dd.MM.yyyy HH:mm} Uhr");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Could not create social media post for event {EventId} or month {Month}", post.EventId, post.Month);
                context.ChangeTracker.Clear();
            }
        }
    }

    private async Task NotifyAsync(List<string> messages, CancellationToken cancellationToken)
    {
        var (settings, _) = await settingsService.LoadAsync(cancellationToken);
        var recipient = settings.NotificationEmail.Length > 0
            ? settings.NotificationEmail
            : await appSettings.GetValueAsync("ContactEmail", cancellationToken);
        if (string.IsNullOrWhiteSpace(recipient)) return;

        var url = $"{options.Value.BaseUrl.TrimEnd('/')}/social-media";
        var html = EmailTemplateHelper.WrapInTemplate(options.Value.BaseUrl.TrimEnd('/'), $"""
            <h2>Social-Media-Beiträge</h2>
            <ul>{string.Concat(messages.Select(m => $"<li>{WebUtility.HtmlEncode(m)}</li>"))}</ul>
            <p>Ohne Freigabe wird kein Beitrag veröffentlicht: <a href="{WebUtility.HtmlEncode(url)}">Beiträge prüfen</a></p>
            """);
        var text = $"Social-Media-Beiträge\n\n{string.Join('\n', messages.Select(m => $"- {m}"))}\n\nOhne Freigabe wird kein Beitrag veröffentlicht: {url}";
        if (!await emailService.SendEmailAsync(recipient, "Vernetzt: Social-Media-Beiträge prüfen", html, text, cancellationToken))
            logger.LogWarning("Social media notification could not be sent");
    }

    // ─── Content ───────────────────────────────────────────────────────────

    /// <summary>Current events of a post: all that can be selected and the selected ones, both by start.</summary>
    private sealed record Content(IReadOnlyList<Event> Available, IReadOnlyList<Event> Selected);

    private async Task<Content> LoadContentAsync(SocialPost post, CancellationToken cancellationToken)
    {
        var query = context.Events.AsNoTracking()
            .Include(e => e.Club)
            .Include(e => e.Department).ThenInclude(d => d!.Club)
            .Include(e => e.Media)
            .AsSplitQuery();

        if (post.Kind == SocialPostKind.Event)
        {
            var found = await query.Where(e => e.Id == post.EventId).ToListAsync(cancellationToken);
            return new Content(found, found);
        }

        var month = post.Month!.Value;
        var fromUtc = SocialText.ToUtc(month, TimeOnly.MinValue);
        var toUtc = SocialText.ToUtc(month.AddMonths(1), TimeOnly.MinValue);
        var available = (await query.Where(e => e.StartUtc < toUtc && e.EndUtc > fromUtc).ToListAsync(cancellationToken))
            // The night of the last day of the previous month still belongs to that month.
            .Where(e => SocialText.Days(e).Last >= month)
            .OrderBy(e => e.StartUtc).ThenBy(e => e.Title, StringComparer.Ordinal).ToList();

        var chosen = post.Items.Select(i => i.EventId).ToHashSet();
        return new Content(available, available.Where(e => post.ItemsEdited ? chosen.Contains(e.Id) : e.IsHighlight).ToList());
    }

    /// <summary>
    /// Renders images and text again if anything they depend on has changed, and then resets an approval.
    /// This covers every way an event can change, without hooks in the event service.
    /// </summary>
    private async Task RefreshAsync(SocialPost post, Content content, Setup setup, CancellationToken cancellationToken)
    {
        if (post.Kind == SocialPostKind.MonthlyOverview)
        {
            var known = post.Items.ToDictionary(i => i.EventId);
            var items = content.Selected.Select(e => known.GetValueOrDefault(e.Id) ?? new SocialPostItem(e.Id)).ToList();
            if (!items.SequenceEqual(post.Items)) post.Items = items;
        }

        var caption = CreateCaption(post, content, setup.Settings);
        if (!post.CaptionEdited) post.Caption = caption;

        var fingerprint = GetFingerprint(post, content, setup, caption);
        if (fingerprint != post.Fingerprint || (post.ImageCount == 0 && content.Selected.Count > 0))
        {
            var isNew = post.Fingerprint.Length == 0;
            var pages = await RenderAsync(post, content, setup, cancellationToken);
            await fileStorage.DeleteDirectoryAsync(post.ImageDirectory, cancellationToken);
            for (var i = 0; i < pages.Images.Count; i++)
                await fileStorage.UploadFileWithExactPathAsync(new MemoryStream(pages.Images[i]), post.GetImagePath(i), cancellationToken);

            if (fingerprint != post.Fingerprint)
            {
                post.NeedsReview |= !isNew && post.CaptionEdited;
                ResetApproval(post);
            }

            post.Fingerprint = fingerprint;
            post.ImageCount = pages.Images.Count;
            post.Warnings = pages.Warnings.ToList();
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task<RenderedPages> RenderAsync(SocialPost post, Content content, Setup setup, CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        if (post.Kind == SocialPostKind.Event)
        {
            var images = new List<byte[]>();
            foreach (var media in GetMedia(content).Where(m => !post.ExcludedMediaIds.Contains(m.Id)))
            {
                try
                {
                    await using var stream = await fileStorage.DownloadFileAsync(media.FilePath, cancellationToken);
                    using var buffer = new MemoryStream();
                    await stream.CopyToAsync(buffer, cancellationToken);
                    images.Add(SocialImageRenderer.RenderMedia(buffer.ToArray()));
                }
                catch (Exception ex) when (ex is IOException or MagickException or InvalidOperationException)
                {
                    logger.LogWarning(ex, "Could not render media {MediaId} for social media post {PostId}", media.Id, post.Id);
                    warnings.Add($"„{media.FileName}“ konnte nicht verarbeitet werden und fehlt im Beitrag.");
                }
            }

            if (images.Count > 0) return new RenderedPages(images, warnings);
        }

        if (content.Selected.Count == 0) return new RenderedPages([], warnings);

        var template = await settingsService.LoadTemplateAsync(setup.Settings.Template, setup.Assets, cancellationToken);
        var items = post.Items.ToDictionary(i => i.EventId);
        var pages = SocialImageRenderer.RenderEvents(template, content.Selected.Select(e =>
        {
            var item = items.GetValueOrDefault(e.Id);
            return new EventBlock(SocialText.Date(e), item?.ShortTitle ?? e.Title, SocialText.Time(e),
                item?.ShortLocation ?? e.Location, SocialText.Organizer(e, shortNames: true));
        }).ToList());

        IReadOnlyList<byte[]> all = post.Month is { } month
            ? [SocialImageRenderer.RenderTitle(template, SocialText.MonthName(month), month.Year.ToString(CultureInfo.InvariantCulture)), .. pages.Images]
            : pages.Images;
        return new RenderedPages(all, [.. warnings, .. pages.Warnings]);
    }

    private string CreateCaption(SocialPost post, Content content, SocialSettingsDto settings)
    {
        if (post.Month is { } month) return SocialText.MonthlyCaption(settings.MonthlyCaption, month, content.Selected);
        return content.Selected is [var e, ..] ? SocialText.EventCaption(settings.EventCaption, e, GetPublicUrl(e)) : post.Caption;
    }

    private static string GetFingerprint(SocialPost post, Content content, Setup setup, string caption) => Hash(JsonSerializer.Serialize(new
    {
        Caption = caption,
        setup.Settings.Template,
        setup.Assets,
        post.Items,
        post.ExcludedMediaIds,
        Events = content.Selected.Select(e => new
        {
            e.Id, e.Title, e.Location, e.StartUtc, e.EndUtc, e.IsAllDay, Organizer = SocialText.Organizer(e, shortNames: true),
            Media = post.Kind == SocialPostKind.Event ? GetMedia(content).Select(m => m.Id) : null
        })
    }));

    /// <summary>What a person approves: rendered content, text and time.</summary>
    private static string GetVersion(SocialPost post) =>
        Hash($"{post.Fingerprint}|{post.ScheduledAtUtc.Ticks}|{post.Caption}");

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Images of an event post: poster, cover, then the other images.</summary>
    private static List<EventMedia> GetMedia(Content content) => content.Selected.SelectMany(e => e.Media)
        .Where(m => m.HasPreview)
        .OrderBy(m => m.Type switch { EventMediaType.Poster => 0, EventMediaType.Cover => 1, _ => 2 })
        .ThenBy(m => m.SortOrder).ThenBy(m => m.Id)
        .ToList();

    // ─── Rules ─────────────────────────────────────────────────────────────

    private List<string> GetBlockingReasons(SocialPost post, Content content)
    {
        var reasons = new List<string>();
        if (content.Selected.Count == 0) reasons.Add("Der Beitrag enthält keine Termine.");
        else if (IsOver(post, content)) reasons.Add("Der Termin oder Monat liegt bereits in der Vergangenheit.");
        else if (post.ImageCount == 0) reasons.Add("Der Beitrag enthält kein Bild.");
        if (post.ImageCount > MaxImages) reasons.Add($"Der Beitrag hat {post.ImageCount} Bilder, erlaubt sind höchstens {MaxImages}. Bitte Termine oder Bilder abwählen.");
        if (post.Caption.Length == 0) reasons.Add("Der Text fehlt.");
        if (post.Caption.Length > SocialText.MaxCaptionLength) reasons.Add($"Der Text hat {post.Caption.Length} Zeichen, erlaubt sind höchstens {SocialText.MaxCaptionLength}.");
        if (SocialText.CountHashtags(post.Caption) > SocialText.MaxHashtags) reasons.Add($"Der Text enthält mehr als {SocialText.MaxHashtags} Hashtags.");
        return reasons;
    }

    private bool IsOver(SocialPost post, Content content) => post.Month is { } month
        ? SocialText.ToUtc(month.AddMonths(1), TimeOnly.MinValue) <= Now
        : content.Selected.Count > 0 && content.Selected[0].EndUtc <= Now;

    private static void EnsureStatus(SocialPost post, params SocialPostStatus[] allowed)
    {
        if (!allowed.Contains(post.Status))
            throw new InvalidOperationException("Das ist im aktuellen Status des Beitrags nicht möglich. Bitte lade die Seite neu.");
    }

    private static void ResetApproval(SocialPost post)
    {
        post.Status = SocialPostStatus.Draft;
        post.ApprovedAt = null;
        post.ApprovedById = null;
    }

    private static DateTime GetSchedule(DateOnly day, int leadDays, SocialSettingsDto settings) =>
        SocialText.ToUtc(day.AddDays(-leadDays), GetPostTime(settings));

    private DateTime NextSlot(SocialSettingsDto settings)
    {
        var today = DateOnly.FromDateTime(SocialText.ToLocal(Now));
        var slot = SocialText.ToUtc(today, GetPostTime(settings));
        return slot > Now ? slot : SocialText.ToUtc(today.AddDays(1), GetPostTime(settings));
    }

    private static TimeOnly GetPostTime(SocialSettingsDto settings) => TimeOnly.ParseExact(settings.PostTime, "HH:mm", CultureInfo.InvariantCulture);

    // ─── Helpers ───────────────────────────────────────────────────────────

    private static async Task<T> RunExclusiveAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return await action();
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<SocialPost> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await context.SocialPosts.FirstOrDefaultAsync(p => p.Id == id, cancellationToken) ?? throw new KeyNotFoundException();

    private Task LogAsync(SocialPost post, AuditAction action, Guid userId, string description, CancellationToken cancellationToken) =>
        auditLog.LogAsync(nameof(SocialPost), post.Id, action, userId, null, description, cancellationToken);

    private async Task<SocialPostDto> MapAsync(SocialPost post, CancellationToken cancellationToken)
    {
        var content = await LoadContentAsync(post, cancellationToken);
        var items = post.Items.ToDictionary(i => i.EventId);
        var selected = content.Selected.Select(e => e.Id).ToHashSet();
        var approvedBy = post.ApprovedById is { } userId
            ? await context.Users.Where(u => u.Id == userId).Select(u => u.FirstName + " " + u.LastName).FirstOrDefaultAsync(cancellationToken)
            : null;

        return new SocialPostDto(
            post.Id, post.Kind, post.Status, GetTitle(post, content), post.ScheduledAtUtc, post.Caption, post.NeedsReview,
            post.ImageCount, GetVersion(post), post.Warnings,
            post.Status == SocialPostStatus.Draft ? GetBlockingReasons(post, content) : [],
            content.Available.Select(e => new SocialPostEventDto(
                e.Id, e.Title, e.Location, SocialText.Organizer(e, shortNames: true), SocialText.Date(e), e.IsHighlight,
                selected.Contains(e.Id), items.GetValueOrDefault(e.Id)?.ShortTitle, items.GetValueOrDefault(e.Id)?.ShortLocation)).ToList(),
            post.Kind == SocialPostKind.Event
                ? GetMedia(content).Select(m => new SocialPostMediaDto(
                    m.Id, m.FileName, $"/api/events/{m.EventId}/media/{m.Id}/preview/160", !post.ExcludedMediaIds.Contains(m.Id))).ToList()
                : [],
            post.ApprovedAt, approvedBy, post.PublishedAt);
    }

    private static string GetTitle(SocialPost post, Content? content = null) => post.Month is { } month
        ? $"Monatsübersicht {SocialText.MonthName(month)} {month.Year}"
        : (content?.Selected is [var first, ..] ? first : post.Event)?.Title ?? "Gelöschter Termin";

    private string? GetPublicUrl(Event e)
    {
        var baseUrl = options.Value.PublicWebUrl?.Trim().TrimEnd('/');
        return string.IsNullOrEmpty(baseUrl) ? null : $"{baseUrl}/veranstaltungen/{e.Id}/{ToSlug(e.Title)}";
    }

    /// <summary>Mirrors toSlug in Igevo.Vernetzt.PublicWeb/app/utils/slug.ts.</summary>
    private static string ToSlug(string value)
    {
        var ascii = Diacritics().Replace(value.Normalize(NormalizationForm.FormD), "").Replace("ß", "ss").ToLowerInvariant();
        var slug = NotSlug().Replace(ascii, "-").Trim('-');
        return slug.Length == 0 ? "eintrag" : slug;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex(@"[\u0300-\u036f]")]
    private static partial Regex Diacritics();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();
}
