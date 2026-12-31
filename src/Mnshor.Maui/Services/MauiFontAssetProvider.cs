using Mnshor.Engines;

namespace Mnshor.Maui.Services;

/// <summary>
/// Loads bundled curated .ttf fonts (Core, Arabic, Signature) directly from the MAUI app package
/// via FileSystem.OpenAppPackageFileAsync — 100% offline with zero network calls.
/// </summary>
public sealed class MauiFontAssetProvider : IFontAssetProvider
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FontCategory _loadedCategories = FontCategory.None;

    private sealed record FontSpec(
        FontCategory Category,
        string FileName,
        string FamilyName,
        string DisplayName,
        bool IsBold = false,
        bool IsArabic = false,
        bool IsSignature = false,
        string[]? Aliases = null);

    private static readonly FontSpec[] Catalog =
    [
        new(FontCategory.Core | FontCategory.Arabic, "IBMPlexSansArabic-Regular.ttf", "IBM Plex Sans Arabic", "IBM Plex Sans Arabic", IsArabic: true,
            Aliases: ["Segoe UI", "Arial", "Calibri", "Tahoma", "arial.ttf"]),
        new(FontCategory.Core | FontCategory.Arabic, "IBMPlexSansArabic-Bold.ttf", "IBM Plex Sans Arabic", "IBM Plex Sans Arabic Bold", IsBold: true, IsArabic: true,
            Aliases: ["Segoe UI", "Arial", "Calibri", "Tahoma", "arialbd.ttf"]),
        new(FontCategory.Arabic, "Amiri-Regular.ttf", "Amiri", "Amiri — أميري", IsArabic: true,
            Aliases: ["Times New Roman", "Traditional Arabic"]),
        new(FontCategory.Arabic, "Amiri-Bold.ttf", "Amiri", "Amiri Bold", IsBold: true, IsArabic: true,
            Aliases: ["Times New Roman", "Traditional Arabic"]),
        new(FontCategory.Signature, "GreatVibes-Regular.ttf", "Great Vibes", "Great Vibes", IsSignature: true,
            Aliases: ["Segoe Script"]),
        new(FontCategory.Signature, "Allura-Regular.ttf", "Allura", "Allura", IsSignature: true,
            Aliases: ["Ink Free"]),
        new(FontCategory.Signature, "Pacifico-Regular.ttf", "Pacifico", "Pacifico", IsSignature: true,
            Aliases: ["Bradley Hand ITC"])
    ];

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

            foreach (var spec in Catalog.Where(f => (f.Category & missing) != FontCategory.None))
            {
                try
                {
                    await using var stream = await FileSystem.OpenAppPackageFileAsync($"fonts/{spec.FileName}");
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms, cancellationToken);
                    var bytes = ms.ToArray();
                    if (bytes.Length > 0)
                    {
                        FontAssetRegistry.RegisterFont(
                            familyName: spec.FamilyName,
                            fontBytes: bytes,
                            isBold: spec.IsBold,
                            isArabic: spec.IsArabic,
                            isSignature: spec.IsSignature,
                            displayName: spec.DisplayName,
                            aliases: spec.Aliases);
                    }
                }
                catch
                {
                }
            }

            _loadedCategories |= missing;
        }
        finally
        {
            _gate.Release();
        }
    }
}
