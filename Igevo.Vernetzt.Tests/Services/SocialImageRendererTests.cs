using System.Text;
using Igevo.Vernetzt.Core.DTOs.SocialMedia;
using Igevo.Vernetzt.Infrastructure.Services.SocialMedia;
using ImageMagick;

namespace Igevo.Vernetzt.Tests.Services;

[TestClass]
public class SocialImageRendererTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");

    private static readonly SocialTemplate Template = new(
        new SocialTemplateDto(), null, null,
        Path.Combine(Fonts, "Jost-400-Book.ttf"), Path.Combine(Fonts, "Jost-700-Bold.ttf"), Path.Combine(Fonts, "Jost-400-BookItalic.ttf"));

    // Every character is half as wide as the font size.
    private static double Measure(string text) => text.Length * 0.5;

    [TestMethod]
    public void Fit_ShortTitle_KeepsConfiguredSize()
    {
        var result = TextFitter.Fit("Prunksitzung", Measure, 780, 86, 2);

        Assert.AreEqual(86, result.Size);
        CollectionAssert.AreEqual(new[] { "Prunksitzung" }, result.Lines.ToArray());
        Assert.IsFalse(result.Truncated);
    }

    [TestMethod]
    public void Fit_LongTitle_WrapsFirstThenShrinks_NeverThreeLines()
    {
        var wrapped = TextFitter.Fit("Auto Musterstadt Klassik", Measure, 780, 86, 2);
        Assert.AreEqual(86, wrapped.Size);
        Assert.HasCount(2, wrapped.Lines);

        var shrunk = TextFitter.Fit("Internationales Sommerfest der Vereine und Schulen", Measure, 780, 86, 2);
        Assert.HasCount(2, shrunk.Lines);
        Assert.IsTrue(shrunk.Size is < 86 and >= 86 * TextFitter.MinScale);
        Assert.IsFalse(shrunk.Truncated);
    }

    [TestMethod]
    [DataRow(200, 2)]
    [DataRow(300, 2)]
    [DataRow(300, 1)]
    public void Fit_FieldLimit_StaysInsideAndReportsTruncation(int length, int maxLines)
    {
        var text = string.Concat(Enumerable.Repeat("Veranstaltung ", 30))[..length];

        var result = TextFitter.Fit(text, Measure, 780, 86, maxLines);

        Assert.IsTrue(result.Truncated);
        Assert.IsTrue(result.Lines.Count <= maxLines);
        Assert.IsTrue(result.Lines.All(l => Measure(l) * result.Size <= 780));
        StringAssert.EndsWith(result.Lines[^1], "…");
    }

    [TestMethod]
    public void Fit_SingleLongWord_ShrinksInsteadOfBreaking()
    {
        var result = TextFitter.Fit("Kunsthandwerkermarkt", Measure, 780, 86, 2);

        CollectionAssert.AreEqual(new[] { "Kunsthandwerkermarkt" }, result.Lines.ToArray());
        Assert.AreEqual(78, result.Size, 1);
    }

    [TestMethod]
    public void Fit_PreferSingleLine_ShrinksBeforeWrapping()
    {
        Assert.HasCount(1, TextFitter.Fit("Erika-Muster-Halle Musterort", Measure, 780, 70, 2, preferSingleLine: true).Lines);
        var wrapped = TextFitter.Fit("Erika-Muster-Halle, Schulstraße 6, 12345 Musterort", Measure, 780, 70, 2, preferSingleLine: true);
        Assert.HasCount(2, wrapped.Lines);
        Assert.AreEqual(42, wrapped.Size, 0.01);
    }

    [TestMethod]
    public void Fit_BreaksAfterHyphenBetweenLetters()
    {
        var result = TextFitter.Fit("Kunsthandwerker-markt", Measure, 780, 90, 2);

        CollectionAssert.AreEqual(new[] { "Kunsthandwerker-", "markt" }, result.Lines.ToArray());
    }

    [TestMethod]
    public void RenderEvents_ManyBlocks_SplitsIntoPagesOfInstagramFormat()
    {
        var blocks = Enumerable.Range(1, 5)
            .Select(i => new EventBlock($"0{i}.02.", "Prunksitzung", "19:11 - 23:00 Uhr", "Erika-Muster-Halle", "MKC")).ToList();

        var result = SocialImageRenderer.RenderEvents(Template, blocks);

        Assert.HasCount(3, result.Images);
        Assert.IsEmpty(result.Warnings);
        foreach (var data in result.Images) AssertInstagramFormat(data);
    }

    [TestMethod]
    public void RenderEvents_OverlongTexts_StayInsideTextAreaAndWarn()
    {
        var words = string.Concat(Enumerable.Repeat("Jubiläumsveranstaltung ", 14));
        var result = SocialImageRenderer.RenderEvents(Template,
            [new EventBlock("04. + 05.07.", words[..200], "ab 10:00 Uhr", words[..300], words[..150])]);

        Assert.HasCount(1, result.Images);
        Assert.HasCount(3, result.Warnings);
        using var image = new MagickImage(result.Images[0]);
        // Everything right of and below the text area is still plain background.
        AssertPlain(image, 884, 0, 196, 1350);
        AssertPlain(image, 0, 1254, 1080, 96);
    }

    [TestMethod]
    public void RenderEvents_ImageMagickSyntax_IsDrawnLiterally()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "X");
            var literal = SocialImageRenderer.RenderEvents(Template, [new EventBlock("01.01.", $"@{file}", "100 %w %[fx:1+1]", null, null)]);
            File.WriteAllText(file, "a completely different text");
            var changed = SocialImageRenderer.RenderEvents(Template, [new EventBlock("01.01.", $"@{file}", "100 %w %[fx:1+1]", null, null)]);

            CollectionAssert.AreEqual(literal.Images[0], changed.Images[0]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [TestMethod]
    [DataRow(1000u, 1414u)]
    [DataRow(1600u, 700u)]
    public void RenderMedia_AnyAspectRatio_ShowsWholeImage(uint width, uint height)
    {
        // A red frame around the source must be visible on all sides.
        using var source = new MagickImage(MagickColors.Red, width, height);
        source.Composite(new MagickImage(MagickColors.White, width - 80, height - 80), 40, 40, CompositeOperator.Over);
        source.Format = MagickFormat.Png;

        var data = SocialImageRenderer.RenderMedia(source.ToByteArray());

        AssertInstagramFormat(data);
        using var image = new MagickImage(data);
        var scale = Math.Min(1080d / width, 1350d / height);
        var left = (1080 - width * scale) / 2;
        var top = (1350 - height * scale) / 2;
        using var pixels = image.GetPixels();
        foreach (var (x, y) in new[] { (left + 12, 675d), (1080 - left - 12, 675d), (540d, top + 10), (540d, 1350 - top - 10) })
        {
            var color = pixels.GetPixel((int)x, (int)y).ToColor()!;
            Assert.IsTrue(color.R > 220 && color.G < 60, $"No frame at {x},{y}: {color}");
        }
    }

    [TestMethod]
    public void NormalizeBackground_UnsupportedFile_IsRejected()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            SocialImageRenderer.NormalizeBackground(Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'/>")));
    }

    private static void AssertInstagramFormat(byte[] data)
    {
        var info = new MagickImageInfo(data);
        Assert.AreEqual(MagickFormat.Jpeg, info.Format);
        Assert.AreEqual(1080u, info.Width);
        Assert.AreEqual(1350u, info.Height);
        Assert.IsTrue(data.Length < 4 * 1024 * 1024);
    }

    private static void AssertPlain(MagickImage image, int x, int y, uint width, uint height)
    {
        using var area = (MagickImage)image.Clone();
        area.Crop(new MagickGeometry(x, y, width, height));
        area.ResetPage();
        using var expected = new MagickImage(new MagickColor("#0D4A70"), width, height);
        Assert.IsTrue(area.Compare(expected, ErrorMetric.PeakAbsolute) < 0.1, $"Text outside of the text area ({x},{y})");
    }
}
