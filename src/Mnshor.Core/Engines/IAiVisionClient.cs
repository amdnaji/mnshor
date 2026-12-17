using Mnshor.Models;

namespace Mnshor.Engines;

public interface IAiVisionClient
{
    Task<AiConnectionTestResult> TestConnectionAsync(
        AiVisionConfig config,
        CancellationToken cancellationToken = default);

    Task<AiStructuredPage> ExtractStructuredPageAsync(
        byte[] pageImageBytes,
        string mimeType,
        int pageNumber,
        double pageWidthPt,
        double pageHeightPt,
        AiVisionConfig config,
        PdfToWordDirectionMode directionMode = PdfToWordDirectionMode.Auto,
        CancellationToken cancellationToken = default);
}
