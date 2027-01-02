using Mnshor.Services;

namespace Mnshor.Maui.Services;

public sealed record PdfToolEntry(string Route, string TitleAr, string TitleEn);

/// <summary>
/// Single source of truth for the overflow (⋮) tools menu across every native PDF page.
/// Shows ONLY the other tools from Catalog, followed by "Open another PDF" at the very end.
/// </summary>
public sealed class PdfToolsMenuService
{
    private static readonly PdfToolEntry[] Catalog =
    [
        new("//viewer", "عارض PDF", "PDF Viewer"),
        new("//sign", "توقيع PDF", "Sign PDF"),
        new("//split", "تقسيم PDF", "Split PDF"),
        new("//merge", "دمج PDF", "Merge PDF")
    ];

    private readonly LocalizationState _loc;
    private readonly ActiveDocumentService _activeDoc;

    public PdfToolsMenuService(LocalizationState loc, ActiveDocumentService activeDoc)
    {
        _loc = loc;
        _activeDoc = activeDoc;
    }

    public async Task ShowMenuAsync(
        Page hostPage,
        string? title,
        string currentRoute,
        string? activeFileName = null,
        byte[]? activePdfBytes = null,
        Action? beforeNavigate = null,
        Action? onOpenAnotherFile = null)
    {
        bool ar = _loc.IsRtl;
        var entries = new List<(string Label, Func<Task> Action)>();

        // 1. Only the other tools/features from the unified catalog
        foreach (var tool in Catalog)
        {
            if (string.Equals(tool.Route, currentRoute, StringComparison.OrdinalIgnoreCase))
                continue;

            var route = tool.Route;
            entries.Add((
                ar ? tool.TitleAr : tool.TitleEn,
                async () =>
                {
                    beforeNavigate?.Invoke();
                    if (activePdfBytes != null && activePdfBytes.Length > 0)
                    {
                        _activeDoc.SetCurrent(activeFileName ?? "document.pdf", activePdfBytes);
                    }
                    await Shell.Current.GoToAsync(route);
                }));
        }

        // 2. "Open another PDF" always at the very end
        if (onOpenAnotherFile != null)
        {
            entries.Add((
                ar ? "فتح ملف PDF آخر" : "Open another PDF",
                () =>
                {
                    beforeNavigate?.Invoke();
                    onOpenAnotherFile();
                    return Task.CompletedTask;
                }));
        }

        var chosen = await hostPage.DisplayActionSheetAsync(
            string.IsNullOrWhiteSpace(title) ? (ar ? "الخدمات" : "Tools") : title,
            ar ? "إلغاء" : "Cancel",
            null,
            entries.Select(e => e.Label).ToArray());

        var match = entries.FirstOrDefault(e => e.Label == chosen);
        if (match.Action != null)
        {
            await match.Action();
        }
    }
}
