using Mnshor.Engines;

namespace Mnshor.Services;

/// <summary>
/// Lazy-loads curated open-source .ttf fonts from wwwroot/fonts/ via HttpClient on demand,
/// keeping initial Blazor WebAssembly boot at 0 MB of font payload.
/// </summary>
public sealed class WebFontAssetProvider : IFontAssetProvider
{
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FontCategory _loadedCategories = FontCategory.None;

    private sealed record FontSpec(
        FontCategory Category,
        string FileName,
        string FamilyName,
        string DisplayName,
        bool IsBold = false,
        bool IsItalic = false,
        bool IsArabic = false,
        bool IsSignature = false,
        bool IsMono = false,
        bool IsEmoji = false,
        string[]? Aliases = null);

    private static readonly FontSpec[] Catalog =
    [
        new(
            FontCategory.Core | FontCategory.Arabic,
            "IBMPlexSansArabic-Regular.ttf",
            "IBM Plex Sans Arabic",
            "IBM Plex Sans Arabic — خط أي بي إم العربي",
            IsArabic: true,
            Aliases: ["Segoe UI", "Arial", "Calibri", "Tahoma", "arial.ttf", "segoeui.ttf", "calibri.ttf", "tahoma.ttf"]),
        new(
            FontCategory.Core | FontCategory.Arabic,
            "IBMPlexSansArabic-Bold.ttf",
            "IBM Plex Sans Arabic",
            "IBM Plex Sans Arabic Bold",
            IsBold: true,
            IsArabic: true,
            Aliases: ["Segoe UI", "Arial", "Calibri", "Tahoma", "arialbd.ttf", "segoeuib.ttf", "calibrib.ttf", "tahomabd.ttf"]),
        new(
            FontCategory.Arabic,
            "Amiri-Regular.ttf",
            "Amiri",
            "Amiri — الخط الأميري الكلاسيكي",
            IsArabic: true,
            Aliases: ["Times New Roman", "Traditional Arabic", "Arabic Typesetting", "times.ttf", "trado.ttf", "arabtype.ttf"]),
        new(
            FontCategory.Arabic,
            "Amiri-Bold.ttf",
            "Amiri",
            "Amiri Bold",
            IsBold: true,
            IsArabic: true,
            Aliases: ["Times New Roman", "Traditional Arabic", "timesbd.ttf", "tradbdo.ttf"]),
        new(
            FontCategory.Signature,
            "GreatVibes-Regular.ttf",
            "Great Vibes",
            "Great Vibes (Calligraphy Script)",
            IsSignature: true,
            Aliases: ["Segoe Script", "Edwardian Script ITC", "Brush Script MT"]),
        new(
            FontCategory.Signature,
            "Allura-Regular.ttf",
            "Allura",
            "Allura (Executive Signature)",
            IsSignature: true,
            Aliases: ["Ink Free", "Lucida Handwriting", "Monotype Corsiva"]),
        new(
            FontCategory.Signature,
            "Pacifico-Regular.ttf",
            "Pacifico",
            "Pacifico (Handwritten Brush)",
            IsSignature: true,
            Aliases: ["Bradley Hand ITC", "Segoe Print", "Freestyle Script"]),
        new(
            FontCategory.Mono,
            "IBMPlexMono-Regular.ttf",
            "IBM Plex Mono",
            "IBM Plex Mono",
            IsMono: true,
            Aliases: ["Consolas", "Courier New", "consola.ttf", "cour.ttf"]),
        new(
            FontCategory.Emoji,
            "NotoEmoji-Regular.ttf",
            "Noto Emoji",
            "Noto Emoji",
            IsEmoji: true,
            Aliases: ["Segoe UI Emoji", "seguiemj.ttf"])
    ];

    public WebFontAssetProvider(HttpClient http)
    {
        _http = http;
    }

    public async Task EnsureCategoryLoadedAsync(FontCategory category, CancellationToken cancellationToken = default)
    {
        var missing = category & ~_loadedCategories;
        if (missing == FontCategory.None)
            return;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            missing = category & ~_loadedCategories;
            if (missing == FontCategory.None)
                return;

            var toFetch = Catalog.Where(f => (f.Category & missing) != FontCategory.None).ToList();
            var tasks = toFetch.Select(async spec =>
            {
                try
                {
                    var bytes = await _http.GetByteArrayAsync($"fonts/{spec.FileName}", cancellationToken);
                    if (bytes.Length > 0)
                    {
                        FontAssetRegistry.RegisterFont(
                            familyName: spec.FamilyName,
                            fontBytes: bytes,
                            isBold: spec.IsBold,
                            isItalic: spec.IsItalic,
                            isArabic: spec.IsArabic,
                            isSignature: spec.IsSignature,
                            isMono: spec.IsMono,
                            isEmoji: spec.IsEmoji,
                            displayName: spec.DisplayName,
                            aliases: spec.Aliases);
                    }
                }
                catch
                {
                    // Non-fatal: fallback font will still render if a single asset fails to fetch
                }
            });

            await Task.WhenAll(tasks);
            _loadedCategories |= missing;
        }
        finally
        {
            _gate.Release();
        }
    }
}
