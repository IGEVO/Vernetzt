using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Igevo.Vernetzt.Core.DTOs.SocialMedia;
using Igevo.Vernetzt.Core.Entities;
using Igevo.Vernetzt.Core.Enums;
using Igevo.Vernetzt.Core.Interfaces.Repositories;
using Igevo.Vernetzt.Core.Interfaces.Services;

namespace Igevo.Vernetzt.Infrastructure.Services.SocialMedia;

/// <summary>Settings and the version of each uploaded template file.</summary>
internal sealed record Setup(SocialSettingsDto Settings, SortedDictionary<SocialAsset, string> Assets);

/// <inheritdoc />
public sealed class SocialMediaSettingsService(
    IAppSettingsService appSettings,
    IFileStorageService fileStorage,
    IAuditLogRepository auditLog) : ISocialMediaSettingsService
{
    internal const string KeySettings = "Social.Settings";
    internal const string KeyAssets = "Social.Assets";
    private const int MaxFontBytes = 5 * 1024 * 1024;
    private const int MaxImageBytes = 7 * 1024 * 1024;

    private static readonly string FontDirectory = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");

    public async Task<SocialSettingsResultDto> GetAsync(CancellationToken cancellationToken = default)
    {
        var (settings, assets) = await LoadAsync(cancellationToken);
        return new SocialSettingsResultDto(settings, assets.Keys.Order().ToList());
    }

    public async Task SaveAsync(Guid userId, SocialSettingsDto settings, CancellationToken cancellationToken = default)
    {
        settings.EventLeadDays = settings.EventLeadDays.Distinct().OrderDescending().ToList();
        if (settings.EventLeadDays.Any(d => d is < 0 or > 90))
            throw new InvalidOperationException("Der Vorlauf muss zwischen 0 und 90 Tagen liegen.");

        settings.NotificationEmail = settings.NotificationEmail.Trim();
        if (settings.NotificationEmail.Length > 0 &&
            !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(settings.NotificationEmail))
            throw new InvalidOperationException("Die E-Mail-Adresse für Benachrichtigungen ist ungültig.");

        ValidateAreas(settings.Template);

        var before = await appSettings.GetValueAsync(KeySettings, cancellationToken);
        var after = JsonSerializer.Serialize(settings);
        await appSettings.SetValueAsync(KeySettings, after, cancellationToken);
        await LogAsync(userId, before, after, cancellationToken);
    }

    public async Task SaveAssetAsync(Guid userId, SocialAsset asset, Stream content, CancellationToken cancellationToken = default)
    {
        var isFont = IsFont(asset);
        var limit = isFont ? MaxFontBytes : MaxImageBytes;
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length > limit)
            throw new InvalidOperationException($"Die Datei ist zu groß (maximal {limit / 1024 / 1024} MB).");

        var data = buffer.ToArray();
        if (isFont) ValidateFont(data);
        else data = Normalize(data);

        await fileStorage.UploadFileWithExactPathAsync(new MemoryStream(data), AssetPath(asset), cancellationToken);
        var (_, assets) = await LoadAsync(cancellationToken);
        assets[asset] = Guid.NewGuid().ToString("N");
        await SaveAssetsAsync(userId, assets, cancellationToken);
    }

    public async Task DeleteAssetAsync(Guid userId, SocialAsset asset, CancellationToken cancellationToken = default)
    {
        var (_, assets) = await LoadAsync(cancellationToken);
        if (!assets.Remove(asset)) return;
        await SaveAssetsAsync(userId, assets, cancellationToken);
        await fileStorage.DeleteFileAsync(AssetPath(asset), cancellationToken);
    }

    public async Task<IReadOnlyList<byte[]>> RenderPreviewAsync(SocialTemplateDto template, CancellationToken cancellationToken = default)
    {
        ValidateAreas(template);
        var (_, assets) = await LoadAsync(cancellationToken);
        var files = await LoadTemplateAsync(template, assets, cancellationToken);
        var events = SocialImageRenderer.RenderEvents(files,
        [
            new EventBlock("04. + 05.07.", "Sommerfest", null, "Festplatz", "TSV Musterstadt"),
            new EventBlock("10.07.", "Internationales Oldtimertreffen mit großer Ausfahrt", "10:45 - 14:15 Uhr",
                "Rathausplatz, Hauptstraße 12, 12345 Musterstadt", "Motorsportclub Musterstadt")
        ]);
        return [SocialImageRenderer.RenderTitle(files, "September", "2026"), .. events.Images];
    }

    internal async Task<Setup> LoadAsync(CancellationToken cancellationToken)
    {
        var values = await appSettings.GetValuesAsync([KeySettings, KeyAssets], cancellationToken);
        return new Setup(
            values.TryGetValue(KeySettings, out var settings) ? JsonSerializer.Deserialize<SocialSettingsDto>(settings) ?? new() : new(),
            values.TryGetValue(KeyAssets, out var assets) ? JsonSerializer.Deserialize<SortedDictionary<SocialAsset, string>>(assets) ?? [] : []);
    }

    internal async Task<SocialTemplate> LoadTemplateAsync(
        SocialTemplateDto layout, IReadOnlyDictionary<SocialAsset, string> assets, CancellationToken cancellationToken) => new(
        layout,
        await ReadAsync(SocialAsset.TitleBackground, assets, cancellationToken),
        await ReadAsync(SocialAsset.EventsBackground, assets, cancellationToken),
        await GetFontPathAsync(SocialAsset.RegularFont, "Jost-400-Book.ttf", assets, cancellationToken),
        await GetFontPathAsync(SocialAsset.BoldFont, "Jost-700-Bold.ttf", assets, cancellationToken),
        await GetFontPathAsync(SocialAsset.ItalicFont, "Jost-400-BookItalic.ttf", assets, cancellationToken));

    private async Task<byte[]?> ReadAsync(
        SocialAsset asset, IReadOnlyDictionary<SocialAsset, string> assets, CancellationToken cancellationToken)
    {
        if (!assets.ContainsKey(asset)) return null;
        await using var stream = await fileStorage.DownloadFileAsync(AssetPath(asset), cancellationToken);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    /// <summary>ImageMagick reads fonts from the local disk only, so uploaded fonts are copied to the temp directory once.</summary>
    private async Task<string> GetFontPathAsync(
        SocialAsset asset, string defaultFile, IReadOnlyDictionary<SocialAsset, string> assets, CancellationToken cancellationToken)
    {
        if (!assets.TryGetValue(asset, out var version)) return Path.Combine(FontDirectory, defaultFile);

        var path = Path.Combine(Path.GetTempPath(), $"vernetzt-font-{version}");
        if (!File.Exists(path))
        {
            var partial = $"{path}.{Guid.NewGuid():N}";
            await File.WriteAllBytesAsync(partial, (await ReadAsync(asset, assets, cancellationToken))!, cancellationToken);
            File.Move(partial, path, overwrite: true);
        }

        return path;
    }

    private static void ValidateAreas(SocialTemplateDto t)
    {
        if (t.TitleX + t.TitleWidth > SocialImageRenderer.Width || t.EventsX + t.EventsWidth > SocialImageRenderer.Width ||
            t.EventsY + t.EventsHeight > SocialImageRenderer.Height)
            throw new InvalidOperationException("Der Textbereich ragt über das Bild hinaus (1080 × 1350 Pixel).");
    }

    private static byte[] Normalize(byte[] data)
    {
        try
        {
            return SocialImageRenderer.NormalizeBackground(data);
        }
        catch (ImageMagick.MagickException)
        {
            throw new InvalidOperationException("Die Bilddatei ist beschädigt oder ungültig.");
        }
    }

    private static void ValidateFont(byte[] data)
    {
        ReadOnlySpan<byte> trueType = [0x00, 0x01, 0x00, 0x00];
        if (!data.AsSpan().StartsWith(trueType) && !data.AsSpan().StartsWith("OTTO"u8))
            throw new InvalidOperationException("Bitte eine Schriftdatei im Format TTF oder OTF auswählen.");
        if (!HasRequiredTables(data)) throw new InvalidOperationException("Die Schriftdatei ist beschädigt oder ungültig.");

        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(path, data);
            if (!SocialImageRenderer.IsUsableFont(path))
                throw new InvalidOperationException("Die Schriftdatei ist beschädigt oder ungültig.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Checks the table directory of the font. ImageMagick does not report an unreadable font but silently
    /// uses any system font instead (after a slow search), so broken files must be found here.
    /// </summary>
    private static bool HasRequiredTables(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12) return false;
        var count = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        if (data.Length < 12 + count * 16) return false;

        var tables = new HashSet<string>();
        for (var i = 0; i < count; i++)
        {
            var entry = data.Slice(12 + i * 16, 16);
            var end = (long)BinaryPrimitives.ReadUInt32BigEndian(entry[8..]) + BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
            if (end > data.Length) return false;
            tables.Add(Encoding.ASCII.GetString(entry[..4]));
        }

        return tables.IsSupersetOf(["cmap", "head", "hhea", "hmtx", "maxp"]) && (tables.Contains("glyf") || tables.Contains("CFF "));
    }

    private async Task SaveAssetsAsync(Guid userId, SortedDictionary<SocialAsset, string> assets, CancellationToken cancellationToken)
    {
        await appSettings.SetValueAsync(KeyAssets, JsonSerializer.Serialize(assets), cancellationToken);
        await LogAsync(userId, null, $"Template files: {string.Join(", ", assets.Keys)}", cancellationToken);
    }

    private Task LogAsync(Guid userId, string? before, string after, CancellationToken cancellationToken) =>
        auditLog.LogAsync(nameof(AppSetting), Guid.Empty, AuditAction.Update, userId, before, after, cancellationToken);

    private static bool IsFont(SocialAsset asset) => asset >= SocialAsset.RegularFont;

    private static string AssetPath(SocialAsset asset) => $"social-template/{asset}{(IsFont(asset) ? ".font" : ".png")}";
}
