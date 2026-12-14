namespace Mnshor.Models;

public enum PdfBlurMode
{
    GaussianBlur = 0,
    Pixelate = 1,
    Blackout = 2
}

public sealed class PdfBlurRegion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int PageNumber { get; set; } = 1;
    public double XPercent { get; set; }
    public double YPercent { get; set; }
    public double WidthPercent { get; set; }
    public double HeightPercent { get; set; }
    public PdfBlurMode Mode { get; set; } = PdfBlurMode.GaussianBlur;
    public int Intensity { get; set; } = 16;
}

public sealed class PdfBlurOptions
{
    public List<PdfBlurRegion> Regions { get; set; } = [];
    public Dictionary<int, byte[]> FlattenedPages { get; set; } = [];
}
