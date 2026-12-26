using Igevo.Vernetzt.Core.Enums;

namespace Igevo.Vernetzt.Core.Entities;

/// <summary>
/// Event shown in a social media post. The short texts replace title and location in the rendered image only.
/// </summary>
public sealed record SocialPostItem(Guid EventId, string? ShortTitle = null, string? ShortLocation = null);

/// <summary>
/// Post for the social media channels of the operator. Nothing is published without approval.
/// </summary>
public class SocialPost : BaseEntity
{
    public SocialPostKind Kind { get; set; }

    public SocialPostStatus Status { get; set; }

    /// <summary>Event of an event post; null for monthly overviews and once the event has been deleted.</summary>
    public Guid? EventId { get; set; }

    /// <summary>Days before the event for automatically created event posts; null if created manually.</summary>
    public int? LeadDays { get; set; }

    /// <summary>First day of the month of a monthly overview.</summary>
    public DateOnly? Month { get; set; }

    /// <summary>Events shown in the images, stored as JSON.</summary>
    public List<SocialPostItem> Items { get; set; } = [];

    /// <summary>True once a person changed the event selection; it then no longer follows the highlights.</summary>
    public bool ItemsEdited { get; set; }

    /// <summary>Event media deselected by a person, stored as JSON.</summary>
    public List<Guid> ExcludedMediaIds { get; set; } = [];

    public string Caption { get; set; } = string.Empty;

    /// <summary>True once a person changed the text; it is then no longer generated.</summary>
    public bool CaptionEdited { get; set; }

    /// <summary>The content changed after the text was edited, so the text has to be checked.</summary>
    public bool NeedsReview { get; set; }

    public DateTime ScheduledAtUtc { get; set; }

    /// <summary>True once a person changed the time; it then no longer follows the event start.</summary>
    public bool ScheduleEdited { get; set; }

    public DateTime? ApprovedAt { get; set; }

    public Guid? ApprovedById { get; set; }

    public DateTime? PublishedAt { get; set; }

    /// <summary>Hash of everything the images and the generated text depend on.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    public int ImageCount { get; set; }

    /// <summary>Hints about the rendered images (e.g. shortened titles), stored as JSON.</summary>
    public List<string> Warnings { get; set; } = [];

    public virtual Event? Event { get; set; }

    public string ImageDirectory => $"social-posts/{Id}";

    public string GetImagePath(int index) => $"{ImageDirectory}/{index}.jpg";
}
