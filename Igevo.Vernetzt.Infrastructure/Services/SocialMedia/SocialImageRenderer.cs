using Igevo.Vernetzt.Core.DTOs.SocialMedia;
using ImageMagick;
using ImageMagick.Drawing;

namespace Igevo.Vernetzt.Infrastructure.Services.SocialMedia;

/// <summary>Texts of one event in the monthly overview; missing details are left out.</summary>
internal sealed record EventBlock(string Date, string Title, string? Time, string? Location, string? Organizer);

/// <summary>Template with its files: background images (null = plain colour) and paths of the font files.</summary>
internal sealed record SocialTemplate(
    SocialTemplateDto Layout, byte[]? TitleBackground, byte[]? EventsBackground,
    string RegularFont, string BoldFont, string ItalicFont);

internal sealed record RenderedPages(IReadOnlyList<byte[]> Images, IReadOnlyList<string> Warnings);

/// <summary>
/// Renders the images of social media posts: always 1080 x 1350 JPEG, the portrait format (4:5) that
/// Instagram and Facebook both accept.
/// User texts are only drawn with <see cref="Drawables"/>, which takes them literally. The "caption:" and
/// "label:" coders would interpret "@file" and "%" expressions.
/// </summary>
internal static class SocialImageRenderer
{
    internal const int Width = 1080;
    internal const int Height = 1350;

    private sealed record Line(string Text, string Font, double Size, string Color, double Advance);

    public static byte[] RenderTitle(SocialTemplate template, string month, string year)
    {
        var layout = template.Layout;
        using var image = CreateCanvas(template.TitleBackground, layout.BackgroundColor);
        var monthText = Fit(month, template.BoldFont, layout.TitleWidth, layout.MonthSize, 1);
        var yearText = Fit(year, template.RegularFont, layout.TitleWidth, layout.YearSize, 1);

        var (alignment, x) = layout.TitleAlign switch
        {
            "left" => (TextAlignment.Left, layout.TitleX),
            "center" => (TextAlignment.Center, layout.TitleX + layout.TitleWidth / 2),
            _ => (TextAlignment.Right, layout.TitleX + layout.TitleWidth)
        };
        var baseline = layout.TitleY + CapHeight * monthText.Size;
        Draw(image, monthText.Lines[0], template.BoldFont, monthText.Size, layout.MonthColor, x, baseline, alignment);
        Draw(image, yearText.Lines[0], template.RegularFont, yearText.Size, layout.YearColor, x, baseline + yearText.Size, alignment);
        return ToJpeg(image);
    }

    /// <summary>Distributes the blocks over as many pages as needed; a block is never split.</summary>
    public static RenderedPages RenderEvents(SocialTemplate template, IReadOnlyList<EventBlock> blocks)
    {
        var layout = template.Layout;
        var warnings = new List<string>();
        var pages = new List<List<List<Line>>>();
        var gap = 0.45 * layout.DateSize;
        var used = 0d;

        foreach (var block in blocks)
        {
            var lines = CreateLines(template, block, warnings);
            var height = lines.Sum(l => l.Advance);
            if (height > layout.EventsHeight)
                warnings.Add($"„{block.Title}“ ist höher als der Textbereich der Vorlage.");

            if (pages.Count == 0 || used + gap + height > layout.EventsHeight)
            {
                pages.Add([]);
                used = height;
            }
            else
            {
                used += gap + height;
            }

            pages[^1].Add(lines);
        }

        return new RenderedPages(pages.Select(page => RenderPage(template, page, gap)).ToList(), warnings);
    }

    /// <summary>
    /// Shows an event image completely (posters must not be cropped) in front of a blurred copy of itself.
    /// </summary>
    public static byte[] RenderMedia(byte[] data)
    {
        using var source = Read(data);
        using var canvas = (MagickImage)source.Clone();
        // Blurring a small copy is much faster than blurring the full size.
        Cover(canvas, Width / 10, Height / 10);
        canvas.Blur(0, 4);
        canvas.Resize(new MagickGeometry(Width, Height) { IgnoreAspectRatio = true });
        canvas.Modulate(new Percentage(70));

        source.Resize(new MagickGeometry(Width, Height));
        canvas.Composite(source, Gravity.Center, CompositeOperator.Over);
        return ToJpeg(canvas);
    }

    /// <summary>Scales a template background to the canvas; used on upload to validate and normalize the file.</summary>
    public static byte[] NormalizeBackground(byte[] data)
    {
        using var image = Read(data);
        Cover(image, Width, Height);
        image.Format = MagickFormat.Png;
        return image.ToByteArray();
    }

    /// <summary>Whether the font file can be used and contains the characters of German texts.</summary>
    public static bool IsUsableFont(string path)
    {
        try
        {
            return new Drawables().Font(path).FontPointSize(50).FontTypeMetrics("Größe 0123")?.TextWidth > 0;
        }
        catch (MagickException)
        {
            return false;
        }
    }

    /// <summary>Approximate height of capital letters relative to the font size.</summary>
    private const double CapHeight = 0.72;

    private static List<Line> CreateLines(SocialTemplate template, EventBlock block, List<string> warnings)
    {
        var layout = template.Layout;
        var lines = new List<Line>();

        void Add(string? text, string label, string font, double size, string color, int maxLines, bool preferSingleLine)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var fitted = Fit(text, font, layout.EventsWidth, size, maxLines, preferSingleLine);
            if (fitted.Truncated) warnings.Add($"{label} von „{block.Title}“ ist zu lang und wurde im Bild gekürzt.");
            lines.AddRange(fitted.Lines.Select(l => new Line(l, font, fitted.Size, color, 1.25 * fitted.Size)));
        }

        Add(block.Date, "Datum", template.BoldFont, layout.DateSize, layout.DateColor, 1, false);
        Add(block.Title, "Titel", template.BoldFont, layout.EventTitleSize, layout.EventTitleColor, 2, false);
        Add(block.Time, "Uhrzeit", template.RegularFont, layout.DetailSize, layout.DetailColor, 1, false);
        Add(block.Location, "Ort", template.RegularFont, layout.DetailSize, layout.DetailColor, 2, true);
        Add(block.Organizer, "Verein", template.ItalicFont, layout.OrganizerSize, layout.DetailColor, 2, true);
        return lines;
    }

    private static byte[] RenderPage(SocialTemplate template, List<List<Line>> blocks, double gap)
    {
        using var image = CreateCanvas(template.EventsBackground, template.Layout.BackgroundColor);
        double top = template.Layout.EventsY;
        foreach (var block in blocks)
        {
            foreach (var line in block)
            {
                Draw(image, line.Text, line.Font, line.Size, line.Color, template.Layout.EventsX, top + CapHeight * line.Size, TextAlignment.Left);
                top += line.Advance;
            }

            top += gap;
        }

        return ToJpeg(image);
    }

    private static FittedText Fit(string text, string font, double width, double size, int maxLines, bool preferSingleLine = false)
    {
        var drawables = new Drawables().Font(font).FontPointSize(100);
        var cache = new Dictionary<string, double>();
        double Measure(string value)
        {
            if (!cache.TryGetValue(value, out var measured))
                cache[value] = measured = (drawables.FontTypeMetrics(value)?.TextWidth ?? 0) / 100;
            return measured;
        }

        return TextFitter.Fit(text, Measure, width, size, maxLines, preferSingleLine);
    }

    private static void Draw(MagickImage image, string text, string font, double size, string color, double x, double baseline, TextAlignment alignment) =>
        new Drawables().Font(font).FontPointSize(size).FillColor(new MagickColor(color)).TextAlignment(alignment).Text(x, baseline, text).Draw(image);

    private static MagickImage CreateCanvas(byte[]? background, string color)
    {
        if (background is null) return new MagickImage(new MagickColor(color), Width, Height);
        // Transparent areas of the background show the configured colour.
        var image = Read(background);
        image.BackgroundColor = new MagickColor(color);
        image.Alpha(AlphaAction.Remove);
        return image;
    }

    private static MagickImage Read(byte[] data)
    {
        var format = ImageProcessingService.DetectFormat(data)
            ?? throw new InvalidOperationException("Dateityp wird nicht unterstützt. Erlaubt sind JPG, PNG, WebP und HEIC.");
        var settings = new MagickReadSettings { Format = format };
        if (ImageProcessingService.ExceedsPixelLimit(data, settings))
            throw new InvalidOperationException("Das Bild ist zu groß. Maximal 40 Megapixel sind erlaubt.");

        var image = new MagickImage(data, settings);
        image.AutoOrient();
        image.Strip();
        image.ColorSpace = ColorSpace.sRGB;
        return image;
    }

    private static void Cover(MagickImage image, uint width, uint height)
    {
        image.Resize(new MagickGeometry(width, height) { FillArea = true });
        image.Crop(width, height, Gravity.Center);
        image.ResetPage();
    }

    private static byte[] ToJpeg(MagickImage image)
    {
        image.BackgroundColor = MagickColors.White;
        image.Alpha(AlphaAction.Remove);
        image.Format = MagickFormat.Jpeg;
        image.Quality = 90;
        return image.ToByteArray();
    }
}
