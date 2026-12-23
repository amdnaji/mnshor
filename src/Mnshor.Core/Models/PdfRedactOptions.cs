namespace Mnshor.Models;

public sealed class PdfRedactRegion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int PageNumber { get; set; } = 1;
    public double XPercent { get; set; }
    public double YPercent { get; set; }
    public double WidthPercent { get; set; }
    public double HeightPercent { get; set; }
    public string ColorHex { get; set; } = "#000000";
    public string? Label { get; set; }
    public string? SourceTerm { get; set; }
}

public sealed class PdfRedactOptions
{
    public List<PdfRedactRegion> Regions { get; set; } = [];
    public Dictionary<int, byte[]> FlattenedPages { get; set; } = [];
    public bool ScrubMetadata { get; set; } = true;
    public bool RemoveAnnotations { get; set; } = true;
}
