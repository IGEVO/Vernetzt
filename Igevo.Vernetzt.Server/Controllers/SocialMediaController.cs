using System.Security.Claims;
using Igevo.Vernetzt.Core.DTOs;
using Igevo.Vernetzt.Core.DTOs.SocialMedia;
using Igevo.Vernetzt.Core.Interfaces.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Igevo.Vernetzt.Server.Controllers;

/// <summary>
/// Social media posts of the operator: drafts and approval (system admins and managers), schedule and
/// template (system admins only).
/// </summary>
[ApiController]
[Route("api/social-media")]
[Authorize(Roles = "SystemAdmin,Manager")]
[Produces("application/json")]
public class SocialMediaController(ISocialPostService posts, ISocialMediaSettingsService settings) : ControllerBase
{
    private const string AdminRole = "SystemAdmin";

    [HttpGet("posts")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SocialPostSummaryDto>>), StatusCodes.Status200OK)]
    public Task<ActionResult> GetPosts(CancellationToken cancellationToken = default) =>
        Run(async () => await posts.GetListAsync(cancellationToken));

    [HttpGet("posts/{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse<SocialPostDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<ActionResult> GetPost(Guid id, CancellationToken cancellationToken = default) =>
        Run(async () => await posts.GetAsync(id, cancellationToken));

    /// <summary>
    /// Creates a draft for an event or a month.
    /// </summary>
    [HttpPost("posts")]
    [ProducesResponseType(typeof(ApiResponse<SocialPostDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public Task<ActionResult> CreatePost([FromBody] CreateSocialPostDto dto, CancellationToken cancellationToken = default) =>
        Run(async () => await posts.CreateAsync(GetUserId(), dto, cancellationToken));

    /// <summary>
    /// Saves changes; an approved post becomes a draft again.
    /// </summary>
    [HttpPut("posts/{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse<SocialPostDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<ActionResult> UpdatePost(Guid id, [FromBody] UpdateSocialPostDto dto, CancellationToken cancellationToken = default) =>
        Run(async () => await posts.UpdateAsync(GetUserId(), id, dto, cancellationToken));

    [HttpPost("posts/{id:guid}/approve")]
    [ProducesResponseType(typeof(ApiResponse<SocialPostDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<ActionResult> ApprovePost(Guid id, [FromBody] ApproveSocialPostDto dto, CancellationToken cancellationToken = default) =>
        Run(async () => await posts.ApproveAsync(GetUserId(), id, dto.Version, cancellationToken));

    /// <summary>
    /// Withdraws an approval or restores a discarded post.
    /// </summary>
    [HttpPost("posts/{id:guid}/reopen")]
    [ProducesResponseType(typeof(ApiResponse<SocialPostDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<ActionResult> ReopenPost(Guid id, CancellationToken cancellationToken = default) =>
        Run(async () => await posts.ReopenAsync(GetUserId(), id, cancellationToken));

    [HttpPost("posts/{id:guid}/discard")]
    [ProducesResponseType(typeof(ApiResponse<SocialPostDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<ActionResult> DiscardPost(Guid id, CancellationToken cancellationToken = default) =>
        Run(async () => await posts.DiscardAsync(GetUserId(), id, cancellationToken));

    /// <summary>
    /// Permanently deletes a discarded post.
    /// </summary>
    [HttpDelete("posts/{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<ActionResult> DeletePost(Guid id, CancellationToken cancellationToken = default) =>
        Run(async () =>
        {
            await posts.DeleteAsync(GetUserId(), id, cancellationToken);
            return true;
        });

    /// <summary>
    /// Marks an approved post as published by hand.
    /// </summary>
    [HttpPost("posts/{id:guid}/published")]
    [ProducesResponseType(typeof(ApiResponse<SocialPostDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public Task<ActionResult> MarkPostPublished(Guid id, CancellationToken cancellationToken = default) =>
        Run(async () => await posts.MarkPublishedAsync(GetUserId(), id, cancellationToken));

    [HttpGet("posts/{id:guid}/images/{index:int}")]
    [Produces("image/jpeg")]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPostImage(Guid id, int index, CancellationToken cancellationToken = default)
    {
        try
        {
            Response.Headers.CacheControl = "no-store";
            return File(await posts.GetImageAsync(id, index, cancellationToken), "image/jpeg");
        }
        catch (Exception ex) when (ex is KeyNotFoundException or FileNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>
    /// Downloads all images and the text as ZIP archive for publishing by hand.
    /// </summary>
    [HttpGet("posts/{id:guid}/archive")]
    [Produces("application/zip")]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPostArchive(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            return File(await posts.GetArchiveAsync(id, cancellationToken), "application/zip", "social-media-beitrag.zip");
        }
        catch (Exception ex) when (ex is KeyNotFoundException or FileNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpGet("settings")]
    [Authorize(Roles = AdminRole)]
    [ProducesResponseType(typeof(ApiResponse<SocialSettingsResultDto>), StatusCodes.Status200OK)]
    public Task<ActionResult> GetSettings(CancellationToken cancellationToken = default) =>
        Run(async () => await settings.GetAsync(cancellationToken));

    [HttpPut("settings")]
    [Authorize(Roles = AdminRole)]
    [ProducesResponseType(typeof(ApiResponse<SocialSettingsResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public Task<ActionResult> SaveSettings([FromBody] SocialSettingsDto dto, CancellationToken cancellationToken = default) =>
        Run(async () =>
        {
            await settings.SaveAsync(GetUserId(), dto, cancellationToken);
            return await settings.GetAsync(cancellationToken);
        });

    /// <summary>
    /// Uploads a background image or font of the template.
    /// </summary>
    [HttpPost("settings/files/{asset}")]
    [Authorize(Roles = AdminRole)]
    [RequestSizeLimit(16 * 1024 * 1024)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public Task<ActionResult> UploadTemplateFile(SocialAsset asset, IFormFile? file, CancellationToken cancellationToken = default) =>
        Run(async () =>
        {
            EnsureDefined(asset);
            if (file is null || file.Length == 0) throw new InvalidOperationException("Keine Datei ausgewählt.");
            await using var stream = file.OpenReadStream();
            await settings.SaveAssetAsync(GetUserId(), asset, stream, cancellationToken);
            return true;
        });

    [HttpDelete("settings/files/{asset}")]
    [Authorize(Roles = AdminRole)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public Task<ActionResult> DeleteTemplateFile(SocialAsset asset, CancellationToken cancellationToken = default) =>
        Run(async () =>
        {
            EnsureDefined(asset);
            await settings.DeleteAssetAsync(GetUserId(), asset, cancellationToken);
            return true;
        });

    /// <summary>
    /// Renders sample pages with a template that is not saved yet (JPEG images, Base64).
    /// </summary>
    [HttpPost("settings/preview")]
    [Authorize(Roles = AdminRole)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<byte[]>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public Task<ActionResult> PreviewTemplate([FromBody] SocialTemplateDto template, CancellationToken cancellationToken = default) =>
        Run(async () => await settings.RenderPreviewAsync(template, cancellationToken));

    private static void EnsureDefined(SocialAsset asset)
    {
        if (!Enum.IsDefined(asset)) throw new InvalidOperationException("Unbekannte Vorlagendatei.");
    }

    private async Task<ActionResult> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(ApiResponse<T>.CreateSuccess(await action()));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ApiResponse<object>.CreateError(ex.Message, "VALIDATION_ERROR"));
        }
        catch (KeyNotFoundException)
        {
            return NotFound(ApiResponse<object>.CreateError("Eintrag nicht gefunden.", "NOT_FOUND"));
        }
    }

    private Guid GetUserId() => Guid.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
}
