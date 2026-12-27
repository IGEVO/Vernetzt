namespace Igevo.Vernetzt.Core.Enums;

/// <summary>
/// Approval state of a social media post.
/// </summary>
public enum SocialPostStatus
{
    /// <summary>Waiting for approval.</summary>
    Draft = 0,

    /// <summary>Approved exactly as rendered; any change of the content resets it to <see cref="Draft"/>.</summary>
    Approved = 1,

    /// <summary>Published on the channels.</summary>
    Published = 2,

    /// <summary>Rejected; can be restored or deleted permanently.</summary>
    Discarded = 3,

    /// <summary>Permanently deleted: an empty, never listed row that keeps the draft from being generated again.</summary>
    Deleted = 4
}
