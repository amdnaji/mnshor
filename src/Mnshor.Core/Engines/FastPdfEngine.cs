using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Mnshor.Models;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace Mnshor.Engines;

public class FastPdfEngine : IPdfEngine
{
    public int GetPageCount(byte[] pdfData)
    {
        if (pdfData == null || pdfData.Length == 0) return 0;
        try
        {
            using var stream = new MemoryStream(pdfData, writable: false);
            using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
            return document.PageCount;
        }
        catch
        {
            return 0;
        }
    }

    public async Task<ExecutionResult> MergeAsync(IReadOnlyList<DocumentItem> documents)
    {
        if (documents == null || documents.Count < 2)
        {
            return ExecutionResult.Fail("At least two documents are required for merging.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var outputDoc = new PdfDocument();
                int totalCopiedPages = 0;

                foreach (var docItem in documents)
                {
                    using var inputStream = new MemoryStream(docItem.Data, writable: false);
                    using var inputDoc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Import);

                    int count = inputDoc.PageCount;
                    for (int i = 0; i < count; i++)
                    {
                        outputDoc.AddPage(inputDoc.Pages[i]);
                        totalCopiedPages++;
                    }
                }

                using var outStream = new MemoryStream();
                outputDoc.Save(outStream, false);
                sw.Stop();

                string fileName = $"merged_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Merged {documents.Count} documents ({totalCopiedPages} pages) in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outStream.ToArray(), fileName, summary, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Merge error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public async Task<ExecutionResult> SplitRangeAsync(DocumentItem document, string rangeExpression)
    {
        if (document == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty document.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputStream = new MemoryStream(document.Data, writable: false);
                using var inputDoc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Import);
                int totalPages = inputDoc.PageCount;

                var pagesToExtract = ParsePageRange(rangeExpression, totalPages);
                if (pagesToExtract.Count == 0)
                {
                    return ExecutionResult.Fail($"No valid pages found in range '{rangeExpression}' (Total document pages: {totalPages}).");
                }

                using var outputDoc = new PdfDocument();
                foreach (int pageIndex in pagesToExtract)
                {
                    outputDoc.AddPage(inputDoc.Pages[pageIndex - 1]);
                }

                using var outStream = new MemoryStream();
                outputDoc.Save(outStream, false);
                sw.Stop();

                string originalBase = Path.GetFileNameWithoutExtension(document.FileName);
                string fileName = $"{originalBase}_pages_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Extracted {pagesToExtract.Count} pages from {totalPages} pages in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outStream.ToArray(), fileName, summary, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Split error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public async Task<ExecutionResult> BurstToZipAsync(DocumentItem document)
    {
        if (document == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty document.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputStream = new MemoryStream(document.Data, writable: false);
                using var inputDoc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Import);
                int totalPages = inputDoc.PageCount;

                if (totalPages == 0)
                {
                    return ExecutionResult.Fail("Document contains no pages.");
                }

                using var zipStream = new MemoryStream();
                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    string originalBase = Path.GetFileNameWithoutExtension(document.FileName);
                    int padDigits = totalPages.ToString().Length;

                    for (int i = 0; i < totalPages; i++)
                    {
                        using var singlePageDoc = new PdfDocument();
                        singlePageDoc.AddPage(inputDoc.Pages[i]);

                        string entryName = $"{originalBase}_page_{(i + 1).ToString().PadLeft(padDigits, '0')}.pdf";
                        var entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);

                        using var entryStream = entry.Open();
                        singlePageDoc.Save(entryStream, false);
                    }
                }

                sw.Stop();

                string originalName = Path.GetFileNameWithoutExtension(document.FileName);
                string zipFileName = $"{originalName}_burst_{DateTime.Now:yyyyMMdd_HHmmss}.zip";
                string summary = $"Burst {totalPages} pages into individual PDF files inside ZIP in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(zipStream.ToArray(), zipFileName, summary, sw.ElapsedMilliseconds, "application/zip");
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Burst error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public async Task<ExecutionResult> RotateAsync(DocumentItem document, int angleDegrees, string pageScope = "all", string? customRange = null)
    {
        if (document == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty document.");
        }

        int normalizedAngle = ((angleDegrees % 360) + 360) % 360;
        if (normalizedAngle == 0)
        {
            normalizedAngle = 90;
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputStream = new MemoryStream(document.Data, writable: false);
                using var inputDoc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Modify);
                int totalPages = inputDoc.PageCount;

                if (totalPages == 0)
                {
                    return ExecutionResult.Fail("Document contains no pages.");
                }

                var targetPages = new HashSet<int>();
                switch (pageScope?.ToLowerInvariant())
                {
                    case "odd":
                        for (int p = 1; p <= totalPages; p += 2) targetPages.Add(p);
                        break;
                    case "even":
                        for (int p = 2; p <= totalPages; p += 2) targetPages.Add(p);
                        break;
                    case "range":
                        var parsed = ParsePageRange(customRange ?? "", totalPages);
                        if (parsed.Count == 0)
                        {
                            return ExecutionResult.Fail($"No valid pages found in range '{customRange}' (Total document pages: {totalPages}).");
                        }
                        foreach (var p in parsed) targetPages.Add(p);
                        break;
                    case "all":
                    default:
                        for (int p = 1; p <= totalPages; p++) targetPages.Add(p);
                        break;
                }

                foreach (var pageNum in targetPages)
                {
                    var page = inputDoc.Pages[pageNum - 1];
                    page.Rotate = ((page.Rotate + normalizedAngle) % 360 + 360) % 360;
                }

                using var outStream = new MemoryStream();
                inputDoc.Save(outStream, false);
                sw.Stop();

                string originalBase = Path.GetFileNameWithoutExtension(document.FileName);
                string fileName = $"{originalBase}_rotated_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Rotated {targetPages.Count} of {totalPages} pages by {normalizedAngle}° in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outStream.ToArray(), fileName, summary, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Rotate error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public async Task<ExecutionResult> RotatePagesAsync(DocumentItem document, IReadOnlyList<int> pageRotations)
    {
        if (document == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty document.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputStream = new MemoryStream(document.Data, writable: false);
                using var inputDoc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Modify);
                int totalPages = inputDoc.PageCount;

                if (totalPages == 0)
                {
                    return ExecutionResult.Fail("Document contains no pages.");
                }

                int rotatedCount = 0;
                for (int i = 0; i < totalPages; i++)
                {
                    int rot = (pageRotations != null && i < pageRotations.Count) ? pageRotations[i] : 0;
                    int norm = ((rot % 360) + 360) % 360;
                    if (norm != 0)
                    {
                        var page = inputDoc.Pages[i];
                        page.Rotate = ((page.Rotate + norm) % 360 + 360) % 360;
                        rotatedCount++;
                    }
                }

                using var outStream = new MemoryStream();
                inputDoc.Save(outStream, false);
                sw.Stop();

                string originalBase = Path.GetFileNameWithoutExtension(document.FileName);
                string fileName = $"{originalBase}_rotated_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Rotated {rotatedCount} of {totalPages} pages in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outStream.ToArray(), fileName, summary, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Rotate error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public async Task<ExecutionResult> RemovePagesAsync(DocumentItem document, IReadOnlyCollection<int> pagesToRemove)
    {
        if (document == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty document.");
        }

        if (pagesToRemove == null || pagesToRemove.Count == 0)
        {
            return ExecutionResult.Fail("Please select at least one page to remove.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputStream = new MemoryStream(document.Data, writable: false);
                using var inputDoc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Import);
                int totalPages = inputDoc.PageCount;

                if (totalPages == 0)
                {
                    return ExecutionResult.Fail("Document contains no pages.");
                }

                var removeSet = new HashSet<int>(pagesToRemove.Where(p => p >= 1 && p <= totalPages));
                if (removeSet.Count == 0)
                {
                    return ExecutionResult.Fail("None of the specified pages exist in this document.");
                }

                if (removeSet.Count >= totalPages)
                {
                    return ExecutionResult.Fail("Cannot remove all pages. At least one page must remain in the document.");
                }

                using var outputDoc = new PdfDocument();
                int keptCount = 0;

                for (int i = 1; i <= totalPages; i++)
                {
                    if (!removeSet.Contains(i))
                    {
                        outputDoc.AddPage(inputDoc.Pages[i - 1]);
                        keptCount++;
                    }
                }

                if (keptCount == 0)
                {
                    return ExecutionResult.Fail("Cannot remove all pages. At least one page must remain.");
                }

                using var outStream = new MemoryStream();
                outputDoc.Save(outStream, false);
                sw.Stop();

                string originalBase = Path.GetFileNameWithoutExtension(document.FileName);
                string fileName = $"{originalBase}_cleaned_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Removed {removeSet.Count} pages ({keptCount} pages remaining) in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outStream.ToArray(), fileName, summary, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Remove pages error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public async Task<ExecutionResult> RemovePagesAsync(DocumentItem document, string rangeExpression)
    {
        if (document == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty document.");
        }

        int totalPages = GetPageCount(document.Data);
        if (totalPages == 0)
        {
            return ExecutionResult.Fail("Document contains no pages.");
        }

        var parsedPages = ParsePageRange(rangeExpression, totalPages);
        if (parsedPages.Count == 0)
        {
            return ExecutionResult.Fail($"Invalid page range '{rangeExpression}'.");
        }

        return await RemovePagesAsync(document, parsedPages);
    }

    public async Task<ExecutionResult> ReorderPagesAsync(DocumentItem document, IReadOnlyList<int> pageOrder)
    {
        if (document == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty document.");
        }

        if (pageOrder == null || pageOrder.Count == 0)
        {
            return ExecutionResult.Fail("Page order list cannot be empty.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputStream = new MemoryStream(document.Data, writable: false);
                using var inputDoc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Import);
                int totalPages = inputDoc.PageCount;

                if (totalPages == 0)
                {
                    return ExecutionResult.Fail("Document contains no pages.");
                }

                var validPages = pageOrder.Where(p => p >= 1 && p <= totalPages).ToList();
                if (validPages.Count == 0)
                {
                    return ExecutionResult.Fail("No valid page numbers found in specified sequence.");
                }

                using var outputDoc = new PdfDocument();
                foreach (var pageNum in validPages)
                {
                    outputDoc.AddPage(inputDoc.Pages[pageNum - 1]);
                }

                using var outStream = new MemoryStream();
                outputDoc.Save(outStream, false);
                sw.Stop();

                string originalBase = Path.GetFileNameWithoutExtension(document.FileName);
                string fileName = $"{originalBase}_reordered_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Reordered {validPages.Count} pages in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outStream.ToArray(), fileName, summary, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Reorder pages error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public async Task<ExecutionResult> ReversePagesAsync(DocumentItem document)
    {
        if (document == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty document.");
        }

        int totalPages = GetPageCount(document.Data);
        if (totalPages == 0)
        {
            return ExecutionResult.Fail("Document contains no pages.");
        }

        var reversedOrder = Enumerable.Range(1, totalPages).Reverse().ToList();
        return await ReorderPagesAsync(document, reversedOrder);
    }

    public PdfMetadataModel GetMetadata(byte[] pdfData)
    {
        var model = new PdfMetadataModel();
        if (pdfData == null || pdfData.Length == 0) return model;

        try
        {
            using var stream = new MemoryStream(pdfData, writable: false);
            using var doc = PdfReader.Open(stream, PdfDocumentOpenMode.Import);

            model.Title = doc.Info.Title ?? string.Empty;
            model.Author = doc.Info.Author ?? string.Empty;
            model.Subject = doc.Info.Subject ?? string.Empty;
            model.Keywords = doc.Info.Keywords ?? string.Empty;
            model.Creator = doc.Info.Creator ?? string.Empty;
            model.Producer = doc.Info.Producer ?? string.Empty;
            model.PdfVersion = $"{doc.Version / 10}.{doc.Version % 10}";

            try
            {
                if (doc.Info.CreationDate != DateTime.MinValue)
                    model.CreationDate = doc.Info.CreationDate;
            }
            catch { }

            try
            {
                if (doc.Info.ModificationDate != DateTime.MinValue)
                    model.ModificationDate = doc.Info.ModificationDate;
            }
            catch { }
        }
        catch
        {
            // Return default model if unreadable
        }

        return model;
    }

    public async Task<ExecutionResult> UpdateMetadataAsync(DocumentItem document, PdfMetadataModel metadata, bool sanitizeAll = false)
    {
        if (document == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty document.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputStream = new MemoryStream(document.Data, writable: false);
                using var doc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Modify);

                if (sanitizeAll || metadata == null)
                {
                    doc.Info.Elements.SetString("/Title", string.Empty);
                    doc.Info.Elements.SetString("/Author", string.Empty);
                    doc.Info.Elements.SetString("/Subject", string.Empty);
                    doc.Info.Elements.SetString("/Keywords", string.Empty);
                    doc.Info.Elements.SetString("/Creator", string.Empty);
                }
                else
                {
                    doc.Info.Elements.SetString("/Title", metadata.Title?.Trim() ?? string.Empty);
                    doc.Info.Elements.SetString("/Author", metadata.Author?.Trim() ?? string.Empty);
                    doc.Info.Elements.SetString("/Subject", metadata.Subject?.Trim() ?? string.Empty);
                    doc.Info.Elements.SetString("/Keywords", metadata.Keywords?.Trim() ?? string.Empty);
                    doc.Info.Elements.SetString("/Creator", metadata.Creator?.Trim() ?? string.Empty);
                }

                using var outStream = new MemoryStream();
                doc.Save(outStream, false);
                sw.Stop();

                string originalBase = Path.GetFileNameWithoutExtension(document.FileName);
                string suffix = sanitizeAll ? "sanitized" : "metadata";
                string fileName = $"{originalBase}_{suffix}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = sanitizeAll
                    ? $"Sanitized and stripped document metadata in {sw.ElapsedMilliseconds} ms"
                    : $"Updated PDF metadata properties in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outStream.ToArray(), fileName, summary, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Metadata update error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public async Task<ExecutionResult> WatermarkAsync(DocumentItem document, PdfWatermarkOptions options)
    {
        if (document == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty document.");
        }

        if (options == null)
        {
            return ExecutionResult.Fail("Watermark options are required.");
        }

        if (options.Mode == WatermarkMode.Text && string.IsNullOrWhiteSpace(options.Text))
        {
            return ExecutionResult.Fail("Please enter watermark text.");
        }

        if (options.Mode == WatermarkMode.Image && (options.ImageData == null || options.ImageData.Length == 0))
        {
            return ExecutionResult.Fail("Please select a valid watermark image.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputStream = new MemoryStream(document.Data, writable: false);
                using var doc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Modify);
                int totalPages = doc.PageCount;

                if (totalPages == 0)
                {
                    return ExecutionResult.Fail("Document contains no pages.");
                }

                var targetPages = new HashSet<int>();
                if (string.Equals(options.PageScope, "range", StringComparison.OrdinalIgnoreCase))
                {
                    var parsed = ParsePageRange(options.CustomRange ?? string.Empty, totalPages);
                    if (parsed.Count == 0)
                    {
                        return ExecutionResult.Fail($"No valid pages found in range '{options.CustomRange}' (Total document pages: {totalPages}).");
                    }
                    foreach (var p in parsed) targetPages.Add(p);
                }
                else
                {
                    for (int p = 1; p <= totalPages; p++) targetPages.Add(p);
                }

                // Render the watermark stamp once in RAM at high DPI
                var (stampPngBytes, basePointWidth, basePointHeight) = RenderWatermarkStamp(options);
                if (stampPngBytes == null || stampPngBytes.Length == 0)
                {
                    return ExecutionResult.Fail("Failed to render watermark stamp in memory.");
                }

                var layerOption = options.Layer == WatermarkLayer.BelowContent
                    ? XGraphicsPdfPageOptions.Prepend
                    : XGraphicsPdfPageOptions.Append;

                int stampedCount = 0;
                using var imgStream = new MemoryStream(stampPngBytes, 0, stampPngBytes.Length, writable: false, publiclyVisible: true);
                using var xImage = XImage.FromStream(imgStream);

                foreach (int pageNum in targetPages.OrderBy(p => p))
                {
                    var page = doc.Pages[pageNum - 1];
                    double pageW = page.Width.Point;
                    double pageH = page.Height.Point;

                    double drawW = basePointWidth;
                    double drawH = basePointHeight;

                    if (options.Mode == WatermarkMode.Image)
                    {
                        double scalePct = Math.Clamp(options.ImageScalePercent, 10, 100) / 100.0;
                        double targetW = pageW * scalePct;
                        double aspect = basePointWidth > 0 ? (basePointHeight / basePointWidth) : 1.0;
                        drawW = targetW;
                        drawH = targetW * aspect;
                    }
                    else
                    {
                        // Ensure text stamp fits comfortably within page width
                        double maxAllowedW = pageW * (options.IsMosaic ? 0.36 : 0.85);
                        if (drawW > maxAllowedW && drawW > 0)
                        {
                            double scale = maxAllowedW / drawW;
                            drawW *= scale;
                            drawH *= scale;
                        }
                    }

                    using var gfx = XGraphics.FromPdfPage(page, layerOption);

                    if (options.IsMosaic)
                    {
                        DrawMosaicWatermark(gfx, xImage, pageW, pageH, drawW, drawH, options.RotationDegrees);
                    }
                    else
                    {
                        var (cx, cy) = CalculateWatermarkCenter(pageW, pageH, drawW, drawH, options.Position, options.RotationDegrees);
                        DrawSingleWatermarkAtCenter(gfx, xImage, cx, cy, drawW, drawH, options.RotationDegrees);
                    }

                    stampedCount++;
                }

                using var outStream = new MemoryStream();
                doc.Save(outStream, false);
                sw.Stop();

                string originalBase = Path.GetFileNameWithoutExtension(document.FileName);
                string fileName = $"{originalBase}_watermarked_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string modeLabel = options.Mode == WatermarkMode.Text ? $"Text (\"{options.Text.Trim()}\")" : "Image";
                string summary = $"Applied {modeLabel} watermark to {stampedCount} of {totalPages} pages in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outStream.ToArray(), fileName, summary, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Watermark error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public async Task<ExecutionResult> SignPdfAsync(DocumentItem document, PdfSignOptions options)
    {
        if (document == null || document.Data == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty PDF document.");
        }

        if (options == null || options.Fields == null || options.Fields.Count == 0)
        {
            return ExecutionResult.Fail("Please place at least one signature, initial, or field on the document before signing.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputStream = new MemoryStream(document.Data, writable: false);
                using var doc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Modify);
                int totalPages = doc.PageCount;

                if (totalPages == 0)
                {
                    return ExecutionResult.Fail("Document contains no pages.");
                }

                var osFontService = new OsFontService();
                int totalStampsApplied = 0;
                var pagesTouched = new HashSet<int>();

                // Group stamp operations per page so we only open one XGraphics per page
                var pageOperations = new Dictionary<int, List<(byte[] PngBytes, double AspectRatio, PdfSignatureField Field)>>();

                foreach (var field in options.Fields)
                {
                    byte[]? pngBytes = field.RenderedPngBytes;
                    double aspect = field.AspectRatio;

                    if (pngBytes == null || pngBytes.Length == 0)
                    {
                        if (string.IsNullOrWhiteSpace(field.Text))
                            continue;

                        var rendered = osFontService.RenderTextSignatureToPng(
                            field.Text,
                            field.FontFamily,
                            field.TextColorHex,
                            fontSizePt: 44f,
                            isBold: field.IsBold,
                            isItalic: field.IsItalic);

                        pngBytes = rendered.PngBytes;
                        aspect = rendered.AspectRatio;
                    }

                    if (pngBytes == null || pngBytes.Length == 0)
                        continue;

                    // Apply opacity if < 100%
                    int opacityPct = Math.Clamp(field.OpacityPercent, 15, 100);
                    if (opacityPct < 100)
                    {
                        pngBytes = ApplyOpacityToPng(pngBytes, opacityPct, out double decodedAspect);
                        if (aspect <= 0.05 && decodedAspect > 0.05)
                        {
                            aspect = decodedAspect;
                        }
                    }
                    else if (aspect <= 0.05)
                    {
                        using var bmp = SKBitmap.Decode(pngBytes);
                        if (bmp != null && bmp.Height > 0)
                        {
                            aspect = (double)bmp.Width / bmp.Height;
                        }
                        else
                        {
                            aspect = 3.0;
                        }
                    }

                    var targetPages = ResolveSignFieldTargetPages(field, totalPages);
                    foreach (int p in targetPages)
                    {
                        if (!pageOperations.TryGetValue(p, out var list))
                        {
                            list = new List<(byte[] PngBytes, double AspectRatio, PdfSignatureField Field)>();
                            pageOperations[p] = list;
                        }
                        list.Add((pngBytes, aspect, field));
                    }
                }

                if (pageOperations.Count == 0)
                {
                    return ExecutionResult.Fail("None of the placed signature fields targeted valid document pages.");
                }

                foreach (var (pageNum, ops) in pageOperations.OrderBy(k => k.Key))
                {
                    var page = doc.Pages[pageNum - 1];
                    double pageW = page.Width.Point;
                    double pageH = page.Height.Point;

                    using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);

                    foreach (var (pngBytes, aspect, field) in ops)
                    {
                        using var imgStream = new MemoryStream(pngBytes, writable: false);
                        using var xImg = XImage.FromStream(imgStream);

                        double wPct = Math.Clamp(field.WidthPercent, 0.04, 0.90);
                        double drawW = pageW * wPct;
                        double safeAspect = Math.Clamp(aspect, 0.15, 20.0);
                        double drawH = drawW / safeAspect;

                        double drawX = Math.Clamp(field.XPercent, 0.0, 0.98) * pageW;
                        double drawY = Math.Clamp(field.YPercent, 0.0, 0.98) * pageH;

                        // Keep stamp within page boundaries
                        if (drawX + drawW > pageW) drawX = Math.Max(0, pageW - drawW);
                        if (drawY + drawH > pageH) drawY = Math.Max(0, pageH - drawH);

                        double cx = drawX + (drawW / 2.0);
                        double cy = drawY + (drawH / 2.0);

                        DrawSingleWatermarkAtCenter(gfx, xImg, cx, cy, drawW, drawH, field.RotationDegrees);
                        totalStampsApplied++;
                        pagesTouched.Add(pageNum);
                    }
                }

                using var outStream = new MemoryStream();
                doc.Save(outStream, false);
                sw.Stop();

                string originalBase = Path.GetFileNameWithoutExtension(document.FileName);
                string fileName = $"{originalBase}_signed_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Signed {pagesTouched.Count} of {totalPages} page(s) ({totalStampsApplied} signature/field stamp(s)) in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outStream.ToArray(), fileName, summary, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Sign PDF error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    private static List<int> ResolveSignFieldTargetPages(PdfSignatureField field, int totalPages)
    {
        var pages = new List<int>();
        switch (field.PageScope)
        {
            case SignPageScope.AllPages:
                for (int p = 1; p <= totalPages; p++) pages.Add(p);
                break;

            case SignPageScope.LastPage:
                pages.Add(totalPages);
                break;

            case SignPageScope.CustomRange:
                var parsed = ParsePageRange(field.CustomRange ?? string.Empty, totalPages);
                pages.AddRange(parsed);
                break;

            case SignPageScope.SpecificPage:
            default:
                int target = Math.Clamp(field.TargetPage, 1, totalPages);
                pages.Add(target);
                break;
        }
        return pages;
    }

    private static byte[] ApplyOpacityToPng(byte[] pngBytes, int opacityPercent, out double aspectRatio)
    {
        aspectRatio = 3.0;
        using var srcBmp = SKBitmap.Decode(pngBytes);
        if (srcBmp == null || srcBmp.Width <= 0 || srcBmp.Height <= 0)
            return pngBytes;

        aspectRatio = (double)srcBmp.Width / srcBmp.Height;
        byte alpha = (byte)Math.Clamp((int)Math.Round((opacityPercent / 100.0) * 255), 15, 255);

        var info = new SKImageInfo(srcBmp.Width, srcBmp.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface == null) return pngBytes;

        surface.Canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(255, 255, 255, alpha)
        };
        surface.Canvas.DrawBitmap(srcBmp, 0, 0, paint);

        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static void DrawSingleWatermarkAtCenter(XGraphics gfx, XImage image, double cx, double cy, double drawW, double drawH, int rotationDegrees)
    {
        var state = gfx.Save();
        gfx.TranslateTransform(cx, cy);
        if (rotationDegrees != 0)
        {
            gfx.RotateTransform(rotationDegrees);
        }
        gfx.DrawImage(image, -drawW / 2.0, -drawH / 2.0, drawW, drawH);
        gfx.Restore(state);
    }

    private static void DrawMosaicWatermark(XGraphics gfx, XImage image, double pageW, double pageH, double drawW, double drawH, int rotationDegrees)
    {
        const int cols = 3;
        const int rows = 4;
        double cellW = pageW / cols;
        double cellH = pageH / rows;

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                double cx = (c + 0.5) * cellW;
                double cy = (r + 0.5) * cellH;
                DrawSingleWatermarkAtCenter(gfx, image, cx, cy, drawW, drawH, rotationDegrees);
            }
        }
    }

    private static (double Cx, double Cy) CalculateWatermarkCenter(
        double pageW,
        double pageH,
        double drawW,
        double drawH,
        WatermarkPosition position,
        int rotationDegrees)
    {
        const double margin = 36.0;
        double rad = rotationDegrees * Math.PI / 180.0;
        double cos = Math.Abs(Math.Cos(rad));
        double sin = Math.Abs(Math.Sin(rad));

        // Bounding box of the rotated stamp so corners never clip outside the page
        double boundW = (drawW * cos) + (drawH * sin);
        double boundH = (drawW * sin) + (drawH * cos);

        double halfW = Math.Min(pageW / 2.0, boundW / 2.0 + margin);
        double halfH = Math.Min(pageH / 2.0, boundH / 2.0 + margin);

        double leftX = halfW;
        double centerX = pageW / 2.0;
        double rightX = Math.Max(halfW, pageW - halfW);

        double topY = halfH;
        double middleY = pageH / 2.0;
        double bottomY = Math.Max(halfH, pageH - halfH);

        return position switch
        {
            WatermarkPosition.TopLeft => (leftX, topY),
            WatermarkPosition.TopCenter => (centerX, topY),
            WatermarkPosition.TopRight => (rightX, topY),
            WatermarkPosition.MiddleLeft => (leftX, middleY),
            WatermarkPosition.Center => (centerX, middleY),
            WatermarkPosition.MiddleRight => (rightX, middleY),
            WatermarkPosition.BottomLeft => (leftX, bottomY),
            WatermarkPosition.BottomCenter => (centerX, bottomY),
            WatermarkPosition.BottomRight => (rightX, bottomY),
            _ => (centerX, middleY)
        };
    }

    private static (byte[]? PngBytes, double PointWidth, double PointHeight) RenderWatermarkStamp(PdfWatermarkOptions options)
    {
        byte alpha = (byte)Math.Clamp((int)Math.Round((options.OpacityPercent / 100.0) * 255), 15, 255);

        if (options.Mode == WatermarkMode.Image)
        {
            if (options.ImageData == null || options.ImageData.Length == 0)
                return (null, 0, 0);

            using var srcBitmap = SKBitmap.Decode(options.ImageData);
            if (srcBitmap == null || srcBitmap.Width <= 0 || srcBitmap.Height <= 0)
                return (null, 0, 0);

            var info = new SKImageInfo(srcBitmap.Width, srcBitmap.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            if (surface == null) return (null, 0, 0);

            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            using var paint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(255, 255, 255, alpha)
            };

            canvas.DrawBitmap(srcBitmap, 0, 0, paint);
            using var image = surface.Snapshot();
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            return (encoded.ToArray(), srcBitmap.Width, srcBitmap.Height);
        }
        else
        {
            const float renderScale = 2.5f;
            string text = options.Text.Trim();
            float fontSizePt = Math.Clamp(options.FontSize, 12f, 140f);
            float scaledFontSize = fontSizePt * renderScale;

            using var typeface = ResolveWatermarkTypeface(options.FontFamily, options.IsBold, options.IsItalic);
            using var font = new SKFont(typeface, scaledFontSize)
            {
                Edging = SKFontEdging.SubpixelAntialias,
                Subpixel = true
            };
            using var shaper = new SKShaper(typeface);

            if (!SKColor.TryParse(options.TextColorHex, out var baseColor))
            {
                baseColor = new SKColor(239, 68, 68);
            }
            var finalColor = baseColor.WithAlpha(alpha);

            using var paint = new SKPaint
            {
                IsAntialias = true,
                Color = finalColor
            };

            bool isRtl = ContainsArabicText(text);
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            float spaceW = font.MeasureText(" ");
            float emojiAdvance = scaledFontSize * 1.15f;

            var measuredWords = new List<(string Word, float Width)>();
            float totalWidth = 0f;

            foreach (var word in words)
            {
                var tokens = EmojiRenderer.TokenizeByEmoji(word);
                float w = 0f;
                foreach (var (tokenText, isEmoji) in tokens)
                {
                    if (isEmoji)
                        w += emojiAdvance;
                    else
                        w += shaper.Shape(tokenText, font).Width;
                }
                measuredWords.Add((word, w));
                totalWidth += (measuredWords.Count == 1 ? w : spaceW + w);
            }

            float padX = scaledFontSize * 0.45f;
            float padY = scaledFontSize * 0.45f;
            int bmpW = Math.Max(32, (int)Math.Ceiling(totalWidth + padX * 2));
            int bmpH = Math.Max(32, (int)Math.Ceiling(scaledFontSize * 1.45f + padY * 2));

            var info = new SKImageInfo(bmpW, bmpH, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            if (surface == null) return (null, 0, 0);

            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            float baselineY = padY + scaledFontSize * 0.92f;
            float startX = (bmpW - totalWidth) / 2f;

            if (isRtl)
            {
                float cursorRight = startX + totalWidth;
                foreach (var (word, wordW) in measuredWords)
                {
                    float wordLeft = cursorRight - wordW;
                    DrawWatermarkWordTokens(canvas, word, shaper, font, paint, scaledFontSize, alpha, isRtl: true, wordLeft, wordW, baselineY);
                    cursorRight = wordLeft - spaceW;
                }
            }
            else
            {
                float cursorLeft = startX;
                foreach (var (word, wordW) in measuredWords)
                {
                    DrawWatermarkWordTokens(canvas, word, shaper, font, paint, scaledFontSize, alpha, isRtl: false, cursorLeft, wordW, baselineY);
                    cursorLeft += wordW + spaceW;
                }
            }

            using var image = surface.Snapshot();
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            return (encoded.ToArray(), bmpW / renderScale, bmpH / renderScale);
        }
    }

    private static void DrawWatermarkWordTokens(
        SKCanvas canvas,
        string word,
        SKShaper shaper,
        SKFont font,
        SKPaint paint,
        float scaledFontSize,
        byte alpha,
        bool isRtl,
        float wordLeft,
        float wordW,
        float baselineY)
    {
        var tokens = EmojiRenderer.TokenizeByEmoji(word);
        float emojiBoxSize = scaledFontSize * 1.1f;
        float emojiAdvance = scaledFontSize * 1.15f;

        if (isRtl && tokens.Count > 1)
        {
            float tokenRight = wordLeft + wordW;
            foreach (var (tokenText, isEmoji) in tokens)
            {
                if (isEmoji)
                {
                    float x = tokenRight - emojiAdvance;
                    DrawStampEmoji(canvas, tokenText, x, baselineY - (scaledFontSize * 0.85f), emojiBoxSize, alpha);
                    tokenRight -= emojiAdvance;
                }
                else
                {
                    var shaped = shaper.Shape(tokenText, font);
                    float x = tokenRight - shaped.Width;
                    canvas.DrawShapedText(shaper, tokenText, x, baselineY, SKTextAlign.Left, font, paint);
                    tokenRight -= shaped.Width;
                }
            }
        }
        else
        {
            float tokenLeft = wordLeft;
            foreach (var (tokenText, isEmoji) in tokens)
            {
                if (isEmoji)
                {
                    DrawStampEmoji(canvas, tokenText, tokenLeft, baselineY - (scaledFontSize * 0.85f), emojiBoxSize, alpha);
                    tokenLeft += emojiAdvance;
                }
                else
                {
                    var shaped = shaper.Shape(tokenText, font);
                    canvas.DrawShapedText(shaper, tokenText, tokenLeft, baselineY, SKTextAlign.Left, font, paint);
                    tokenLeft += shaped.Width;
                }
            }
        }
    }

    private static void DrawStampEmoji(SKCanvas canvas, string emojiCluster, float x, float y, float size, byte alpha)
    {
        var pngBytes = EmojiRenderer.RenderEmojiToPng(emojiCluster, 96);
        if (pngBytes == null || pngBytes.Length == 0) return;

        using var skImage = SKImage.FromEncodedData(pngBytes);
        if (skImage == null) return;

        using var emojiPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(255, 255, 255, alpha)
        };

        var destRect = new SKRect(x, y, x + size, y + size);
        canvas.DrawImage(skImage, destRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), emojiPaint);
    }

    private static SKTypeface ResolveWatermarkTypeface(string? fontFamily, bool isBold, bool isItalic)
    {
        string family = (fontFamily ?? "Segoe UI").Trim();

        // 1. Check in-memory registered web/app fonts first (WASM & MAUI)
        var registered = FontAssetRegistry.TryResolveTypeface(family, isBold, isItalic, requiresArabicGlyphs: true)
            ?? FontAssetRegistry.TryResolveTypeface(family, isBold, isItalic);
        if (registered != null)
        {
            return registered;
        }

        if (OperatingSystem.IsBrowser())
        {
            return SKTypeface.Default;
        }

        string fontsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");

        string candidateFile = (family.ToLowerInvariant(), isBold, isItalic) switch
        {
            ("arial", true, true) => "arialbi.ttf",
            ("arial", true, false) => "arialbd.ttf",
            ("arial", false, true) => "ariali.ttf",
            ("arial", false, false) => "arial.ttf",
            ("times new roman", true, true) => "timesbi.ttf",
            ("times new roman", true, false) => "timesbd.ttf",
            ("times new roman", false, true) => "timesi.ttf",
            ("times new roman", false, false) => "times.ttf",
            ("calibri", true, true) => "calibriz.ttf",
            ("calibri", true, false) => "calibrib.ttf",
            ("calibri", false, true) => "calibrii.ttf",
            ("calibri", false, false) => "calibri.ttf",
            (_, true, true) => "segoeuiz.ttf",
            (_, true, false) => "segoeuib.ttf",
            (_, false, true) => "segoeuii.ttf",
            _ => "segoeui.ttf"
        };

        string fullPath = Path.Combine(fontsDir, candidateFile);
        if (File.Exists(fullPath))
        {
            var tf = SKTypeface.FromFile(fullPath);
            if (tf != null) return tf;
        }

        string fallbackPath = Path.Combine(fontsDir, isBold ? "arialbd.ttf" : "arial.ttf");
        if (File.Exists(fallbackPath))
        {
            var tf = SKTypeface.FromFile(fallbackPath);
            if (tf != null) return tf;
        }

        var style = new SKFontStyle(
            isBold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal,
            isItalic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

        return SKTypeface.FromFamilyName(family, style) ?? SKTypeface.Default;
    }

    private static bool ContainsArabicText(string text)
    {
        foreach (char c in text)
        {
            if ((c >= '\u0600' && c <= '\u06FF') ||
                (c >= '\u0750' && c <= '\u077F') ||
                (c >= '\uFB50' && c <= '\uFDFF') ||
                (c >= '\uFE70' && c <= '\uFEFF'))
            {
                return true;
            }
        }
        return false;
    }

    private static List<int> ParsePageRange(string rangeExpression, int totalPages)
    {
        var result = new List<int>();
        if (string.IsNullOrWhiteSpace(rangeExpression)) return result;

        var parts = rangeExpression.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (part.Contains('-'))
            {
                var rangeLimits = part.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (rangeLimits.Length == 2 && int.TryParse(rangeLimits[0], out int start) && int.TryParse(rangeLimits[1], out int end))
                {
                    int step = start <= end ? 1 : -1;
                    for (int p = start; start <= end ? p <= end : p >= end; p += step)
                    {
                        if (p >= 1 && p <= totalPages && !result.Contains(p))
                        {
                            result.Add(p);
                        }
                    }
                }
            }
            else if (int.TryParse(part, out int singlePage))
            {
                if (singlePage >= 1 && singlePage <= totalPages && !result.Contains(singlePage))
                {
                    result.Add(singlePage);
                }
            }
        }

        return result;
    }

    // =========================================================================
    // Add Page Numbers to PDF (Single / Facing Pages, HarfBuzz Arabic + Vector)
    // =========================================================================

    public async Task<ExecutionResult> AddPageNumbersAsync(
        DocumentItem document,
        PdfPageNumberOptions options,
        bool preferArabicPreset = false,
        IProgress<(int Current, int Total)>? progress = null)
    {
        if (document == null || document.Data == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty PDF document.");
        }

        options ??= new PdfPageNumberOptions();
        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputMs = new MemoryStream(document.Data, writable: false);
                using var doc = PdfReader.Open(inputMs, PdfDocumentOpenMode.Modify);
                doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

                int totalPages = doc.PageCount;
                if (totalPages == 0)
                {
                    return ExecutionResult.Fail("Document contains no pages.");
                }

                int fromPage = Math.Clamp(options.FromPage, 1, totalPages);
                int toPage = options.ToPage.HasValue
                    ? Math.Clamp(options.ToPage.Value, 1, totalPages)
                    : totalPages;

                if (fromPage > toPage)
                {
                    return ExecutionResult.Fail($"Invalid page range: From ({fromPage}) cannot be greater than To ({toPage}).");
                }

                var targetPages = new List<int>();
                for (int p = fromPage; p <= toPage; p++)
                {
                    if (options.FirstPageIsCover && p == 1)
                        continue;
                    targetPages.Add(p);
                }

                if (targetPages.Count == 0)
                {
                    return ExecutionResult.Fail("No pages selected to number (check cover page and range settings).");
                }

                double marginXPt = options.GetHorizontalMarginPoints();
                double marginYPt = options.GetVerticalMarginPoints();
                float fontSize = Math.Clamp(options.FontSize, 6f, 72f);
                byte alpha = (byte)Math.Clamp((int)Math.Round((options.OpacityPercent / 100.0) * 255.0), 15, 255);
                var skColor = SKColor.TryParse(options.TextColorHex, out var parsedClr)
                    ? parsedClr.WithAlpha(alpha)
                    : new SKColor(30, 41, 59, alpha);

                using var typeface = ResolveWatermarkTypeface(options.FontFamily, options.IsBold, options.IsItalic);
                using var shaper = new SKShaper(typeface);

                int numberedCount = 0;
                for (int i = 0; i < targetPages.Count; i++)
                {
                    int pageNum = targetPages[i];
                    int displayNum = options.FirstNumber + i;
                    string label = options.FormatLabel(displayNum, totalPages, preferArabicPreset);
                    var pos = options.Position;

                    var page = doc.Pages[pageNum - 1];
                    double pageW = page.Width.Point;
                    double pageH = page.Height.Point;

                    // Respect CropBox when present so cropped PDFs (e.g. academic/print books)
                    // position page numbers relative to the visible page edges rather than hidden bleed.
                    double visLeft = 0.0;
                    double visTop = 0.0;
                    double visRight = pageW;
                    double visBottom = pageH;

                    var media = page.MediaBox;
                    var crop = page.CropBox;
                    if (!crop.IsZero && crop.Width > 0 && crop.Height > 0 && !media.IsZero && media.Width > 0 && media.Height > 0)
                    {
                        double cLeft = Math.Clamp(crop.X1 - media.X1, 0.0, pageW);
                        double cRight = Math.Clamp(crop.X2 - media.X1, 0.0, pageW);
                        double cTop = Math.Clamp(media.Y2 - crop.Y2, 0.0, pageH);
                        double cBottom = Math.Clamp(media.Y2 - crop.Y1, 0.0, pageH);
                        if (cRight - cLeft > 20.0 && cBottom - cTop > 20.0)
                        {
                            visLeft = cLeft;
                            visRight = cRight;
                            visTop = cTop;
                            visBottom = cBottom;
                        }
                    }

                    double visW = visRight - visLeft;

                    // Render crisp 4x supersampled transparent PNG stamp via SkiaSharp + HarfBuzz
                    // (guarantees exact Arabic RTL ligatures, Arabic-Indic numerals, opacity, bold/italic/underline, and zero font embedding issues)
                    var (pngBytes, stampWPt, stampHPt) = RenderPageNumberStampPng(
                        label, typeface, shaper, fontSize, skColor, options.IsUnderline);

                    if (pngBytes != null && pngBytes.Length > 0 && stampWPt > 0 && stampHPt > 0)
                    {
                        double drawX = pos switch
                        {
                            PageNumberPosition.TopLeft or PageNumberPosition.BottomLeft => visLeft + marginXPt,
                            PageNumberPosition.TopRight or PageNumberPosition.BottomRight => Math.Max(visLeft + 4.0, visRight - marginXPt - stampWPt),
                            _ => visLeft + (visW - stampWPt) / 2.0
                        };

                        double drawY = pos switch
                        {
                            PageNumberPosition.TopLeft or PageNumberPosition.TopCenter or PageNumberPosition.TopRight => visTop + marginYPt,
                            _ => Math.Max(visTop + 4.0, visBottom - marginYPt - stampHPt)
                        };

                        using var imgStream = new MemoryStream(pngBytes, writable: false);
                        using var xImg = XImage.FromStream(imgStream);
                        using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
                        gfx.DrawImage(xImg, drawX, drawY, stampWPt, stampHPt);
                        numberedCount++;
                    }

                    progress?.Report((i + 1, targetPages.Count));
                }

                using var outMs = new MemoryStream();
                doc.Save(outMs, false);
                sw.Stop();

                string baseName = Path.GetFileNameWithoutExtension(
                    string.IsNullOrWhiteSpace(document.FileName) ? "Document.pdf" : document.FileName);
                string fileName = $"{baseName}_numbered_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Added page numbers to {numberedCount} page(s) in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outMs.ToArray(), fileName, summary, sw.ElapsedMilliseconds, "application/pdf");
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Add page numbers error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    private static (byte[]? PngBytes, double WidthPt, double HeightPt) RenderPageNumberStampPng(
        string text,
        SKTypeface typeface,
        SKShaper shaper,
        float fontSizePt,
        SKColor color,
        bool isUnderline)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (null, 0, 0);

        const float dpiScale = 4.0f; // 288 DPI crispness
        float scaledSize = fontSizePt * dpiScale;

        using var font = new SKFont(typeface, scaledSize)
        {
            Subpixel = true,
            Edging = SKFontEdging.SubpixelAntialias
        };
        using var paint = new SKPaint
        {
            Color = color,
            IsAntialias = true
        };

        var shaped = shaper.Shape(text, font);
        var metrics = font.Metrics;
        float textW = Math.Max(shaped.Width, font.MeasureText(text));
        float ascent = Math.Abs(metrics.Ascent);
        float descent = Math.Abs(metrics.Descent);
        float pad = 1.5f * dpiScale;

        int bmpW = Math.Max(16, (int)Math.Ceiling(textW + pad * 2));
        int bmpH = Math.Max(16, (int)Math.Ceiling(ascent + descent + pad * 2));

        using var surface = SKSurface.Create(new SKImageInfo(bmpW, bmpH, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (surface == null)
            return (null, 0, 0);

        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        float baselineY = pad + ascent;
        canvas.DrawShapedText(shaper, text, pad, baselineY, SKTextAlign.Left, font, paint);

        if (isUnderline)
        {
            float ulY = baselineY + Math.Max(1.5f * dpiScale, descent * 0.35f);
            using var linePaint = new SKPaint
            {
                Color = color,
                StrokeWidth = Math.Max(1.0f, fontSizePt * 0.075f * dpiScale),
                IsAntialias = true
            };
            canvas.DrawLine(pad, ulY, pad + textW, ulY, linePaint);
        }

        using var snap = surface.Snapshot();
        using var encoded = snap.Encode(SKEncodedImageFormat.Png, 95);
        if (encoded == null)
            return (null, 0, 0);

        return (encoded.ToArray(), bmpW / dpiScale, bmpH / dpiScale);
    }

    // =========================================================================
    // Compress PDF (Pure-.NET, In-Memory, Quality-Preserving)
    // =========================================================================

    public async Task<(ExecutionResult Result, PdfCompressionReport Report)> CompressPdfAsync(
        DocumentItem document,
        PdfCompressionOptions options,
        IProgress<(int Current, int Total, string Stage)>? progress = null)
    {
        var emptyReport = new PdfCompressionReport();
        if (document == null || document.Data == null || document.Data.Length == 0)
        {
            return (ExecutionResult.Fail("Invalid or empty PDF document."), emptyReport);
        }

        options ??= new PdfCompressionOptions();
        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                var (outBytes, stats) = CompressSinglePdfCore(document, options, progress);
                sw.Stop();

                var report = new PdfCompressionReport
                {
                    OriginalBytes = stats.OriginalBytes,
                    CompressedBytes = stats.CompressedBytes,
                    TotalImagesFound = stats.TotalImagesFound,
                    ImagesOptimized = stats.ImagesOptimized,
                    ImagesSkipped = stats.ImagesSkipped,
                    WasAlreadyOptimized = stats.WasAlreadyOptimized,
                    FileReports = new List<PdfFileCompressionStats> { stats }
                };

                string baseName = Path.GetFileNameWithoutExtension(
                    string.IsNullOrWhiteSpace(document.FileName) ? "Document.pdf" : document.FileName);
                string fileName = $"{baseName}_compressed_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = stats.WasAlreadyOptimized
                    ? $"Already optimized ({FormatBytesShort(stats.OriginalBytes)}) — {stats.PageCount} page(s) in {sw.ElapsedMilliseconds} ms"
                    : $"Compressed {FormatBytesShort(stats.OriginalBytes)} → {FormatBytesShort(stats.CompressedBytes)} (-{stats.SavingsPercent:F1}%, {stats.ImagesOptimized} image(s) optimized) in {sw.ElapsedMilliseconds} ms";

                return (ExecutionResult.Ok(outBytes, fileName, summary, sw.ElapsedMilliseconds, "application/pdf"), report);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return (ExecutionResult.Fail($"Compress PDF error: {ex.Message}", sw.ElapsedMilliseconds), emptyReport);
            }
        });
    }

    public async Task<(ExecutionResult Result, PdfCompressionReport Report)> CompressPdfsBatchAsync(
        IReadOnlyList<DocumentItem> documents,
        PdfCompressionOptions options,
        IProgress<(int Current, int Total, string Stage)>? progress = null)
    {
        var emptyReport = new PdfCompressionReport();
        if (documents == null || documents.Count == 0)
        {
            return (ExecutionResult.Fail("No PDF documents provided for compression."), emptyReport);
        }

        if (documents.Count == 1)
        {
            return await CompressPdfAsync(documents[0], options, progress);
        }

        options ??= new PdfCompressionOptions();
        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                var report = new PdfCompressionReport();
                var usedEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                using var zipMs = new MemoryStream();
                using (var archive = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
                {
                    for (int i = 0; i < documents.Count; i++)
                    {
                        var docItem = documents[i];
                        progress?.Report((i, documents.Count, docItem.FileName));

                        var (outBytes, stats) = CompressSinglePdfCore(docItem, options, null);

                        report.OriginalBytes += stats.OriginalBytes;
                        report.CompressedBytes += stats.CompressedBytes;
                        report.TotalImagesFound += stats.TotalImagesFound;
                        report.ImagesOptimized += stats.ImagesOptimized;
                        report.ImagesSkipped += stats.ImagesSkipped;
                        report.FileReports.Add(stats);

                        string baseName = Path.GetFileNameWithoutExtension(
                            string.IsNullOrWhiteSpace(docItem.FileName) ? $"Document_{i + 1}" : docItem.FileName);
                        string entryName = $"{baseName}_compressed.pdf";
                        int dup = 2;
                        while (!usedEntryNames.Add(entryName))
                        {
                            entryName = $"{baseName}_compressed_{dup++}.pdf";
                        }

                        var entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
                        using var entryStream = entry.Open();
                        entryStream.Write(outBytes, 0, outBytes.Length);

                        progress?.Report((i + 1, documents.Count, docItem.FileName));
                    }
                }

                report.WasAlreadyOptimized = report.SavedBytes == 0;
                sw.Stop();

                string zipName = $"Mnshor_Compressed_{documents.Count}files_{DateTime.Now:yyyyMMdd_HHmmss}.zip";
                string summary = report.WasAlreadyOptimized
                    ? $"All {documents.Count} PDF(s) already optimized ({FormatBytesShort(report.OriginalBytes)}) in {sw.ElapsedMilliseconds} ms"
                    : $"Compressed {documents.Count} PDF(s): {FormatBytesShort(report.OriginalBytes)} → {FormatBytesShort(report.CompressedBytes)} (-{report.SavingsPercent:F1}%) in {sw.ElapsedMilliseconds} ms";

                return (ExecutionResult.Ok(zipMs.ToArray(), zipName, summary, sw.ElapsedMilliseconds, "application/zip"), report);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return (ExecutionResult.Fail($"Batch compress PDF error: {ex.Message}", sw.ElapsedMilliseconds), emptyReport);
            }
        });
    }

    private static (byte[] OutputBytes, PdfFileCompressionStats Stats) CompressSinglePdfCore(
        DocumentItem document,
        PdfCompressionOptions options,
        IProgress<(int Current, int Total, string Stage)>? progress)
    {
        byte[] originalBytes = document.Data;
        int jpegQuality = options.GetEffectiveJpegQuality();
        int maxDim = options.GetEffectiveMaxImageDimension();

        using var inputMs = new MemoryStream(originalBytes, writable: false);
        using var doc = PdfReader.Open(inputMs, PdfDocumentOpenMode.Modify);

        doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
        doc.Options.CompressContentStreams = true;
        doc.Options.EnableCcittCompressionForBilevelImages = true;
        doc.Options.NoCompression = false;

        int pageCount = doc.PageCount;

        // Pass 1: Collect unique /Image XObjects and count /SMask references
        var imageDicts = new List<PdfDictionary>();
        var visitedDicts = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var smaskRefCounts = new Dictionary<PdfDictionary, int>(ReferenceEqualityComparer.Instance);

        for (int p = 0; p < pageCount; p++)
        {
            var page = doc.Pages[p];
            if (options.RemoveThumbnails && page.Elements.ContainsKey("/Thumb"))
            {
                page.Elements.Remove("/Thumb");
            }

            var resources = page.Elements.GetDictionary("/Resources");
            if (resources != null)
            {
                CollectCompressionImages(resources, visitedDicts, imageDicts, smaskRefCounts, depth: 0);
            }
        }

        // Optional metadata & XMP stripping
        if (options.RemoveMetadata)
        {
            doc.Info.Title = string.Empty;
            doc.Info.Author = string.Empty;
            doc.Info.Subject = string.Empty;
            doc.Info.Keywords = string.Empty;
            doc.Info.Creator = string.Empty;
            if (doc.Internals.Catalog.Elements.ContainsKey("/Metadata"))
            {
                doc.Internals.Catalog.Elements.Remove("/Metadata");
            }
        }

        // Pass 2: Optimize each embedded raster image with strict quality & size guards
        int totalImages = imageDicts.Count;
        int optimizedCount = 0;
        int skippedCount = 0;

        for (int i = 0; i < totalImages; i++)
        {
            progress?.Report((i + 1, Math.Max(1, totalImages), "images"));
            try
            {
                bool optimized = TryOptimizePdfImageObject(
                    imageDicts[i],
                    smaskRefCounts,
                    jpegQuality,
                    maxDim,
                    options.ConvertImagesToGrayscale);

                if (optimized)
                    optimizedCount++;
                else
                    skippedCount++;
            }
            catch
            {
                skippedCount++;
            }
        }

        using var outMs = new MemoryStream();
        doc.Save(outMs, false);
        byte[] compressedBytes = outMs.ToArray();

        // Final "Never-Make-Output-Larger" safety guard
        bool alreadyOptimized = compressedBytes.Length >= originalBytes.Length;
        byte[] finalBytes = alreadyOptimized ? originalBytes : compressedBytes;

        var stats = new PdfFileCompressionStats
        {
            FileName = document.FileName,
            PageCount = pageCount,
            OriginalBytes = originalBytes.Length,
            CompressedBytes = finalBytes.Length,
            TotalImagesFound = totalImages,
            ImagesOptimized = alreadyOptimized ? 0 : optimizedCount,
            ImagesSkipped = alreadyOptimized ? totalImages : skippedCount,
            WasAlreadyOptimized = alreadyOptimized
        };

        return (finalBytes, stats);
    }

    private static void CollectCompressionImages(
        PdfDictionary resources,
        HashSet<PdfDictionary> visited,
        List<PdfDictionary> images,
        Dictionary<PdfDictionary, int> smaskRefCounts,
        int depth)
    {
        if (depth > 6) return;

        var xObjects = resources.Elements.GetDictionary("/XObject");
        if (xObjects == null) return;

        foreach (var key in xObjects.Elements.Keys)
        {
            var dict = ResolvePdfDictionary(xObjects.Elements[key]);
            if (dict == null || !visited.Add(dict)) continue;

            string subtype = dict.Elements.GetName("/Subtype");
            if (string.Equals(subtype, "/Form", StringComparison.Ordinal))
            {
                var formRes = dict.Elements.GetDictionary("/Resources");
                if (formRes != null)
                {
                    CollectCompressionImages(formRes, visited, images, smaskRefCounts, depth + 1);
                }
                continue;
            }

            if (!string.Equals(subtype, "/Image", StringComparison.Ordinal))
                continue;

            images.Add(dict);

            var smask = ResolvePdfDictionary(dict.Elements["/SMask"]);
            if (smask != null)
            {
                smaskRefCounts[smask] = smaskRefCounts.TryGetValue(smask, out int c) ? c + 1 : 1;
            }
        }
    }

    private static bool TryOptimizePdfImageObject(
        PdfDictionary imgDict,
        Dictionary<PdfDictionary, int> smaskRefCounts,
        int jpegQuality,
        int maxDim,
        bool convertToGrayscale)
    {
        if (imgDict.Stream?.Value == null || imgDict.Stream.Value.Length == 0)
            return false;

        // Skip 1-bit stencil masks and explicit color-key masks
        if (imgDict.Elements.GetBoolean("/ImageMask") || imgDict.Elements.ContainsKey("/Mask"))
            return false;

        int width = imgDict.Elements.GetInteger("/Width");
        int height = imgDict.Elements.GetInteger("/Height");
        if (width < 32 || height < 32)
            return false;

        string filter = GetPdfPrimaryFilterName(imgDict);
        string colorSpace = GetPdfColorSpaceName(imgDict);

        // Skip indexed/palette or exotic color spaces we cannot safely re-encode
        if (string.Equals(colorSpace, "/Indexed", StringComparison.Ordinal))
            return false;

        var smaskDict = ResolvePdfDictionary(imgDict.Elements["/SMask"]);
        byte[]? origSmaskRaw = null;
        int origSmaskCompressedLen = 0;
        bool canResizeSmask = false;

        if (smaskDict != null)
        {
            int mw = smaskDict.Elements.GetInteger("/Width");
            int mh = smaskDict.Elements.GetInteger("/Height");
            int mbpc = smaskDict.Elements.GetInteger("/BitsPerComponent");
            if (smaskDict.Stream?.Value != null && mw == width && mh == height && mbpc == 8)
            {
                origSmaskCompressedLen = smaskDict.Stream.Value.Length;
                var smaskParms = ResolvePdfDictionary(smaskDict.Elements["/DecodeParms"]);
                bool smaskHasPredictor = smaskParms != null && smaskParms.Elements.GetInteger("/Predictor") > 1;
                bool isExclusiveSmask = smaskRefCounts.TryGetValue(smaskDict, out int rc) && rc == 1;
                if (isExclusiveSmask && !smaskHasPredictor)
                {
                    try
                    {
                        byte[] rawAlpha = smaskDict.Stream.UnfilteredValue;
                        if (rawAlpha != null && rawAlpha.Length == width * height)
                        {
                            origSmaskRaw = rawAlpha;
                            canResizeSmask = true;
                        }
                    }
                    catch
                    {
                        canResizeSmask = false;
                    }
                }
            }
        }

        SKBitmap? decodedBmp = null;
        bool wasGrayscale = string.Equals(colorSpace, "/DeviceGray", StringComparison.Ordinal);

        try
        {
            if (string.Equals(filter, "/DCTDecode", StringComparison.Ordinal))
            {
                // Skip CMYK JPEGs to avoid Adobe inverted-CMYK color shifts
                if (string.Equals(colorSpace, "/DeviceCMYK", StringComparison.Ordinal))
                    return false;

                decodedBmp = SKBitmap.Decode(imgDict.Stream.Value);
            }
            else if (string.Equals(filter, "/FlateDecode", StringComparison.Ordinal) || string.IsNullOrEmpty(filter))
            {
                int bpc = imgDict.Elements.GetInteger("/BitsPerComponent");
                if (bpc != 8) return false;

                // Skip Flate streams with TIFF/PNG predictors so scanlines are never misaligned
                var decodeParms = ResolvePdfDictionary(imgDict.Elements["/DecodeParms"]);
                if (decodeParms != null && decodeParms.Elements.GetInteger("/Predictor") > 1)
                    return false;

                byte[] raw = imgDict.Stream.UnfilteredValue;
                if (raw == null || raw.Length == 0) return false;

                decodedBmp = DecodePdfRawPixelsToBitmap(raw, width, height, colorSpace);
            }
            else
            {
                return false;
            }

            if (decodedBmp == null || decodedBmp.Width <= 0 || decodedBmp.Height <= 0)
                return false;

            int targetW = width;
            int targetH = height;
            bool shouldResize = maxDim > 0 && (width > maxDim || height > maxDim) && (smaskDict == null || canResizeSmask);
            if (shouldResize)
            {
                double scale = Math.Min((double)maxDim / width, (double)maxDim / height);
                targetW = Math.Max(32, (int)Math.Round(width * scale));
                targetH = Math.Max(32, (int)Math.Round(height * scale));
            }

            bool outputGray = wasGrayscale || convertToGrayscale;
            byte[] newJpegBytes = EncodeBitmapForPdfJpeg(decodedBmp, targetW, targetH, jpegQuality, outputGray);
            if (newJpegBytes.Length == 0)
                return false;

            byte[]? newSmaskZlib = null;
            if (smaskDict != null && (targetW != width || targetH != height))
            {
                if (origSmaskRaw == null) return false;
                newSmaskZlib = ResizeAndCompressSMask(origSmaskRaw, width, height, targetW, targetH);
                if (newSmaskZlib == null) return false;
            }

            long origTotal = imgDict.Stream.Value.Length + (newSmaskZlib != null ? origSmaskCompressedLen : 0);
            long newTotal = newJpegBytes.Length + (newSmaskZlib?.Length ?? 0);

            // Strict per-image guard: only replace if meaningfully smaller (>= 5% reduction)
            // or if user explicitly requested grayscale conversion and size did not grow
            bool meetsThreshold = newTotal < (long)(origTotal * 0.95)
                || (convertToGrayscale && !wasGrayscale && newTotal <= origTotal);
            if (!meetsThreshold)
                return false;

            // Replace image XObject stream in-place
            imgDict.Elements["/Width"] = new PdfInteger(targetW);
            imgDict.Elements["/Height"] = new PdfInteger(targetH);
            imgDict.Elements["/BitsPerComponent"] = new PdfInteger(8);
            imgDict.Elements["/ColorSpace"] = new PdfName(outputGray ? "/DeviceGray" : "/DeviceRGB");
            imgDict.Elements["/Filter"] = new PdfName("/DCTDecode");
            imgDict.Elements.Remove("/DecodeParms");
            imgDict.Elements.Remove("/Decode");
            imgDict.Elements["/Length"] = new PdfInteger(newJpegBytes.Length);
            imgDict.Stream.Value = newJpegBytes;

            if (smaskDict?.Stream != null && newSmaskZlib != null)
            {
                smaskDict.Elements["/Width"] = new PdfInteger(targetW);
                smaskDict.Elements["/Height"] = new PdfInteger(targetH);
                smaskDict.Elements["/BitsPerComponent"] = new PdfInteger(8);
                smaskDict.Elements["/ColorSpace"] = new PdfName("/DeviceGray");
                smaskDict.Elements["/Filter"] = new PdfName("/FlateDecode");
                smaskDict.Elements.Remove("/DecodeParms");
                smaskDict.Elements["/Length"] = new PdfInteger(newSmaskZlib.Length);
                smaskDict.Stream.Value = newSmaskZlib;
            }

            return true;
        }
        finally
        {
            decodedBmp?.Dispose();
        }
    }

    private static byte[] EncodeBitmapForPdfJpeg(SKBitmap src, int targetW, int targetH, int quality, bool grayscale)
    {
        var colorType = grayscale ? SKColorType.Gray8 : SKColorType.Rgba8888;
        var info = new SKImageInfo(targetW, targetH, colorType, SKAlphaType.Opaque);
        using var surface = SKSurface.Create(info);
        if (surface == null) return Array.Empty<byte>();

        surface.Canvas.Clear(SKColors.White);
        using var srcImg = SKImage.FromBitmap(src);
        var sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);

        using var paint = new SKPaint { IsAntialias = true };
        if (grayscale)
        {
            paint.ColorFilter = SKColorFilter.CreateColorMatrix(new float[]
            {
                0.2126f, 0.7152f, 0.0722f, 0f, 0f,
                0.2126f, 0.7152f, 0.0722f, 0f, 0f,
                0.2126f, 0.7152f, 0.0722f, 0f, 0f,
                0f,      0f,      0f,      1f, 0f
            });
        }

        surface.Canvas.DrawImage(srcImg, new SKRect(0, 0, targetW, targetH), sampling, paint);

        using var snap = surface.Snapshot();
        using var encoded = snap.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(quality, 35, 95));
        return encoded?.ToArray() ?? Array.Empty<byte>();
    }

    private static byte[]? ResizeAndCompressSMask(byte[] origAlpha, int origW, int origH, int targetW, int targetH)
    {
        using var srcBmp = new SKBitmap(new SKImageInfo(origW, origH, SKColorType.Gray8, SKAlphaType.Opaque));
        Marshal.Copy(origAlpha, 0, srcBmp.GetPixels(), origW * origH);

        using var surface = SKSurface.Create(new SKImageInfo(targetW, targetH, SKColorType.Gray8, SKAlphaType.Opaque));
        if (surface == null) return null;

        using var srcImg = SKImage.FromBitmap(srcBmp);
        surface.Canvas.DrawImage(srcImg, new SKRect(0, 0, targetW, targetH), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

        using var dstBmp = new SKBitmap(new SKImageInfo(targetW, targetH, SKColorType.Gray8, SKAlphaType.Opaque));
        if (!surface.ReadPixels(dstBmp.Info, dstBmp.GetPixels(), dstBmp.RowBytes, 0, 0))
            return null;

        int dstLen = targetW * targetH;
        var rawDst = new byte[dstLen];
        if (dstBmp.RowBytes == targetW)
        {
            Marshal.Copy(dstBmp.GetPixels(), rawDst, 0, dstLen);
        }
        else
        {
            IntPtr basePtr = dstBmp.GetPixels();
            for (int y = 0; y < targetH; y++)
            {
                Marshal.Copy(IntPtr.Add(basePtr, y * dstBmp.RowBytes), rawDst, y * targetW, targetW);
            }
        }

        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(rawDst, 0, rawDst.Length);
        }
        return ms.ToArray();
    }

    private static SKBitmap? DecodePdfRawPixelsToBitmap(byte[] raw, int width, int height, string colorSpace)
    {
        int pixelCount = width * height;
        var pixels = new int[pixelCount];

        if (string.Equals(colorSpace, "/DeviceRGB", StringComparison.Ordinal))
        {
            if (raw.Length < pixelCount * 3) return null;
            for (int i = 0, p = 0; p < pixelCount; i += 3, p++)
            {
                pixels[p] = (255 << 24) | (raw[i + 2] << 16) | (raw[i + 1] << 8) | raw[i];
            }
        }
        else if (string.Equals(colorSpace, "/DeviceGray", StringComparison.Ordinal))
        {
            if (raw.Length < pixelCount) return null;
            for (int p = 0; p < pixelCount; p++)
            {
                byte v = raw[p];
                pixels[p] = (255 << 24) | (v << 16) | (v << 8) | v;
            }
        }
        else if (string.Equals(colorSpace, "/DeviceCMYK", StringComparison.Ordinal))
        {
            if (raw.Length < pixelCount * 4) return null;
            for (int i = 0, p = 0; p < pixelCount; i += 4, p++)
            {
                float c = raw[i] / 255f;
                float m = raw[i + 1] / 255f;
                float y = raw[i + 2] / 255f;
                float k = raw[i + 3] / 255f;
                byte r = (byte)Math.Clamp((int)Math.Round(255f * (1f - c) * (1f - k)), 0, 255);
                byte g = (byte)Math.Clamp((int)Math.Round(255f * (1f - m) * (1f - k)), 0, 255);
                byte b = (byte)Math.Clamp((int)Math.Round(255f * (1f - y) * (1f - k)), 0, 255);
                pixels[p] = (255 << 24) | (b << 16) | (g << 8) | r;
            }
        }
        else
        {
            return null;
        }

        var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        Marshal.Copy(pixels, 0, bmp.GetPixels(), pixelCount);
        return bmp;
    }

    private static PdfDictionary? ResolvePdfDictionary(PdfItem? item)
    {
        if (item is PdfReference pdfRef)
            return pdfRef.Value as PdfDictionary;
        return item as PdfDictionary;
    }

    private static string GetPdfPrimaryFilterName(PdfDictionary dict)
    {
        var filterItem = dict.Elements["/Filter"];
        if (filterItem is PdfName name) return name.Value;
        if (filterItem is PdfArray arr && arr.Elements.Count == 1 && arr.Elements[0] is PdfName first)
            return first.Value;
        if (filterItem is PdfArray)
            return "/MultiFilter";
        return string.Empty;
    }

    private static string GetPdfColorSpaceName(PdfDictionary dict)
    {
        var csItem = dict.Elements["/ColorSpace"];
        if (csItem is PdfReference r) csItem = r.Value;
        if (csItem is PdfName name) return name.Value;
        if (csItem is PdfArray arr && arr.Elements.Count > 0)
        {
            var head = arr.Elements[0];
            if (head is PdfName headName)
            {
                if (string.Equals(headName.Value, "/ICCBased", StringComparison.Ordinal) && arr.Elements.Count > 1)
                {
                    var iccDict = ResolvePdfDictionary(arr.Elements[1]);
                    int n = iccDict?.Elements.GetInteger("/N") ?? 0;
                    return n switch
                    {
                        1 => "/DeviceGray",
                        3 => "/DeviceRGB",
                        4 => "/DeviceCMYK",
                        _ => headName.Value
                    };
                }
                return headName.Value;
            }
        }
        return "/DeviceRGB";
    }

    private static string FormatBytesShort(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    // =========================================================================
    // Protect & Unlock PDF (AES-256 / AES-128 Encryption & Clean Decryption)
    // =========================================================================

    public PdfSecurityInspection InspectPdfSecurity(byte[] pdfData)
    {
        if (pdfData == null || pdfData.Length == 0)
        {
            return new PdfSecurityInspection { IsValidPdf = false, ErrorMessage = "Empty PDF data." };
        }

        try
        {
            using var ms = new MemoryStream(pdfData, writable: false);
            using var doc = PdfReader.Open(ms, PdfDocumentOpenMode.Import);
            bool isEnc = doc.SecuritySettings.IsEncrypted;
            return new PdfSecurityInspection
            {
                IsValidPdf = true,
                IsEncrypted = isEnc,
                RequiresUserPassword = false,
                HasOwnerRestrictionsOnly = isEnc,
                PageCount = doc.PageCount
            };
        }
        catch (PdfReaderException ex)
        {
            string msg = ex.Message ?? string.Empty;
            if (msg.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("encrypt", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("protected", StringComparison.OrdinalIgnoreCase))
            {
                return new PdfSecurityInspection
                {
                    IsValidPdf = true,
                    IsEncrypted = true,
                    RequiresUserPassword = true,
                    HasOwnerRestrictionsOnly = false
                };
            }

            return new PdfSecurityInspection
            {
                IsValidPdf = false,
                ErrorMessage = msg
            };
        }
        catch (Exception ex)
        {
            return new PdfSecurityInspection
            {
                IsValidPdf = false,
                ErrorMessage = ex.Message
            };
        }
    }

    public async Task<ExecutionResult> ProtectPdfAsync(DocumentItem document, PdfProtectOptions options)
    {
        if (document == null || document.Data == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty PDF document.");
        }

        options ??= new PdfProtectOptions();
        if (string.IsNullOrEmpty(options.UserPassword) && string.IsNullOrEmpty(options.OwnerPassword))
        {
            return ExecutionResult.Fail("Please enter a password to protect this PDF.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                using var inputMs = new MemoryStream(document.Data, writable: false);
                using var doc = PdfReader.Open(inputMs, PdfDocumentOpenMode.Modify);

                if (doc.SecuritySettings.IsEncrypted)
                {
                    return ExecutionResult.Fail("This PDF is already encrypted. Unlock it first before applying new protection.");
                }

                doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

                var sec = doc.SecuritySettings;
                string userPwd = options.UserPassword ?? string.Empty;
                string ownerPwd = string.IsNullOrEmpty(options.OwnerPassword) ? userPwd : options.OwnerPassword;

                sec.UserPassword = userPwd;
                sec.OwnerPassword = ownerPwd;

                sec.PermitPrint = options.PermitPrint;
                sec.PermitFullQualityPrint = options.PermitPrint && options.PermitFullQualityPrint;
                sec.PermitExtractContent = options.PermitExtractContent;
                sec.PermitModifyDocument = options.PermitModifyDocument;
                sec.PermitAnnotations = options.PermitAnnotations;
                sec.PermitFormsFill = options.PermitFormsFill;
                sec.PermitAssembleDocument = options.PermitAssembleDocument;

                if (options.Algorithm == PdfEncryptionAlgorithm.Aes128)
                {
                    doc.SecurityHandler.SetEncryptionToV4UsingAES(encryptMetadata: true);
                }
                else
                {
                    doc.SecurityHandler.SetEncryptionToV5(encryptMetadata: true);
                }

                int pageCount = doc.PageCount;
                using var outMs = new MemoryStream();
                doc.Save(outMs, false);
                sw.Stop();

                string baseName = Path.GetFileNameWithoutExtension(
                    string.IsNullOrWhiteSpace(document.FileName) ? "Document.pdf" : document.FileName);
                string fileName = $"{baseName}_protected_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string algoLabel = options.Algorithm == PdfEncryptionAlgorithm.Aes128 ? "AES-128" : "AES-256";
                string summary = $"Protected {pageCount} page(s) with {algoLabel} encryption in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(outMs.ToArray(), fileName, summary, sw.ElapsedMilliseconds, "application/pdf");
            }
            catch (PdfReaderException ex)
            {
                sw.Stop();
                if ((ex.Message ?? string.Empty).Contains("password", StringComparison.OrdinalIgnoreCase))
                {
                    return ExecutionResult.Fail("This PDF is already password-protected. Unlock it first in the Unlock PDF tab.", sw.ElapsedMilliseconds);
                }
                return ExecutionResult.Fail($"Protect PDF error: {ex.Message}", sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Protect PDF error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public async Task<ExecutionResult> UnlockPdfAsync(DocumentItem document, string? password)
    {
        if (document == null || document.Data == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty PDF document.");
        }

        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                string pwd = password ?? string.Empty;
                byte[] unlockedBytes;
                int pageCount;

                // Import mode accepts BOTH User and Owner passwords and cleanly decrypts all streams/objects
                using (var importMs = new MemoryStream(document.Data, writable: false))
                using (var inDoc = PdfReader.Open(importMs, pwd, PdfDocumentOpenMode.Import))
                {
                    pageCount = inDoc.PageCount;

                    if (string.IsNullOrEmpty(pwd) && !inDoc.SecuritySettings.IsEncrypted)
                    {
                        sw.Stop();
                        string unBase = Path.GetFileNameWithoutExtension(
                            string.IsNullOrWhiteSpace(document.FileName) ? "Document.pdf" : document.FileName);
                        return ExecutionResult.Ok(
                            document.Data,
                            $"{unBase}_unlocked.pdf",
                            $"PDF is already unlocked ({pageCount} page(s)) — no encryption found.",
                            sw.ElapsedMilliseconds,
                            "application/pdf");
                    }

                    using var outDoc = new PdfDocument();
                    outDoc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

                    outDoc.Info.Title = inDoc.Info.Title;
                    outDoc.Info.Author = inDoc.Info.Author;
                    outDoc.Info.Subject = inDoc.Info.Subject;
                    outDoc.Info.Keywords = inDoc.Info.Keywords;
                    outDoc.Info.Creator = inDoc.Info.Creator;

                    for (int i = 0; i < pageCount; i++)
                    {
                        outDoc.AddPage(inDoc.Pages[i]);
                    }

                    using var outMs = new MemoryStream();
                    outDoc.Save(outMs, false);
                    unlockedBytes = outMs.ToArray();
                }

                sw.Stop();
                string baseName = Path.GetFileNameWithoutExtension(
                    string.IsNullOrWhiteSpace(document.FileName) ? "Document.pdf" : document.FileName);
                string fileName = $"{baseName}_unlocked_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Unlocked {pageCount} page(s) and removed password & restrictions in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(unlockedBytes, fileName, summary, sw.ElapsedMilliseconds, "application/pdf");
            }
            catch (PdfReaderException ex)
            {
                sw.Stop();
                string msg = ex.Message ?? string.Empty;
                if (msg.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("invalid", StringComparison.OrdinalIgnoreCase))
                {
                    return ExecutionResult.Fail("Incorrect password. Please check the password and try again.", sw.ElapsedMilliseconds);
                }
                return ExecutionResult.Fail($"Unlock PDF error: {msg}", sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Unlock PDF error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public Task<ExecutionResult> BlurPdfAsync(DocumentItem document, PdfBlurOptions options)
    {
        return Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (document?.Data == null || document.Data.Length == 0)
                {
                    sw.Stop();
                    return ExecutionResult.Fail("Source PDF is empty.", sw.ElapsedMilliseconds);
                }

                if (options == null || options.FlattenedPages == null || options.FlattenedPages.Count == 0)
                {
                    sw.Stop();
                    return ExecutionResult.Fail("No blurred pages provided.", sw.ElapsedMilliseconds);
                }

                using var inMs = new MemoryStream(document.Data, writable: false);
                using var inDoc = PdfReader.Open(inMs, PdfDocumentOpenMode.Import);
                using var outDoc = new PdfDocument();
                outDoc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

                outDoc.Info.Title = inDoc.Info.Title;
                outDoc.Info.Author = inDoc.Info.Author;
                outDoc.Info.Subject = inDoc.Info.Subject;
                outDoc.Info.Keywords = inDoc.Info.Keywords;
                outDoc.Info.Creator = "Mnshor";

                int pageCount = inDoc.PageCount;
                int modifiedPages = 0;

                for (int i = 0; i < pageCount; i++)
                {
                    int pageNum = i + 1;
                    var srcPage = inDoc.Pages[i];

                    if (options.FlattenedPages.TryGetValue(pageNum, out var imgBytes) &&
                        imgBytes != null && imgBytes.Length > 0)
                    {
                        var newPage = outDoc.AddPage();
                        bool isRotated90 = (srcPage.Rotate % 180) != 0;
                        newPage.Width = isRotated90 ? srcPage.Height : srcPage.Width;
                        newPage.Height = isRotated90 ? srcPage.Width : srcPage.Height;
                        newPage.Rotate = 0;

                        using var imgMs = new MemoryStream(imgBytes, writable: false);
                        using var xImg = XImage.FromStream(imgMs);
                        using var gfx = XGraphics.FromPdfPage(newPage);
                        gfx.DrawImage(xImg, 0, 0, newPage.Width.Point, newPage.Height.Point);
                        modifiedPages++;
                    }
                    else
                    {
                        outDoc.AddPage(srcPage);
                    }
                }

                using var outMs = new MemoryStream();
                outDoc.Save(outMs, false);
                var resultBytes = outMs.ToArray();

                sw.Stop();
                string baseName = Path.GetFileNameWithoutExtension(
                    string.IsNullOrWhiteSpace(document.FileName) ? "Document.pdf" : document.FileName);
                string fileName = $"{baseName}_blurred_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Blurred {modifiedPages} of {pageCount} page(s) in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(resultBytes, fileName, summary, sw.ElapsedMilliseconds, "application/pdf");
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Blur PDF error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public Task<ExecutionResult> RedactPdfAsync(DocumentItem document, PdfRedactOptions options)
    {
        return Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (document?.Data == null || document.Data.Length == 0)
                {
                    sw.Stop();
                    return ExecutionResult.Fail("Source PDF is empty.", sw.ElapsedMilliseconds);
                }

                if (options == null || options.FlattenedPages == null || options.FlattenedPages.Count == 0)
                {
                    sw.Stop();
                    return ExecutionResult.Fail("No redacted pages provided.", sw.ElapsedMilliseconds);
                }

                using var inMs = new MemoryStream(document.Data, writable: false);
                using var inDoc = PdfReader.Open(inMs, PdfDocumentOpenMode.Import);
                using var outDoc = new PdfDocument();
                outDoc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

                if (options.ScrubMetadata)
                {
                    outDoc.Info.Elements.Clear();
                    if (outDoc.Internals.Catalog.Elements.ContainsKey("/Metadata"))
                        outDoc.Internals.Catalog.Elements.Remove("/Metadata");
                    if (outDoc.Internals.Catalog.Elements.ContainsKey("/PieceInfo"))
                        outDoc.Internals.Catalog.Elements.Remove("/PieceInfo");
                    if (outDoc.Internals.Catalog.Elements.ContainsKey("/StructTreeRoot"))
                        outDoc.Internals.Catalog.Elements.Remove("/StructTreeRoot");
                    if (outDoc.Internals.Catalog.Elements.ContainsKey("/Outlines"))
                        outDoc.Internals.Catalog.Elements.Remove("/Outlines");
                    if (outDoc.Internals.Catalog.Elements.ContainsKey("/Names"))
                        outDoc.Internals.Catalog.Elements.Remove("/Names");
                }
                else
                {
                    outDoc.Info.Title = inDoc.Info.Title;
                    outDoc.Info.Author = inDoc.Info.Author;
                    outDoc.Info.Subject = inDoc.Info.Subject;
                    outDoc.Info.Keywords = inDoc.Info.Keywords;
                    outDoc.Info.Creator = "Mnshor";
                }

                int pageCount = inDoc.PageCount;
                int modifiedPages = 0;

                for (int i = 0; i < pageCount; i++)
                {
                    int pageNum = i + 1;
                    var srcPage = inDoc.Pages[i];

                    if (options.FlattenedPages.TryGetValue(pageNum, out var imgBytes) &&
                        imgBytes != null && imgBytes.Length > 0)
                    {
                        var newPage = outDoc.AddPage();
                        bool isRotated90 = (srcPage.Rotate % 180) != 0;
                        newPage.Width = isRotated90 ? srcPage.Height : srcPage.Width;
                        newPage.Height = isRotated90 ? srcPage.Width : srcPage.Height;
                        newPage.Rotate = 0;

                        using var imgMs = new MemoryStream(imgBytes, writable: false);
                        using var xImg = XImage.FromStream(imgMs);
                        using var gfx = XGraphics.FromPdfPage(newPage);
                        gfx.DrawImage(xImg, 0, 0, newPage.Width.Point, newPage.Height.Point);
                        modifiedPages++;
                    }
                    else
                    {
                        var copiedPage = outDoc.AddPage(srcPage);
                        if (options.RemoveAnnotations && copiedPage.Elements.ContainsKey("/Annots"))
                        {
                            copiedPage.Elements.Remove("/Annots");
                        }
                        if (options.ScrubMetadata)
                        {
                            copiedPage.Elements.Remove("/Metadata");
                            copiedPage.Elements.Remove("/PieceInfo");
                            copiedPage.Elements.Remove("/Thumb");
                        }
                    }
                }

                if (modifiedPages == 0)
                {
                    sw.Stop();
                    return ExecutionResult.Fail("No valid redacted pages matched the document.", sw.ElapsedMilliseconds);
                }

                if (options.RemoveAnnotations && outDoc.Internals.Catalog.Elements.ContainsKey("/AcroForm"))
                {
                    outDoc.Internals.Catalog.Elements.Remove("/AcroForm");
                }

                using var outMs = new MemoryStream();
                outDoc.Save(outMs, false);
                var resultBytes = outMs.ToArray();

                sw.Stop();
                string baseName = Path.GetFileNameWithoutExtension(
                    string.IsNullOrWhiteSpace(document.FileName) ? "Document.pdf" : document.FileName);
                string fileName = $"{baseName}_redacted_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Redacted {modifiedPages} of {pageCount} page(s) in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(resultBytes, fileName, summary, sw.ElapsedMilliseconds, "application/pdf");
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Redact PDF error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    public Task<ExecutionResult> CropPdfAsync(DocumentItem document, PdfCropOptions options)
    {
        return Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (document?.Data == null || document.Data.Length == 0)
                {
                    sw.Stop();
                    return ExecutionResult.Fail("Source PDF is empty.", sw.ElapsedMilliseconds);
                }

                if (options == null)
                {
                    sw.Stop();
                    return ExecutionResult.Fail("Crop options are required.", sw.ElapsedMilliseconds);
                }

                using var inMs = new MemoryStream(document.Data, writable: false);
                using var doc = PdfReader.Open(inMs, PdfDocumentOpenMode.Modify);
                doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

                int pageCount = doc.PageCount;
                if (pageCount == 0)
                {
                    sw.Stop();
                    return ExecutionResult.Fail("Document contains no pages.", sw.ElapsedMilliseconds);
                }

                var pageTargets = new Dictionary<int, PdfCropRegion>();

                if (options.Scope == CropPageScope.CurrentPage &&
                    options.PageRegions != null &&
                    options.PageRegions.Count > 0)
                {
                    foreach (var kvp in options.PageRegions)
                    {
                        if (kvp.Key >= 1 && kvp.Key <= pageCount && kvp.Value != null)
                        {
                            pageTargets[kvp.Key] = kvp.Value;
                        }
                    }
                }
                else
                {
                    var targetIndices = ResolveCropTargetPages(options, pageCount);
                    foreach (int p in targetIndices)
                    {
                        pageTargets[p] = options.Region ?? new PdfCropRegion();
                    }
                }

                if (pageTargets.Count == 0)
                {
                    sw.Stop();
                    return ExecutionResult.Fail("No valid pages matched the selected crop scope.", sw.ElapsedMilliseconds);
                }

                int modifiedPages = 0;
                foreach (var (pageNum, region) in pageTargets)
                {
                    var page = doc.Pages[pageNum - 1];
                    var media = page.MediaBox;

                    if (options.ResetToMediaBox)
                    {
                        page.CropBox = media;
                        modifiedPages++;
                        continue;
                    }

                    var cropRect = ComputeCroppedRectangle(page, region);
                    if (cropRect.Width < 5.0 || cropRect.Height < 5.0)
                    {
                        sw.Stop();
                        return ExecutionResult.Fail($"Crop region on page {pageNum} is too small.", sw.ElapsedMilliseconds);
                    }

                    page.CropBox = cropRect;
                    if (options.UpdateMediaBox)
                    {
                        page.MediaBox = cropRect;
                    }

                    modifiedPages++;
                }

                using var outMs = new MemoryStream();
                doc.Save(outMs, false);
                var resultBytes = outMs.ToArray();

                sw.Stop();
                string baseName = Path.GetFileNameWithoutExtension(
                    string.IsNullOrWhiteSpace(document.FileName) ? "Document.pdf" : document.FileName);
                string fileName = $"{baseName}_cropped_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
                string summary = $"Cropped {modifiedPages} of {pageCount} page(s) in {sw.ElapsedMilliseconds} ms";

                return ExecutionResult.Ok(resultBytes, fileName, summary, sw.ElapsedMilliseconds, "application/pdf");
            }
            catch (Exception ex)
            {
                sw.Stop();
                return ExecutionResult.Fail($"Crop PDF error: {ex.Message}", sw.ElapsedMilliseconds);
            }
        });
    }

    private static List<int> ResolveCropTargetPages(PdfCropOptions options, int totalPages)
    {
        switch (options.Scope)
        {
            case CropPageScope.AllPages:
                return Enumerable.Range(1, totalPages).ToList();

            case CropPageScope.CurrentPage:
                if (options.CurrentPageNumber >= 1 && options.CurrentPageNumber <= totalPages)
                    return [options.CurrentPageNumber];
                return [];

            case CropPageScope.OddPages:
                return Enumerable.Range(1, totalPages).Where(p => (p % 2) == 1).ToList();

            case CropPageScope.EvenPages:
                return Enumerable.Range(1, totalPages).Where(p => (p % 2) == 0).ToList();

            case CropPageScope.CustomRange:
                return ParsePageRange(options.CustomRange ?? string.Empty, totalPages);

            default:
                return [];
        }
    }

    private static PdfRectangle ComputeCroppedRectangle(PdfPage page, PdfCropRegion region)
    {
        var media = page.MediaBox;
        var currentCrop = page.CropBox;

        // Effective visible box before this crop (PDF.js renders CropBox if present, else MediaBox)
        double vx1 = media.X1;
        double vy1 = media.Y1;
        double vx2 = media.X2;
        double vy2 = media.Y2;

        if (!currentCrop.IsZero && currentCrop.Width > 5.0 && currentCrop.Height > 5.0)
        {
            double cx1 = Math.Clamp(currentCrop.X1, media.X1, media.X2);
            double cy1 = Math.Clamp(currentCrop.Y1, media.Y1, media.Y2);
            double cx2 = Math.Clamp(currentCrop.X2, media.X1, media.X2);
            double cy2 = Math.Clamp(currentCrop.Y2, media.Y1, media.Y2);
            if (cx2 - cx1 > 5.0 && cy2 - cy1 > 5.0)
            {
                vx1 = cx1;
                vy1 = cy1;
                vx2 = cx2;
                vy2 = cy2;
            }
        }

        double vw = vx2 - vx1;
        double vh = vy2 - vy1;

        double xPct = Math.Clamp(region.XPercent, 0.0, 0.99);
        double yPct = Math.Clamp(region.YPercent, 0.0, 0.99);
        double wPct = Math.Clamp(region.WidthPercent, 0.01, 1.0 - xPct);
        double hPct = Math.Clamp(region.HeightPercent, 0.01, 1.0 - yPct);

        int rotate = ((page.Rotate % 360) + 360) % 360;
        double llx, lly, urx, ury;

        switch (rotate)
        {
            case 90:
                lly = vy1 + xPct * vh;
                ury = vy1 + (xPct + wPct) * vh;
                llx = vx1 + yPct * vw;
                urx = vx1 + (yPct + hPct) * vw;
                break;

            case 180:
                urx = vx2 - xPct * vw;
                llx = vx2 - (xPct + wPct) * vw;
                lly = vy1 + yPct * vh;
                ury = vy1 + (yPct + hPct) * vh;
                break;

            case 270:
                ury = vy2 - xPct * vh;
                lly = vy2 - (xPct + wPct) * vh;
                urx = vx2 - yPct * vw;
                llx = vx2 - (yPct + hPct) * vw;
                break;

            default: // 0
                llx = vx1 + xPct * vw;
                urx = vx1 + (xPct + wPct) * vw;
                ury = vy2 - yPct * vh;
                lly = vy2 - (yPct + hPct) * vh;
                break;
        }

        llx = Math.Clamp(llx, media.X1, media.X2);
        urx = Math.Clamp(urx, media.X1, media.X2);
        lly = Math.Clamp(lly, media.Y1, media.Y2);
        ury = Math.Clamp(ury, media.Y1, media.Y2);

        return new PdfRectangle(
            new XPoint(Math.Min(llx, urx), Math.Min(lly, ury)),
            new XPoint(Math.Max(llx, urx), Math.Max(lly, ury)));
    }
}
