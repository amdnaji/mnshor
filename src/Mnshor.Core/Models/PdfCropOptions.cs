namespace Mnshor.Models;

public enum CropPageScope
{
    AllPages,
    CurrentPage,
    OddPages,
    EvenPages,
    CustomRange
}

public sealed class PdfCropRegion
{
    /// <summary>Normalized visual left [0..1] relative to the rendered page.</summary>
    public double XPercent { get; set; } = 0.05;

    /// <summary>Normalized visual top [0..1] relative to the rendered page.</summary>
    public double YPercent { get; set; } = 0.05;

    /// <summary>Normalized visual width [0..1] relative to the rendered page.</summary>
    public double WidthPercent { get; set; } = 0.90;

    /// <summary>Normalized visual height [0..1] relative to the rendered page.</summary>
    public double HeightPercent { get; set; } = 0.90;
}

public sealed class PdfCropOptions
{
    public PdfCropRegion Region { get; set; } = new();
    public CropPageScope Scope { get; set; } = CropPageScope.AllPages;
    public int CurrentPageNumber { get; set; } = 1;
    public string? CustomRange { get; set; }

    /// <summary>
    /// Optional per-page crop regions (1-based page number -> region).
    /// Used in CurrentPage / per-page mode so multiple pages can have distinct crop boxes in one pass.
    /// </summary>
    public Dictionary<int, PdfCropRegion>? PageRegions { get; set; }

    /// <summary>
    /// When true, also sets MediaBox = CropBox so viewers/printers that ignore CropBox
    /// use the new cropped page size.
    /// </summary>
    public bool UpdateMediaBox { get; set; } = false;

    /// <summary>
    /// When true, resets CropBox to MediaBox for targeted pages (undoes prior cropping).
    /// </summary>
    public bool ResetToMediaBox { get; set; } = false;
}
