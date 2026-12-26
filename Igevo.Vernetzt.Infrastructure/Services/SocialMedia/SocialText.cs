using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Igevo.Vernetzt.Core.Entities;

namespace Igevo.Vernetzt.Infrastructure.Services.SocialMedia;

/// <summary>
/// Date, time and caption texts of social media posts (German, local time of the clubs).
/// </summary>
internal static partial class SocialText
{
    internal const int MaxCaptionLength = 2200;
    internal const int MaxHashtags = 30;
    private const int MaxDescriptionLength = 500;

    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Berlin);

    public static DateTime ToUtc(DateOnly day, TimeOnly time)
    {
        var local = day.ToDateTime(time);
        // The hour skipped in spring does not exist: use the next valid time.
        if (Berlin.IsInvalidTime(local)) local = local.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, Berlin);
    }

    /// <summary>First and last day (inclusive). Events that end during the following night count as one day.</summary>
    public static (DateOnly First, DateOnly Last) Days(Event e)
    {
        var start = ToLocal(e.StartUtc);
        var end = ToLocal(e.EndUtc);
        var first = DateOnly.FromDateTime(start);
        var last = DateOnly.FromDateTime(end);
        // The end is exclusive: midnight still belongs to the previous day.
        if (end.TimeOfDay == TimeSpan.Zero) last = last.AddDays(-1);
        else if (!e.IsAllDay && last == first.AddDays(1) && end.TimeOfDay <= TimeSpan.FromHours(6)) last = first;
        return (first, last < first ? first : last);
    }

    /// <summary>For example "07.02.", "04. + 05.07.", "31.07. + 01.08." or "04. - 08.07.".</summary>
    public static string Date(Event e)
    {
        var (first, last) = Days(e);
        if (first == last) return first.ToString("dd.MM.", CultureInfo.InvariantCulture);
        var from = first.ToString(first.Month == last.Month && first.Year == last.Year ? "dd." : "dd.MM.", CultureInfo.InvariantCulture);
        var separator = last == first.AddDays(1) ? "+" : "-";
        return $"{from} {separator} {last.ToString("dd.MM.", CultureInfo.InvariantCulture)}";
    }

    /// <summary>For example "13:00 - 17:00 Uhr"; "ab 10:00 Uhr" for several days; null for all-day events.</summary>
    public static string? Time(Event e)
    {
        if (e.IsAllDay) return null;
        var (first, last) = Days(e);
        var start = ToLocal(e.StartUtc).ToString("HH:mm", CultureInfo.InvariantCulture);
        return first == last
            ? $"{start} - {ToLocal(e.EndUtc).ToString("HH:mm", CultureInfo.InvariantCulture)} Uhr"
            : $"ab {start} Uhr";
    }

    /// <summary>Club and department; the image uses the short names if there are any.</summary>
    public static string? Organizer(Event e, bool shortNames)
    {
        var club = e.Club ?? e.Department?.Club;
        string? Name(string? name, string? shortName) => shortNames && !string.IsNullOrWhiteSpace(shortName) ? shortName : name;
        var parts = new[] { Name(club?.Name, club?.ShortName), Name(e.Department?.Name, e.Department?.ShortName) }
            .Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return parts.Count == 0 ? null : string.Join(" – ", parts);
    }

    public static string MonthName(DateOnly month) => month.ToString("MMMM", German);

    public static string EventCaption(string template, Event e, string? link) => Fill(template, new()
    {
        ["titel"] = e.Title,
        ["datum"] = Date(e),
        ["uhrzeit"] = Time(e),
        ["ort"] = e.Location,
        ["verein"] = Organizer(e, shortNames: false),
        ["beschreibung"] = Shorten(ToPlainText(e.Description)),
        ["link"] = link
    });

    public static string MonthlyCaption(string template, DateOnly month, IEnumerable<Event> events) => Fill(template, new()
    {
        ["monat"] = MonthName(month),
        ["jahr"] = month.Year.ToString(CultureInfo.InvariantCulture),
        ["termine"] = string.Join('\n', events.Select(Line))
    });

    /// <summary>One line per event; also used as text alternative of the images.</summary>
    public static string Line(Event e)
    {
        var details = new[] { Time(e), e.Location, Organizer(e, shortNames: true) }.Where(d => !string.IsNullOrWhiteSpace(d));
        return string.Join(", ", details.Prepend($"{Date(e)} {e.Title}"));
    }

    public static int CountHashtags(string caption) => Hashtag().Count(caption);

    /// <summary>Replaces the placeholders in one pass; lines whose placeholders are all empty are dropped.</summary>
    private static string Fill(string template, Dictionary<string, string?> values)
    {
        var result = new StringBuilder();
        foreach (var line in template.ReplaceLineEndings("\n").Split('\n'))
        {
            var known = Placeholder().Matches(line).Select(m => m.Groups[1].Value).Where(values.ContainsKey).ToList();
            if (known.Count > 0 && known.All(k => string.IsNullOrWhiteSpace(values[k]))) continue;
            result.Append(Placeholder().Replace(line, m => values.TryGetValue(m.Groups[1].Value, out var v) ? v?.Trim() ?? "" : m.Value)).Append('\n');
        }

        return BlankLines().Replace(result.ToString(), "\n\n").Trim();
    }

    /// <summary>Event descriptions are rich text; posts are plain text.</summary>
    internal static string? ToPlainText(string? html)
    {
        if (html is null) return null;
        var text = BlockEnd().Replace(html, m => m.Value.StartsWith("<li", StringComparison.OrdinalIgnoreCase) ? "• " : "\n");
        text = System.Net.WebUtility.HtmlDecode(Tag().Replace(text, string.Empty)).Replace('\u00a0', ' ');
        return BlankLines().Replace(text, "\n\n").Trim();
    }

    [GeneratedRegex(@"<br\s*/?>|</(?:p|li|h[1-6]|div|blockquote)>|<li\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();

    [GeneratedRegex("<[a-zA-Z/!][^>]*>")]
    private static partial Regex Tag();

    private static string? Shorten(string? text)
    {
        text = text?.Trim();
        if (text is null || text.Length <= MaxDescriptionLength) return text;
        var end = text.LastIndexOfAny([' ', '\n'], MaxDescriptionLength);
        return text[..(end > 0 ? end : MaxDescriptionLength)].TrimEnd() + " …";
    }

    [GeneratedRegex(@"\{([a-z]+)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"(?<![\w&])#\w+")]
    private static partial Regex Hashtag();
}
