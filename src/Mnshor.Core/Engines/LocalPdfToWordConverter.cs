using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Mnshor.Models;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Graphics.Colors;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace Mnshor.Engines;

/// <summary>
/// 100% local, pure-.NET PDF-to-Word (.docx) reconstruction engine.
/// Supports:
/// - Flowing editable mode (headings, merged paragraphs, 2-column reading order, repeating headers/footers,
///   real OpenXML tables with RTL & shading, clickable hyperlinks, section divider borders, inline images)
/// - Exact layout frame mode (positioned OpenXML frames preserving exact X/Y coordinates)
/// - Full Arabic (RTL) visual-to-logical BiDi reconstruction & Presentation Forms normalization
/// - Spatial OCR ingestion (Tesseract LSTM TSV word boxes -> full Word layout & tables)
/// - Automatic scanned/image-only & garbled-CMap font page detection
/// </summary>
public sealed class LocalPdfToWordConverter : IPdfToWordConverter
{
    private const double TwipsPerPoint = 20.0;
    private const long EmusPerPoint = 12700L;
    private const string DocxContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string HtmlContentType = "text/html; charset=utf-8";
    private const string TxtContentType = "text/plain; charset=utf-8";

    private static readonly Regex BulletListRegex = new(
        @"^(\u2022|\u25CF|\u25AA|\u25E6|\u2043|\u2219|[\-\*]|(?:\d+|[\u0660-\u0669]+)[\.\)\-]|[A-Za-z\u0621-\u064A][\.\)\-])\s+",
        RegexOptions.Compiled);

    private static readonly Regex StandalonePageNumRegex = new(
        @"^(?:[\-\u2013\u2014]?\s*(?:\d+|[\u0660-\u0669]+)\s*[\-\u2013\u2014]?|(?:page|صفحة|ص)\s*(?:\d+|[\u0660-\u0669]+)(?:\s*(?:of|/|من)\s*(?:\d+|[\u0660-\u0669]+))?)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ExplicitUrlRegex = new(
        @"^(https?://[^\s]+|mailto:[^\s]+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DigitsRegex = new(
        @"[\d\u0660-\u0669\u06F0-\u06F9]+",
        RegexOptions.Compiled);

    private static readonly Regex TocLeaderRunRegex = new(
        @"([_\.\u2026]{6,})",
        RegexOptions.Compiled);

    public PdfToWordInspectionInfo InspectPdf(
        byte[] pdfData,
        IProgress<(int Current, int Total)>? progress = null)
    {
        if (pdfData == null || pdfData.Length == 0)
        {
            return new PdfToWordInspectionInfo
            {
                IsValid = false,
                ErrorMessage = "Invalid or empty PDF file."
            };
        }

        try
        {
            using var pdf = PdfDocument.Open(pdfData, new ParsingOptions { ClipPaths = false });
            int pageCount = pdf.NumberOfPages;
            int textPages = 0;
            int scannedPages = 0;
            int garbledPages = 0;
            int totalWords = 0;
            int totalTables = 0;
            bool hasArabic = false;
            var scannedList = new List<int>();
            var garbledList = new List<int>();

            for (int p = 1; p <= pageCount; p++)
            {
                var page = pdf.GetPage(p);
                bool isGarbled = IsPageGarbledFont(page);
                var extracted = ExtractPagePrimitives(page, includeImages: false, inspectOnly: true);

                int meaningfulGlyphs = 0;
                foreach (var g in extracted.Glyphs)
                {
                    if (!string.IsNullOrWhiteSpace(g.Text))
                    {
                        meaningfulGlyphs++;
                        if (!hasArabic && ArabicPdfTextNormalizer.ContainsArabic(g.Text))
                        {
                            hasArabic = true;
                        }
                    }
                }

                if (isGarbled)
                {
                    garbledPages++;
                    garbledList.Add(p);
                }
                else if (meaningfulGlyphs >= 3)
                {
                    textPages++;
                    var lines = ClusterGlyphsIntoLines(extracted.Glyphs, PdfToWordDirectionMode.Auto);
                    foreach (var line in lines)
                    {
                        if (!string.IsNullOrWhiteSpace(line.PlainText))
                        {
                            totalWords += CountWords(line.PlainText);
                        }
                    }

                    var tables = DetectTablesOnPage(extracted, lines, PdfToWordDirectionMode.Auto);
                    totalTables += tables.Count;
                }
                else if (page.NumberOfImages > 0)
                {
                    scannedPages++;
                    scannedList.Add(p);
                }

                progress?.Report((p, pageCount));
            }

            return new PdfToWordInspectionInfo
            {
                IsValid = true,
                PageCount = pageCount,
                TextPageCount = textPages,
                ScannedPageCount = scannedPages,
                GarbledPageCount = garbledPages,
                TotalExtractedWords = totalWords,
                DetectedTableCount = totalTables,
                HasArabicContent = hasArabic,
                ScannedPageNumbers = scannedList,
                GarbledPageNumbers = garbledList
            };
        }
        catch (Exception ex)
        {
            return new PdfToWordInspectionInfo
            {
                IsValid = false,
                ErrorMessage = $"Unable to read PDF file: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Detects PDFs whose embedded fonts lack valid ToUnicode CMaps (producing U+FFFD replacement chars
    /// or Private Use Area U+E000..U+F8FF mojibake), so Auto OCR can cleanly recover the real visual text.
    /// </summary>
    private static bool IsPageGarbledFont(Page page)
    {
        int puaOrReplacementChars = 0;
        int controlChars = 0;
        int validReadableChars = 0;

        foreach (var letter in page.Letters)
        {
            if (string.IsNullOrEmpty(letter.Value))
                continue;

            foreach (char ch in letter.Value)
            {
                if (char.IsWhiteSpace(ch))
                    continue;

                if (ch == '\uFFFD' || (ch >= '\uE000' && ch <= '\uF8FF'))
                {
                    puaOrReplacementChars++;
                }
                else if (ch < 0x20 && ch != '\0' && ch != '\t' && ch != '\n' && ch != '\r')
                {
                    controlChars++;
                }
                else if (char.IsLetterOrDigit(ch))
                {
                    validReadableChars++;
                }
            }
        }

        // Even 3+ PUA / U+FFFD characters (e.g., Arabic fonts mapping only ف/ق to PUA) prove a broken ToUnicode CMap
        if (puaOrReplacementChars >= 3)
            return true;

        int totalGarbled = puaOrReplacementChars + controlChars;
        return totalGarbled >= 4 && totalGarbled >= validReadableChars * 0.45;
    }

    public async Task<ExecutionResult> ConvertPdfToDocxAsync(
        DocumentItem document,
        PdfToWordOptions? options = null,
        IReadOnlyList<PdfRenderedFallbackPage>? scannedFallbacks = null,
        IProgress<(int Current, int Total, string Stage)>? progress = null,
        IReadOnlyList<PdfOcrPageResult>? ocrPageResults = null,
        IReadOnlyList<AiStructuredPage>? aiStructuredPages = null)
    {
        if (document == null || document.Data == null || document.Data.Length == 0)
        {
            return ExecutionResult.Fail("Invalid or empty PDF document.");
        }

        options ??= new PdfToWordOptions();
        var sw = Stopwatch.StartNew();

        return await Task.Run(() =>
        {
            try
            {
                var fallbackMap = new Dictionary<int, PdfRenderedFallbackPage>();
                if (scannedFallbacks != null)
                {
                    foreach (var fb in scannedFallbacks)
                    {
                        if (fb.ImageBytes is { Length: > 0 })
                        {
                            fallbackMap[fb.PageNumber] = fb;
                        }
                    }
                }

                var ocrMap = new Dictionary<int, PdfOcrPageResult>();
                if (ocrPageResults != null)
                {
                    foreach (var ocr in ocrPageResults)
                    {
                        if (ocr != null && ocr.Lines is { Count: > 0 })
                        {
                            ocrMap[ocr.PageNumber] = ocr;
                        }
                    }
                }

                var aiMap = new Dictionary<int, AiStructuredPage>();
                if (aiStructuredPages != null)
                {
                    foreach (var ap in aiStructuredPages)
                    {
                        if (ap != null && ap.Elements is { Count: > 0 })
                        {
                            aiMap[ap.PageNumber] = ap;
                        }
                    }
                }

                using var pdf = PdfDocument.Open(document.Data, new ParsingOptions { ClipPaths = false });
                int totalPdfPages = pdf.NumberOfPages;
                if (totalPdfPages == 0)
                {
                    return ExecutionResult.Fail("The PDF document contains no pages.");
                }

                var targetPages = ResolveTargetPages(options, totalPdfPages);
                if (targetPages.Count == 0)
                {
                    return ExecutionResult.Fail("No valid pages selected for conversion.");
                }

                // Pre-extract pages so we can detect repeating Headers & Footers across multi-page documents
                var preparedPages = new List<PreparedPageData>(targetPages.Count);
                bool docHasArabic = false;

                for (int idx = 0; idx < targetPages.Count; idx++)
                {
                    int pageNum = targetPages[idx];
                    var page = pdf.GetPage(pageNum);
                    double pageW = page.Width > 36 ? page.Width : 595.28;
                    double pageH = page.Height > 36 ? page.Height : 841.89;

                    AiStructuredPage? aiData = null;
                    bool hasAi = aiMap.TryGetValue(pageNum, out aiData) && aiData != null && aiData.Elements.Count > 0;
                    PdfOcrPageResult? ocrData = null;
                    bool hasOcr = !hasAi && ocrMap.TryGetValue(pageNum, out ocrData) && ocrData != null && ocrData.Lines.Count > 0;
                    var primitives = hasAi
                        ? new PagePrimitives { PageWidth = pageW, PageHeight = pageH }
                        : ExtractPagePrimitives(page, options.IncludeImages, inspectOnly: false);

                    List<ArabicPdfTextNormalizer.ReconstructedLine> lines;
                    bool isScannedImageFallback = false;

                    if (hasAi && aiData != null)
                    {
                        if (aiData.PageWidthPt > 36 && aiData.PageHeightPt > 36)
                        {
                            pageW = aiData.PageWidthPt;
                            pageH = aiData.PageHeightPt;
                        }
                        if (string.Equals(aiData.Direction, "rtl", StringComparison.OrdinalIgnoreCase))
                        {
                            docHasArabic = true;
                        }
                        lines = new List<ArabicPdfTextNormalizer.ReconstructedLine>();
                    }
                    else if (hasOcr && ocrData != null)
                    {
                        // Adopt OCR-corrected page dimensions when Auto-Orientation rotated a sideways scan (e.g., Landscape certificate)
                        bool ocrRotatedPage = false;
                        if (ocrData.PageWidthPt > 36 && ocrData.PageHeightPt > 36)
                        {
                            ocrRotatedPage = Math.Abs(ocrData.PageWidthPt - pageW) > 5.0 ||
                                             Math.Abs(ocrData.PageHeightPt - pageH) > 5.0;
                            pageW = ocrData.PageWidthPt;
                            pageH = ocrData.PageHeightPt;
                        }
                        lines = BuildLinesAndGlyphsFromOcr(ocrData, primitives, options.DirectionMode);
                        // Clear unrotated primitives when OCR auto-rotated the page, or strip full-page scan bitmaps
                        if (ocrRotatedPage)
                        {
                            primitives.Images.Clear();
                            primitives.HorizontalRules.Clear();
                            primitives.VerticalRules.Clear();
                            primitives.ShadedBoxes.Clear();
                            primitives.Hyperlinks.Clear();
                        }
                        else if (options.LayoutMode == PdfToWordLayoutMode.FlowingEditable)
                        {
                            double pageArea = pageW * pageH;
                            primitives.Images.RemoveAll(img =>
                                (img.Width * img.Height) >= pageArea * 0.55 ||
                                (img.Width >= pageW * 0.72 && img.Height >= pageH * 0.72));
                        }
                    }
                    else
                    {
                        int meaningfulGlyphs = primitives.Glyphs.Count(g => !string.IsNullOrWhiteSpace(g.Text));
                        if (meaningfulGlyphs < 3)
                        {
                            isScannedImageFallback = true;
                            lines = new List<ArabicPdfTextNormalizer.ReconstructedLine>();
                        }
                        else
                        {
                            lines = ClusterGlyphsIntoLines(primitives.Glyphs, options.DirectionMode);
                        }
                    }

                    foreach (var l in lines)
                    {
                        if (!docHasArabic && ArabicPdfTextNormalizer.ContainsArabic(l.PlainText))
                        {
                            docHasArabic = true;
                        }
                    }

                    preparedPages.Add(new PreparedPageData
                    {
                        PageNumber = pageNum,
                        PageWidth = pageW,
                        PageHeight = pageH,
                        Primitives = primitives,
                        Lines = lines,
                        IsOcrPage = hasOcr,
                        IsScannedImageFallback = isScannedImageFallback,
                        AiPage = hasAi ? aiData : null
                    });
                }

                // Detect & strip repeating Headers/Footers (including header logos & multi-line footers)
                DetectedHeaderFooterInfo? headerFooterInfo = null;

                if (options.LayoutMode == PdfToWordLayoutMode.FlowingEditable &&
                    options.DetectHeadersAndFooters &&
                    preparedPages.Count >= 2)
                {
                    headerFooterInfo = ExtractRepeatingHeadersAndFooters(preparedPages);
                }

                int ocrPagesCount = preparedPages.Count(p => p.IsOcrPage);
                string baseName = Path.GetFileNameWithoutExtension(
                    string.IsNullOrWhiteSpace(document.FileName) ? "Document.pdf" : document.FileName);

                if (options.OutputFormat == PdfToWordOutputFormat.Txt)
                {
                    return BuildTxtExport(preparedPages, options, docHasArabic, ocrPagesCount, baseName, sw, progress);
                }

                if (options.OutputFormat == PdfToWordOutputFormat.Html)
                {
                    return BuildHtmlExport(preparedPages, headerFooterInfo, fallbackMap, options, docHasArabic, ocrPagesCount, baseName, sw, progress);
                }

                using var outStream = new MemoryStream();
                int exportedParagraphs = 0;
                int exportedTables = 0;
                int exportedImages = 0;
                uint drawingIdCounter = 1;

                using (var wordDoc = WordprocessingDocument.Create(outStream, WordprocessingDocumentType.Document, true))
                {
                    var mainPart = wordDoc.AddMainDocumentPart();
                    EnsureStyleDefinitions(mainPart);
                    EnsureFontTable(mainPart, preparedPages);
                    EnsureDocumentSettings(mainPart);

                    string? contentHeaderRelId = null;
                    string? emptyHeaderRelId = null;
                    string? contentFooterRelId = null;
                    string? textOnlyFooterRelId = null;
                    string? emptyFooterRelId = null;

                    if (headerFooterInfo != null)
                    {
                        if (!string.IsNullOrWhiteSpace(headerFooterInfo.HeaderText) || headerFooterInfo.HeaderLogo != null)
                        {
                            contentHeaderRelId = CreateHeaderPart(mainPart, headerFooterInfo, ref drawingIdCounter);
                            if (preparedPages.Any(p => !p.HasDetectedHeader))
                            {
                                emptyHeaderRelId = CreateEmptyHeaderPart(mainPart);
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(headerFooterInfo.FooterText) || headerFooterInfo.FooterHasPageNumber)
                        {
                            contentFooterRelId = CreateFooterPart(
                                mainPart,
                                headerFooterInfo.FooterText,
                                headerFooterInfo.FooterHasPageNumber,
                                headerFooterInfo.FooterRtl,
                                headerFooterInfo.FooterColorHex);

                            if (!string.IsNullOrWhiteSpace(headerFooterInfo.FooterText) &&
                                headerFooterInfo.FooterHasPageNumber &&
                                preparedPages.Any(p => p.HasDetectedFooter && !p.HasDetectedFooterPageNumber))
                            {
                                textOnlyFooterRelId = CreateFooterPart(
                                    mainPart,
                                    headerFooterInfo.FooterText,
                                    includeDynamicPageNumber: false,
                                    headerFooterInfo.FooterRtl,
                                    headerFooterInfo.FooterColorHex);
                            }

                            if (preparedPages.Any(p => !p.HasDetectedFooter))
                            {
                                emptyFooterRelId = CreateEmptyFooterPart(mainPart);
                            }
                        }
                    }

                    mainPart.Document = new Document();
                    var body = mainPart.Document.AppendChild(new Body());

                    double lastPageWidth = 595.28;
                    double lastPageHeight = 841.89;
                    double lastMarginLeft = 54.0;
                    double lastMarginRight = 54.0;
                    double lastMarginTop = 54.0;
                    double lastMarginBottom = 54.0;

                    for (int idx = 0; idx < preparedPages.Count; idx++)
                    {
                        var pData = preparedPages[idx];
                        progress?.Report((idx + 1, preparedPages.Count, $"Page {pData.PageNumber}"));

                        lastPageWidth = pData.PageWidth;
                        lastPageHeight = pData.PageHeight;

                        if (pData.AiPage != null)
                        {
                            lastMarginLeft = 45;
                            lastMarginRight = 45;
                            lastMarginTop = 45;
                            lastMarginBottom = 45;
                            double aiContentWidth = Math.Max(120.0, pData.PageWidth - lastMarginLeft - lastMarginRight);
                            EmitAiStructuredPageToWord(body, pData.AiPage, options, aiContentWidth, ref exportedParagraphs, ref exportedTables);
                        }
                        else if (pData.IsScannedImageFallback)
                        {
                            byte[]? pageImgBytes = null;
                            double imgW = pData.PageWidth - 72;
                            double imgH = pData.PageHeight - 72;

                            if (fallbackMap.TryGetValue(pData.PageNumber, out var fb))
                            {
                                pageImgBytes = fb.ImageBytes;
                            }
                            else if (pData.Primitives.Images.Count > 0)
                            {
                                var largest = pData.Primitives.Images
                                    .OrderByDescending(i => (i.Right - i.Left) * (i.BottomY - i.TopY))
                                    .First();
                                pageImgBytes = largest.PngBytes;
                            }

                            lastMarginLeft = 36;
                            lastMarginRight = 36;
                            lastMarginTop = 36;
                            lastMarginBottom = 36;

                            if (pageImgBytes is { Length: > 0 })
                            {
                                var imgPara = CreateInlineImageParagraph(
                                    mainPart,
                                    pageImgBytes,
                                    imgW,
                                    imgH,
                                    ref drawingIdCounter,
                                    centerAlign: true);
                                body.AppendChild(imgPara);
                                exportedImages++;
                            }
                            else
                            {
                                body.AppendChild(new Paragraph(new Run(new Text(string.Empty))));
                            }
                        }
                        else if (options.LayoutMode == PdfToWordLayoutMode.ExactFrames)
                        {
                            lastMarginLeft = 36;
                            lastMarginRight = 36;
                            lastMarginTop = 36;
                            lastMarginBottom = 36;

                            EmitExactFramePage(
                                mainPart,
                                body,
                                pData.PageWidth,
                                pData.PageHeight,
                                pData.Lines,
                                pData.Primitives,
                                options,
                                ref drawingIdCounter,
                                ref exportedParagraphs,
                                ref exportedImages);
                        }
                        else
                        {
                            var margins = EstimatePageMargins(pData.PageWidth, pData.PageHeight, pData.Lines, pData.Primitives.Images);
                            if (pData.HasDetectedHeader && margins.Top < 84.0)
                            {
                                margins = margins with { Top = 84.0 };
                            }
                            if (pData.HasDetectedFooter && margins.Bottom < 64.0)
                            {
                                margins = margins with { Bottom = 64.0 };
                            }
                            lastMarginLeft = margins.Left;
                            lastMarginRight = margins.Right;
                            lastMarginTop = margins.Top;
                            lastMarginBottom = margins.Bottom;

                            EmitFlowingEditablePage(
                                mainPart,
                                body,
                                pData.PageWidth,
                                pData.PageHeight,
                                margins,
                                pData.Primitives,
                                pData.Lines,
                                options,
                                ref drawingIdCounter,
                                ref exportedParagraphs,
                                ref exportedTables,
                                ref exportedImages);
                        }

                        string? pageHeaderRelId = pData.HasDetectedHeader ? contentHeaderRelId : emptyHeaderRelId;
                        string? pageFooterRelId = pData.HasDetectedFooter
                            ? (pData.HasDetectedFooterPageNumber || textOnlyFooterRelId == null ? contentFooterRelId : textOnlyFooterRelId)
                            : emptyFooterRelId;

                        bool isLast = idx == preparedPages.Count - 1;
                        if (!isLast && options.PreservePageBreaks)
                        {
                            bool pageRtl = options.DirectionMode == PdfToWordDirectionMode.Rtl ||
                                           (options.DirectionMode == PdfToWordDirectionMode.Auto && docHasArabic);

                            var sectPara = new Paragraph(
                                new ParagraphProperties(
                                    BuildSectionProperties(
                                        lastPageWidth,
                                        lastPageHeight,
                                        lastMarginLeft,
                                        lastMarginRight,
                                        lastMarginTop,
                                        lastMarginBottom,
                                        pageRtl,
                                        includeNextPageType: true,
                                        headerRelId: pageHeaderRelId,
                                        footerRelId: pageFooterRelId)));
                            body.AppendChild(sectPara);
                        }
                    }

                    bool finalRtl = options.DirectionMode == PdfToWordDirectionMode.Rtl ||
                                    (options.DirectionMode == PdfToWordDirectionMode.Auto && docHasArabic);
                    var lastPageData = preparedPages[^1];
                    string? finalHeaderRelId = lastPageData.HasDetectedHeader ? contentHeaderRelId : emptyHeaderRelId;
                    string? finalFooterRelId = lastPageData.HasDetectedFooter
                        ? (lastPageData.HasDetectedFooterPageNumber || textOnlyFooterRelId == null ? contentFooterRelId : textOnlyFooterRelId)
                        : emptyFooterRelId;

                    body.AppendChild(BuildSectionProperties(
                        lastPageWidth,
                        lastPageHeight,
                        lastMarginLeft,
                        lastMarginRight,
                        lastMarginTop,
                        lastMarginBottom,
                        finalRtl,
                        includeNextPageType: false,
                        headerRelId: finalHeaderRelId,
                        footerRelId: finalFooterRelId));

                    mainPart.Document.Save();
                }

                byte[] docxBytes = outStream.ToArray();
                sw.Stop();

                string outputName = $"{baseName}.docx";

                string ocrNote = ocrPagesCount > 0 ? $", {ocrPagesCount} OCR page(s)" : string.Empty;
                string summary = $"Converted {targetPages.Count} page(s) to editable Word (.docx) — " +
                                 $"{exportedParagraphs} paragraph(s), {exportedTables} table(s), {exportedImages} image(s){ocrNote} in {sw.ElapsedMilliseconds} ms.";

                return ExecutionResult.Ok(
                    docxBytes,
                    outputName,
                    summary,
                    sw.ElapsedMilliseconds,
                    DocxContentType);
            }
            catch (Exception ex)
            {
                return ExecutionResult.Fail($"PDF to Word conversion failed: {ex.Message}");
            }
        });
    }

    private sealed class PreparedPageData
    {
        public required int PageNumber { get; init; }
        public required double PageWidth { get; init; }
        public required double PageHeight { get; init; }
        public required PagePrimitives Primitives { get; init; }
        public required List<ArabicPdfTextNormalizer.ReconstructedLine> Lines { get; set; }
        public required bool IsOcrPage { get; init; }
        public required bool IsScannedImageFallback { get; init; }
        public AiStructuredPage? AiPage { get; init; }
        public bool HasDetectedHeader { get; set; }
        public bool HasDetectedFooter { get; set; }
        public bool HasDetectedFooterPageNumber { get; set; }
    }

    // =========================================================================
    // Spatial OCR Page Ingestion (Tesseract LSTM TSV -> Word Layout Primitives)
    // =========================================================================

    private static List<ArabicPdfTextNormalizer.ReconstructedLine> BuildLinesAndGlyphsFromOcr(
        PdfOcrPageResult ocrPage,
        PagePrimitives primitives,
        PdfToWordDirectionMode directionMode)
    {
        primitives.Glyphs.Clear();
        var reconstructed = new List<ArabicPdfTextNormalizer.ReconstructedLine>(ocrPage.Lines.Count);

        foreach (var ocrLine in ocrPage.Lines)
        {
            if (ocrLine.Words == null || ocrLine.Words.Count == 0)
                continue;

            var cleanedWords = new List<(string Text, PdfOcrWord Word)>(ocrLine.Words.Count);
            int arabicCount = 0;
            int latinCount = 0;

            foreach (var w in ocrLine.Words)
            {
                string clean = ArabicPdfTextNormalizer.NormalizeGlyphText(w.Text).Trim();
                if (string.IsNullOrEmpty(clean))
                    continue;

                cleanedWords.Add((clean, w));
                foreach (char ch in clean)
                {
                    if (ArabicPdfTextNormalizer.IsArabicChar(ch) && !(ch >= '\u0660' && ch <= '\u0669'))
                        arabicCount++;
                    else if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z'))
                        latinCount++;
                }
            }

            if (cleanedWords.Count == 0)
                continue;

            bool isRtl = directionMode switch
            {
                PdfToWordDirectionMode.Rtl => true,
                PdfToWordDirectionMode.Ltr => false,
                _ => arabicCount > 0 && arabicCount >= latinCount * 0.30
            };

            double fontSize = Math.Clamp(ocrLine.FontSizePt > 4 ? ocrLine.FontSizePt : 11.0, 7.5, 42.0);
            string defaultFont = isRtl ? "Arial" : "Calibri";

            // Populate whole-word PositionedGlyphs so borderless & vector table detectors work on scanned pages!
            foreach (var (text, w) in cleanedWords)
            {
                primitives.Glyphs.Add(new ArabicPdfTextNormalizer.PositionedGlyph(
                    Text: text,
                    Left: w.LeftPt,
                    Right: Math.Max(w.RightPt, w.LeftPt + 1.0),
                    Bottom: w.BottomPt,
                    Top: w.TopPt,
                    FontSize: fontSize,
                    FontName: defaultFont,
                    IsBold: fontSize >= 15.0,
                    IsItalic: false,
                    ColorHex: "000000"));
            }

            // Tesseract TSV emits words in logical reading order per line; assemble clean logical runs
            var lineTextBuilder = new StringBuilder();
            for (int i = 0; i < cleanedWords.Count; i++)
            {
                if (i > 0) lineTextBuilder.Append(' ');
                lineTextBuilder.Append(cleanedWords[i].Text);
            }

            string plainText = lineTextBuilder.ToString().Trim();
            if (string.IsNullOrEmpty(plainText))
                continue;

            var runs = new List<ArabicPdfTextNormalizer.ReconstructedTextRun>
            {
                new()
                {
                    Text = plainText,
                    FontSize = fontSize,
                    FontName = defaultFont,
                    IsBold = fontSize >= 15.5,
                    IsItalic = false,
                    ColorHex = "000000",
                    IsRtl = isRtl
                }
            };

            reconstructed.Add(new ArabicPdfTextNormalizer.ReconstructedLine
            {
                PlainText = plainText,
                Runs = runs,
                IsRtl = isRtl,
                Left = ocrLine.LeftPt,
                Right = ocrLine.RightPt,
                Top = ocrLine.TopPt,
                Bottom = ocrLine.BottomPt,
                DominantFontSize = fontSize,
                DominantBold = fontSize >= 15.5
            });
        }

        reconstructed.Sort(static (a, b) => a.Top.CompareTo(b.Top));
        return reconstructed;
    }

    // =========================================================================
    // Repeating Header & Footer Detection (Multi-Page Documents)
    // =========================================================================

    private sealed class DetectedHeaderFooterInfo
    {
        public string? HeaderText { get; init; }
        public bool HeaderRtl { get; init; }
        public string HeaderColorHex { get; init; } = "64748B";
        public double HeaderFontSize { get; init; } = 9.0;
        public JustificationValues HeaderAlignment { get; init; } = JustificationValues.Center;
        public ExtractedImageElement? HeaderLogo { get; init; }
        public string? FooterText { get; init; }
        public bool FooterRtl { get; init; }
        public string FooterColorHex { get; init; } = "64748B";
        public bool FooterHasPageNumber { get; init; }
    }

    private static DetectedHeaderFooterInfo ExtractRepeatingHeadersAndFooters(List<PreparedPageData> pages)
    {
        int minMatches = Math.Max(2, (int)Math.Ceiling(pages.Count * 0.45));

        var topCounts = new Dictionary<string, (int Count, ArabicPdfTextNormalizer.ReconstructedLine Sample, double PageW)>(StringComparer.OrdinalIgnoreCase);
        var botTextCounts = new Dictionary<string, (int Count, ArabicPdfTextNormalizer.ReconstructedLine Sample)>(StringComparer.OrdinalIgnoreCase);
        int pageNumCount = 0;

        // Track repeating top-band header logos (same approximate size & Y band)
        var topImgGroups = new List<(int Count, ExtractedImageElement Sample)>();

        foreach (var p in pages)
        {
            // Check top-band lines
            foreach (var line in p.Lines)
            {
                if (line.Bottom > p.PageHeight * 0.115) break;
                if (line.PlainText.Length > 140) continue;

                string sig = NormalizeHeaderFooterSignature(line.PlainText);
                if (!string.IsNullOrEmpty(sig))
                {
                    if (topCounts.TryGetValue(sig, out var existing))
                        topCounts[sig] = (existing.Count + 1, existing.Sample, existing.PageW);
                    else
                        topCounts[sig] = (1, line, p.PageWidth);
                }
            }

            // Check top-band header logos
            foreach (var img in p.Primitives.Images)
            {
                if (img.IsBackground) continue;
                if (img.BottomY <= p.PageHeight * 0.15 && img.Width <= p.PageWidth * 0.55 && img.Height <= p.PageHeight * 0.14)
                {
                    int matchIdx = -1;
                    for (int g = 0; g < topImgGroups.Count; g++)
                    {
                        var s = topImgGroups[g].Sample;
                        if (Math.Abs(s.Width - img.Width) <= 12.0 &&
                            Math.Abs(s.Height - img.Height) <= 12.0 &&
                            Math.Abs(s.PngBytes.Length - img.PngBytes.Length) <= Math.Max(128, s.PngBytes.Length * 0.05))
                        {
                            matchIdx = g;
                            break;
                        }
                    }
                    if (matchIdx >= 0)
                        topImgGroups[matchIdx] = (topImgGroups[matchIdx].Count + 1, topImgGroups[matchIdx].Sample);
                    else
                        topImgGroups.Add((1, img));
                }
            }

            // Check ALL lines in the bottom 13% band (supports BOTH page number + classification text!)
            bool pageHadPageNum = false;
            var seenBotSigsOnPage = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = p.Lines.Count - 1; i >= 0; i--)
            {
                var line = p.Lines[i];
                if (line.Top < p.PageHeight * 0.87) break;
                if (line.PlainText.Length > 140) continue;

                if (StandalonePageNumRegex.IsMatch(line.PlainText.Trim()))
                {
                    if (!pageHadPageNum)
                    {
                        pageHadPageNum = true;
                        pageNumCount++;
                    }
                }
                else
                {
                    string sig = NormalizeHeaderFooterSignature(line.PlainText);
                    if (!string.IsNullOrEmpty(sig) && seenBotSigsOnPage.Add(sig))
                    {
                        if (botTextCounts.TryGetValue(sig, out var existing))
                            botTextCounts[sig] = (existing.Count + 1, existing.Sample);
                        else
                            botTextCounts[sig] = (1, line);
                    }
                }
            }
        }

        string? winningTopSig = null;
        string? headerText = null;
        bool headerRtl = false;
        string headerColor = "64748B";
        double headerFontSize = 9.0;
        JustificationValues headerAlign = JustificationValues.Center;

        var bestTop = topCounts.OrderByDescending(kv => kv.Value.Count).FirstOrDefault();
        if (bestTop.Key != null && bestTop.Value.Count >= minMatches)
        {
            winningTopSig = bestTop.Key;
            var sample = bestTop.Value.Sample;
            headerText = sample.PlainText;
            headerRtl = sample.IsRtl;
            headerFontSize = Math.Clamp(sample.DominantFontSize, 8.0, 12.0);
            if (sample.Runs.Count > 0 && !string.IsNullOrWhiteSpace(sample.Runs[0].ColorHex))
                headerColor = sample.Runs[0].ColorHex;

            double centerX = (sample.Left + sample.Right) * 0.5;
            if (centerX < bestTop.Value.PageW * 0.42)
                headerAlign = sample.IsRtl ? JustificationValues.End : JustificationValues.Start;
            else if (centerX > bestTop.Value.PageW * 0.58)
                headerAlign = sample.IsRtl ? JustificationValues.Start : JustificationValues.End;
            else
                headerAlign = JustificationValues.Center;
        }

        ExtractedImageElement? winningHeaderLogo = null;
        var bestLogo = topImgGroups.OrderByDescending(g => g.Count).FirstOrDefault();
        if (bestLogo.Sample != null && bestLogo.Count >= minMatches)
        {
            winningHeaderLogo = bestLogo.Sample;
        }

        string? winningBotTextSig = null;
        string? footerText = null;
        bool footerRtl = false;
        string footerColor = "64748B";

        var bestBotText = botTextCounts.OrderByDescending(kv => kv.Value.Count).FirstOrDefault();
        if (bestBotText.Key != null && bestBotText.Value.Count >= minMatches)
        {
            winningBotTextSig = bestBotText.Key;
            var sample = bestBotText.Value.Sample;
            footerText = sample.PlainText;
            footerRtl = sample.IsRtl;
            if (sample.Runs.Count > 0 && !string.IsNullOrWhiteSpace(sample.Runs[0].ColorHex))
                footerColor = sample.Runs[0].ColorHex;
        }

        bool footerHasPageNumber = pageNumCount >= minMatches;

        // Strip matched repeating header text, header logo, footer text, and footer page numbers per page
        foreach (var p in pages)
        {
            if (winningTopSig != null)
            {
                for (int i = p.Lines.Count - 1; i >= 0; i--)
                {
                    var line = p.Lines[i];
                    if (line.Bottom <= p.PageHeight * 0.115 &&
                        string.Equals(NormalizeHeaderFooterSignature(line.PlainText), winningTopSig, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Lines.RemoveAt(i);
                        RemoveGlyphsInBand(p.Primitives.Glyphs, line.Top - 2, line.Bottom + 2);
                        p.HasDetectedHeader = true;
                    }
                }
            }

            if (winningHeaderLogo != null)
            {
                int removed = p.Primitives.Images.RemoveAll(img =>
                    !img.IsBackground &&
                    img.BottomY <= p.PageHeight * 0.15 &&
                    Math.Abs(img.Width - winningHeaderLogo.Width) <= 12.0 &&
                    Math.Abs(img.Height - winningHeaderLogo.Height) <= 12.0 &&
                    Math.Abs(img.PngBytes.Length - winningHeaderLogo.PngBytes.Length) <= Math.Max(128, winningHeaderLogo.PngBytes.Length * 0.05));
                if (removed > 0)
                {
                    p.HasDetectedHeader = true;
                }
            }

            for (int i = p.Lines.Count - 1; i >= 0; i--)
            {
                var line = p.Lines[i];
                if (line.Top < p.PageHeight * 0.87) continue;

                if (footerHasPageNumber && StandalonePageNumRegex.IsMatch(line.PlainText.Trim()))
                {
                    p.Lines.RemoveAt(i);
                    RemoveGlyphsInBand(p.Primitives.Glyphs, line.Top - 2, line.Bottom + 2);
                    p.HasDetectedFooter = true;
                    p.HasDetectedFooterPageNumber = true;
                }
                else if (winningBotTextSig != null &&
                         string.Equals(NormalizeHeaderFooterSignature(line.PlainText), winningBotTextSig, StringComparison.OrdinalIgnoreCase))
                {
                    p.Lines.RemoveAt(i);
                    RemoveGlyphsInBand(p.Primitives.Glyphs, line.Top - 2, line.Bottom + 2);
                    p.HasDetectedFooter = true;
                }
            }
        }

        return new DetectedHeaderFooterInfo
        {
            HeaderText = headerText,
            HeaderRtl = headerRtl,
            HeaderColorHex = headerColor,
            HeaderFontSize = headerFontSize,
            HeaderAlignment = headerAlign,
            HeaderLogo = winningHeaderLogo,
            FooterText = footerText,
            FooterRtl = footerRtl,
            FooterColorHex = footerColor,
            FooterHasPageNumber = footerHasPageNumber
        };
    }

    private static string NormalizeHeaderFooterSignature(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return DigitsRegex.Replace(text.Trim(), "#");
    }

    private static void RemoveGlyphsInBand(List<ArabicPdfTextNormalizer.PositionedGlyph> glyphs, double topY, double bottomY)
    {
        glyphs.RemoveAll(g =>
        {
            double cy = (g.Top + g.Bottom) * 0.5;
            return cy >= topY && cy <= bottomY;
        });
    }

    private static string CreateEmptyHeaderPart(MainDocumentPart mainPart)
    {
        var headerPart = mainPart.AddNewPart<HeaderPart>();
        headerPart.Header = new Header(
            new Paragraph(new ParagraphProperties(new SpacingBetweenLines { Before = "0", After = "0" })));
        headerPart.Header.Save();
        return mainPart.GetIdOfPart(headerPart);
    }

    private static string CreateEmptyFooterPart(MainDocumentPart mainPart)
    {
        var footerPart = mainPart.AddNewPart<FooterPart>();
        footerPart.Footer = new Footer(
            new Paragraph(new ParagraphProperties(new SpacingBetweenLines { Before = "0", After = "0" })));
        footerPart.Footer.Save();
        return mainPart.GetIdOfPart(footerPart);
    }

    private static string CreateHeaderPart(
        MainDocumentPart mainPart,
        DetectedHeaderFooterInfo info,
        ref uint drawingIdCounter)
    {
        var headerPart = mainPart.AddNewPart<HeaderPart>();
        var pPr = new ParagraphProperties(
            new Justification { Val = info.HeaderAlignment },
            new SpacingBetweenLines { Before = "120", After = "60" });
        if (info.HeaderRtl) pPr.AppendChild(new BiDi());

        var para = new Paragraph(pPr);

        if (info.HeaderLogo != null)
        {
            var imgPart = headerPart.AddImagePart(ImagePartType.Png);
            using (var ms = new MemoryStream(info.HeaderLogo.PngBytes, writable: false))
            {
                imgPart.FeedData(ms);
            }
            string imgRelId = headerPart.GetIdOfPart(imgPart);
            para.AppendChild(new Run(BuildAnchoredDrawing(imgRelId, info.HeaderLogo, ref drawingIdCounter)));
        }

        if (!string.IsNullOrWhiteSpace(info.HeaderText))
        {
            string sz = ((int)Math.Round(info.HeaderFontSize * 2.0)).ToString(CultureInfo.InvariantCulture);
            var rPr = new RunProperties(
                new RunFonts { Ascii = info.HeaderRtl ? "Segoe UI" : "Calibri", HighAnsi = info.HeaderRtl ? "Segoe UI" : "Calibri", ComplexScript = "Segoe UI" },
                new Color { Val = info.HeaderColorHex },
                new FontSize { Val = sz },
                new FontSizeComplexScript { Val = sz });
            if (info.HeaderRtl)
            {
                rPr.AppendChild(new RightToLeftText());
                rPr.AppendChild(new Languages { Val = "en-US", Bidi = "ar-SA" });
            }
            para.AppendChild(new Run(rPr, new Text(info.HeaderText) { Space = SpaceProcessingModeValues.Preserve }));
        }

        headerPart.Header = new Header(para);
        headerPart.Header.Save();
        return mainPart.GetIdOfPart(headerPart);
    }

    private static string CreateFooterPart(
        MainDocumentPart mainPart,
        string? footerText,
        bool includeDynamicPageNumber,
        bool isRtl,
        string colorHex = "64748B")
    {
        var footerPart = mainPart.AddNewPart<FooterPart>();
        var footer = new Footer();

        if (includeDynamicPageNumber)
        {
            var pgPPr = new ParagraphProperties(
                new Justification { Val = string.IsNullOrWhiteSpace(footerText) ? JustificationValues.Center : JustificationValues.Left },
                new SpacingBetweenLines { Before = "20", After = "20" });
            var pgPara = new Paragraph(pgPPr);
            pgPara.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.Begin }));
            pgPara.AppendChild(new Run(new FieldCode(" PAGE ") { Space = SpaceProcessingModeValues.Preserve }));
            pgPara.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.Separate }));
            pgPara.AppendChild(new Run(
                new RunProperties(new Color { Val = "64748B" }, new FontSize { Val = "20" }),
                new Text("1")));
            pgPara.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.End }));
            footer.AppendChild(pgPara);
        }

        if (!string.IsNullOrWhiteSpace(footerText))
        {
            var pPr = new ParagraphProperties(
                new Justification { Val = JustificationValues.Center },
                new SpacingBetweenLines { Before = "20", After = "0" });
            if (isRtl) pPr.AppendChild(new BiDi());

            var rPr = new RunProperties(
                new RunFonts { Ascii = isRtl ? "Segoe UI" : "Calibri", HighAnsi = isRtl ? "Segoe UI" : "Calibri", ComplexScript = "Segoe UI" },
                new Color { Val = colorHex },
                new FontSize { Val = "20" },
                new FontSizeComplexScript { Val = "20" });
            if (isRtl)
            {
                rPr.AppendChild(new RightToLeftText());
                rPr.AppendChild(new Languages { Val = "en-US", Bidi = "ar-SA" });
            }

            footer.AppendChild(new Paragraph(pPr, new Run(rPr, new Text(footerText) { Space = SpaceProcessingModeValues.Preserve })));
        }

        footerPart.Footer = footer;
        footerPart.Footer.Save();
        return mainPart.GetIdOfPart(footerPart);
    }

    // =========================================================================
    // Primitive Extraction (Top-Down Coordinates: Y=0 at Top of Page)
    // =========================================================================

    private sealed class ExtractedImageElement
    {
        public required byte[] PngBytes { get; init; }
        public required double Left { get; init; }
        public required double Right { get; init; }
        public required double TopY { get; init; }
        public required double BottomY { get; init; }
        public bool IsBackground { get; init; }
        public double Width => Math.Max(1.0, Right - Left);
        public double Height => Math.Max(1.0, BottomY - TopY);
    }

    private readonly record struct HorizontalRule(double Left, double Right, double Y, string ColorHex);

    private readonly record struct VerticalRule(double X, double TopY, double BottomY, string ColorHex);

    private readonly record struct ShadedBox(double Left, double Right, double TopY, double BottomY, string FillHex);

    private readonly record struct ExtractedHyperlink(string Uri, double Left, double Right, double TopY, double BottomY);

    private sealed class PagePrimitives
    {
        public required double PageWidth { get; init; }
        public required double PageHeight { get; init; }
        public string? PageBackgroundHex { get; set; }
        public List<ArabicPdfTextNormalizer.PositionedGlyph> Glyphs { get; } = new();
        public List<HorizontalRule> HorizontalRules { get; } = new();
        public List<VerticalRule> VerticalRules { get; } = new();
        public List<ShadedBox> ShadedBoxes { get; } = new();
        public List<ExtractedHyperlink> Hyperlinks { get; } = new();
        public List<ExtractedImageElement> Images { get; } = new();
    }

    private static PagePrimitives ExtractPagePrimitives(Page page, bool includeImages, bool inspectOnly)
    {
        double pageW = page.Width > 10 ? page.Width : 595.28;
        double pageH = page.Height > 10 ? page.Height : 841.89;

        var result = new PagePrimitives
        {
            PageWidth = pageW,
            PageHeight = pageH
        };

        // 1. Extract glyphs in top-down coordinates
        foreach (var letter in page.Letters)
        {
            if (string.IsNullOrEmpty(letter.Value))
                continue;

            var rect = letter.BoundingBox;
            double ptSize = letter.PointSize > 0.5 ? letter.PointSize : (letter.FontSize > 0.5 ? letter.FontSize : rect.Height);
            ptSize = Math.Clamp(ptSize, 4.5, 120.0);

            double left = rect.Left;
            double right = Math.Max(rect.Right, left + Math.Max(0.5, letter.Width));
            double topY = pageH - Math.Max(rect.Top, rect.Bottom + ptSize * 0.75);
            double bottomY = pageH - rect.Bottom;

            if (right < -5 || left > pageW + 5 || bottomY < -5 || topY > pageH + 5)
                continue;

            string fontName = letter.FontName ?? letter.FontDetails?.Name ?? "Calibri";
            bool isBold = (letter.FontDetails?.IsBold ?? false) ||
                          (letter.FontDetails?.Weight >= 600) ||
                          fontName.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                          fontName.Contains("Black", StringComparison.OrdinalIgnoreCase) ||
                          fontName.Contains("Heavy", StringComparison.OrdinalIgnoreCase);

            bool isItalic = (letter.FontDetails?.IsItalic ?? false) ||
                            fontName.Contains("Italic", StringComparison.OrdinalIgnoreCase) ||
                            fontName.Contains("Oblique", StringComparison.OrdinalIgnoreCase);

            string colorHex = ExtractColorHex(letter.FillColor ?? letter.Color, defaultHex: "000000");

            result.Glyphs.Add(new ArabicPdfTextNormalizer.PositionedGlyph(
                Text: letter.Value,
                Left: left,
                Right: right,
                Bottom: bottomY,
                Top: topY,
                FontSize: ptSize,
                FontName: fontName,
                IsBold: isBold,
                IsItalic: isItalic,
                ColorHex: colorHex));
        }

        // Deduplicate overstruck/fake-bold identical glyphs rendered multiple times at the same (X, Y)
        DeduplicateOverstruckGlyphs(result.Glyphs);

        // 2. Extract clickable PDF hyperlink annotations
        if (!inspectOnly)
        {
            try
            {
                foreach (var hl in page.GetHyperlinks())
                {
                    if (string.IsNullOrWhiteSpace(hl.Uri))
                        continue;

                    if (Uri.TryCreate(hl.Uri.Trim(), UriKind.Absolute, out var parsed) &&
                        (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeMailto))
                    {
                        var hb = hl.Bounds;
                        result.Hyperlinks.Add(new ExtractedHyperlink(
                            parsed.AbsoluteUri,
                            hb.Left,
                            hb.Right,
                            pageH - hb.Top,
                            pageH - hb.Bottom));
                    }
                }
            }
            catch { }
        }

        // 3. Extract vector lines & shaded rectangles for table & divider detection
        if (page.Paths != null)
        {
            foreach (var path in page.Paths)
            {
                if (path.IsClipping)
                    continue;

                string strokeHex = ExtractColorHex(path.StrokeColor, "CBD5E1");
                string fillHex = ExtractColorHex(path.FillColor, "FFFFFF");

                for (int s = 0; s < path.Count; s++)
                {
                    var subpath = path[s];

                    if (path.IsStroked)
                    {
                        foreach (var cmd in subpath.Commands)
                        {
                            if (cmd is PdfSubpath.Line lineCmd)
                            {
                                double x1 = lineCmd.From.X;
                                double y1 = pageH - lineCmd.From.Y;
                                double x2 = lineCmd.To.X;
                                double y2 = pageH - lineCmd.To.Y;

                                if (Math.Abs(y1 - y2) <= 1.8 && Math.Abs(x2 - x1) >= 12.0)
                                {
                                    result.HorizontalRules.Add(new HorizontalRule(
                                        Math.Min(x1, x2),
                                        Math.Max(x1, x2),
                                        (y1 + y2) * 0.5,
                                        strokeHex));
                                }
                                else if (Math.Abs(x1 - x2) <= 1.8 && Math.Abs(y2 - y1) >= 8.0)
                                {
                                    result.VerticalRules.Add(new VerticalRule(
                                        (x1 + x2) * 0.5,
                                        Math.Min(y1, y2),
                                        Math.Max(y1, y2),
                                        strokeHex));
                                }
                            }
                        }

                        var bbox = subpath.GetBoundingRectangle();
                        if (bbox.HasValue && subpath.IsDrawnAsRectangle)
                        {
                            var r = bbox.Value;
                            double left = r.Left;
                            double right = r.Right;
                            double topY = pageH - r.Top;
                            double bottomY = pageH - r.Bottom;

                            if (right - left >= 12.0 && bottomY - topY >= 8.0 && right - left < pageW * 0.98)
                            {
                                result.HorizontalRules.Add(new HorizontalRule(left, right, topY, strokeHex));
                                result.HorizontalRules.Add(new HorizontalRule(left, right, bottomY, strokeHex));
                                result.VerticalRules.Add(new VerticalRule(left, topY, bottomY, strokeHex));
                                result.VerticalRules.Add(new VerticalRule(right, topY, bottomY, strokeHex));
                            }
                        }
                    }

                    if (path.IsFilled)
                    {
                        var bbox = subpath.GetBoundingRectangle();
                        if (bbox.HasValue)
                        {
                            var r = bbox.Value;
                            double w = r.Width;
                            double h = r.Height;
                            double left = r.Left;
                            double right = r.Right;
                            double topY = pageH - r.Top;
                            double bottomY = pageH - r.Bottom;

                            if (h <= 3.0 && w >= 12.0)
                            {
                                result.HorizontalRules.Add(new HorizontalRule(left, right, (topY + bottomY) * 0.5, fillHex));
                            }
                            else if (w <= 3.0 && h >= 8.0)
                            {
                                result.VerticalRules.Add(new VerticalRule((left + right) * 0.5, topY, bottomY, fillHex));
                            }
                            else if (w >= pageW * 0.90 && h >= pageH * 0.90 &&
                                     !string.Equals(fillHex, "FFFFFF", StringComparison.OrdinalIgnoreCase))
                            {
                                result.PageBackgroundHex ??= fillHex;
                            }
                            else if (w >= 15.0 && h >= 10.0 && w < pageW * 0.96 && h < pageH * 0.90 &&
                                     !string.Equals(fillHex, "FFFFFF", StringComparison.OrdinalIgnoreCase))
                            {
                                result.ShadedBoxes.Add(new ShadedBox(left, right, topY, bottomY, fillHex));
                            }
                        }
                    }
                }
            }
        }

        // 4. Extract embedded raster images
        if (!inspectOnly && (includeImages || result.Glyphs.Count < 3))
        {
            try
            {
                foreach (var pdfImg in page.GetImages())
                {
                    if (pdfImg.IsImageMask || pdfImg.WidthInSamples < 4 || pdfImg.HeightInSamples < 4)
                        continue;

                    var b = pdfImg.BoundingBox;
                    double left = Math.Max(0, b.Left);
                    double right = Math.Min(pageW, b.Right);
                    double topY = Math.Max(0, pageH - b.Top);
                    double bottomY = Math.Min(pageH, pageH - b.Bottom);

                    if (right - left < 6 || bottomY - topY < 6)
                        continue;

                    bool isFullPageBg = (right - left) >= pageW * 0.85 &&
                                        (bottomY - topY) >= pageH * 0.85;

                    byte[]? pngBytes = TryDecodePdfImageToPng(pdfImg);
                    if (pngBytes is { Length: > 0 })
                    {
                        result.Images.Add(new ExtractedImageElement
                        {
                            PngBytes = pngBytes,
                            Left = left,
                            Right = right,
                            TopY = topY,
                            BottomY = bottomY,
                            IsBackground = isFullPageBg
                        });
                    }
                }

                DeduplicateOverlappingImages(result.Images);
            }
            catch { }
        }

        return result;
    }

    private static void DeduplicateOverstruckGlyphs(List<ArabicPdfTextNormalizer.PositionedGlyph> glyphs)
    {
        if (glyphs.Count < 2)
            return;

        // Group/check identical non-whitespace glyphs at nearly identical (Left, Bottom) coordinates
        // (classic PDF synthetic bold / double-strike watermark overlay -> prevents "مممقققيييددد").
        var kept = new List<ArabicPdfTextNormalizer.PositionedGlyph>(glyphs.Count);
        for (int i = 0; i < glyphs.Count; i++)
        {
            var g = glyphs[i];
            if (string.IsNullOrWhiteSpace(g.Text))
            {
                kept.Add(g);
                continue;
            }

            int dupIdx = -1;
            for (int j = kept.Count - 1; j >= 0; j--)
            {
                var prev = kept[j];
                if (string.Equals(prev.Text, g.Text, StringComparison.Ordinal) &&
                    Math.Abs(prev.Left - g.Left) <= 1.5 &&
                    Math.Abs(prev.Bottom - g.Bottom) <= 1.5 &&
                    Math.Abs(prev.FontSize - g.FontSize) <= 1.0)
                {
                    dupIdx = j;
                    break;
                }
            }

            if (dupIdx >= 0)
            {
                var prev = kept[dupIdx];
                if (!prev.IsBold)
                {
                    kept[dupIdx] = prev with { IsBold = true };
                }
            }
            else
            {
                kept.Add(g);
            }
        }

        if (kept.Count != glyphs.Count)
        {
            glyphs.Clear();
            glyphs.AddRange(kept);
        }
    }

    private static void DeduplicateOverlappingImages(List<ExtractedImageElement> images)
    {
        if (images.Count < 2)
            return;

        var kept = new List<ExtractedImageElement>(images.Count);
        foreach (var img in images)
        {
            int dupIdx = -1;
            for (int j = 0; j < kept.Count; j++)
            {
                if (ComputeBoxIoU(kept[j], img) >= 0.85)
                {
                    dupIdx = j;
                    break;
                }
            }

            if (dupIdx >= 0)
            {
                // Keep the richer / higher-detail layer
                if (img.PngBytes.Length > kept[dupIdx].PngBytes.Length)
                {
                    kept[dupIdx] = img;
                }
            }
            else
            {
                kept.Add(img);
            }
        }

        if (kept.Count != images.Count)
        {
            images.Clear();
            images.AddRange(kept);
        }
    }

    private static double ComputeBoxIoU(ExtractedImageElement a, ExtractedImageElement b)
    {
        double interL = Math.Max(a.Left, b.Left);
        double interT = Math.Max(a.TopY, b.TopY);
        double interR = Math.Min(a.Right, b.Right);
        double interB = Math.Min(a.BottomY, b.BottomY);

        double interW = Math.Max(0, interR - interL);
        double interH = Math.Max(0, interB - interT);
        double interArea = interW * interH;
        if (interArea <= 0) return 0;

        double areaA = a.Width * a.Height;
        double areaB = b.Width * b.Height;
        return interArea / Math.Max(1.0, areaA + areaB - interArea);
    }

    private static byte[] CreateSolidColorPng(string hexColor)
    {
        byte r = 255, g = 255, b = 255;
        if (!string.IsNullOrEmpty(hexColor) && hexColor.Length == 6)
        {
            byte.TryParse(hexColor.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r);
            byte.TryParse(hexColor.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g);
            byte.TryParse(hexColor.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
        }

        using var bmp = new SKBitmap(4, 4);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(r, g, b));
        using var img = SKImage.FromBitmap(bmp);
        using var encoded = img.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static byte[]? TryDecodePdfImageToPng(IPdfImage pdfImg)
    {
        try
        {
            if (pdfImg.TryGetPng(out var png) && png is { Length: > 0 })
                return png;
        }
        catch { }

        try
        {
            var raw = pdfImg.RawMemory;
            if (raw.Length > 4)
            {
                using var skBmp = SKBitmap.Decode(raw.Span);
                if (skBmp != null)
                {
                    using var skImg = SKImage.FromBitmap(skBmp);
                    using var encoded = skImg.Encode(SKEncodedImageFormat.Png, 100);
                    return encoded?.ToArray();
                }
            }
        }
        catch { }

        return null;
    }

    private static string ExtractColorHex(IColor? color, string defaultHex)
    {
        if (color == null)
            return defaultHex;

        try
        {
            var (r, g, b) = color.ToRGBValues();
            int ri = Math.Clamp((int)Math.Round(r * 255.0), 0, 255);
            int gi = Math.Clamp((int)Math.Round(g * 255.0), 0, 255);
            int bi = Math.Clamp((int)Math.Round(b * 255.0), 0, 255);
            return $"{ri:X2}{gi:X2}{bi:X2}";
        }
        catch
        {
            return defaultHex;
        }
    }

    // =========================================================================
    // Line Clustering & 2-Column XY-Cut Reading Order
    // =========================================================================

    private static List<ArabicPdfTextNormalizer.ReconstructedLine> ClusterGlyphsIntoLines(
        List<ArabicPdfTextNormalizer.PositionedGlyph> glyphs,
        PdfToWordDirectionMode directionMode)
    {
        var result = new List<ArabicPdfTextNormalizer.ReconstructedLine>();
        if (glyphs.Count == 0)
            return result;

        var baseGlyphs = new List<ArabicPdfTextNormalizer.PositionedGlyph>(glyphs.Count);
        var floatingTashkeel = new List<ArabicPdfTextNormalizer.PositionedGlyph>();
        foreach (var g in glyphs)
        {
            if (ArabicPdfTextNormalizer.IsPureTashkeelGlyph(g.Text))
                floatingTashkeel.Add(g);
            else
                baseGlyphs.Add(g);
        }

        if (baseGlyphs.Count == 0)
            return result;

        var sorted = baseGlyphs
            .OrderBy(g => g.Bottom)
            .ThenBy(g => g.Left)
            .ToList();

        var buckets = new List<List<ArabicPdfTextNormalizer.PositionedGlyph>>();

        foreach (var g in sorted)
        {
            int matchedBucket = -1;
            double bestDelta = double.MaxValue;

            for (int b = buckets.Count - 1; b >= Math.Max(0, buckets.Count - 8); b--)
            {
                var bucket = buckets[b];
                var sample = bucket[^1];
                double minFont = Math.Min(sample.FontSize, g.FontSize);
                double tolerance = Math.Max(2.5, minFont * 0.48);

                double baselineDelta = Math.Abs(g.Bottom - sample.Bottom);
                if (baselineDelta <= tolerance && baselineDelta < bestDelta)
                {
                    bestDelta = baselineDelta;
                    matchedBucket = b;
                }
            }

            if (matchedBucket >= 0)
            {
                buckets[matchedBucket].Add(g);
            }
            else
            {
                buckets.Add([g]);
            }
        }

        // Attach floating Arabic tashkeel/diacritic glyphs (e.g. superscript tanween 'ً')
        // to their nearest base line bucket so they never form orphan diacritic-only lines.
        foreach (var mark in floatingTashkeel)
        {
            double markCx = (mark.Left + mark.Right) * 0.5;
            double markCy = (mark.Top + mark.Bottom) * 0.5;
            int bestBucket = -1;
            double bestDist = double.MaxValue;

            for (int b = 0; b < buckets.Count; b++)
            {
                var bucket = buckets[b];
                double bMinX = double.MaxValue, bMaxX = double.MinValue;
                double bTop = double.MaxValue, bBot = double.MinValue;
                double maxFs = 10.0;
                foreach (var bg in bucket)
                {
                    if (bg.Left < bMinX) bMinX = bg.Left;
                    if (bg.Right > bMaxX) bMaxX = bg.Right;
                    if (bg.Top < bTop) bTop = bg.Top;
                    if (bg.Bottom > bBot) bBot = bg.Bottom;
                    if (bg.FontSize > maxFs) maxFs = bg.FontSize;
                }

                if (markCx < bMinX - maxFs || markCx > bMaxX + maxFs)
                    continue;

                double vDist = markCy < bTop ? (bTop - markCy) : (markCy > bBot ? (markCy - bBot) : 0);
                if (vDist <= maxFs * 1.25 && vDist < bestDist)
                {
                    bestDist = vDist;
                    bestBucket = b;
                }
            }

            if (bestBucket >= 0)
            {
                buckets[bestBucket].Add(mark);
            }
        }

        foreach (var bucket in buckets)
        {
            var line = ArabicPdfTextNormalizer.ReconstructLine(bucket, directionMode);
            if (!string.IsNullOrWhiteSpace(line.PlainText))
            {
                result.Add(line);
            }
        }

        result.Sort(static (a, b) => a.Top.CompareTo(b.Top));
        return result;
    }

    /// <summary>
    /// Detects 2-column academic/CV/brochure layouts directly at the glyph level (even when Left & Right
    /// columns share identical Y baselines!) by locating a shared central vertical gutter across >= 3 rows,
    /// then clustering Left Column and Right Column independently in proper LTR/RTL reading order.
    /// </summary>
    private static (List<ArabicPdfTextNormalizer.ReconstructedLine> Lines, bool IsTwoColumn) ClusterBodyGlyphsWithColumnDetection(
        List<ArabicPdfTextNormalizer.PositionedGlyph> glyphs,
        List<ArabicPdfTextNormalizer.ReconstructedLine>? preClusteredLines,
        double pageWidth,
        PdfToWordDirectionMode directionMode)
    {
        if (glyphs.Count < 12)
        {
            return (preClusteredLines ?? ClusterGlyphsIntoLines(glyphs, directionMode), false);
        }

        // 1. Group glyphs into raw Y-bands
        var sorted = glyphs.OrderBy(g => g.Bottom).ThenBy(g => g.Left).ToList();
        var rawBands = new List<List<ArabicPdfTextNormalizer.PositionedGlyph>>();

        foreach (var g in sorted)
        {
            int matched = -1;
            double bestDelta = double.MaxValue;
            for (int b = rawBands.Count - 1; b >= Math.Max(0, rawBands.Count - 8); b--)
            {
                var sample = rawBands[b][^1];
                double tol = Math.Max(2.5, Math.Min(sample.FontSize, g.FontSize) * 0.48);
                double delta = Math.Abs(g.Bottom - sample.Bottom);
                if (delta <= tol && delta < bestDelta)
                {
                    bestDelta = delta;
                    matched = b;
                }
            }
            if (matched >= 0) rawBands[matched].Add(g);
            else rawBands.Add([g]);
        }

        if (rawBands.Count < 3)
        {
            return (preClusteredLines ?? ClusterGlyphsIntoLines(glyphs, directionMode), false);
        }

        // 2. Find a shared central vertical gutter [32% .. 68% of pageWidth] across bands that have both left & right text
        double searchMinX = pageWidth * 0.32;
        double searchMaxX = pageWidth * 0.68;

        var bandGaps = new List<(int BandIndex, double GapLeft, double GapRight)>();
        for (int b = 0; b < rawBands.Count; b++)
        {
            var band = rawBands[b];
            band.Sort(static (a, c) => a.Left.CompareTo(c.Left));

            double bestGapW = 0;
            double bestGL = 0, bestGR = 0;
            double runningRight = band[0].Right;

            for (int i = 1; i < band.Count; i++)
            {
                double gap = band[i].Left - runningRight;
                if (gap >= 22.0)
                {
                    double mid = (runningRight + band[i].Left) * 0.5;
                    if (mid >= searchMinX && mid <= searchMaxX && gap > bestGapW)
                    {
                        bestGapW = gap;
                        bestGL = runningRight;
                        bestGR = band[i].Left;
                    }
                }
                if (band[i].Right > runningRight) runningRight = band[i].Right;
            }

            if (bestGapW >= 22.0)
            {
                bandGaps.Add((b, bestGL, bestGR));
            }
        }

        if (bandGaps.Count < 3)
        {
            return (preClusteredLines ?? ClusterGlyphsIntoLines(glyphs, directionMode), false);
        }

        // Find the X coordinate inside [searchMinX..searchMaxX] that falls inside the most band gaps
        double bestGutterX = -1;
        int bestSupport = 0;

        for (int x = (int)Math.Floor(searchMinX); x <= (int)Math.Ceiling(searchMaxX); x += 2)
        {
            int support = 0;
            foreach (var bg in bandGaps)
            {
                if (x >= bg.GapLeft + 6.0 && x <= bg.GapRight - 6.0)
                    support++;
            }
            if (support > bestSupport)
            {
                bestSupport = support;
                bestGutterX = x;
            }
        }

        if (bestSupport < 3 || bestGutterX < 0)
        {
            return (preClusteredLines ?? ClusterGlyphsIntoLines(glyphs, directionMode), false);
        }

        // 3. Partition bands into top spanning, 2-column region (left & right), and bottom spanning
        int firstColBand = bandGaps.Where(bg => bestGutterX >= bg.GapLeft + 4 && bestGutterX <= bg.GapRight - 4).Min(bg => bg.BandIndex);
        int lastColBand = bandGaps.Where(bg => bestGutterX >= bg.GapLeft + 4 && bestGutterX <= bg.GapRight - 4).Max(bg => bg.BandIndex);

        var topGlyphs = new List<ArabicPdfTextNormalizer.PositionedGlyph>();
        var leftGlyphs = new List<ArabicPdfTextNormalizer.PositionedGlyph>();
        var rightGlyphs = new List<ArabicPdfTextNormalizer.PositionedGlyph>();
        var botGlyphs = new List<ArabicPdfTextNormalizer.PositionedGlyph>();

        for (int b = 0; b < rawBands.Count; b++)
        {
            var band = rawBands[b];
            bool crossesGutter = band.Any(g => g.Left < bestGutterX - 4 && g.Right > bestGutterX + 4);

            if (b < firstColBand || (b < lastColBand && crossesGutter && b == firstColBand))
            {
                topGlyphs.AddRange(band);
            }
            else if (b > lastColBand)
            {
                botGlyphs.AddRange(band);
            }
            else
            {
                foreach (var g in band)
                {
                    if ((g.Left + g.Right) * 0.5 < bestGutterX)
                        leftGlyphs.Add(g);
                    else
                        rightGlyphs.Add(g);
                }
            }
        }

        var leftLines = ClusterGlyphsIntoLines(leftGlyphs, directionMode);
        var rightLines = ClusterGlyphsIntoLines(rightGlyphs, directionMode);
        if (leftLines.Count < 3 || rightLines.Count < 3)
        {
            return (preClusteredLines ?? ClusterGlyphsIntoLines(glyphs, directionMode), false);
        }

        var topLines = ClusterGlyphsIntoLines(topGlyphs, directionMode);
        var botLines = ClusterGlyphsIntoLines(botGlyphs, directionMode);

        int rtlCount = leftLines.Count(l => l.IsRtl) + rightLines.Count(l => l.IsRtl);
        bool pageIsRtl = directionMode switch
        {
            PdfToWordDirectionMode.Rtl => true,
            PdfToWordDirectionMode.Ltr => false,
            _ => rtlCount * 2 >= (leftLines.Count + rightLines.Count)
        };

        var ordered = new List<ArabicPdfTextNormalizer.ReconstructedLine>(topLines.Count + leftLines.Count + rightLines.Count + botLines.Count);
        ordered.AddRange(topLines);
        if (pageIsRtl)
        {
            ordered.AddRange(rightLines);
            ordered.AddRange(leftLines);
        }
        else
        {
            ordered.AddRange(leftLines);
            ordered.AddRange(rightLines);
        }
        ordered.AddRange(botLines);

        return (ordered, true);
    }

    // =========================================================================
    // Table Grid Detection (Vector Rules + Borderless Columnar Alignment)
    // =========================================================================

    private sealed class DetectedTable
    {
        public required double Left { get; init; }
        public required double Right { get; init; }
        public required double TopY { get; init; }
        public required double BottomY { get; init; }
        public required List<double> ColumnEdgesX { get; init; }
        public required List<double> RowEdgesY { get; init; }
        public required bool HasVisibleBorders { get; init; }
        public required string BorderColorHex { get; init; }
        public bool IsCardGrid { get; init; }
    }

    private static List<DetectedTable> DetectTablesOnPage(
        PagePrimitives primitives,
        List<ArabicPdfTextNormalizer.ReconstructedLine> allLines,
        PdfToWordDirectionMode directionMode)
    {
        var tables = new List<DetectedTable>();

        tables.AddRange(DetectVectorTables(primitives));

        var uncoveredLines = allLines
            .Where(l => !tables.Any(t => IsVerticallyInside(l.Top, l.Bottom, t.TopY, t.BottomY)))
            .ToList();

        tables.AddRange(DetectBorderlessAlignedTables(uncoveredLines, primitives.Glyphs, primitives.PageWidth));

        uncoveredLines = allLines
            .Where(l => !tables.Any(t => IsVerticallyInside(l.Top, l.Bottom, t.TopY, t.BottomY)))
            .ToList();

        tables.AddRange(DetectMultiCardHorizontalGrids(uncoveredLines, primitives, primitives.PageWidth));

        tables.Sort(static (a, b) => a.TopY.CompareTo(b.TopY));
        return tables;
    }

    /// <summary>
    /// Detects side-by-side multi-card horizontal grids (2, 3, or 4 KPI cards, pricing tiers,
    /// or feature columns in slides/dashboards/brochures) and reconstructs each row of cards
    /// as a clean 1-row x N-column table so each card's stacked number/title/description stays intact.
    /// </summary>
    private static List<DetectedTable> DetectMultiCardHorizontalGrids(
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        PagePrimitives primitives,
        double pageWidth)
    {
        var grids = new List<DetectedTable>();
        if (lines.Count < 2)
            return grids;

        // Pass A: Detect horizontal rows of 2..4 side-by-side shaded card boxes
        var candidateBoxes = primitives.ShadedBoxes
            .Where(b => (b.Right - b.Left) >= pageWidth * 0.16 &&
                        (b.Right - b.Left) <= pageWidth * 0.48 &&
                        (b.BottomY - b.TopY) >= 48.0)
            .OrderBy(b => b.TopY)
            .ThenBy(b => b.Left)
            .ToList();

        var usedBox = new bool[candidateBoxes.Count];
        for (int i = 0; i < candidateBoxes.Count; i++)
        {
            if (usedBox[i]) continue;
            var seed = candidateBoxes[i];
            var rowBoxes = new List<ShadedBox> { seed };
            usedBox[i] = true;

            for (int j = i + 1; j < candidateBoxes.Count; j++)
            {
                if (usedBox[j]) continue;
                var cand = candidateBoxes[j];
                if (Math.Abs(cand.TopY - seed.TopY) <= 22.0 && Math.Abs(cand.BottomY - seed.BottomY) <= 22.0)
                {
                    bool disjointX = rowBoxes.All(rb => cand.Left >= rb.Right - 24.0 || cand.Right <= rb.Left + 24.0);
                    if (disjointX)
                    {
                        rowBoxes.Add(cand);
                        usedBox[j] = true;
                    }
                }
            }

            if (rowBoxes.Count is >= 2 and <= 4)
            {
                rowBoxes.Sort(static (a, b) => a.Left.CompareTo(b.Left));
                double topY = rowBoxes.Min(b => b.TopY);
                double botY = rowBoxes.Max(b => b.BottomY);

                // Verify at least 2 cards actually contain text lines
                int populatedCards = rowBoxes.Count(b =>
                    lines.Any(l => IsVerticallyInside(l.Top, l.Bottom, b.TopY, b.BottomY) &&
                                   ((l.Left + l.Right) * 0.5) >= b.Left - 4 &&
                                   ((l.Left + l.Right) * 0.5) <= b.Right + 4));

                if (populatedCards >= 2)
                {
                    var colEdges = new List<double> { rowBoxes[0].Left };
                    for (int k = 0; k < rowBoxes.Count - 1; k++)
                    {
                        colEdges.Add((rowBoxes[k].Right + rowBoxes[k + 1].Left) * 0.5);
                    }
                    colEdges.Add(rowBoxes[^1].Right);

                    grids.Add(new DetectedTable
                    {
                        Left = colEdges[0],
                        Right = colEdges[^1],
                        TopY = topY,
                        BottomY = botY,
                        ColumnEdgesX = colEdges,
                        RowEdgesY = [topY, botY],
                        HasVisibleBorders = true,
                        BorderColorHex = "CBD5E1",
                        IsCardGrid = true
                    });
                }
            }
        }

        // Pass A2: Generalized shaded header-bar + value-row form grids (e.g., 2..4 side-by-side shaded bars
        // of height 15..48pt with aligned values underneath, common in government forms, invoices & reports)
        var headerBars = primitives.ShadedBoxes
            .Where(b => (b.Right - b.Left) >= pageWidth * 0.16 &&
                        (b.Right - b.Left) <= pageWidth * 0.52 &&
                        (b.BottomY - b.TopY) >= 15.0 &&
                        (b.BottomY - b.TopY) < 48.0 &&
                        !grids.Any(g => IsVerticallyInside(b.TopY, b.BottomY, g.TopY, g.BottomY)))
            .OrderBy(b => b.TopY)
            .ThenBy(b => b.Left)
            .ToList();

        var barRows = new List<(double TopY, double BotY, List<double> ColEdges)>();
        var usedBar = new bool[headerBars.Count];
        for (int i = 0; i < headerBars.Count; i++)
        {
            if (usedBar[i]) continue;
            var seed = headerBars[i];
            var rowBars = new List<ShadedBox> { seed };
            usedBar[i] = true;

            for (int j = i + 1; j < headerBars.Count; j++)
            {
                if (usedBar[j]) continue;
                var cand = headerBars[j];
                if (Math.Abs(cand.TopY - seed.TopY) <= 6.0 && Math.Abs(cand.BottomY - seed.BottomY) <= 6.0)
                {
                    bool disjointX = rowBars.All(rb => cand.Left >= rb.Right - 4.0 || cand.Right <= rb.Left + 4.0);
                    if (disjointX)
                    {
                        rowBars.Add(cand);
                        usedBar[j] = true;
                    }
                }
            }

            if (rowBars.Count is >= 2 and <= 4)
            {
                rowBars.Sort(static (a, b) => a.Left.CompareTo(b.Left));
                double topY = rowBars.Min(b => b.TopY);
                double botY = rowBars.Max(b => b.BottomY);

                int populated = rowBars.Count(b =>
                    lines.Any(l => IsVerticallyInside(l.Top, l.Bottom, b.TopY, b.BottomY) &&
                                   ((l.Left + l.Right) * 0.5) >= b.Left - 4 &&
                                   ((l.Left + l.Right) * 0.5) <= b.Right + 4));

                if (populated >= 2)
                {
                    var cols = new List<double> { rowBars[0].Left };
                    for (int k = 0; k < rowBars.Count - 1; k++)
                        cols.Add((rowBars[k].Right + rowBars[k + 1].Left) * 0.5);
                    cols.Add(rowBars[^1].Right);
                    barRows.Add((topY, botY, cols));
                }
            }
        }

        // Group consecutive aligned shaded-bar rows (including their unshaded value lines below each bar) into one clean table
        int brIdx = 0;
        while (brIdx < barRows.Count)
        {
            var firstBar = barRows[brIdx];
            var colEdges = firstBar.ColEdges;
            var rowEdges = new List<double> { firstBar.TopY, firstBar.BotY };

            int endIdx = brIdx;
            while (endIdx + 1 < barRows.Count)
            {
                var nextBar = barRows[endIdx + 1];
                bool sameCols = nextBar.ColEdges.Count == colEdges.Count &&
                                Enumerable.Range(0, colEdges.Count).All(c => Math.Abs(nextBar.ColEdges[c] - colEdges[c]) <= 14.0);
                double gapToNextBar = nextBar.TopY - barRows[endIdx].BotY;

                if (sameCols && gapToNextBar >= 2.0 && gapToNextBar <= 65.0)
                {
                    // Value row sits between current bar bottom and next bar top
                    if (gapToNextBar >= 10.0)
                        rowEdges.Add(nextBar.TopY);
                    rowEdges.Add(nextBar.BotY);
                    endIdx++;
                }
                else
                {
                    break;
                }
            }

            // Include trailing value line directly below the last shaded bar row (within 36pt)
            double lastBarBot = barRows[endIdx].BotY;
            var trailingValLines = lines
                .Where(l => l.Top >= lastBarBot - 1.0 && l.Top <= lastBarBot + 36.0 &&
                            l.Left >= colEdges[0] - 8.0 && l.Right <= colEdges[^1] + 8.0 &&
                            !primitives.ShadedBoxes.Any(sb => IsVerticallyInside(l.Top, l.Bottom, sb.TopY, sb.BottomY)))
                .ToList();

            if (trailingValLines.Count > 0)
            {
                double valBot = trailingValLines.Max(l => l.Bottom) + 4.0;
                if (valBot > rowEdges[^1] + 6.0)
                    rowEdges.Add(valBot);
            }

            grids.Add(new DetectedTable
            {
                Left = colEdges[0],
                Right = colEdges[^1],
                TopY = rowEdges[0],
                BottomY = rowEdges[^1],
                ColumnEdgesX = colEdges,
                RowEdgesY = rowEdges,
                HasVisibleBorders = false,
                BorderColorHex = "E2E8F0",
                IsCardGrid = false
            });

            brIdx = endIdx + 1;
        }

        // Pass B: Detect borderless 2..4-row multi-column KPI/card bands (e.g. 3 KPI numbers above 3 labels)
        var remaining = lines
            .Where(l => !grids.Any(g => IsVerticallyInside(l.Top, l.Bottom, g.TopY, g.BottomY)))
            .OrderBy(l => l.Top)
            .ToList();

        var lineSegments = new List<(ArabicPdfTextNormalizer.ReconstructedLine Line, int SegCount)>(remaining.Count);
        foreach (var line in remaining)
        {
            var lg = primitives.Glyphs
                .Where(g => !string.IsNullOrWhiteSpace(g.Text) &&
                            !ArabicPdfTextNormalizer.IsPureTashkeelGlyph(g.Text) &&
                            g.Bottom >= line.Top - 2.0 && g.Top <= line.Bottom + 2.0)
                .OrderBy(g => g.Left)
                .ToList();

            int segs = 0;
            double prevR = double.MinValue;
            foreach (var g in lg)
            {
                if (segs == 0 || g.Left - prevR >= Math.Max(28.0, line.DominantFontSize * 2.0))
                    segs++;
                if (g.Right > prevR) prevR = g.Right;
            }
            lineSegments.Add((line, segs));
        }

        int idx = 0;
        while (idx < lineSegments.Count)
        {
            if (lineSegments[idx].SegCount < 2)
            {
                idx++;
                continue;
            }

            int start = idx;
            int end = idx;
            while (end + 1 < lineSegments.Count &&
                   lineSegments[end + 1].SegCount >= 2 &&
                   lineSegments[end + 1].Line.Top - lineSegments[end].Line.Bottom <= 48.0 &&
                   (end - start + 1) < 4)
            {
                end++;
            }

            int rowCount = end - start + 1;
            if (rowCount >= 2)
            {
                var bandLines = lineSegments.Skip(start).Take(rowCount).Select(x => x.Line).ToList();
                double minLeft = bandLines.Min(l => l.Left);
                double maxRight = bandLines.Max(l => l.Right);
                double topY = bandLines[0].Top - 4.0;
                double botY = bandLines[^1].Bottom + 4.0;

                var colEdges = InferColumnsFromGlyphGaps(primitives.Glyphs, minLeft, maxRight, topY, botY);
                int numCols = colEdges.Count - 1;
                double minFs = bandLines.Min(l => l.DominantFontSize);
                double maxFs = bandLines.Max(l => l.DominantFontSize);

                // Accept 3..4 column grids directly, or 2-column KPI cards with distinct header/value font size
                bool isValidCardGrid =
                    (numCols is >= 3 and <= 4) ||
                    (numCols == 2 && rowCount <= 3 && maxFs >= minFs * 1.22);

                if (isValidCardGrid)
                {
                    grids.Add(new DetectedTable
                    {
                        Left = colEdges[0],
                        Right = colEdges[^1],
                        TopY = topY,
                        BottomY = botY,
                        ColumnEdgesX = colEdges,
                        RowEdgesY = [topY, botY],
                        HasVisibleBorders = true,
                        BorderColorHex = "E2E8F0",
                        IsCardGrid = true
                    });
                }
            }

            idx = end + 1;
        }

        return grids;
    }

    private static List<DetectedTable> DetectVectorTables(PagePrimitives primitives)
    {
        var detected = new List<DetectedTable>();
        if (primitives.HorizontalRules.Count < 2)
            return detected;

        var hBands = MergeHorizontalRules(primitives.HorizontalRules);
        if (hBands.Count < 2)
            return detected;

        var usedBands = new bool[hBands.Count];

        for (int i = 0; i < hBands.Count; i++)
        {
            if (usedBands[i]) continue;
            var seed = hBands[i];
            if (seed.Right - seed.Left < 80) continue;

            var group = new List<HorizontalRule> { seed };
            usedBands[i] = true;

            bool groupHasVerticalBridges = false;
            for (int j = i + 1; j < hBands.Count; j++)
            {
                if (usedBands[j]) continue;
                var cand = hBands[j];

                bool sameLeft = Math.Abs(cand.Left - seed.Left) <= 18.0;
                bool sameRight = Math.Abs(cand.Right - seed.Right) <= 18.0;
                double prevY = group[^1].Y;
                double gapY = cand.Y - prevY;
                bool gapReasonable = gapY <= 140.0 && gapY >= 8.0;

                if (!sameLeft || !sameRight || !gapReasonable)
                    continue;

                // Universal Connected-Component rule (Camelot/Tabula):
                // Check if vertical border segments actually bridge [prevY .. cand.Y]
                bool bridgedByVertical = primitives.VerticalRules.Any(v =>
                    v.X >= seed.Left - 6.0 && v.X <= seed.Right + 6.0 &&
                    v.TopY <= prevY + 4.5 && v.BottomY >= cand.Y - 4.5);

                if (bridgedByVertical)
                {
                    groupHasVerticalBridges = true;
                    group.Add(cand);
                    usedBands[j] = true;
                }
                else
                {
                    // If this table already has vertical borders, an unbridged gap means a SEPARATE table below!
                    if (groupHasVerticalBridges)
                        break;

                    // Also do not bridge across a standalone shaded section banner between two separate tables
                    bool hasBannerBetween = primitives.ShadedBoxes.Any(sb =>
                        sb.TopY >= prevY + 1.0 && sb.BottomY <= cand.Y - 1.0 &&
                        (sb.Right - sb.Left) < (seed.Right - seed.Left) * 0.72);
                    if (hasBannerBetween)
                        break;

                    // Check if any vertical rule starts at cand.Y (meaning cand is the top of a new bordered table)
                    bool candStartsNewBorderedTable = primitives.VerticalRules.Any(v =>
                        v.X >= cand.Left - 6.0 && v.X <= cand.Right + 6.0 &&
                        Math.Abs(v.TopY - cand.Y) <= 4.5 && v.BottomY > cand.Y + 8.0);
                    if (candStartsNewBorderedTable)
                        break;

                    group.Add(cand);
                    usedBands[j] = true;
                }
            }

            if (group.Count < 2)
                continue;

            double tableLeft = group.Min(r => r.Left);
            double tableRight = group.Max(r => r.Right);
            double tableTop = group[0].Y;
            double tableBottom = group[^1].Y;

            if (tableBottom - tableTop < 14.0)
                continue;

            var vXs = primitives.VerticalRules
                .Where(v => v.X >= tableLeft - 4 && v.X <= tableRight + 4 &&
                            v.BottomY >= tableTop + 4 && v.TopY <= tableBottom - 4 &&
                            Math.Min(v.BottomY, tableBottom) - Math.Max(v.TopY, tableTop) >= (tableBottom - tableTop) * 0.25)
                .Select(v => v.X)
                .ToList();

            var colEdges = SnapCoordinates(vXs, tolerance: 4.5);

            if (colEdges.Count == 0 || Math.Abs(colEdges[0] - tableLeft) > 10.0)
                colEdges.Insert(0, tableLeft);
            if (Math.Abs(colEdges[^1] - tableRight) > 10.0)
                colEdges.Add(tableRight);

            if (colEdges.Count < 3 && group.Count >= 3)
            {
                var inferredCols = InferColumnsFromGlyphGaps(primitives.Glyphs, tableLeft, tableRight, tableTop, tableBottom);
                if (inferredCols.Count >= 3)
                {
                    colEdges = inferredCols;
                }
            }

            if (colEdges.Count >= 3)
            {
                var rowEdges = group.Select(g => g.Y).ToList();

                bool hasTextInside = primitives.Glyphs.Any(g =>
                {
                    double cx = (g.Left + g.Right) * 0.5;
                    double cy = (g.Top + g.Bottom) * 0.5;
                    return cx >= tableLeft - 2 && cx <= tableRight + 2 && cy >= tableTop - 2 && cy <= tableBottom + 2;
                });

                if (hasTextInside)
                {
                    rowEdges = RefineRowEdgesWithTextRows(primitives.Glyphs, tableLeft, tableRight, rowEdges);

                    detected.Add(new DetectedTable
                    {
                        Left = colEdges[0],
                        Right = colEdges[^1],
                        TopY = rowEdges[0],
                        BottomY = rowEdges[^1],
                        ColumnEdgesX = colEdges,
                        RowEdgesY = rowEdges,
                        HasVisibleBorders = true,
                        BorderColorHex = group[0].ColorHex is "FFFFFF" ? "CBD5E1" : group[0].ColorHex
                    });
                }
            }
        }

        return detected;
    }

    private static List<HorizontalRule> MergeHorizontalRules(List<HorizontalRule> raw)
    {
        var sorted = raw.OrderBy(r => r.Y).ThenBy(r => r.Left).ToList();
        var merged = new List<HorizontalRule>();

        foreach (var r in sorted)
        {
            if (merged.Count > 0 &&
                Math.Abs(merged[^1].Y - r.Y) <= 2.5 &&
                r.Left <= merged[^1].Right + 8.0)
            {
                var prev = merged[^1];
                merged[^1] = new HorizontalRule(
                    Math.Min(prev.Left, r.Left),
                    Math.Max(prev.Right, r.Right),
                    (prev.Y + r.Y) * 0.5,
                    prev.ColorHex);
            }
            else
            {
                merged.Add(r);
            }
        }

        return merged;
    }

    private static List<double> SnapCoordinates(IEnumerable<double> coords, double tolerance)
    {
        var sorted = coords.OrderBy(x => x).ToList();
        var snapped = new List<double>();

        foreach (double val in sorted)
        {
            if (snapped.Count == 0 || val - snapped[^1] > tolerance)
            {
                snapped.Add(val);
            }
            else
            {
                snapped[^1] = (snapped[^1] + val) * 0.5;
            }
        }

        return snapped;
    }

    private static List<double> InferColumnsFromGlyphGaps(
        List<ArabicPdfTextNormalizer.PositionedGlyph> glyphs,
        double left,
        double right,
        double topY,
        double bottomY)
    {
        var regionGlyphs = glyphs
            .Where(g => !string.IsNullOrWhiteSpace(g.Text) &&
                        g.Left >= left - 3 && g.Right <= right + 3 &&
                        g.Top >= topY - 3 && g.Bottom <= bottomY + 3)
            .ToList();

        if (regionGlyphs.Count < 4)
            return [left, right];

        int widthBins = Math.Max(20, (int)Math.Ceiling(right - left));
        var occupied = new int[widthBins];

        foreach (var g in regionGlyphs)
        {
            int startBin = Math.Clamp((int)Math.Floor(g.Left - left), 0, widthBins - 1);
            int endBin = Math.Clamp((int)Math.Ceiling(g.Right - left), 0, widthBins - 1);
            for (int b = startBin; b <= endBin; b++)
                occupied[b]++;
        }

        var edges = new List<double> { left };
        int bin = 6;
        while (bin < widthBins - 6)
        {
            if (occupied[bin] == 0)
            {
                int gapStart = bin;
                while (bin < widthBins - 6 && occupied[bin] == 0)
                    bin++;
                int gapEnd = bin - 1;
                int gapWidth = gapEnd - gapStart + 1;

                if (gapWidth >= 14)
                {
                    double splitX = left + (gapStart + gapEnd) * 0.5;
                    if (splitX - edges[^1] >= 28 && right - splitX >= 28)
                    {
                        edges.Add(splitX);
                    }
                }
            }
            else
            {
                bin++;
            }
        }

        edges.Add(right);
        return edges;
    }

    private static List<double> RefineRowEdgesWithTextRows(
        List<ArabicPdfTextNormalizer.PositionedGlyph> glyphs,
        double left,
        double right,
        List<double> baseRowEdges)
    {
        var refined = new List<double> { baseRowEdges[0] };

        for (int r = 0; r < baseRowEdges.Count - 1; r++)
        {
            double rTop = baseRowEdges[r];
            double rBot = baseRowEdges[r + 1];

            if (rBot - rTop >= 34.0)
            {
                var bandGlyphs = glyphs
                    .Where(g => !string.IsNullOrWhiteSpace(g.Text) &&
                                g.Left >= left - 2 && g.Right <= right + 2 &&
                                (g.Top + g.Bottom) * 0.5 >= rTop &&
                                (g.Top + g.Bottom) * 0.5 <= rBot)
                    .OrderBy(g => g.Top)
                    .ToList();

                var yBands = new List<(double Top, double Bottom, double MinX, double MaxX)>();
                foreach (var g in bandGlyphs)
                {
                    if (yBands.Count > 0 && g.Top <= yBands[^1].Bottom + 2.0)
                    {
                        var last = yBands[^1];
                        yBands[^1] = (Math.Min(last.Top, g.Top), Math.Max(last.Bottom, g.Bottom), Math.Min(last.MinX, g.Left), Math.Max(last.MaxX, g.Right));
                    }
                    else
                    {
                        yBands.Add((g.Top, g.Bottom, g.Left, g.Right));
                    }
                }

                if (yBands.Count >= 2 && yBands.All(b => (b.MaxX - b.MinX) >= (right - left) * 0.45))
                {
                    for (int k = 0; k < yBands.Count - 1; k++)
                    {
                        double midY = (yBands[k].Bottom + yBands[k + 1].Top) * 0.5;
                        if (midY - refined[^1] >= 10.0 && rBot - midY >= 10.0)
                        {
                            refined.Add(midY);
                        }
                    }
                }
            }

            refined.Add(rBot);
        }

        return refined;
    }

    private static List<DetectedTable> DetectBorderlessAlignedTables(
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        List<ArabicPdfTextNormalizer.PositionedGlyph> allGlyphs,
        double pageWidth)
    {
        var result = new List<DetectedTable>();
        if (lines.Count < 3)
            return result;

        var rowCandidates = new List<(ArabicPdfTextNormalizer.ReconstructedLine Line, List<(double Left, double Right)> Cells)>();
        foreach (var line in lines)
        {
            var lineGlyphs = allGlyphs
                .Where(g => !string.IsNullOrWhiteSpace(g.Text) &&
                            g.Bottom >= line.Top - 2.0 && g.Top <= line.Bottom + 2.0)
                .OrderBy(g => g.Left)
                .ToList();

            var cells = new List<(double Left, double Right)>();
            foreach (var g in lineGlyphs)
            {
                if (cells.Count > 0 && g.Left - cells[^1].Right < Math.Max(26.0, line.DominantFontSize * 2.2))
                {
                    cells[^1] = (cells[^1].Left, Math.Max(cells[^1].Right, g.Right));
                }
                else
                {
                    cells.Add((g.Left, g.Right));
                }
            }

            // Require concise tabular cells (avoid false positives on 2-column prose articles)
            if (cells.Count >= 2 &&
                cells.All(c => (c.Right - c.Left) <= pageWidth * 0.42) &&
                CountWords(line.PlainText) <= cells.Count * 5)
            {
                rowCandidates.Add((line, cells));
            }
            else
            {
                rowCandidates.Add((line, new List<(double Left, double Right)>()));
            }
        }

        int i = 0;
        while (i < rowCandidates.Count)
        {
            if (rowCandidates[i].Cells.Count < 2)
            {
                i++;
                continue;
            }

            int start = i;
            int end = i;
            while (end + 1 < rowCandidates.Count &&
                   rowCandidates[end + 1].Cells.Count >= 2 &&
                   rowCandidates[end + 1].Line.Top - rowCandidates[end].Line.Bottom <= 28.0)
            {
                end++;
            }

            if (end - start + 1 >= 3)
            {
                double minLeft = rowCandidates.Skip(start).Take(end - start + 1).Min(r => r.Line.Left);
                double maxRight = rowCandidates.Skip(start).Take(end - start + 1).Max(r => r.Line.Right);
                double topY = rowCandidates[start].Line.Top - 2.0;
                double botY = rowCandidates[end].Line.Bottom + 2.0;

                var colEdges = InferColumnsFromGlyphGaps(allGlyphs, minLeft, maxRight, topY, botY);
                if (colEdges.Count >= 3)
                {
                    var rowEdges = new List<double> { topY };
                    for (int k = start; k < end; k++)
                    {
                        rowEdges.Add((rowCandidates[k].Line.Bottom + rowCandidates[k + 1].Line.Top) * 0.5);
                    }
                    rowEdges.Add(botY);

                    result.Add(new DetectedTable
                    {
                        Left = colEdges[0],
                        Right = colEdges[^1],
                        TopY = topY,
                        BottomY = botY,
                        ColumnEdgesX = colEdges,
                        RowEdgesY = rowEdges,
                        HasVisibleBorders = false,
                        BorderColorHex = "E2E8F0"
                    });
                }
            }

            i = end + 1;
        }

        return result;
    }

    private static bool IsVerticallyInside(double top, double bottom, double regionTop, double regionBottom)
    {
        double mid = (top + bottom) * 0.5;
        return mid >= regionTop - 2.0 && mid <= regionBottom + 2.0;
    }

    // =========================================================================
    // Page Margins & Flowing Editable Mode Reconstruction
    // =========================================================================

    private readonly record struct PageMargins(double Left, double Right, double Top, double Bottom);

    private static PageMargins EstimatePageMargins(
        double pageW,
        double pageH,
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        List<ExtractedImageElement> images)
    {
        if (lines.Count == 0 && images.Count == 0)
            return new PageMargins(54, 54, 54, 54);

        double minLeft = double.MaxValue;
        double maxRight = double.MinValue;
        double minTop = double.MaxValue;
        double maxBottom = double.MinValue;

        foreach (var l in lines)
        {
            if (l.Left < minLeft) minLeft = l.Left;
            if (l.Right > maxRight) maxRight = l.Right;
            if (l.Top < minTop) minTop = l.Top;
            if (l.Bottom > maxBottom) maxBottom = l.Bottom;
        }

        foreach (var img in images)
        {
            if (img.IsBackground) continue;
            if (img.Left < minLeft) minLeft = img.Left;
            if (img.Right > maxRight) maxRight = img.Right;
            if (img.TopY < minTop) minTop = img.TopY;
            if (img.BottomY > maxBottom) maxBottom = img.BottomY;
        }

        double mLeft = Math.Clamp(minLeft, 24.0, Math.Min(108.0, pageW * 0.22));
        double mRight = Math.Clamp(pageW - maxRight, 24.0, Math.Min(108.0, pageW * 0.22));
        double mTop = Math.Clamp(minTop, 24.0, Math.Min(108.0, pageH * 0.18));
        double mBottom = Math.Clamp(pageH - maxBottom, 24.0, Math.Min(108.0, pageH * 0.18));

        return new PageMargins(mLeft, mRight, mTop, mBottom);
    }

    private abstract class FlowItem
    {
        public required double TopY { get; init; }
        public required double BottomY { get; init; }
        public int SequenceOrder { get; init; }
    }

    private sealed class ParagraphFlowItem : FlowItem
    {
        public required List<ArabicPdfTextNormalizer.ReconstructedLine> Lines { get; init; }
    }

    private sealed class TableFlowItem : FlowItem
    {
        public required DetectedTable Table { get; init; }
    }

    private sealed class ImageFlowItem : FlowItem
    {
        public required ExtractedImageElement Image { get; init; }
    }

    private static void EmitFlowingEditablePage(
        MainDocumentPart mainPart,
        Body body,
        double pageW,
        double pageH,
        PageMargins margins,
        PagePrimitives primitives,
        List<ArabicPdfTextNormalizer.ReconstructedLine> allLines,
        PdfToWordOptions options,
        ref uint drawingIdCounter,
        ref int exportedParagraphs,
        ref int exportedTables,
        ref int exportedImages)
    {
        var tables = options.DetectTables
            ? DetectTablesOnPage(primitives, allLines, options.DirectionMode)
            : new List<DetectedTable>();

        var nonTableGlyphs = new List<ArabicPdfTextNormalizer.PositionedGlyph>(primitives.Glyphs.Count);
        foreach (var g in primitives.Glyphs)
        {
            double cx = (g.Left + g.Right) * 0.5;
            double cy = (g.Top + g.Bottom) * 0.5;
            bool inTable = false;

            foreach (var t in tables)
            {
                if (cx >= t.Left - 3.0 && cx <= t.Right + 3.0 &&
                    cy >= t.TopY - 3.0 && cy <= t.BottomY + 3.0)
                {
                    inTable = true;
                    break;
                }
            }

            if (!inTable)
            {
                nonTableGlyphs.Add(g);
            }
        }

        var (orderedBodyLines, isTwoColumnReordered) = ClusterBodyGlyphsWithColumnDetection(
            nonTableGlyphs,
            tables.Count > 0 ? null : allLines,
            pageW,
            options.DirectionMode);

        double bodyFontSize = EstimateBodyFontSize(orderedBodyLines);
        var paragraphGroups = MergeLinesIntoParagraphs(orderedBodyLines, pageW, margins, bodyFontSize);

        // Standalone horizontal divider rules (not part of any detected table)
        double contentWidth = Math.Max(100.0, pageW - margins.Left - margins.Right);
        var dividerRules = MergeHorizontalRules(primitives.HorizontalRules)
            .Where(r => (r.Right - r.Left) >= contentWidth * 0.50 &&
                        !tables.Any(t => r.Y >= t.TopY - 4.0 && r.Y <= t.BottomY + 4.0))
            .ToList();

        var flowItems = new List<FlowItem>();
        int seq = 0;

        foreach (var pg in paragraphGroups)
        {
            flowItems.Add(new ParagraphFlowItem
            {
                TopY = pg[0].Top,
                BottomY = pg[^1].Bottom,
                SequenceOrder = seq++,
                Lines = pg
            });
        }

        foreach (var tbl in tables)
        {
            flowItems.Add(new TableFlowItem
            {
                TopY = tbl.TopY,
                BottomY = tbl.BottomY,
                SequenceOrder = seq++,
                Table = tbl
            });
        }

        // Emit full-page background image or solid colored page background (e.g., dark cover / back-cover)
        // as behind-text anchored drawings so white/light overlay text renders cleanly on top!
        bool hasFullPageBgImage = false;
        var anchoredFloatingImages = new List<ExtractedImageElement>();
        var inlineImages = new List<ExtractedImageElement>();

        if (options.IncludeImages)
        {
            foreach (var img in primitives.Images)
            {
                if (img.IsBackground)
                {
                    hasFullPageBgImage = true;
                    anchoredFloatingImages.Add(img);
                }
                else
                {
                    // If an image sits horizontally beside text lines in the exact same Y-band
                    // (e.g. cover page logo on the right alongside agency name on the left),
                    // anchor it behind text at its exact X/Y instead of pushing text down inline!
                    bool sharesYBandWithSideText = orderedBodyLines.Any(l =>
                        l.Bottom >= img.TopY + 4 && l.Top <= img.BottomY - 4 &&
                        (l.Right <= img.Left + 8 || l.Left >= img.Right - 8));

                    if (sharesYBandWithSideText)
                        anchoredFloatingImages.Add(img);
                    else
                        inlineImages.Add(img);
                }
            }
        }

        if (!hasFullPageBgImage && !string.IsNullOrEmpty(primitives.PageBackgroundHex))
        {
            var bgElem = new ExtractedImageElement
            {
                PngBytes = CreateSolidColorPng(primitives.PageBackgroundHex),
                Left = 0,
                Right = pageW,
                TopY = 0,
                BottomY = pageH,
                IsBackground = true
            };
            body.AppendChild(CreateAnchoredImageParagraph(mainPart, bgElem, ref drawingIdCounter));
        }

        foreach (var bgImg in anchoredFloatingImages)
        {
            body.AppendChild(CreateAnchoredImageParagraph(mainPart, bgImg, ref drawingIdCounter));
            exportedImages++;
        }

        if (options.IncludeImages)
        {
            foreach (var img in inlineImages)
            {
                flowItems.Add(new ImageFlowItem
                {
                    TopY = img.TopY,
                    BottomY = img.BottomY,
                    SequenceOrder = seq++,
                    Image = img
                });
            }
        }

        // Keep 2-column paragraph sequence intact when 2-column reordering was applied; otherwise sort strictly by TopY
        if (!isTwoColumnReordered)
        {
            flowItems.Sort(static (a, b) => a.TopY.CompareTo(b.TopY));
        }

        bool pageHasBackdrop = hasFullPageBgImage ||
                               (!string.IsNullOrEmpty(primitives.PageBackgroundHex) && IsDarkColorHex(primitives.PageBackgroundHex));

        double prevBottomY = margins.Top;

        foreach (var item in flowItems)
        {
            double verticalGapPt = Math.Max(0, item.TopY - prevBottomY);
            prevBottomY = Math.Max(prevBottomY, item.BottomY);

            switch (item)
            {
                case ParagraphFlowItem pItem:
                {
                    // Check if a standalone horizontal divider line sits directly under this paragraph
                    string? dividerHex = null;
                    double pBottom = pItem.Lines[^1].Bottom;
                    foreach (var dr in dividerRules)
                    {
                        if (dr.Y >= pBottom - 1.0 && dr.Y <= pBottom + 14.0)
                        {
                            dividerHex = dr.ColorHex is "FFFFFF" ? "CBD5E1" : dr.ColorHex;
                            break;
                        }
                    }

                    bool overBackdrop = pageHasBackdrop ||
                                        pItem.Lines.Any(l => IsLineOverBackgroundImage(l, anchoredFloatingImages));

                    var para = BuildFlowingParagraph(
                        mainPart,
                        pItem.Lines,
                        pageW,
                        margins,
                        bodyFontSize,
                        verticalGapPt,
                        primitives.Hyperlinks,
                        primitives.ShadedBoxes,
                        dividerHex,
                        overBackdrop);
                    body.AppendChild(para);
                    exportedParagraphs++;
                    break;
                }

                case TableFlowItem tItem:
                {
                    var wordTable = BuildOpenXmlTable(
                        tItem.Table,
                        primitives,
                        options.DirectionMode,
                        contentWidth);
                    body.AppendChild(wordTable);
                    exportedTables++;
                    break;
                }

                case ImageFlowItem iItem:
                {
                    double drawW = Math.Min(iItem.Image.Width, contentWidth);
                    double scale = drawW / Math.Max(1.0, iItem.Image.Width);
                    double drawH = Math.Min(iItem.Image.Height * scale, pageH - margins.Top - margins.Bottom);

                    bool isCentered = Math.Abs((iItem.Image.Left - margins.Left) - ((pageW - margins.Right) - iItem.Image.Right)) <= 24.0;
                    var imgPara = CreateInlineImageParagraph(
                        mainPart,
                        iItem.Image.PngBytes,
                        drawW,
                        drawH,
                        ref drawingIdCounter,
                        centerAlign: isCentered);
                    body.AppendChild(imgPara);
                    exportedImages++;
                    break;
                }
            }
        }
    }

    private static double EstimateBodyFontSize(List<ArabicPdfTextNormalizer.ReconstructedLine> lines)
    {
        if (lines.Count == 0) return 11.0;

        var buckets = new Dictionary<double, int>();
        foreach (var l in lines)
        {
            double rounded = Math.Round(l.DominantFontSize * 2.0) / 2.0;
            buckets[rounded] = buckets.GetValueOrDefault(rounded) + l.PlainText.Length;
        }

        return buckets.OrderByDescending(kv => kv.Value).First().Key;
    }

    private static List<List<ArabicPdfTextNormalizer.ReconstructedLine>> MergeLinesIntoParagraphs(
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        double pageW,
        PageMargins margins,
        double bodyFontSize)
    {
        var paragraphs = new List<List<ArabicPdfTextNormalizer.ReconstructedLine>>();
        if (lines.Count == 0)
            return paragraphs;

        double contentLeft = margins.Left;
        double contentRight = pageW - margins.Right;
        double contentWidth = Math.Max(100.0, contentRight - contentLeft);

        var current = new List<ArabicPdfTextNormalizer.ReconstructedLine> { lines[0] };

        for (int i = 1; i < lines.Count; i++)
        {
            var prev = current[^1];
            var next = lines[i];

            bool shouldMerge = ShouldMergeConsecutiveLines(prev, next, contentLeft, contentRight, contentWidth, bodyFontSize);
            if (shouldMerge)
            {
                current.Add(next);
            }
            else
            {
                paragraphs.Add(current);
                current = [next];
            }
        }

        paragraphs.Add(current);
        return paragraphs;
    }

    private static bool ShouldMergeConsecutiveLines(
        ArabicPdfTextNormalizer.ReconstructedLine prev,
        ArabicPdfTextNormalizer.ReconstructedLine next,
        double contentLeft,
        double contentRight,
        double contentWidth,
        double bodyFontSize)
    {
        if (prev.IsRtl != next.IsRtl)
            return false;

        if (prev.DominantFontSize >= bodyFontSize * 1.18 || next.DominantFontSize >= bodyFontSize * 1.18)
            return false;

        if (Math.Abs(prev.DominantFontSize - next.DominantFontSize) > 1.0 || prev.DominantBold != next.DominantBold)
            return false;

        double lineHeight = Math.Max(8.0, prev.DominantFontSize * 1.2);
        double verticalGap = next.Top - prev.Bottom;
        if (verticalGap < -lineHeight * 0.4 || verticalGap > lineHeight * 0.85)
            return false;

        if (BulletListRegex.IsMatch(next.PlainText))
            return false;

        if (TocLeaderRunRegex.IsMatch(prev.PlainText) || TocLeaderRunRegex.IsMatch(next.PlainText))
            return false;

        if (IsLineCentered(prev, contentLeft, contentRight) || IsLineCentered(next, contentLeft, contentRight))
            return false;

        // If 2-column lines have completely disjoint horizontal spans, never merge across columns!
        if (prev.Right < next.Left - 8.0 || next.Right < prev.Left - 8.0)
            return false;

        // If the previous line ended a sentence with a period and did NOT fill the full width
        // (e.g., separate bullet/step items whose bullet icons were tiny images), start a new paragraph!
        string prevTrimmed = prev.PlainText.TrimEnd();
        if (prevTrimmed.EndsWith('.') || prevTrimmed.EndsWith('؟') || prevTrimmed.EndsWith('!'))
        {
            double remainingMargin = prev.IsRtl
                ? (prev.Left - contentLeft)
                : (contentRight - prev.Right);
            if (remainingMargin > contentWidth * 0.12)
                return false;
        }

        double localLeft = Math.Min(prev.Left, next.Left);
        double localRight = Math.Max(prev.Right, next.Right);
        double localSpan = Math.Max(contentWidth * 0.35, localRight - localLeft);

        if (prev.IsRtl)
        {
            double distFromLeftEdge = prev.Left - localLeft;
            if (distFromLeftEdge > localSpan * 0.25)
                return false;
        }
        else
        {
            double distFromRightEdge = localRight - prev.Right;
            if (distFromRightEdge > localSpan * 0.25)
                return false;
        }

        if (prev.PlainText.EndsWith(':') || prev.PlainText.EndsWith("：", StringComparison.Ordinal))
            return false;

        return true;
    }

    private static bool IsLineCentered(
        ArabicPdfTextNormalizer.ReconstructedLine line,
        double contentLeft,
        double contentRight)
    {
        double leftSpace = line.Left - contentLeft;
        double rightSpace = contentRight - line.Right;
        double contentW = contentRight - contentLeft;

        return leftSpace >= 28.0 &&
               rightSpace >= 28.0 &&
               (line.Right - line.Left) <= contentW * 0.82 &&
               Math.Abs(leftSpace - rightSpace) <= 22.0;
    }

    private static bool IsLineEndAligned(
        ArabicPdfTextNormalizer.ReconstructedLine line,
        double contentLeft,
        double contentRight)
    {
        double leftSpace = line.Left - contentLeft;
        double rightSpace = contentRight - line.Right;
        double contentW = Math.Max(1.0, contentRight - contentLeft);
        double lineW = line.Right - line.Left;

        if (lineW > contentW * 0.65)
            return false;

        return line.IsRtl
            ? (leftSpace <= 32.0 && rightSpace >= 64.0)
            : (rightSpace <= 32.0 && leftSpace >= 64.0);
    }

    private static Paragraph BuildFlowingParagraph(
        MainDocumentPart mainPart,
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        double pageW,
        PageMargins margins,
        double bodyFontSize,
        double verticalGapBeforePt,
        List<ExtractedHyperlink> pageHyperlinks,
        List<ShadedBox> shadedBoxes,
        string? bottomDividerHex,
        bool overBackdropImage = false)
    {
        var first = lines[0];
        bool isRtl = first.IsRtl;
        double contentLeft = margins.Left;
        double contentRight = pageW - margins.Right;
        double contentWidth = Math.Max(100.0, contentRight - contentLeft);

        // Detect Table-of-Contents leader lines (e.g. "مقدمة عن الخدمة ________ 2")
        // and emit a crisp Word Tab Stop with Underscore/Dot leader so it never wraps or overflows!
        if (lines.Count == 1 && TocLeaderRunRegex.IsMatch(first.PlainText))
        {
            var tocPara = TryBuildTocLeaderParagraph(first, contentWidth, verticalGapBeforePt, isRtl);
            if (tocPara != null)
                return tocPara;
        }

        string? styleId = null;
        if (lines.Count <= 2)
        {
            if (first.DominantFontSize >= bodyFontSize * 1.55 && first.DominantFontSize >= 15.0)
                styleId = "Heading1";
            else if (first.DominantFontSize >= bodyFontSize * 1.28 && first.DominantFontSize >= 13.0)
                styleId = "Heading2";
            else if (first.DominantFontSize >= bodyFontSize * 1.14 && first.DominantBold)
                styleId = "Heading3";
        }

        bool centered = lines.Count <= 2 && IsLineCentered(first, contentLeft, contentRight);
        bool endAligned = !centered && lines.Count <= 2 && IsLineEndAligned(first, contentLeft, contentRight);
        bool justified = !centered && !endAligned && lines.Count >= 2 && IsParagraphJustified(lines, contentLeft, contentRight);

        var pPr = new ParagraphProperties();
        if (styleId != null)
        {
            pPr.AppendChild(new ParagraphStyleId { Val = styleId });
        }

        if (isRtl)
        {
            pPr.AppendChild(new BiDi());
        }

        var jcVal = centered
            ? JustificationValues.Center
            : (endAligned
                ? JustificationValues.End
                : (justified ? JustificationValues.Both : JustificationValues.Start));
        pPr.AppendChild(new Justification { Val = jcVal });

        int beforeTwips = (int)Math.Clamp(Math.Round(Math.Max(0, verticalGapBeforePt - 2.0) * TwipsPerPoint), 0, 4800);
        int lineSpacing240 = 240;
        if (lines.Count >= 2)
        {
            double avgStep = 0;
            for (int k = 1; k < lines.Count; k++)
            {
                avgStep += Math.Max(lines[k - 1].DominantFontSize, lines[k].Bottom - lines[k - 1].Bottom);
            }
            avgStep /= (lines.Count - 1);
            double ratio = avgStep / Math.Max(8.0, first.DominantFontSize * 1.15);
            lineSpacing240 = (int)Math.Clamp(Math.Round(ratio * 240.0), 220, 340);
        }
        pPr.AppendChild(new SpacingBetweenLines
        {
            Before = beforeTwips.ToString(CultureInfo.InvariantCulture),
            After = "40",
            Line = lineSpacing240.ToString(CultureInfo.InvariantCulture),
            LineRule = LineSpacingRuleValues.Auto
        });

        string? paraFillHex = FindParagraphBackgroundHex(shadedBoxes, lines, pageW);
        bool hasDarkBg = overBackdropImage || (!string.IsNullOrEmpty(paraFillHex) && IsDarkColorHex(paraFillHex));
        if (!string.IsNullOrEmpty(paraFillHex))
        {
            pPr.AppendChild(new DocumentFormat.OpenXml.Wordprocessing.Shading
            {
                Val = ShadingPatternValues.Clear,
                Color = "auto",
                Fill = paraFillHex
            });
        }

        if (!string.IsNullOrEmpty(bottomDividerHex))
        {
            pPr.AppendChild(new ParagraphBorders(
                new BottomBorder
                {
                    Val = BorderValues.Single,
                    Color = bottomDividerHex,
                    Size = 6,
                    Space = 4
                }));
        }

        if (!centered && !endAligned)
        {
            double startIndentPt = isRtl
                ? Math.Max(0, contentRight - lines.Max(l => l.Right))
                : Math.Max(0, lines.Min(l => l.Left) - contentLeft);

            if (startIndentPt >= 14.0 && startIndentPt <= 180.0)
            {
                int startTwips = (int)Math.Round(startIndentPt * TwipsPerPoint);
                pPr.AppendChild(new Indentation { Start = startTwips.ToString(CultureInfo.InvariantCulture) });
            }
        }

        var para = new Paragraph(pPr);

        for (int lIdx = 0; lIdx < lines.Count; lIdx++)
        {
            var line = lines[lIdx];
            if (lIdx > 0 && line.Runs.Count > 0)
            {
                para.AppendChild(BuildOpenXmlRun(" ", line.Runs[0], isRtl));
            }

            string? lineLinkUri = FindMatchingHyperlinkUri(line, pageHyperlinks);

            foreach (var r in line.Runs)
            {
                string? runUri = lineLinkUri;
                if (runUri == null && ExplicitUrlRegex.IsMatch(r.Text.Trim()))
                {
                    runUri = r.Text.Trim();
                }

                if (!string.IsNullOrEmpty(runUri) && Uri.TryCreate(runUri, UriKind.Absolute, out var validUri))
                {
                    var rel = mainPart.AddHyperlinkRelationship(validUri, true);
                    var linkRun = BuildOpenXmlRun(r.Text, r, isRtl, forceHyperlinkStyle: true);
                    para.AppendChild(new DocumentFormat.OpenXml.Wordprocessing.Hyperlink(linkRun) { Id = rel.Id });
                }
                else
                {
                    para.AppendChild(BuildOpenXmlRun(r.Text, r, isRtl, hasDarkBackground: hasDarkBg));
                }
            }
        }

        return para;
    }

    private static Paragraph? TryBuildTocLeaderParagraph(
        ArabicPdfTextNormalizer.ReconstructedLine line,
        double contentWidthPt,
        double verticalGapBeforePt,
        bool isRtl)
    {
        var match = TocLeaderRunRegex.Match(line.PlainText);
        if (!match.Success) return null;

        string beforeLeader = line.PlainText[..match.Index].Trim();
        string afterLeader = line.PlainText[(match.Index + match.Length)..].Trim();
        string leaderChars = match.Value;
        var leaderKind = leaderChars.Contains('_')
            ? TabStopLeaderCharValues.Underscore
            : TabStopLeaderCharValues.Dot;

        string title = beforeLeader;
        string pageNum = afterLeader;

        // Handle case where page number landed right before the leader run
        if (string.IsNullOrEmpty(pageNum) && !string.IsNullOrEmpty(title))
        {
            var trailingNum = Regex.Match(title, @"^(.*?\S)\s+(\d+|[\u0660-\u0669]+)$");
            if (trailingNum.Success)
            {
                title = trailingNum.Groups[1].Value.Trim();
                pageNum = trailingNum.Groups[2].Value.Trim();
            }
        }

        if (string.IsNullOrEmpty(title))
            return null;

        var style = line.Runs.Count > 0
            ? line.Runs[0]
            : new ArabicPdfTextNormalizer.ReconstructedTextRun
            {
                Text = title,
                FontSize = line.DominantFontSize,
                FontName = isRtl ? "Segoe UI" : "Calibri",
                IsBold = line.DominantBold,
                IsItalic = false,
                ColorHex = "262626",
                IsRtl = isRtl
            };

        int tabPosTwips = (int)Math.Round(contentWidthPt * TwipsPerPoint);
        int beforeTwips = (int)Math.Clamp(Math.Round(Math.Max(0, verticalGapBeforePt - 2.0) * TwipsPerPoint), 0, 240);

        var pPr = new ParagraphProperties();
        if (isRtl) pPr.AppendChild(new BiDi());
        pPr.AppendChild(new Justification { Val = JustificationValues.Start });
        pPr.AppendChild(new Tabs(new TabStop
        {
            Val = TabStopValues.Right,
            Leader = leaderKind,
            Position = tabPosTwips
        }));
        pPr.AppendChild(new SpacingBetweenLines
        {
            Before = beforeTwips.ToString(CultureInfo.InvariantCulture),
            After = "60",
            Line = "260",
            LineRule = LineSpacingRuleValues.Auto
        });

        var para = new Paragraph(pPr);
        para.AppendChild(BuildOpenXmlRun(title, style, isRtl));
        para.AppendChild(new Run(new TabChar()));
        if (!string.IsNullOrEmpty(pageNum))
        {
            var numStyle = new ArabicPdfTextNormalizer.ReconstructedTextRun
            {
                Text = pageNum,
                FontSize = style.FontSize,
                FontName = style.FontName,
                IsBold = style.IsBold,
                IsItalic = style.IsItalic,
                ColorHex = style.ColorHex,
                IsRtl = false
            };
            para.AppendChild(BuildOpenXmlRun(pageNum, numStyle, isRtl));
        }

        return para;
    }

    private static string? FindMatchingHyperlinkUri(
        ArabicPdfTextNormalizer.ReconstructedLine line,
        List<ExtractedHyperlink> links)
    {
        if (links.Count == 0) return null;

        double lineMidY = (line.Top + line.Bottom) * 0.5;
        foreach (var hl in links)
        {
            if (lineMidY >= hl.TopY - 3.0 && lineMidY <= hl.BottomY + 3.0 &&
                line.Right >= hl.Left - 3.0 && line.Left <= hl.Right + 3.0)
            {
                return hl.Uri;
            }
        }

        return null;
    }

    private static bool IsParagraphJustified(
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        double contentLeft,
        double contentRight)
    {
        if (lines.Count < 2) return false;

        for (int i = 0; i < lines.Count - 1; i++)
        {
            var l = lines[i];
            if (Math.Abs(l.Left - contentLeft) > 12.0 || Math.Abs(contentRight - l.Right) > 12.0)
                return false;
        }

        return true;
    }

    private static string? FindParagraphBackgroundHex(
        List<ShadedBox> boxes,
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        double pageWidth)
    {
        if (boxes.Count == 0 || lines.Count == 0)
            return null;

        double pLeft = lines.Min(l => l.Left);
        double pRight = lines.Max(l => l.Right);
        double pTop = lines[0].Top;
        double pBot = lines[^1].Bottom;
        double cx = (pLeft + pRight) * 0.5;
        double cy = (pTop + pBot) * 0.5;

        string? bestFill = null;
        double bestArea = double.MaxValue;

        foreach (var b in boxes)
        {
            double bh = b.BottomY - b.TopY;
            double bw = b.Right - b.Left;
            if (bh > 80.0 || bw > pageWidth * 0.96)
                continue;

            if (cx >= b.Left - 4.0 && cx <= b.Right + 4.0 &&
                cy >= b.TopY - 3.0 && cy <= b.BottomY + 3.0)
            {
                double area = bw * bh;
                if (area < bestArea)
                {
                    bestArea = area;
                    bestFill = b.FillHex;
                }
            }
        }

        return bestFill;
    }

    private static bool IsDarkColorHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 6)
            return false;
        if (int.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int r) &&
            int.TryParse(hex[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int g) &&
            int.TryParse(hex[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int b))
        {
            double lum = 0.299 * r + 0.587 * g + 0.114 * b;
            return lum < 170.0;
        }
        return false;
    }

    private static bool IsVeryLightColorHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 6)
            return false;
        if (int.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int r) &&
            int.TryParse(hex[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int g) &&
            int.TryParse(hex[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int b))
        {
            double lum = 0.299 * r + 0.587 * g + 0.114 * b;
            return lum >= 225.0;
        }
        return false;
    }

    private static Run BuildOpenXmlRun(
        string text,
        ArabicPdfTextNormalizer.ReconstructedTextRun style,
        bool paragraphIsRtl,
        bool forceHyperlinkStyle = false,
        bool hasDarkBackground = false)
    {
        var rPr = new RunProperties();

        string fontName = style.FontName;
        bool hasArabic = ArabicPdfTextNormalizer.ContainsArabic(text) || style.IsRtl;
        rPr.AppendChild(new RunFonts
        {
            Ascii = fontName,
            HighAnsi = fontName,
            ComplexScript = hasArabic ? fontName : "Segoe UI"
        });

        if (style.IsBold)
        {
            rPr.AppendChild(new Bold());
            rPr.AppendChild(new BoldComplexScript());
        }
        else
        {
            // Explicitly turn off bold so Heading1/2/3 styles never accidentally bold regular PDF text
            rPr.AppendChild(new Bold { Val = false });
            rPr.AppendChild(new BoldComplexScript { Val = false });
        }

        if (style.IsItalic)
        {
            rPr.AppendChild(new Italic());
            rPr.AppendChild(new ItalicComplexScript());
        }

        if (forceHyperlinkStyle)
        {
            rPr.AppendChild(new Color { Val = "1D4ED8" });
            rPr.AppendChild(new Underline { Val = UnderlineValues.Single });
        }
        else if (!string.IsNullOrEmpty(style.ColorHex) &&
                 !string.Equals(style.ColorHex, "000000", StringComparison.OrdinalIgnoreCase))
        {
            // Universal Contrast Invariant: never emit invisible white/very-light text on an unshaded white page
            string safeColor = (!hasDarkBackground && IsVeryLightColorHex(style.ColorHex))
                ? "1E293B"
                : style.ColorHex;
            rPr.AppendChild(new Color { Val = safeColor });
        }

        int halfPoints = (int)Math.Clamp(Math.Round(style.FontSize * 2.0), 12, 192);
        string hpStr = halfPoints.ToString(CultureInfo.InvariantCulture);
        rPr.AppendChild(new FontSize { Val = hpStr });
        rPr.AppendChild(new FontSizeComplexScript { Val = hpStr });

        if (hasArabic)
        {
            rPr.AppendChild(new Languages { Val = "en-US", Bidi = "ar-SA" });
        }

        if (style.IsRtl || (paragraphIsRtl && ArabicPdfTextNormalizer.ContainsArabic(text)))
        {
            rPr.AppendChild(new RightToLeftText());
        }

        var run = new Run(rPr);
        run.AppendChild(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    // =========================================================================
    // Native OpenXML Table Reconstruction (RTL <w:bidiVisual/> + Shading)
    // =========================================================================

    private static Table BuildOpenXmlTable(
        DetectedTable detected,
        PagePrimitives primitives,
        PdfToWordDirectionMode directionMode,
        double maxContentWidthPt)
    {
        int numCols = detected.ColumnEdgesX.Count - 1;
        int numRows = detected.RowEdgesY.Count - 1;

        int arabicChars = 0, latinChars = 0;
        foreach (var g in primitives.Glyphs)
        {
            double cx = (g.Left + g.Right) * 0.5;
            double cy = (g.Top + g.Bottom) * 0.5;
            if (cx >= detected.Left - 3 && cx <= detected.Right + 3 &&
                cy >= detected.TopY - 3 && cy <= detected.BottomY + 3)
            {
                foreach (char ch in g.Text)
                {
                    if (ArabicPdfTextNormalizer.IsArabicChar(ch)) arabicChars++;
                    else if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) latinChars++;
                }
            }
        }

        bool isRtlTable = directionMode switch
        {
            PdfToWordDirectionMode.Rtl => true,
            PdfToWordDirectionMode.Ltr => false,
            _ => arabicChars > 0 && arabicChars >= latinChars * 0.35
        };

        double rawTableWidth = Math.Max(40.0, detected.Right - detected.Left);
        double scale = rawTableWidth > maxContentWidthPt ? maxContentWidthPt / rawTableWidth : 1.0;

        var tbl = new Table();
        var tblPr = new TableProperties(
            new TableStyle { Val = "TableGrid" },
            new TableWidth
            {
                Width = ((int)Math.Round(rawTableWidth * scale * TwipsPerPoint)).ToString(CultureInfo.InvariantCulture),
                Type = TableWidthUnitValues.Dxa
            });

        if (isRtlTable)
        {
            tblPr.AppendChild(new BiDiVisual());
        }

        var borderVal = detected.HasVisibleBorders ? BorderValues.Single : BorderValues.None;
        string bColor = detected.BorderColorHex;
        tblPr.AppendChild(new TableBorders(
            new TopBorder { Val = borderVal, Size = 4, Space = 0, Color = bColor },
            new BottomBorder { Val = borderVal, Size = 4, Space = 0, Color = bColor },
            new LeftBorder { Val = borderVal, Size = 4, Space = 0, Color = bColor },
            new RightBorder { Val = borderVal, Size = 4, Space = 0, Color = bColor },
            new InsideHorizontalBorder { Val = borderVal, Size = 4, Space = 0, Color = bColor },
            new InsideVerticalBorder { Val = borderVal, Size = 4, Space = 0, Color = bColor }));

        tbl.AppendChild(tblPr);

        var orderedColIndices = Enumerable.Range(0, numCols).ToList();
        if (isRtlTable)
        {
            orderedColIndices.Reverse();
        }

        var tblGrid = new TableGrid();
        foreach (int colIdx in orderedColIndices)
        {
            double colW = (detected.ColumnEdgesX[colIdx + 1] - detected.ColumnEdgesX[colIdx]) * scale;
            int colTwips = Math.Max(240, (int)Math.Round(colW * TwipsPerPoint));
            tblGrid.AppendChild(new GridColumn { Width = colTwips.ToString(CultureInfo.InvariantCulture) });
        }
        tbl.AppendChild(tblGrid);

        for (int r = 0; r < numRows; r++)
        {
            double rTop = detected.RowEdgesY[r];
            double rBot = detected.RowEdgesY[r + 1];

            var tr = new TableRow();
            if (r == 0 && numRows > 1)
            {
                tr.AppendChild(new TableRowProperties(new TableHeader()));
            }

            foreach (int colIdx in orderedColIndices)
            {
                double cLeft = detected.ColumnEdgesX[colIdx];
                double cRight = detected.ColumnEdgesX[colIdx + 1];
                double colW = (cRight - cLeft) * scale;
                int colTwips = Math.Max(240, (int)Math.Round(colW * TwipsPerPoint));

                var cellGlyphs = primitives.Glyphs
                    .Where(g =>
                    {
                        double cx = (g.Left + g.Right) * 0.5;
                        double cy = (g.Top + g.Bottom) * 0.5;
                        return cx >= cLeft - 2.5 && cx <= cRight + 2.5 &&
                               cy >= rTop - 2.5 && cy <= rBot + 2.5;
                    })
                    .ToList();

                var tcPr = new TableCellProperties(
                    new TableCellWidth
                    {
                        Width = colTwips.ToString(CultureInfo.InvariantCulture),
                        Type = TableWidthUnitValues.Dxa
                    },
                    new TableCellVerticalAlignment { Val = TableVerticalAlignmentValues.Center },
                    new TableCellMargin(
                        new TopMargin { Width = "60", Type = TableWidthUnitValues.Dxa },
                        new BottomMargin { Width = "60", Type = TableWidthUnitValues.Dxa },
                        new LeftMargin { Width = "90", Type = TableWidthUnitValues.Dxa },
                        new RightMargin { Width = "90", Type = TableWidthUnitValues.Dxa }));

                string? cellFill = detected.IsCardGrid
                    ? "F8FAFC"
                    : FindSafeCellBackgroundHex(primitives.ShadedBoxes, cLeft, cRight, rTop, rBot, cellGlyphs);
                if (!string.IsNullOrEmpty(cellFill))
                {
                    tcPr.AppendChild(new DocumentFormat.OpenXml.Wordprocessing.Shading
                    {
                        Val = ShadingPatternValues.Clear,
                        Color = "auto",
                        Fill = cellFill
                    });
                }

                var tc = new TableCell(tcPr);

                var cellLines = ClusterGlyphsIntoLines(cellGlyphs, directionMode);
                if (cellLines.Count == 0)
                {
                    var emptyPr = new ParagraphProperties(
                        new SpacingBetweenLines { Before = "0", After = "0" });
                    if (isRtlTable) emptyPr.AppendChild(new BiDi());
                    tc.AppendChild(new Paragraph(emptyPr));
                }
                else
                {
                    foreach (var cl in cellLines)
                    {
                        var pPr = new ParagraphProperties();
                        if (cl.IsRtl || isRtlTable)
                        {
                            pPr.AppendChild(new BiDi());
                        }
                        if (detected.IsCardGrid)
                        {
                            pPr.AppendChild(new Justification { Val = JustificationValues.Center });
                        }
                        pPr.AppendChild(new SpacingBetweenLines { Before = "20", After = "20", Line = "240", LineRule = LineSpacingRuleValues.Auto });

                        bool cellHasDarkBg = !string.IsNullOrEmpty(cellFill) && IsDarkColorHex(cellFill);
                        var p = new Paragraph(pPr);
                        foreach (var run in cl.Runs)
                        {
                            p.AppendChild(BuildOpenXmlRun(run.Text, run, cl.IsRtl || isRtlTable, hasDarkBackground: cellHasDarkBg));
                        }
                        tc.AppendChild(p);
                    }
                }

                tr.AppendChild(tc);
            }

            tbl.AppendChild(tr);
        }

        return tbl;
    }

    private static string? FindSafeCellBackgroundHex(
        List<ShadedBox> boxes,
        double cLeft,
        double cRight,
        double rTop,
        double rBot,
        List<ArabicPdfTextNormalizer.PositionedGlyph> cellGlyphs)
    {
        string? hex = FindCellBackgroundHex(boxes, cLeft, cRight, rTop, rBot);
        if (string.IsNullOrEmpty(hex)) return null;

        // Contrast guard: never apply a dark shadow fill behind dark text (e.g. drop-shadow box under a white card)
        double bgLum = GetHexLuminance(hex);
        if (bgLum < 0.35 && cellGlyphs.Count > 0)
        {
            double avgTextLum = cellGlyphs.Average(g => GetHexLuminance(g.ColorHex));
            if (avgTextLum < 0.55)
                return null;
        }
        return hex;
    }

    private static double GetHexLuminance(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 6) return 0;
        if (!byte.TryParse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)) return 0;
        if (!byte.TryParse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)) return 0;
        if (!byte.TryParse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)) return 0;
        return (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
    }

    private static string? FindCellBackgroundHex(
        List<ShadedBox> boxes,
        double cLeft,
        double cRight,
        double rTop,
        double rBot)
    {
        double cx = (cLeft + cRight) * 0.5;
        double cy = (rTop + rBot) * 0.5;

        foreach (var b in boxes)
        {
            if (cx >= b.Left - 2 && cx <= b.Right + 2 && cy >= b.TopY - 2 && cy <= b.BottomY + 2)
            {
                return b.FillHex;
            }
        }

        return null;
    }

    // =========================================================================
    // Exact Layout Mode (Positioned OpenXML Frames <w:framePr>)
    // =========================================================================

    private static bool IsLineOverBackgroundImage(
        ArabicPdfTextNormalizer.ReconstructedLine line,
        List<ExtractedImageElement> bgImages)
    {
        if (bgImages.Count == 0) return false;
        double cx = (line.Left + line.Right) * 0.5;
        double cy = (line.Top + line.Bottom) * 0.5;
        foreach (var img in bgImages)
        {
            if (img.IsBackground) return true;
            if (cx >= img.Left - 2 && cx <= img.Right + 2 && cy >= img.TopY - 2 && cy <= img.BottomY + 2)
                return true;
        }
        return false;
    }

    private static void EmitExactFramePage(
        MainDocumentPart mainPart,
        Body body,
        double pageW,
        double pageH,
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        PagePrimitives primitives,
        PdfToWordOptions options,
        ref uint drawingIdCounter,
        ref int exportedParagraphs,
        ref int exportedImages)
    {
        var images = primitives.Images;
        bool pageHasDarkBg = !string.IsNullOrEmpty(primitives.PageBackgroundHex) && IsDarkColorHex(primitives.PageBackgroundHex);

        if (options.IncludeImages)
        {
            if (pageHasDarkBg && !images.Any(i => i.IsBackground))
            {
                var bgElem = new ExtractedImageElement
                {
                    PngBytes = CreateSolidColorPng(primitives.PageBackgroundHex!),
                    Left = 0,
                    Right = pageW,
                    TopY = 0,
                    BottomY = pageH,
                    IsBackground = true
                };
                body.AppendChild(CreateAnchoredImageParagraph(mainPart, bgElem, ref drawingIdCounter));
            }

            foreach (var img in images)
            {
                var anchorPara = CreateAnchoredImageParagraph(mainPart, img, ref drawingIdCounter);
                body.AppendChild(anchorPara);
                exportedImages++;
            }
        }

        foreach (var line in lines)
        {
            int xTwips = Math.Max(0, (int)Math.Round(line.Left * TwipsPerPoint));
            int yTwips = Math.Max(0, (int)Math.Round(line.Top * TwipsPerPoint));
            int wTwips = Math.Max(400, (int)Math.Round(((line.Right - line.Left) + line.DominantFontSize * 1.5) * TwipsPerPoint));
            wTwips = Math.Min(wTwips, Math.Max(400, (int)Math.Round((pageW - line.Left) * TwipsPerPoint)));

            var pPr = new ParagraphProperties(
                new FrameProperties
                {
                    Width = wTwips.ToString(CultureInfo.InvariantCulture),
                    HeightType = HeightRuleValues.Auto,
                    HorizontalPosition = HorizontalAnchorValues.Page,
                    VerticalPosition = VerticalAnchorValues.Page,
                    X = xTwips.ToString(CultureInfo.InvariantCulture),
                    Y = yTwips.ToString(CultureInfo.InvariantCulture),
                    Wrap = TextWrappingValues.None
                },
                new SpacingBetweenLines { Before = "0", After = "0", Line = "240", LineRule = LineSpacingRuleValues.Auto });

            if (line.IsRtl)
            {
                pPr.AppendChild(new BiDi());
            }

            string? lineFillHex = FindCellBackgroundHex(primitives.ShadedBoxes, line.Left, line.Right, line.Top, line.Bottom);
            bool overBgImg = options.IncludeImages && IsLineOverBackgroundImage(line, images);
            bool lineHasDarkBg = pageHasDarkBg || overBgImg || (!string.IsNullOrEmpty(lineFillHex) && IsDarkColorHex(lineFillHex));
            if (!overBgImg && !string.IsNullOrEmpty(lineFillHex))
            {
                pPr.AppendChild(new DocumentFormat.OpenXml.Wordprocessing.Shading
                {
                    Val = ShadingPatternValues.Clear,
                    Color = "auto",
                    Fill = lineFillHex
                });
            }

            var para = new Paragraph(pPr);
            foreach (var r in line.Runs)
            {
                para.AppendChild(BuildOpenXmlRun(r.Text, r, line.IsRtl, hasDarkBackground: lineHasDarkBg));
            }

            body.AppendChild(para);
            exportedParagraphs++;
        }

        if (lines.Count == 0 && images.Count == 0)
        {
            body.AppendChild(new Paragraph(new Run(new Text(string.Empty))));
        }
    }

    // =========================================================================
    // OpenXML Images, Styles & Section Properties
    // =========================================================================

    private static Paragraph CreateInlineImageParagraph(
        MainDocumentPart mainPart,
        byte[] pngBytes,
        double widthPt,
        double heightPt,
        ref uint drawingIdCounter,
        bool centerAlign)
    {
        var imagePart = mainPart.AddImagePart(ImagePartType.Png);
        using (var ms = new MemoryStream(pngBytes, writable: false))
        {
            imagePart.FeedData(ms);
        }

        string relId = mainPart.GetIdOfPart(imagePart);
        long cx = Math.Max(12700L, (long)Math.Round(widthPt * EmusPerPoint));
        long cy = Math.Max(12700L, (long)Math.Round(heightPt * EmusPerPoint));
        uint docPrId = drawingIdCounter++;

        var drawing = new Drawing(
            new DW.Inline(
                new DW.Extent { Cx = cx, Cy = cy },
                new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
                new DW.DocProperties { Id = docPrId, Name = $"Image_{docPrId}" },
                new DW.NonVisualGraphicFrameDrawingProperties(
                    new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = docPrId, Name = $"Image_{docPrId}.png" },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0L, Y = 0L },
                                    new A.Extents { Cx = cx, Cy = cy }),
                                new A.PresetGeometry(new A.AdjustValueList())
                                { Preset = A.ShapeTypeValues.Rectangle })))
                    { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
            {
                DistanceFromTop = 0U,
                DistanceFromBottom = 0U,
                DistanceFromLeft = 0U,
                DistanceFromRight = 0U
            });

        var pPr = new ParagraphProperties(
            new SpacingBetweenLines { Before = "80", After = "80" });
        if (centerAlign)
        {
            pPr.AppendChild(new Justification { Val = JustificationValues.Center });
        }

        return new Paragraph(pPr, new Run(drawing));
    }

    private static Paragraph CreateAnchoredImageParagraph(
        MainDocumentPart mainPart,
        ExtractedImageElement img,
        ref uint drawingIdCounter)
    {
        var imagePart = mainPart.AddImagePart(ImagePartType.Png);
        using (var ms = new MemoryStream(img.PngBytes, writable: false))
        {
            imagePart.FeedData(ms);
        }

        string relId = mainPart.GetIdOfPart(imagePart);
        var drawing = BuildAnchoredDrawing(relId, img, ref drawingIdCounter);

        return new Paragraph(
            new ParagraphProperties(new SpacingBetweenLines { Before = "0", After = "0" }),
            new Run(drawing));
    }

    private static Drawing BuildAnchoredDrawing(
        string relId,
        ExtractedImageElement img,
        ref uint drawingIdCounter)
    {
        long cx = Math.Max(12700L, (long)Math.Round(img.Width * EmusPerPoint));
        long cy = Math.Max(12700L, (long)Math.Round(img.Height * EmusPerPoint));
        long offsetX = Math.Max(0L, (long)Math.Round(img.Left * EmusPerPoint));
        long offsetY = Math.Max(0L, (long)Math.Round(img.TopY * EmusPerPoint));
        uint docPrId = drawingIdCounter++;

        var anchor = new DW.Anchor(
            new DW.SimplePosition { X = 0L, Y = 0L },
            new DW.HorizontalPosition(new DW.PositionOffset(offsetX.ToString(CultureInfo.InvariantCulture)))
            { RelativeFrom = DW.HorizontalRelativePositionValues.Page },
            new DW.VerticalPosition(new DW.PositionOffset(offsetY.ToString(CultureInfo.InvariantCulture)))
            { RelativeFrom = DW.VerticalRelativePositionValues.Page },
            new DW.Extent { Cx = cx, Cy = cy },
            new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
            new DW.WrapNone(),
            new DW.DocProperties { Id = docPrId, Name = $"BgImage_{docPrId}" },
            new DW.NonVisualGraphicFrameDrawingProperties(
                new A.GraphicFrameLocks { NoChangeAspect = true }),
            new A.Graphic(
                new A.GraphicData(
                    new PIC.Picture(
                        new PIC.NonVisualPictureProperties(
                            new PIC.NonVisualDrawingProperties { Id = docPrId, Name = $"BgImage_{docPrId}.png" },
                            new PIC.NonVisualPictureDrawingProperties()),
                        new PIC.BlipFill(
                            new A.Blip { Embed = relId },
                            new A.Stretch(new A.FillRectangle())),
                        new PIC.ShapeProperties(
                            new A.Transform2D(
                                new A.Offset { X = 0L, Y = 0L },
                                new A.Extents { Cx = cx, Cy = cy }),
                            new A.PresetGeometry(new A.AdjustValueList())
                            { Preset = A.ShapeTypeValues.Rectangle })))
                { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        {
            DistanceFromTop = 0U,
            DistanceFromBottom = 0U,
            DistanceFromLeft = 0U,
            DistanceFromRight = 0U,
            SimplePos = false,
            RelativeHeight = img.IsBackground ? 1U : 10U,
            BehindDoc = true,
            Locked = false,
            LayoutInCell = true,
            AllowOverlap = true
        };

        return new Drawing(anchor);
    }

    private static SectionProperties BuildSectionProperties(
        double widthPt,
        double heightPt,
        double marginLeftPt,
        double marginRightPt,
        double marginTopPt,
        double marginBottomPt,
        bool isRtlSection,
        bool includeNextPageType,
        string? headerRelId = null,
        string? footerRelId = null)
    {
        uint wTwips = (uint)Math.Clamp(Math.Round(widthPt * TwipsPerPoint), 2880, 31680);
        uint hTwips = (uint)Math.Clamp(Math.Round(heightPt * TwipsPerPoint), 2880, 31680);
        bool isLandscape = widthPt > heightPt;

        var sectPr = new SectionProperties();
        if (!string.IsNullOrEmpty(headerRelId))
        {
            sectPr.AppendChild(new HeaderReference { Type = HeaderFooterValues.Default, Id = headerRelId });
        }
        if (!string.IsNullOrEmpty(footerRelId))
        {
            sectPr.AppendChild(new FooterReference { Type = HeaderFooterValues.Default, Id = footerRelId });
        }

        if (includeNextPageType)
        {
            sectPr.AppendChild(new SectionType { Val = SectionMarkValues.NextPage });
        }

        sectPr.AppendChild(new DocumentFormat.OpenXml.Wordprocessing.PageSize
        {
            Width = wTwips,
            Height = hTwips,
            Orient = isLandscape ? PageOrientationValues.Landscape : PageOrientationValues.Portrait
        });

        sectPr.AppendChild(new PageMargin
        {
            Top = (int)Math.Round(marginTopPt * TwipsPerPoint),
            Bottom = (int)Math.Round(marginBottomPt * TwipsPerPoint),
            Left = (uint)Math.Round(marginLeftPt * TwipsPerPoint),
            Right = (uint)Math.Round(marginRightPt * TwipsPerPoint),
            Header = 720U,
            Footer = 720U,
            Gutter = 0U
        });

        if (isRtlSection)
        {
            sectPr.AppendChild(new BiDi());
        }

        return sectPr;
    }

    private static void EnsureStyleDefinitions(MainDocumentPart mainPart)
    {
        var stylePart = mainPart.AddNewPart<StyleDefinitionsPart>();
        var styles = new Styles(
            new DocDefaults(
                new RunPropertiesDefault(
                    new RunPropertiesBaseStyle(
                        new RunFonts { Ascii = "Calibri", HighAnsi = "Calibri", ComplexScript = "Segoe UI" },
                        new FontSize { Val = "22" },
                        new FontSizeComplexScript { Val = "22" },
                        new Languages { Val = "en-US", Bidi = "ar-SA" })),
                new ParagraphPropertiesDefault(
                    new ParagraphPropertiesBaseStyle(
                        new SpacingBetweenLines { After = "0", Line = "240", LineRule = LineSpacingRuleValues.Auto }))));

        styles.AppendChild(CreateParagraphStyle("Normal", "Normal", isDefault: true, fontHalfPts: 22, bold: false));
        styles.AppendChild(CreateParagraphStyle("Heading1", "heading 1", isDefault: false, fontHalfPts: 36, bold: false));
        styles.AppendChild(CreateParagraphStyle("Heading2", "heading 2", isDefault: false, fontHalfPts: 28, bold: false));
        styles.AppendChild(CreateParagraphStyle("Heading3", "heading 3", isDefault: false, fontHalfPts: 24, bold: false));

        var tableGridStyle = new Style
        {
            Type = StyleValues.Table,
            StyleId = "TableGrid",
            Default = true
        };
        tableGridStyle.AppendChild(new StyleName { Val = "Table Grid" });
        styles.AppendChild(tableGridStyle);

        stylePart.Styles = styles;
        stylePart.Styles.Save();
    }

    private static Style CreateParagraphStyle(string styleId, string name, bool isDefault, int fontHalfPts, bool bold)
    {
        var style = new Style
        {
            Type = StyleValues.Paragraph,
            StyleId = styleId,
            Default = isDefault
        };
        style.AppendChild(new StyleName { Val = name });
        style.AppendChild(new PrimaryStyle());

        var rPr = new StyleRunProperties();
        if (bold)
        {
            rPr.AppendChild(new Bold());
            rPr.AppendChild(new BoldComplexScript());
        }
        string sz = fontHalfPts.ToString(CultureInfo.InvariantCulture);
        rPr.AppendChild(new FontSize { Val = sz });
        rPr.AppendChild(new FontSizeComplexScript { Val = sz });
        style.AppendChild(rPr);

        return style;
    }

    private static void EnsureFontTable(MainDocumentPart mainPart, List<PreparedPageData> pages)
    {
        var fontSet = new Dictionary<string, (FontFamilyValues Family, FontPitchValues Pitch)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Segoe UI"] = (FontFamilyValues.Swiss, FontPitchValues.Variable),
            ["Tahoma"] = (FontFamilyValues.Swiss, FontPitchValues.Variable),
            ["Calibri"] = (FontFamilyValues.Swiss, FontPitchValues.Variable),
            ["Arial"] = (FontFamilyValues.Swiss, FontPitchValues.Variable),
            ["Times New Roman"] = (FontFamilyValues.Roman, FontPitchValues.Variable)
        };

        foreach (var p in pages)
        {
            foreach (var l in p.Lines)
            {
                foreach (var r in l.Runs)
                {
                    if (string.IsNullOrWhiteSpace(r.FontName) || fontSet.ContainsKey(r.FontName))
                        continue;

                    var profile = ArabicPdfTextNormalizer.ResolveFontProfile(r.FontName, r.IsRtl);
                    var fam = profile.FamilyKind switch
                    {
                        "roman" => FontFamilyValues.Roman,
                        "modern" => FontFamilyValues.Modern,
                        _ => FontFamilyValues.Swiss
                    };
                    var pitch = profile.IsFixedPitch ? FontPitchValues.Fixed : FontPitchValues.Variable;
                    fontSet[r.FontName] = (fam, pitch);
                }
            }
        }

        var fontTablePart = mainPart.AddNewPart<FontTablePart>();
        var fonts = new Fonts();
        foreach (var (name, meta) in fontSet)
        {
            fonts.AppendChild(new Font(
                new FontCharSet { Val = "01" },
                new FontFamily { Val = meta.Family },
                new Pitch { Val = meta.Pitch })
            { Name = name });
        }

        fontTablePart.Fonts = fonts;
        fontTablePart.Fonts.Save();
    }

    private static void EnsureDocumentSettings(MainDocumentPart mainPart)
    {
        var settingsPart = mainPart.AddNewPart<DocumentSettingsPart>();
        settingsPart.Settings = new Settings(
            new Compatibility(
                new CompatibilitySetting
                {
                    Name = CompatSettingNameValues.CompatibilityMode,
                    Uri = "http://schemas.microsoft.com/office/word",
                    Val = "15"
                }));
        settingsPart.Settings.Save();
    }

    private static List<int> ResolveTargetPages(PdfToWordOptions options, int totalPages)
    {
        if (options.SelectedPages != null && options.SelectedPages.Count > 0)
        {
            return options.SelectedPages
                .Where(p => p >= 1 && p <= totalPages)
                .Distinct()
                .OrderBy(p => p)
                .ToList();
        }

        return Enumerable.Range(1, totalPages).ToList();
    }

    private static int CountWords(string text)
    {
        int count = 0;
        bool inWord = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                count++;
            }
        }
        return count;
    }

    // =========================================================================
    // Plain Text (.txt) Export (UTF-8 with BOM, Reading Order + Tables)
    // =========================================================================

    private static ExecutionResult BuildTxtExport(
        List<PreparedPageData> preparedPages,
        PdfToWordOptions options,
        bool docHasArabic,
        int ocrPagesCount,
        string baseName,
        Stopwatch sw,
        IProgress<(int Current, int Total, string Stage)>? progress)
    {
        var sb = new StringBuilder(16384);
        int exportedParagraphs = 0;
        int exportedTables = 0;

        for (int idx = 0; idx < preparedPages.Count; idx++)
        {
            var pData = preparedPages[idx];
            progress?.Report((idx + 1, preparedPages.Count, $"Page {pData.PageNumber}"));

            if (options.PreservePageBreaks && preparedPages.Count > 1)
            {
                if (idx > 0) sb.AppendLine();
                sb.AppendLine(docHasArabic
                    ? $"========== صفحة {pData.PageNumber} =========="
                    : $"========== Page {pData.PageNumber} ==========");
                sb.AppendLine();
            }

            if (pData.AiPage != null)
            {
                EmitAiStructuredPageToTxt(sb, pData.AiPage, ref exportedParagraphs, ref exportedTables);
                continue;
            }

            if (pData.IsScannedImageFallback)
                continue;

            var margins = EstimatePageMargins(pData.PageWidth, pData.PageHeight, pData.Lines, pData.Primitives.Images);
            var tables = options.DetectTables
                ? DetectTablesOnPage(pData.Primitives, pData.Lines, options.DirectionMode)
                : new List<DetectedTable>();

            var nonTableGlyphs = FilterNonTableGlyphs(pData.Primitives.Glyphs, tables);
            var (orderedBodyLines, isTwoColumnReordered) = ClusterBodyGlyphsWithColumnDetection(
                nonTableGlyphs,
                tables.Count > 0 ? null : pData.Lines,
                pData.PageWidth,
                options.DirectionMode);

            double bodyFontSize = EstimateBodyFontSize(orderedBodyLines);
            var paragraphGroups = MergeLinesIntoParagraphs(orderedBodyLines, pData.PageWidth, margins, bodyFontSize);

            var flowItems = new List<FlowItem>();
            int seq = 0;
            foreach (var pg in paragraphGroups)
            {
                flowItems.Add(new ParagraphFlowItem { TopY = pg[0].Top, BottomY = pg[^1].Bottom, SequenceOrder = seq++, Lines = pg });
            }
            foreach (var tbl in tables)
            {
                flowItems.Add(new TableFlowItem { TopY = tbl.TopY, BottomY = tbl.BottomY, SequenceOrder = seq++, Table = tbl });
            }

            if (!isTwoColumnReordered)
            {
                flowItems.Sort(static (a, b) => a.TopY.CompareTo(b.TopY));
            }

            foreach (var item in flowItems)
            {
                if (item is ParagraphFlowItem pItem)
                {
                    string paraText = string.Join(" ", pItem.Lines.Select(l => l.PlainText.Trim())).Trim();
                    if (!string.IsNullOrEmpty(paraText))
                    {
                        // Clean long underscore/dot TOC runs into a neat separator for plain text
                        paraText = TocLeaderRunRegex.Replace(paraText, " .... ");
                        sb.AppendLine(paraText);
                        sb.AppendLine();
                        exportedParagraphs++;
                    }
                }
                else if (item is TableFlowItem tItem)
                {
                    AppendTableAsText(sb, tItem.Table, pData.Primitives, options.DirectionMode);
                    sb.AppendLine();
                    exportedTables++;
                }
            }
        }

        byte[] utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetBytes(sb.ToString().TrimEnd() + Environment.NewLine);
        sw.Stop();

        string ocrNote = ocrPagesCount > 0 ? $", {ocrPagesCount} OCR page(s)" : string.Empty;
        string summary = $"Converted {preparedPages.Count} page(s) to Plain Text (.txt) — " +
                         $"{exportedParagraphs} paragraph(s), {exportedTables} table(s){ocrNote} in {sw.ElapsedMilliseconds} ms.";

        return ExecutionResult.Ok(utf8WithBom, $"{baseName}.txt", summary, sw.ElapsedMilliseconds, TxtContentType);
    }

    private static void AppendTableAsText(
        StringBuilder sb,
        DetectedTable detected,
        PagePrimitives primitives,
        PdfToWordDirectionMode directionMode)
    {
        int numCols = detected.ColumnEdgesX.Count - 1;
        int numRows = detected.RowEdgesY.Count - 1;
        bool isRtlTable = DetectIsRtlTable(detected, primitives.Glyphs, directionMode);

        var colOrder = Enumerable.Range(0, numCols).ToList();
        if (isRtlTable) colOrder.Reverse();

        for (int r = 0; r < numRows; r++)
        {
            double rTop = detected.RowEdgesY[r];
            double rBot = detected.RowEdgesY[r + 1];
            var rowCells = new List<string>(numCols);

            foreach (int colIdx in colOrder)
            {
                double cLeft = detected.ColumnEdgesX[colIdx];
                double cRight = detected.ColumnEdgesX[colIdx + 1];
                var cellGlyphs = ExtractCellGlyphs(primitives.Glyphs, cLeft, cRight, rTop, rBot);
                var cellLines = ClusterGlyphsIntoLines(cellGlyphs, directionMode);
                rowCells.Add(string.Join(" ", cellLines.Select(cl => cl.PlainText.Trim())).Trim());
            }

            sb.AppendLine(string.Join("\t", rowCells));
        }
    }

    // =========================================================================
    // Standalone Self-Contained HTML (.html) Export
    // =========================================================================

    private static ExecutionResult BuildHtmlExport(
        List<PreparedPageData> preparedPages,
        DetectedHeaderFooterInfo? headerFooterInfo,
        Dictionary<int, PdfRenderedFallbackPage> fallbackMap,
        PdfToWordOptions options,
        bool docHasArabic,
        int ocrPagesCount,
        string baseName,
        Stopwatch sw,
        IProgress<(int Current, int Total, string Stage)>? progress)
    {
        bool docRtl = options.DirectionMode == PdfToWordDirectionMode.Rtl ||
                      (options.DirectionMode == PdfToWordDirectionMode.Auto && docHasArabic);
        string dirAttr = docRtl ? "rtl" : "ltr";
        string langAttr = docRtl ? "ar" : "en";

        var sb = new StringBuilder(32768);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine($"<html lang=\"{langAttr}\" dir=\"{dirAttr}\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\">");
        sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.AppendLine($"  <title>{System.Net.WebUtility.HtmlEncode(baseName)}</title>");
        sb.AppendLine("  <style>");
        sb.AppendLine("    * { box-sizing: border-box; }");
        sb.AppendLine("    body { margin: 0; padding: 28px 16px; background: #F1F5F9; color: #0F172A; font-family: Tahoma, 'Segoe UI', Arial, sans-serif; line-height: 1.55; }");
        sb.AppendLine("    .mnshor-doc { max-width: 860px; margin: 0 auto; display: flex; flex-direction: column; gap: 24px; }");
        sb.AppendLine("    .mnshor-page { position: relative; background: #FFFFFF; border-radius: 10px; box-shadow: 0 4px 20px rgba(15,23,42,0.08); padding: 48px 54px; overflow: hidden; background-size: cover; background-position: center; }");
        sb.AppendLine("    .mnshor-header { display: flex; align-items: center; justify-content: space-between; gap: 16px; padding-bottom: 12px; margin-bottom: 20px; border-bottom: 1px solid #E2E8F0; font-size: 0.82rem; }");
        sb.AppendLine("    .mnshor-header img { max-height: 52px; width: auto; }");
        sb.AppendLine("    .mnshor-footer { margin-top: 28px; padding-top: 10px; border-top: 1px solid rgba(148,163,184,0.35); display: flex; align-items: center; justify-content: space-between; font-size: 0.8rem; }");
        sb.AppendLine("    .mnshor-page h1, .mnshor-page h2, .mnshor-page h3, .mnshor-page p { margin: 0 0 10px 0; font-weight: 400; }");
        sb.AppendLine("    .mnshor-page a { color: #1D4ED8; text-decoration: underline; word-break: break-word; }");
        sb.AppendLine("    .mnshor-table { width: 100%; border-collapse: collapse; margin: 14px 0; font-size: 0.92rem; }");
        sb.AppendLine("    .mnshor-table td, .mnshor-table th { border: 1px solid #CBD5E1; padding: 7px 10px; vertical-align: middle; }");
        sb.AppendLine("    .mnshor-table.borderless td, .mnshor-table.borderless th { border: none; }");
        sb.AppendLine("    .mnshor-figure { margin: 14px 0; text-align: center; }");
        sb.AppendLine("    .mnshor-figure img { max-width: 100%; height: auto; border-radius: 4px; }");
        sb.AppendLine("    .mnshor-toc { display: flex; align-items: baseline; gap: 10px; margin: 4px 0; }");
        sb.AppendLine("    .mnshor-toc-leader { flex: 1; border-bottom: 1px solid currentColor; opacity: 0.5; min-width: 24px; }");
        sb.AppendLine("    .mnshor-toc-leader.dotted { border-bottom-style: dotted; }");
        sb.AppendLine("    @media print { body { background: #FFF; padding: 0; } .mnshor-doc { max-width: none; gap: 0; } .mnshor-page { box-shadow: none; border-radius: 0; break-after: page; page-break-after: always; } }");
        sb.AppendLine("  </style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("  <main class=\"mnshor-doc\">");

        string? headerLogoDataUri = headerFooterInfo?.HeaderLogo != null
            ? $"data:image/png;base64,{Convert.ToBase64String(headerFooterInfo.HeaderLogo.PngBytes)}"
            : null;

        int exportedParagraphs = 0;
        int exportedTables = 0;
        int exportedImages = 0;

        for (int idx = 0; idx < preparedPages.Count; idx++)
        {
            var pData = preparedPages[idx];
            progress?.Report((idx + 1, preparedPages.Count, $"Page {pData.PageNumber}"));

            var bgImg = options.IncludeImages
                ? pData.Primitives.Images.FirstOrDefault(i => i.IsBackground)
                : null;

            string pageStyle = string.Empty;
            if (bgImg != null)
            {
                string bgB64 = Convert.ToBase64String(bgImg.PngBytes);
                pageStyle = $" style=\"background-image: url('data:image/png;base64,{bgB64}'); min-height: 920px;\"";
            }
            else if (!string.IsNullOrEmpty(pData.Primitives.PageBackgroundHex))
            {
                pageStyle = $" style=\"background-color: #{pData.Primitives.PageBackgroundHex}; min-height: 920px;\"";
            }

            sb.AppendLine($"    <section class=\"mnshor-page\" data-page=\"{pData.PageNumber}\"{pageStyle}>");

            if (pData.HasDetectedHeader && headerFooterInfo != null &&
                (!string.IsNullOrWhiteSpace(headerFooterInfo.HeaderText) || headerLogoDataUri != null))
            {
                sb.Append("      <header class=\"mnshor-header\">");
                if (headerLogoDataUri != null)
                {
                    sb.Append($"<img src=\"{headerLogoDataUri}\" alt=\"Header Logo\" />");
                }
                if (!string.IsNullOrWhiteSpace(headerFooterInfo.HeaderText))
                {
                    sb.Append($"<span style=\"color: #{headerFooterInfo.HeaderColorHex};\">{System.Net.WebUtility.HtmlEncode(headerFooterInfo.HeaderText)}</span>");
                }
                sb.AppendLine("</header>");
            }

            if (pData.AiPage != null)
            {
                EmitAiStructuredPageToHtml(sb, pData.AiPage, options, ref exportedParagraphs, ref exportedTables);
            }
            else if (pData.IsScannedImageFallback)
            {
                byte[]? pageImgBytes = null;
                if (fallbackMap.TryGetValue(pData.PageNumber, out var fb))
                    pageImgBytes = fb.ImageBytes;
                else if (pData.Primitives.Images.Count > 0)
                    pageImgBytes = pData.Primitives.Images.OrderByDescending(i => i.Width * i.Height).First().PngBytes;

                if (pageImgBytes is { Length: > 0 })
                {
                    sb.AppendLine($"      <figure class=\"mnshor-figure\"><img src=\"data:image/png;base64,{Convert.ToBase64String(pageImgBytes)}\" alt=\"Page {pData.PageNumber}\" /></figure>");
                    exportedImages++;
                }
            }
            else
            {
                var margins = EstimatePageMargins(pData.PageWidth, pData.PageHeight, pData.Lines, pData.Primitives.Images);
                var tables = options.DetectTables
                    ? DetectTablesOnPage(pData.Primitives, pData.Lines, options.DirectionMode)
                    : new List<DetectedTable>();

                var nonTableGlyphs = FilterNonTableGlyphs(pData.Primitives.Glyphs, tables);
                var (orderedBodyLines, isTwoColumnReordered) = ClusterBodyGlyphsWithColumnDetection(
                    nonTableGlyphs,
                    tables.Count > 0 ? null : pData.Lines,
                    pData.PageWidth,
                    options.DirectionMode);

                double bodyFontSize = EstimateBodyFontSize(orderedBodyLines);
                var paragraphGroups = MergeLinesIntoParagraphs(orderedBodyLines, pData.PageWidth, margins, bodyFontSize);

                var flowItems = new List<FlowItem>();
                int seq = 0;
                foreach (var pg in paragraphGroups)
                    flowItems.Add(new ParagraphFlowItem { TopY = pg[0].Top, BottomY = pg[^1].Bottom, SequenceOrder = seq++, Lines = pg });
                foreach (var tbl in tables)
                    flowItems.Add(new TableFlowItem { TopY = tbl.TopY, BottomY = tbl.BottomY, SequenceOrder = seq++, Table = tbl });

                if (options.IncludeImages)
                {
                    foreach (var img in pData.Primitives.Images)
                    {
                        if (img.IsBackground) continue;
                        flowItems.Add(new ImageFlowItem { TopY = img.TopY, BottomY = img.BottomY, SequenceOrder = seq++, Image = img });
                    }
                }

                if (!isTwoColumnReordered)
                    flowItems.Sort(static (a, b) => a.TopY.CompareTo(b.TopY));

                double contentLeft = margins.Left;
                double contentRight = pData.PageWidth - margins.Right;

                foreach (var item in flowItems)
                {
                    switch (item)
                    {
                        case ParagraphFlowItem pItem:
                            AppendHtmlParagraph(sb, pItem.Lines, contentLeft, contentRight, bodyFontSize, pData.Primitives.Hyperlinks);
                            exportedParagraphs++;
                            break;

                        case TableFlowItem tItem:
                            AppendHtmlTable(sb, tItem.Table, pData.Primitives, options.DirectionMode);
                            exportedTables++;
                            break;

                        case ImageFlowItem iItem:
                            sb.AppendLine($"      <figure class=\"mnshor-figure\"><img src=\"data:image/png;base64,{Convert.ToBase64String(iItem.Image.PngBytes)}\" style=\"max-width: {Math.Round(iItem.Image.Width * 1.33)}px;\" alt=\"Image\" /></figure>");
                            exportedImages++;
                            break;
                    }
                }
            }

            if (pData.HasDetectedFooter && headerFooterInfo != null &&
                (!string.IsNullOrWhiteSpace(headerFooterInfo.FooterText) || pData.HasDetectedFooterPageNumber))
            {
                sb.Append("      <footer class=\"mnshor-footer\">");
                if (!string.IsNullOrWhiteSpace(headerFooterInfo.FooterText))
                    sb.Append($"<span style=\"color: #{headerFooterInfo.FooterColorHex};\">{System.Net.WebUtility.HtmlEncode(headerFooterInfo.FooterText)}</span>");
                else
                    sb.Append("<span></span>");

                if (pData.HasDetectedFooterPageNumber)
                    sb.Append($"<span style=\"color: #64748B;\">{pData.PageNumber}</span>");
                sb.AppendLine("</footer>");
            }

            sb.AppendLine("    </section>");
        }

        sb.AppendLine("  </main>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        byte[] htmlBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(sb.ToString());
        sw.Stop();

        string ocrNote = ocrPagesCount > 0 ? $", {ocrPagesCount} OCR page(s)" : string.Empty;
        string summary = $"Converted {preparedPages.Count} page(s) to standalone HTML (.html) — " +
                         $"{exportedParagraphs} paragraph(s), {exportedTables} table(s), {exportedImages} image(s){ocrNote} in {sw.ElapsedMilliseconds} ms.";

        return ExecutionResult.Ok(htmlBytes, $"{baseName}.html", summary, sw.ElapsedMilliseconds, HtmlContentType);
    }

    private static void AppendHtmlParagraph(
        StringBuilder sb,
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        double contentLeft,
        double contentRight,
        double bodyFontSize,
        List<ExtractedHyperlink> pageHyperlinks)
    {
        var first = lines[0];
        bool isRtl = first.IsRtl;
        string dir = isRtl ? "rtl" : "ltr";

        // TOC leader row -> clean CSS flexbox leader
        if (lines.Count == 1 && TocLeaderRunRegex.IsMatch(first.PlainText))
        {
            var m = TocLeaderRunRegex.Match(first.PlainText);
            string before = first.PlainText[..m.Index].Trim();
            string after = first.PlainText[(m.Index + m.Length)..].Trim();
            if (string.IsNullOrEmpty(after) && !string.IsNullOrEmpty(before))
            {
                var trailing = Regex.Match(before, @"^(.*?\S)\s+(\d+|[\u0660-\u0669]+)$");
                if (trailing.Success)
                {
                    before = trailing.Groups[1].Value.Trim();
                    after = trailing.Groups[2].Value.Trim();
                }
            }
            string leaderCls = m.Value.Contains('_') ? "mnshor-toc-leader" : "mnshor-toc-leader dotted";
            string col = first.Runs.Count > 0 && !string.IsNullOrWhiteSpace(first.Runs[0].ColorHex) ? $"color: #{first.Runs[0].ColorHex};" : string.Empty;
            sb.AppendLine($"      <div class=\"mnshor-toc\" dir=\"{dir}\" style=\"font-size: {first.DominantFontSize:F1}pt; {col}\"><span>{System.Net.WebUtility.HtmlEncode(before)}</span><span class=\"{leaderCls}\"></span><span>{System.Net.WebUtility.HtmlEncode(after)}</span></div>");
            return;
        }

        string tag = "p";
        if (lines.Count <= 2)
        {
            if (first.DominantFontSize >= bodyFontSize * 1.55 && first.DominantFontSize >= 15.0) tag = "h1";
            else if (first.DominantFontSize >= bodyFontSize * 1.28 && first.DominantFontSize >= 13.0) tag = "h2";
            else if (first.DominantFontSize >= bodyFontSize * 1.14 && first.DominantBold) tag = "h3";
        }

        bool centered = lines.Count <= 2 && IsLineCentered(first, contentLeft, contentRight);
        bool endAligned = !centered && lines.Count <= 2 && IsLineEndAligned(first, contentLeft, contentRight);
        bool justified = !centered && !endAligned && lines.Count >= 2 && IsParagraphJustified(lines, contentLeft, contentRight);

        string align = centered ? "center" : (endAligned ? "end" : (justified ? "justify" : "start"));
        sb.Append($"      <{tag} dir=\"{dir}\" style=\"text-align: {align};\">");

        for (int lIdx = 0; lIdx < lines.Count; lIdx++)
        {
            var line = lines[lIdx];
            if (lIdx > 0) sb.Append(' ');

            string? lineLinkUri = FindMatchingHyperlinkUri(line, pageHyperlinks);
            foreach (var r in line.Runs)
            {
                string encoded = System.Net.WebUtility.HtmlEncode(r.Text);
                string? uri = lineLinkUri ?? (ExplicitUrlRegex.IsMatch(r.Text.Trim()) ? r.Text.Trim() : null);

                var styleParts = new List<string>(5)
                {
                    $"font-size: {r.FontSize:F1}pt"
                };
                if (r.IsBold) styleParts.Add("font-weight: 700");
                if (r.IsItalic) styleParts.Add("font-style: italic");
                if (!string.IsNullOrWhiteSpace(r.ColorHex) && !string.Equals(r.ColorHex, "000000", StringComparison.OrdinalIgnoreCase))
                    styleParts.Add($"color: #{r.ColorHex}");

                string spanStyle = string.Join("; ", styleParts);
                if (!string.IsNullOrEmpty(uri) && Uri.TryCreate(uri, UriKind.Absolute, out var validUri))
                {
                    sb.Append($"<a href=\"{System.Net.WebUtility.HtmlEncode(validUri.AbsoluteUri)}\" target=\"_blank\" rel=\"noopener\" style=\"{spanStyle};\">{encoded}</a>");
                }
                else
                {
                    sb.Append($"<span style=\"{spanStyle};\">{encoded}</span>");
                }
            }
        }

        sb.AppendLine($"</{tag}>");
    }

    private static void AppendHtmlTable(
        StringBuilder sb,
        DetectedTable detected,
        PagePrimitives primitives,
        PdfToWordDirectionMode directionMode)
    {
        int numCols = detected.ColumnEdgesX.Count - 1;
        int numRows = detected.RowEdgesY.Count - 1;
        bool isRtlTable = DetectIsRtlTable(detected, primitives.Glyphs, directionMode);

        var colOrder = Enumerable.Range(0, numCols).ToList();
        if (isRtlTable) colOrder.Reverse();

        string cls = detected.HasVisibleBorders ? "mnshor-table" : "mnshor-table borderless";
        sb.AppendLine($"      <table class=\"{cls}\" dir=\"{(isRtlTable ? "rtl" : "ltr")}\">");

        for (int r = 0; r < numRows; r++)
        {
            double rTop = detected.RowEdgesY[r];
            double rBot = detected.RowEdgesY[r + 1];
            string cellTag = (r == 0 && numRows > 1) ? "th" : "td";

            sb.Append("        <tr>");
            foreach (int colIdx in colOrder)
            {
                double cLeft = detected.ColumnEdgesX[colIdx];
                double cRight = detected.ColumnEdgesX[colIdx + 1];
                var cellGlyphs = ExtractCellGlyphs(primitives.Glyphs, cLeft, cRight, rTop, rBot);
                var cellLines = ClusterGlyphsIntoLines(cellGlyphs, directionMode);

                string? fillHex = detected.IsCardGrid
                    ? "F8FAFC"
                    : FindSafeCellBackgroundHex(primitives.ShadedBoxes, cLeft, cRight, rTop, rBot, cellGlyphs);
                string styleAttr = string.Empty;
                if (!string.IsNullOrEmpty(fillHex) || detected.IsCardGrid)
                {
                    var parts = new List<string>(2);
                    if (!string.IsNullOrEmpty(fillHex)) parts.Add($"background-color: #{fillHex}");
                    if (detected.IsCardGrid) parts.Add("text-align: center");
                    styleAttr = $" style=\"{string.Join("; ", parts)};\"";
                }
                string cellText = string.Join("<br/>", cellLines.Select(cl => System.Net.WebUtility.HtmlEncode(cl.PlainText)));

                sb.Append($"<{cellTag}{styleAttr}>{cellText}</{cellTag}>");
            }
            sb.AppendLine("</tr>");
        }

        sb.AppendLine("      </table>");
    }

    private static List<ArabicPdfTextNormalizer.PositionedGlyph> FilterNonTableGlyphs(
        List<ArabicPdfTextNormalizer.PositionedGlyph> glyphs,
        List<DetectedTable> tables)
    {
        if (tables.Count == 0) return glyphs;
        var filtered = new List<ArabicPdfTextNormalizer.PositionedGlyph>(glyphs.Count);
        foreach (var g in glyphs)
        {
            double cx = (g.Left + g.Right) * 0.5;
            double cy = (g.Top + g.Bottom) * 0.5;
            bool inTable = false;
            foreach (var t in tables)
            {
                if (cx >= t.Left - 3.0 && cx <= t.Right + 3.0 && cy >= t.TopY - 3.0 && cy <= t.BottomY + 3.0)
                {
                    inTable = true;
                    break;
                }
            }
            if (!inTable) filtered.Add(g);
        }
        return filtered;
    }

    private static List<ArabicPdfTextNormalizer.PositionedGlyph> ExtractCellGlyphs(
        List<ArabicPdfTextNormalizer.PositionedGlyph> glyphs,
        double cLeft,
        double cRight,
        double rTop,
        double rBot)
    {
        return glyphs.Where(g =>
        {
            double cx = (g.Left + g.Right) * 0.5;
            double cy = (g.Top + g.Bottom) * 0.5;
            return cx >= cLeft - 2.5 && cx <= cRight + 2.5 && cy >= rTop - 2.5 && cy <= rBot + 2.5;
        }).ToList();
    }

    private static bool DetectIsRtlTable(
        DetectedTable detected,
        List<ArabicPdfTextNormalizer.PositionedGlyph> glyphs,
        PdfToWordDirectionMode directionMode)
    {
        if (directionMode == PdfToWordDirectionMode.Rtl) return true;
        if (directionMode == PdfToWordDirectionMode.Ltr) return false;

        int arabicChars = 0, latinChars = 0;
        foreach (var g in glyphs)
        {
            double cx = (g.Left + g.Right) * 0.5;
            double cy = (g.Top + g.Bottom) * 0.5;
            if (cx >= detected.Left - 3 && cx <= detected.Right + 3 && cy >= detected.TopY - 3 && cy <= detected.BottomY + 3)
            {
                foreach (char ch in g.Text)
                {
                    if (ArabicPdfTextNormalizer.IsArabicChar(ch)) arabicChars++;
                    else if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) latinChars++;
                }
            }
        }
        return arabicChars > 0 && arabicChars >= latinChars * 0.35;
    }

    // =========================================================================
    // Advanced AI Vision Mode Reconstruction (Structured JSON -> Word/HTML/TXT)
    // =========================================================================

    private static void EmitAiStructuredPageToWord(
        Body body,
        AiStructuredPage aiPage,
        PdfToWordOptions options,
        double contentWidthPt,
        ref int exportedParagraphs,
        ref int exportedTables)
    {
        bool pageRtl = options.DirectionMode switch
        {
            PdfToWordDirectionMode.Rtl => true,
            PdfToWordDirectionMode.Ltr => false,
            _ => string.Equals(aiPage.Direction, "rtl", StringComparison.OrdinalIgnoreCase)
        };

        foreach (var el in aiPage.Elements)
        {
            if (el == null) continue;

            switch (el.Type)
            {
                case "table":
                {
                    var tbl = BuildAiOpenXmlTable(el, pageRtl, contentWidthPt);
                    if (tbl != null)
                    {
                        body.AppendChild(tbl);
                        exportedTables++;
                    }
                    break;
                }

                case "list":
                {
                    if (el.Items == null) break;
                    for (int i = 0; i < el.Items.Count; i++)
                    {
                        string itemText = el.Items[i]?.Trim() ?? string.Empty;
                        if (string.IsNullOrEmpty(itemText)) continue;
                        bool itemRtl = pageRtl || ArabicPdfTextNormalizer.ContainsArabic(itemText);
                        string prefix = el.Ordered ? $"{i + 1}. " : "• ";
                        body.AppendChild(BuildAiWordParagraph(
                            prefix + itemText,
                            styleId: null,
                            fontSizePt: 11.5,
                            bold: el.Bold,
                            align: el.Align,
                            fillHex: el.FillHex,
                            textHex: el.TextHex,
                            isRtl: itemRtl,
                            indentStartTwips: 320));
                        exportedParagraphs++;
                    }
                    break;
                }

                case "banner":
                {
                    if (string.IsNullOrWhiteSpace(el.Text)) break;
                    bool isRtl = pageRtl || ArabicPdfTextNormalizer.ContainsArabic(el.Text);
                    string fill = string.IsNullOrWhiteSpace(el.FillHex) ? "475569" : el.FillHex;
                    string txtColor = string.IsNullOrWhiteSpace(el.TextHex)
                        ? (IsDarkColorHex(fill) ? "FFFFFF" : "0F172A")
                        : el.TextHex;

                    body.AppendChild(BuildAiWordParagraph(
                        el.Text.Trim(),
                        styleId: null,
                        fontSizePt: 12.5,
                        bold: true,
                        align: el.Align,
                        fillHex: fill,
                        textHex: txtColor,
                        isRtl: isRtl,
                        spaceBeforeTwips: 180,
                        spaceAfterTwips: 80));
                    exportedParagraphs++;
                    break;
                }

                case "heading":
                {
                    if (string.IsNullOrWhiteSpace(el.Text)) break;
                    bool isRtl = pageRtl || ArabicPdfTextNormalizer.ContainsArabic(el.Text);
                    string styleId = el.Level switch
                    {
                        <= 1 => "Heading1",
                        2 => "Heading2",
                        _ => "Heading3"
                    };
                    double sz = el.Level switch
                    {
                        <= 1 => 18.0,
                        2 => 14.5,
                        _ => 12.5
                    };
                    body.AppendChild(BuildAiWordParagraph(
                        el.Text.Trim(),
                        styleId: styleId,
                        fontSizePt: sz,
                        bold: true,
                        align: el.Align,
                        fillHex: el.FillHex,
                        textHex: el.TextHex,
                        isRtl: isRtl,
                        spaceBeforeTwips: 200,
                        spaceAfterTwips: 100));
                    exportedParagraphs++;
                    break;
                }

                default: // paragraph
                {
                    if (string.IsNullOrWhiteSpace(el.Text)) break;
                    bool isRtl = pageRtl || ArabicPdfTextNormalizer.ContainsArabic(el.Text);
                    body.AppendChild(BuildAiWordParagraph(
                        el.Text.Trim(),
                        styleId: null,
                        fontSizePt: 11.5,
                        bold: el.Bold,
                        align: el.Align,
                        fillHex: el.FillHex,
                        textHex: el.TextHex,
                        isRtl: isRtl));
                    exportedParagraphs++;
                    break;
                }
            }
        }
    }

    private static Paragraph BuildAiWordParagraph(
        string text,
        string? styleId,
        double fontSizePt,
        bool bold,
        string align,
        string? fillHex,
        string? textHex,
        bool isRtl,
        int spaceBeforeTwips = 60,
        int spaceAfterTwips = 80,
        int indentStartTwips = 0)
    {
        var pPr = new ParagraphProperties();
        if (!string.IsNullOrEmpty(styleId))
            pPr.AppendChild(new ParagraphStyleId { Val = styleId });
        if (isRtl)
            pPr.AppendChild(new BiDi());

        var jc = align switch
        {
            "center" => JustificationValues.Center,
            "end" or "left" when isRtl => JustificationValues.End,
            "right" when !isRtl => JustificationValues.End,
            "both" or "justify" => JustificationValues.Both,
            _ => JustificationValues.Start
        };
        pPr.AppendChild(new Justification { Val = jc });

        pPr.AppendChild(new SpacingBetweenLines
        {
            Before = spaceBeforeTwips.ToString(CultureInfo.InvariantCulture),
            After = spaceAfterTwips.ToString(CultureInfo.InvariantCulture),
            Line = "276",
            LineRule = LineSpacingRuleValues.Auto
        });

        if (indentStartTwips > 0)
        {
            pPr.AppendChild(new Indentation { Start = indentStartTwips.ToString(CultureInfo.InvariantCulture) });
        }

        bool hasDarkBg = false;
        if (!string.IsNullOrEmpty(fillHex))
        {
            hasDarkBg = IsDarkColorHex(fillHex);
            pPr.AppendChild(new DocumentFormat.OpenXml.Wordprocessing.Shading
            {
                Val = ShadingPatternValues.Clear,
                Color = "auto",
                Fill = fillHex
            });
        }

        var runStyle = new ArabicPdfTextNormalizer.ReconstructedTextRun
        {
            Text = text,
            FontSize = fontSizePt,
            FontName = isRtl ? "Segoe UI" : "Calibri",
            IsBold = bold,
            IsItalic = false,
            ColorHex = string.IsNullOrEmpty(textHex) ? "000000" : textHex,
            IsRtl = isRtl
        };

        var para = new Paragraph(pPr);
        para.AppendChild(BuildOpenXmlRun(text, runStyle, isRtl, hasDarkBackground: hasDarkBg));
        return para;
    }

    private static Table? BuildAiOpenXmlTable(AiDocumentElement el, bool pageRtl, double contentWidthPt)
    {
        if (el.Rows == null || el.Rows.Count == 0)
            return null;

        bool isRtlTable = string.IsNullOrWhiteSpace(el.Direction)
            ? pageRtl
            : string.Equals(el.Direction, "rtl", StringComparison.OrdinalIgnoreCase);

        int maxCols = 1;
        foreach (var row in el.Rows)
        {
            if (row == null) continue;
            int spanSum = row.Sum(c => Math.Max(1, c?.ColSpan ?? 1));
            if (spanSum > maxCols) maxCols = spanSum;
        }

        int totalTwips = Math.Max(2400, (int)Math.Round(contentWidthPt * TwipsPerPoint));
        int baseColTwips = Math.Max(360, totalTwips / maxCols);

        var tbl = new Table();
        var tblPr = new TableProperties(
            new TableStyle { Val = "TableGrid" },
            new TableWidth { Width = totalTwips.ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa });

        if (isRtlTable)
            tblPr.AppendChild(new BiDiVisual());

        var bVal = el.Bordered ? BorderValues.Single : BorderValues.None;
        tblPr.AppendChild(new TableBorders(
            new TopBorder { Val = bVal, Size = 4, Space = 0, Color = "CBD5E1" },
            new BottomBorder { Val = bVal, Size = 4, Space = 0, Color = "CBD5E1" },
            new LeftBorder { Val = bVal, Size = 4, Space = 0, Color = "CBD5E1" },
            new RightBorder { Val = bVal, Size = 4, Space = 0, Color = "CBD5E1" },
            new InsideHorizontalBorder { Val = bVal, Size = 4, Space = 0, Color = "CBD5E1" },
            new InsideVerticalBorder { Val = bVal, Size = 4, Space = 0, Color = "CBD5E1" }));
        tbl.AppendChild(tblPr);

        var grid = new TableGrid();
        for (int c = 0; c < maxCols; c++)
            grid.AppendChild(new GridColumn { Width = baseColTwips.ToString(CultureInfo.InvariantCulture) });
        tbl.AppendChild(grid);

        // Track remaining vertical rowSpan slots per grid column for proper OpenXML VerticalMerge Continue cells
        var remainingRowSpan = new int[maxCols];

        for (int rIdx = 0; rIdx < el.Rows.Count; rIdx++)
        {
            var srcRow = el.Rows[rIdx] ?? new List<AiTableCell>();
            var tr = new TableRow();
            if (rIdx == 0 && el.Rows.Count > 1)
                tr.AppendChild(new TableRowProperties(new TableHeader()));

            int colCursor = 0;
            int cellIdx = 0;

            while (colCursor < maxCols)
            {
                if (remainingRowSpan[colCursor] > 0)
                {
                    remainingRowSpan[colCursor]--;
                    var contPr = new TableCellProperties(
                        new TableCellWidth { Width = baseColTwips.ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa },
                        new VerticalMerge { Val = MergedCellValues.Continue });
                    var emptyP = new ParagraphProperties(new SpacingBetweenLines { Before = "0", After = "0" });
                    if (isRtlTable) emptyP.AppendChild(new BiDi());
                    tr.AppendChild(new TableCell(contPr, new Paragraph(emptyP)));
                    colCursor++;
                    continue;
                }

                AiTableCell cell = cellIdx < srcRow.Count && srcRow[cellIdx] != null
                    ? srcRow[cellIdx]
                    : new AiTableCell();
                cellIdx++;

                int colSpan = Math.Clamp(cell.ColSpan, 1, maxCols - colCursor);
                int rowSpan = Math.Max(1, cell.RowSpan);
                if (rowSpan > 1)
                {
                    for (int s = 0; s < colSpan; s++)
                        remainingRowSpan[colCursor + s] = rowSpan - 1;
                }

                int cellTwips = baseColTwips * colSpan;
                var tcPr = new TableCellProperties(
                    new TableCellWidth { Width = cellTwips.ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa },
                    new TableCellVerticalAlignment { Val = TableVerticalAlignmentValues.Center },
                    new TableCellMargin(
                        new TopMargin { Width = "70", Type = TableWidthUnitValues.Dxa },
                        new BottomMargin { Width = "70", Type = TableWidthUnitValues.Dxa },
                        new LeftMargin { Width = "100", Type = TableWidthUnitValues.Dxa },
                        new RightMargin { Width = "100", Type = TableWidthUnitValues.Dxa }));

                if (colSpan > 1)
                    tcPr.AppendChild(new GridSpan { Val = colSpan });
                if (rowSpan > 1)
                    tcPr.AppendChild(new VerticalMerge { Val = MergedCellValues.Restart });

                bool cellDark = false;
                if (!string.IsNullOrEmpty(cell.FillHex))
                {
                    cellDark = IsDarkColorHex(cell.FillHex);
                    tcPr.AppendChild(new DocumentFormat.OpenXml.Wordprocessing.Shading
                    {
                        Val = ShadingPatternValues.Clear,
                        Color = "auto",
                        Fill = cell.FillHex
                    });
                }

                bool cellRtl = isRtlTable || ArabicPdfTextNormalizer.ContainsArabic(cell.Text);
                var p = BuildAiWordParagraph(
                    cell.Text,
                    styleId: null,
                    fontSizePt: 11.0,
                    bold: cell.Bold,
                    align: cell.Align,
                    fillHex: null,
                    textHex: string.IsNullOrEmpty(cell.TextHex) && cellDark ? "FFFFFF" : cell.TextHex,
                    isRtl: cellRtl,
                    spaceBeforeTwips: 20,
                    spaceAfterTwips: 20);

                // Ensure dark cell text contrast is preserved inside BuildOpenXmlRun
                if (cellDark && string.IsNullOrEmpty(cell.TextHex))
                {
                    foreach (var rPr in p.Descendants<RunProperties>())
                    {
                        rPr.RemoveAllChildren<Color>();
                        rPr.AppendChild(new Color { Val = "FFFFFF" });
                    }
                }

                tr.AppendChild(new TableCell(tcPr, p));
                colCursor += colSpan;
            }

            tbl.AppendChild(tr);
        }

        return tbl;
    }

    private static void EmitAiStructuredPageToTxt(
        StringBuilder sb,
        AiStructuredPage aiPage,
        ref int exportedParagraphs,
        ref int exportedTables)
    {
        foreach (var el in aiPage.Elements)
        {
            if (el == null) continue;
            if (el.Type == "table")
            {
                foreach (var row in el.Rows)
                {
                    if (row == null) continue;
                    sb.AppendLine(string.Join("\t", row.Select(c => (c?.Text ?? string.Empty).Replace('\n', ' '))));
                }
                sb.AppendLine();
                exportedTables++;
            }
            else if (el.Type == "list")
            {
                for (int i = 0; i < el.Items.Count; i++)
                {
                    string prefix = el.Ordered ? $"{i + 1}. " : "• ";
                    sb.AppendLine(prefix + el.Items[i]);
                    exportedParagraphs++;
                }
                sb.AppendLine();
            }
            else if (!string.IsNullOrWhiteSpace(el.Text))
            {
                sb.AppendLine(el.Text.Trim());
                sb.AppendLine();
                exportedParagraphs++;
            }
        }
    }

    private static void EmitAiStructuredPageToHtml(
        StringBuilder sb,
        AiStructuredPage aiPage,
        PdfToWordOptions options,
        ref int exportedParagraphs,
        ref int exportedTables)
    {
        bool pageRtl = options.DirectionMode switch
        {
            PdfToWordDirectionMode.Rtl => true,
            PdfToWordDirectionMode.Ltr => false,
            _ => string.Equals(aiPage.Direction, "rtl", StringComparison.OrdinalIgnoreCase)
        };
        string dirAttr = pageRtl ? "rtl" : "ltr";

        foreach (var el in aiPage.Elements)
        {
            if (el == null) continue;

            if (el.Type == "table" && el.Rows.Count > 0)
            {
                string tblDir = string.Equals(el.Direction, "ltr", StringComparison.OrdinalIgnoreCase) ? "ltr" : dirAttr;
                string cls = el.Bordered ? "mnshor-table" : "mnshor-table borderless";
                sb.AppendLine($"      <table class=\"{cls}\" dir=\"{tblDir}\">");
                foreach (var row in el.Rows)
                {
                    sb.Append("        <tr>");
                    foreach (var cell in row)
                    {
                        if (cell == null) continue;
                        var style = new StringBuilder();
                        if (!string.IsNullOrEmpty(cell.FillHex)) style.Append($"background:#{cell.FillHex};");
                        if (!string.IsNullOrEmpty(cell.TextHex)) style.Append($"color:#{cell.TextHex};");
                        else if (!string.IsNullOrEmpty(cell.FillHex) && IsDarkColorHex(cell.FillHex)) style.Append("color:#FFFFFF;");
                        if (cell.Bold) style.Append("font-weight:700;");
                        if (cell.Align == "center") style.Append("text-align:center;");
                        string cs = cell.ColSpan > 1 ? $" colspan=\"{cell.ColSpan}\"" : string.Empty;
                        string rs = cell.RowSpan > 1 ? $" rowspan=\"{cell.RowSpan}\"" : string.Empty;
                        string st = style.Length > 0 ? $" style=\"{style}\"" : string.Empty;
                        sb.Append($"<td{cs}{rs}{st}>{System.Net.WebUtility.HtmlEncode(cell.Text)}</td>");
                    }
                    sb.AppendLine("</tr>");
                }
                sb.AppendLine("      </table>");
                exportedTables++;
            }
            else if (el.Type == "list" && el.Items.Count > 0)
            {
                string tag = el.Ordered ? "ol" : "ul";
                sb.AppendLine($"      <{tag} dir=\"{dirAttr}\">");
                foreach (var item in el.Items)
                {
                    sb.AppendLine($"        <li>{System.Net.WebUtility.HtmlEncode(item)}</li>");
                    exportedParagraphs++;
                }
                sb.AppendLine($"      </{tag}>");
            }
            else if (el.Type == "banner" && !string.IsNullOrWhiteSpace(el.Text))
            {
                string fill = string.IsNullOrWhiteSpace(el.FillHex) ? "475569" : el.FillHex;
                string color = string.IsNullOrWhiteSpace(el.TextHex) ? (IsDarkColorHex(fill) ? "FFFFFF" : "0F172A") : el.TextHex;
                sb.AppendLine($"      <div dir=\"{dirAttr}\" style=\"background:#{fill};color:#{color};font-weight:700;padding:8px 14px;border-radius:4px;margin:14px 0 8px;\">{System.Net.WebUtility.HtmlEncode(el.Text)}</div>");
                exportedParagraphs++;
            }
            else if (el.Type == "heading" && !string.IsNullOrWhiteSpace(el.Text))
            {
                string tag = el.Level switch { <= 1 => "h1", 2 => "h2", _ => "h3" };
                string alignCss = el.Align == "center" ? "text-align:center;" : string.Empty;
                sb.AppendLine($"      <{tag} dir=\"{dirAttr}\" style=\"font-weight:700;{alignCss}\">{System.Net.WebUtility.HtmlEncode(el.Text)}</{tag}>");
                exportedParagraphs++;
            }
            else if (!string.IsNullOrWhiteSpace(el.Text))
            {
                var st = new StringBuilder();
                if (el.Bold) st.Append("font-weight:700;");
                if (el.Align == "center") st.Append("text-align:center;");
                if (!string.IsNullOrEmpty(el.FillHex)) st.Append($"background:#{el.FillHex};padding:6px 10px;");
                if (!string.IsNullOrEmpty(el.TextHex)) st.Append($"color:#{el.TextHex};");
                string styleAttr = st.Length > 0 ? $" style=\"{st}\"" : string.Empty;
                sb.AppendLine($"      <p dir=\"{dirAttr}\"{styleAttr}>{System.Net.WebUtility.HtmlEncode(el.Text)}</p>");
                exportedParagraphs++;
            }
        }
    }
}
