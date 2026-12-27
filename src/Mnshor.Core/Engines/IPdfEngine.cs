using Mnshor.Models;

namespace Mnshor.Engines;

public interface IPdfEngine
{
    int GetPageCount(byte[] pdfData);
    Task<ExecutionResult> MergeAsync(IReadOnlyList<DocumentItem> documents);
    Task<ExecutionResult> SplitRangeAsync(DocumentItem document, string rangeExpression);
    Task<ExecutionResult> BurstToZipAsync(DocumentItem document);
    Task<ExecutionResult> RotateAsync(DocumentItem document, int angleDegrees, string pageScope = "all", string? customRange = null);
    Task<ExecutionResult> RotatePagesAsync(DocumentItem document, IReadOnlyList<int> pageRotations);
    Task<ExecutionResult> CropPdfAsync(DocumentItem document, PdfCropOptions options);
    Task<ExecutionResult> RemovePagesAsync(DocumentItem document, IReadOnlyCollection<int> pagesToRemove);
    Task<ExecutionResult> RemovePagesAsync(DocumentItem document, string rangeExpression);
    Task<ExecutionResult> ReorderPagesAsync(DocumentItem document, IReadOnlyList<int> pageOrder);
    Task<ExecutionResult> ReversePagesAsync(DocumentItem document);
    PdfMetadataModel GetMetadata(byte[] pdfData);
    Task<ExecutionResult> UpdateMetadataAsync(DocumentItem document, PdfMetadataModel metadata, bool sanitizeAll = false);
    Task<ExecutionResult> WatermarkAsync(DocumentItem document, PdfWatermarkOptions options);
    Task<ExecutionResult> SignPdfAsync(DocumentItem document, PdfSignOptions options);
    Task<ExecutionResult> BlurPdfAsync(DocumentItem document, PdfBlurOptions options);
    Task<ExecutionResult> RedactPdfAsync(DocumentItem document, PdfRedactOptions options);
    Task<ExecutionResult> AddPageNumbersAsync(
        DocumentItem document,
        PdfPageNumberOptions options,
        bool preferArabicPreset = false,
        IProgress<(int Current, int Total)>? progress = null);
    Task<(ExecutionResult Result, PdfCompressionReport Report)> CompressPdfAsync(
        DocumentItem document,
        PdfCompressionOptions options,
        IProgress<(int Current, int Total, string Stage)>? progress = null);
    Task<(ExecutionResult Result, PdfCompressionReport Report)> CompressPdfsBatchAsync(
        IReadOnlyList<DocumentItem> documents,
        PdfCompressionOptions options,
        IProgress<(int Current, int Total, string Stage)>? progress = null);
    PdfSecurityInspection InspectPdfSecurity(byte[] pdfData);
    Task<ExecutionResult> ProtectPdfAsync(DocumentItem document, PdfProtectOptions options);
    Task<ExecutionResult> UnlockPdfAsync(DocumentItem document, string? password);
}
