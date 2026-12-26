namespace Igevo.Vernetzt.Core.Enums;

/// <summary>
/// Content type of a social media post.
/// </summary>
public enum SocialPostKind
{
    /// <summary>Post about a single event, using the event's media.</summary>
    Event = 0,

    /// <summary>Overview of the events of one month, rendered with the template.</summary>
    MonthlyOverview = 1
}
