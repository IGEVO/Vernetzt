using System.ComponentModel.DataAnnotations;
using Igevo.Vernetzt.Core.Enums;

namespace Igevo.Vernetzt.Core.DTOs.SocialMedia;

/// <summary>
/// Text areas, colours and maximum font sizes of the templates, in pixels on the 1080 x 1350 canvas.
/// The defaults match a plain background with a margin of 100 pixels.
/// </summary>
public sealed class SocialTemplateDto
{
    private const string ColorPattern = "^#[0-9a-fA-F]{6}$";

    /// <summary>Background colour used while no background image is uploaded.</summary>
    [Required, RegularExpression(ColorPattern)]
    public string BackgroundColor { get; set; } = "#0D4A70";

    [Range(0, 1080)] public int TitleX { get; set; } = 100;
    [Range(0, 1350)] public int TitleY { get; set; } = 950;
    [Range(100, 1080)] public int TitleWidth { get; set; } = 880;
    [Required, RegularExpression("^(left|center|right)$")] public string TitleAlign { get; set; } = "right";
    [Required, RegularExpression(ColorPattern)] public string MonthColor { get; set; } = "#FFFFFF";
    [Range(20, 300)] public int MonthSize { get; set; } = 170;
    [Required, RegularExpression(ColorPattern)] public string YearColor { get; set; } = "#FFFFFF";
    [Range(20, 300)] public int YearSize { get; set; } = 170;

    [Range(0, 1080)] public int EventsX { get; set; } = 100;
    [Range(0, 1350)] public int EventsY { get; set; } = 100;
    [Range(100, 1080)] public int EventsWidth { get; set; } = 780;
    [Range(200, 1350)] public int EventsHeight { get; set; } = 1150;
    [Required, RegularExpression(ColorPattern)] public string DateColor { get; set; } = "#FFB000";
    [Range(20, 200)] public int DateSize { get; set; } = 104;
    [Required, RegularExpression(ColorPattern)] public string EventTitleColor { get; set; } = "#FFFFFF";
    [Range(20, 200)] public int EventTitleSize { get; set; } = 86;
    [Required, RegularExpression(ColorPattern)] public string DetailColor { get; set; } = "#FFFFFF";
    [Range(20, 200)] public int DetailSize { get; set; } = 70;
    [Range(20, 200)] public int OrganizerSize { get; set; } = 52;
}

/// <summary>
/// Schedule, texts and template of the social media posts (SystemAdmin settings).
/// </summary>
public sealed class SocialSettingsDto
{
    /// <summary>Whether drafts are created automatically. Posts can always be created manually.</summary>
    public bool Enabled { get; set; }

    /// <summary>Days before a highlight at which it is posted.</summary>
    [Required, MaxLength(5)]
    public List<int> EventLeadDays { get; set; } = [14, 3];

    public bool MonthlyEnabled { get; set; } = true;

    /// <summary>Days before the first of the month at which the overview is posted.</summary>
    [Range(0, 28)]
    public int MonthlyLeadDays { get; set; } = 3;

    /// <summary>Local time of day (Europe/Berlin) of all posts.</summary>
    [Required, RegularExpression("^([01][0-9]|2[0-3]):[0-5][0-9]$")]
    public string PostTime { get; set; } = "10:00";

    /// <summary>Days before the scheduled time at which the draft is created.</summary>
    [Range(1, 60)]
    public int DraftDays { get; set; } = 7;

    /// <summary>Recipient of the notifications. Empty = contact person of the system settings.</summary>
    [MaxLength(200)]
    public string NotificationEmail { get; set; } = string.Empty;

    [Required, MaxLength(2200)]
    public string EventCaption { get; set; } =
        "{titel}\n\n📅 {datum}\n🕒 {uhrzeit}\n📍 {ort}\n👥 {verein}\n\n{beschreibung}\n\nMehr Infos: {link}";

    [Required, MaxLength(2200)]
    public string MonthlyCaption { get; set; } =
        "Veranstaltungen der Vereine und Organisationen im {monat} {jahr}:\n\n{termine}";

    [Required]
    public SocialTemplateDto Template { get; set; } = new();
}

/// <summary>
/// Files of the template. The value is the route segment used by the API.
/// </summary>
public enum SocialAsset
{
    TitleBackground = 0,
    EventsBackground = 1,
    RegularFont = 2,
    BoldFont = 3,
    ItalicFont = 4
}

/// <summary>
/// Settings together with the uploaded template files.
/// </summary>
public sealed record SocialSettingsResultDto(SocialSettingsDto Settings, IReadOnlyList<SocialAsset> Assets);

public sealed record SocialPostSummaryDto(
    Guid Id, SocialPostKind Kind, SocialPostStatus Status, string Title, DateTime ScheduledAtUtc,
    int ImageCount, bool NeedsReview, string Version, DateTime? PublishedAt);

/// <summary>Event that is part of a post or can be added to a monthly overview.</summary>
public sealed record SocialPostEventDto(
    Guid EventId, string Title, string? Location, string? Organizer, string Date, bool IsHighlight,
    bool Selected, string? ShortTitle, string? ShortLocation);

public sealed record SocialPostMediaDto(Guid Id, string FileName, string PreviewUrl, bool Selected);

/// <summary>
/// A post with everything needed to edit it. <c>BlockingReasons</c> lists why it cannot be approved.
/// </summary>
public sealed record SocialPostDto(
    Guid Id, SocialPostKind Kind, SocialPostStatus Status, string Title, DateTime ScheduledAtUtc,
    string Caption, bool NeedsReview, int ImageCount, string Version,
    IReadOnlyList<string> Warnings, IReadOnlyList<string> BlockingReasons,
    IReadOnlyList<SocialPostEventDto> Events, IReadOnlyList<SocialPostMediaDto> Media,
    DateTime? ApprovedAt, string? ApprovedByName, DateTime? PublishedAt);

/// <summary>Creates a post for an event or for a month (exactly one of both).</summary>
public sealed class CreateSocialPostDto
{
    public Guid? EventId { get; set; }
    public DateOnly? Month { get; set; }
}

public sealed class SocialPostItemDto
{
    public Guid EventId { get; set; }
    [MaxLength(200)] public string? ShortTitle { get; set; }
    [MaxLength(300)] public string? ShortLocation { get; set; }
}

public sealed class UpdateSocialPostDto
{
    [Required(AllowEmptyStrings = true), MaxLength(10_000)]
    public string Caption { get; set; } = string.Empty;

    public DateTime ScheduledAtUtc { get; set; }

    [Required, MaxLength(200)]
    public List<SocialPostItemDto> Items { get; set; } = [];

    [Required, MaxLength(100)]
    public List<Guid> ExcludedMediaIds { get; set; } = [];
}

/// <summary>The version the approving person has seen; approval fails if the content has changed since.</summary>
public sealed class ApproveSocialPostDto
{
    [Required, MaxLength(64)]
    public string Version { get; set; } = string.Empty;
}
