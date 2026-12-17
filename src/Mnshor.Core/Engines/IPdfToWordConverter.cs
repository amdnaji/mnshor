using Mnshor.Models;

namespace Mnshor.Engines;

public interface IPdfToWordConverter
{
    PdfToWordInspectionInfo InspectPdf(
        byte[] pdfData,
        IProgress<(int Current, int Total)>? progress = null);

    Task<ExecutionResult> ConvertPdfToDocxAsync(
        DocumentItem document,
        PdfToWordOptions? options = null,
        IReadOnlyList<PdfRenderedFallbackPage>? scannedFallbacks = null,
        IProgress<(int Current, int Total, string Stage)>? progress = null,
        IReadOnlyList<PdfOcrPageResult>? ocrPageResults = null,
        IReadOnlyList<AiStructuredPage>? aiStructuredPages = null);
}
