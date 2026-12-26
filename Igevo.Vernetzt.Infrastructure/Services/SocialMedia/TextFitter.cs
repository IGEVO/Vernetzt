using System.Text.RegularExpressions;

namespace Igevo.Vernetzt.Infrastructure.Services.SocialMedia;

/// <summary>Text broken into lines at the font size that fits.</summary>
internal sealed record FittedText(IReadOnlyList<string> Lines, double Size, bool Truncated);

/// <summary>
/// Fits texts of any length into a given width by wrapping and reducing the font size.
/// </summary>
internal static partial class TextFitter
{
    /// <summary>Smallest allowed size relative to the configured one, so that texts stay readable on a phone.</summary>
    internal const double MinScale = 0.6;

    /// <param name="text">Text to fit; white space is collapsed.</param>
    /// <param name="measure">Width of a text at font size 1 (text widths scale linearly).</param>
    /// <param name="width">Available width.</param>
    /// <param name="maxSize">Configured font size.</param>
    /// <param name="maxLines">Maximum number of lines.</param>
    /// <param name="preferSingleLine">Reduce the size first and wrap only if the smallest size is still too wide.</param>
    public static FittedText Fit(
        string text, Func<string, double> measure, double width, double maxSize, int maxLines, bool preferSingleLine = false)
    {
        text = WhiteSpace().Replace(text, " ").Trim();
        var minSize = maxSize * MinScale;

        if (preferSingleLine && maxLines > 1)
        {
            var single = Fit(text, measure, width, maxSize, 1);
            if (!single.Truncated) return single;
            maxSize = minSize;
        }

        for (var size = maxSize; ; size = Math.Max(minSize, size - 1))
        {
            if (Wrap(text, measure, width / size) is { } lines && lines.Count <= maxLines)
                return new FittedText(lines, size, false);
            if (size <= minSize) break;
        }

        for (var length = text.Length - 1; length > 0; length--)
        {
            // Do not cut an emoji or another surrogate pair in half.
            if (char.IsHighSurrogate(text[length - 1])) continue;
            if (Wrap(text[..length].TrimEnd() + "…", measure, width / minSize) is { } lines && lines.Count <= maxLines)
                return new FittedText(lines, minSize, true);
        }

        return new FittedText(["…"], minSize, true);
    }

    /// <summary>Breaks after spaces and hyphens. Null if a single word is wider than the line.</summary>
    private static List<string>? Wrap(string text, Func<string, double> measure, double width)
    {
        var lines = new List<string>();
        var line = string.Empty;
        foreach (var word in BreakPoints().Split(text))
        {
            if (measure(word.TrimEnd()) > width) return null;
            if (line.Length > 0 && measure((line + word).TrimEnd()) > width)
            {
                lines.Add(line.TrimEnd());
                line = string.Empty;
            }

            line += word;
        }

        if (line.Length > 0) lines.Add(line.TrimEnd());
        return lines;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();

    /// <summary>Break opportunities: after a space and after a hyphen between letters.</summary>
    [GeneratedRegex(@"(?<=\s)|(?<=\p{L}-)(?=\p{L})")]
    private static partial Regex BreakPoints();
}
