namespace Mnshor.Maui.Services;

public sealed record RenderedPdfPage(byte[] PngBytes, int Width, int Height);

/// <summary>
/// Platform-native PDF page rasterizer (uses Android.Graphics.Pdf.PdfRenderer on Android — zero JS/pdf.js).
/// </summary>
public interface INativePdfRenderer
{
    Task<int> GetPageCountAsync(byte[] pdfData, CancellationToken cancellationToken = default);
    Task<RenderedPdfPage?> RenderPageAsync(byte[] pdfData, int pageNumber1Based, int targetWidthPx = 1080, CancellationToken cancellationToken = default);
}
