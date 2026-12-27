using Igevo.Vernetzt.Core.DTOs.SocialMedia;

namespace Igevo.Vernetzt.Core.Interfaces.Services;

/// <summary>
/// Schedule, texts and template of the social media posts. Invalid input throws
/// <see cref="InvalidOperationException"/> with a German message.
/// </summary>
public interface ISocialMediaSettingsService
{
    Task<SocialSettingsResultDto> GetAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(Guid userId, SocialSettingsDto settings, CancellationToken cancellationToken = default);

    /// <summary>Validates and stores a background image or font.</summary>
    Task SaveAssetAsync(Guid userId, SocialAsset asset, Stream content, CancellationToken cancellationToken = default);
    Task DeleteAssetAsync(Guid userId, SocialAsset asset, CancellationToken cancellationToken = default);

    /// <summary>Renders title page and event pages with sample events, using a template that is not saved yet.</summary>
    Task<IReadOnlyList<byte[]>> RenderPreviewAsync(SocialTemplateDto template, CancellationToken cancellationToken = default);
}

/// <summary>
/// Drafts, approval and content of the social media posts. Invalid input throws
/// <see cref="InvalidOperationException"/>, unknown posts <see cref="KeyNotFoundException"/>.
/// </summary>
public interface ISocialPostService
{
    Task<IReadOnlyList<SocialPostSummaryDto>> GetListAsync(CancellationToken cancellationToken = default);
    Task<SocialPostDto> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task<SocialPostDto> CreateAsync(Guid userId, CreateSocialPostDto dto, CancellationToken cancellationToken = default);

    /// <summary>Saves the changes and resets an approval.</summary>
    Task<SocialPostDto> UpdateAsync(Guid userId, Guid id, UpdateSocialPostDto dto, CancellationToken cancellationToken = default);

    /// <summary>Approves exactly the given version; fails if the content has changed since.</summary>
    Task<SocialPostDto> ApproveAsync(Guid userId, Guid id, string version, CancellationToken cancellationToken = default);

    /// <summary>Turns an approved or discarded post into a draft again.</summary>
    Task<SocialPostDto> ReopenAsync(Guid userId, Guid id, CancellationToken cancellationToken = default);
    Task<SocialPostDto> DiscardAsync(Guid userId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>Permanently deletes a discarded post; it is not generated automatically again.</summary>
    Task DeleteAsync(Guid userId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>Marks an approved post as published by hand.</summary>
    Task<SocialPostDto> MarkPublishedAsync(Guid userId, Guid id, CancellationToken cancellationToken = default);

    /// <param name="id">Post</param>
    /// <param name="index">Zero-based position of the image</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<Stream> GetImageAsync(Guid id, int index, CancellationToken cancellationToken = default);

    /// <summary>ZIP archive with all images and the text.</summary>
    Task<byte[]> GetArchiveAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Creates due drafts, updates open posts whose content changed and sends the notification.</summary>
    Task SyncAsync(CancellationToken cancellationToken = default);
}
