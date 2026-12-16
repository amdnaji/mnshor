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
        int garbledChars = 0;
        int validReadableChars = 0;

        foreach (var letter in page.Letters)
        {
            if (string.IsNullOrEmpty(letter.Value))
                continue;

            foreach (char ch in letter.Value)
            {
                if (char.IsWhiteSpace(ch))
                    continue;

                if (ch == '\uFFFD' ||
                    (ch >= '\uE000' && ch <= '\uF8FF') ||
                    (ch < 0x20 && ch != '\0' && ch != '\t' && ch != '\n' && ch != '\r'))
                {
                    garbledChars++;
                }
                else if (char.IsLetterOrDigit(ch))
                {
                    validReadableChars++;
                }
            }
        }

        return garbledChars >= 4 && garbledChars >= validReadableChars * 0.45;
    }

    public async Task<ExecutionResult> ConvertPdfToDocxAsync(
        DocumentItem document,
        PdfToWordOptions? options = null,
        IReadOnlyList<PdfRenderedFallbackPage>? scannedFallbacks = null,
        IProgress<(int Current, int Total, string Stage)>? progress = null,
        IReadOnlyList<PdfOcrPageResult>? ocrPageResults = null)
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

                    bool hasOcr = ocrMap.TryGetValue(pageNum, out var ocrData) && ocrData.Lines.Count > 0;
                    var primitives = ExtractPagePrimitives(page, options.IncludeImages, inspectOnly: false);

                    List<ArabicPdfTextNormalizer.ReconstructedLine> lines;
                    bool isScannedImageFallback = false;

                    if (hasOcr && ocrData != null)
                    {
                        lines = BuildLinesAndGlyphsFromOcr(ocrData, primitives, options.DirectionMode);
                        // Remove full-page background scan bitmaps when OCR successfully extracted editable text
                        if (options.LayoutMode == PdfToWordLayoutMode.FlowingEditable)
                        {
                            primitives.Images.RemoveAll(img =>
                                img.Width >= pageW * 0.72 && img.Height >= pageH * 0.72);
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
                        IsScannedImageFallback = isScannedImageFallback
                    });
                }

                // Detect & strip repeating Headers/Footers across multi-page FlowingEditable documents
                string? detectedHeaderText = null;
                bool detectedHeaderRtl = false;
                string? detectedFooterText = null;
                bool detectedFooterRtl = false;
                bool detectedFooterHasPageNumber = false;

                if (options.LayoutMode == PdfToWordLayoutMode.FlowingEditable &&
                    options.DetectHeadersAndFooters &&
                    preparedPages.Count >= 2)
                {
                    ExtractRepeatingHeadersAndFooters(
                        preparedPages,
                        out detectedHeaderText,
                        out detectedHeaderRtl,
                        out detectedFooterText,
                        out detectedFooterRtl,
                        out detectedFooterHasPageNumber);
                }

                using var outStream = new MemoryStream();
                int exportedParagraphs = 0;
                int exportedTables = 0;
                int exportedImages = 0;
                int ocrPagesCount = preparedPages.Count(p => p.IsOcrPage);
                uint drawingIdCounter = 1;

                using (var wordDoc = WordprocessingDocument.Create(outStream, WordprocessingDocumentType.Document, true))
                {
                    var mainPart = wordDoc.AddMainDocumentPart();
                    EnsureStyleDefinitions(mainPart);
                    EnsureDocumentSettings(mainPart);

                    string? headerRelId = null;
                    string? footerRelId = null;

                    if (!string.IsNullOrWhiteSpace(detectedHeaderText))
                    {
                        headerRelId = CreateHeaderPart(mainPart, detectedHeaderText, detectedHeaderRtl);
                    }

                    if (!string.IsNullOrWhiteSpace(detectedFooterText) || detectedFooterHasPageNumber)
                    {
                        footerRelId = CreateFooterPart(mainPart, detectedFooterText, detectedFooterHasPageNumber, detectedFooterRtl);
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

                        if (pData.IsScannedImageFallback)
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
                                pData.Primitives.Images,
                                options,
                                ref drawingIdCounter,
                                ref exportedParagraphs,
                                ref exportedImages);
                        }
                        else
                        {
                            var margins = EstimatePageMargins(pData.PageWidth, pData.PageHeight, pData.Lines, pData.Primitives.Images);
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
                                        headerRelId: headerRelId,
                                        footerRelId: footerRelId)));
                            body.AppendChild(sectPara);
                        }
                    }

                    bool finalRtl = options.DirectionMode == PdfToWordDirectionMode.Rtl ||
                                    (options.DirectionMode == PdfToWordDirectionMode.Auto && docHasArabic);

                    body.AppendChild(BuildSectionProperties(
                        lastPageWidth,
                        lastPageHeight,
                        lastMarginLeft,
                        lastMarginRight,
                        lastMarginTop,
                        lastMarginBottom,
                        finalRtl,
                        includeNextPageType: false,
                        headerRelId: headerRelId,
                        footerRelId: footerRelId));

                    mainPart.Document.Save();
                }

                byte[] docxBytes = outStream.ToArray();
                sw.Stop();

                string baseName = Path.GetFileNameWithoutExtension(
                    string.IsNullOrWhiteSpace(document.FileName) ? "Document.pdf" : document.FileName);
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

    private static void ExtractRepeatingHeadersAndFooters(
        List<PreparedPageData> pages,
        out string? headerText,
        out bool headerRtl,
        out string? footerText,
        out bool footerRtl,
        out bool footerHasPageNumber)
    {
        headerText = null;
        headerRtl = false;
        footerText = null;
        footerRtl = false;
        footerHasPageNumber = false;

        int minMatches = Math.Max(2, (int)Math.Ceiling(pages.Count * 0.5));

        var topCounts = new Dictionary<string, (int Count, string Sample, bool IsRtl)>(StringComparer.OrdinalIgnoreCase);
        var botCounts = new Dictionary<string, (int Count, string Sample, bool IsRtl, bool IsPageNum)>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in pages)
        {
            if (p.Lines.Count == 0) continue;

            var topLine = p.Lines[0];
            if (topLine.Bottom <= p.PageHeight * 0.105 && topLine.PlainText.Length <= 120)
            {
                string sig = NormalizeHeaderFooterSignature(topLine.PlainText);
                if (!string.IsNullOrEmpty(sig))
                {
                    if (topCounts.TryGetValue(sig, out var existing))
                        topCounts[sig] = (existing.Count + 1, existing.Sample, existing.IsRtl);
                    else
                        topCounts[sig] = (1, topLine.PlainText, topLine.IsRtl);
                }
            }

            var botLine = p.Lines[^1];
            if (botLine.Top >= p.PageHeight * 0.885 && botLine.PlainText.Length <= 120)
            {
                bool isPg = StandalonePageNumRegex.IsMatch(botLine.PlainText.Trim());
                string sig = isPg ? "__PAGENUM__" : NormalizeHeaderFooterSignature(botLine.PlainText);
                if (!string.IsNullOrEmpty(sig))
                {
                    if (botCounts.TryGetValue(sig, out var existing))
                        botCounts[sig] = (existing.Count + 1, existing.Sample, existing.IsRtl, existing.IsPageNum || isPg);
                    else
                        botCounts[sig] = (1, botLine.PlainText, botLine.IsRtl, isPg);
                }
            }
        }

        string? winningTopSig = null;
        var bestTop = topCounts.OrderByDescending(kv => kv.Value.Count).FirstOrDefault();
        if (bestTop.Key != null && bestTop.Value.Count >= minMatches)
        {
            winningTopSig = bestTop.Key;
            headerText = bestTop.Value.Sample;
            headerRtl = bestTop.Value.IsRtl;
        }

        string? winningBotSig = null;
        var bestBot = botCounts.OrderByDescending(kv => kv.Value.Count).FirstOrDefault();
        if (bestBot.Key != null && bestBot.Value.Count >= minMatches)
        {
            winningBotSig = bestBot.Key;
            footerHasPageNumber = bestBot.Value.IsPageNum;
            footerText = bestBot.Value.IsPageNum ? null : bestBot.Value.Sample;
            footerRtl = bestBot.Value.IsRtl;
        }

        // Strip matched repeating header & footer lines from each page body
        if (winningTopSig != null || winningBotSig != null)
        {
            foreach (var p in pages)
            {
                if (p.Lines.Count == 0) continue;

                if (winningTopSig != null && p.Lines.Count > 0)
                {
                    var topLine = p.Lines[0];
                    if (topLine.Bottom <= p.PageHeight * 0.105 &&
                        string.Equals(NormalizeHeaderFooterSignature(topLine.PlainText), winningTopSig, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Lines.RemoveAt(0);
                        RemoveGlyphsInBand(p.Primitives.Glyphs, topLine.Top - 2, topLine.Bottom + 2);
                    }
                }

                if (winningBotSig != null && p.Lines.Count > 0)
                {
                    var botLine = p.Lines[^1];
                    bool isPg = StandalonePageNumRegex.IsMatch(botLine.PlainText.Trim());
                    string sig = isPg ? "__PAGENUM__" : NormalizeHeaderFooterSignature(botLine.PlainText);
                    if (botLine.Top >= p.PageHeight * 0.885 &&
                        string.Equals(sig, winningBotSig, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Lines.RemoveAt(p.Lines.Count - 1);
                        RemoveGlyphsInBand(p.Primitives.Glyphs, botLine.Top - 2, botLine.Bottom + 2);
                    }
                }
            }
        }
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

    private static string CreateHeaderPart(MainDocumentPart mainPart, string text, bool isRtl)
    {
        var headerPart = mainPart.AddNewPart<HeaderPart>();
        var pPr = new ParagraphProperties(
            new Justification { Val = JustificationValues.Center },
            new SpacingBetweenLines { Before = "0", After = "60" });
        if (isRtl) pPr.AppendChild(new BiDi());

        var rPr = new RunProperties(
            new RunFonts { Ascii = isRtl ? "Arial" : "Calibri", HighAnsi = isRtl ? "Arial" : "Calibri", ComplexScript = "Arial" },
            new Color { Val = "64748B" },
            new FontSize { Val = "18" },
            new FontSizeComplexScript { Val = "18" });
        if (isRtl) rPr.AppendChild(new RightToLeftText());

        headerPart.Header = new Header(
            new Paragraph(pPr, new Run(rPr, new Text(text) { Space = SpaceProcessingModeValues.Preserve })));
        headerPart.Header.Save();
        return mainPart.GetIdOfPart(headerPart);
    }

    private static string CreateFooterPart(MainDocumentPart mainPart, string? footerText, bool includeDynamicPageNumber, bool isRtl)
    {
        var footerPart = mainPart.AddNewPart<FooterPart>();
        var pPr = new ParagraphProperties(
            new Justification { Val = JustificationValues.Center },
            new SpacingBetweenLines { Before = "60", After = "0" });
        if (isRtl) pPr.AppendChild(new BiDi());

        var para = new Paragraph(pPr);

        if (!string.IsNullOrWhiteSpace(footerText))
        {
            var rPr = new RunProperties(
                new RunFonts { Ascii = isRtl ? "Arial" : "Calibri", HighAnsi = isRtl ? "Arial" : "Calibri", ComplexScript = "Arial" },
                new Color { Val = "64748B" },
                new FontSize { Val = "18" },
                new FontSizeComplexScript { Val = "18" });
            if (isRtl) rPr.AppendChild(new RightToLeftText());
            para.AppendChild(new Run(rPr, new Text(footerText) { Space = SpaceProcessingModeValues.Preserve }));
        }
        else if (includeDynamicPageNumber)
        {
            // Dynamic Microsoft Word PAGE field
            para.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.Begin }));
            para.AppendChild(new Run(new FieldCode(" PAGE ") { Space = SpaceProcessingModeValues.Preserve }));
            para.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.Separate }));
            para.AppendChild(new Run(
                new RunProperties(new Color { Val = "64748B" }, new FontSize { Val = "18" }),
                new Text("1")));
            para.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.End }));
        }

        footerPart.Footer = new Footer(para);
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

                    if (result.Glyphs.Count >= 15 &&
                        (right - left) >= pageW * 0.95 &&
                        (bottomY - topY) >= pageH * 0.95)
                    {
                        continue;
                    }

                    byte[]? pngBytes = TryDecodePdfImageToPng(pdfImg);
                    if (pngBytes is { Length: > 0 })
                    {
                        result.Images.Add(new ExtractedImageElement
                        {
                            PngBytes = pngBytes,
                            Left = left,
                            Right = right,
                            TopY = topY,
                            BottomY = bottomY
                        });
                    }
                }
            }
            catch { }
        }

        return result;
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

        var sorted = glyphs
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

        tables.Sort(static (a, b) => a.TopY.CompareTo(b.TopY));
        return tables;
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

            for (int j = i + 1; j < hBands.Count; j++)
            {
                if (usedBands[j]) continue;
                var cand = hBands[j];

                bool sameLeft = Math.Abs(cand.Left - seed.Left) <= 18.0;
                bool sameRight = Math.Abs(cand.Right - seed.Right) <= 18.0;
                bool gapReasonable = cand.Y - group[^1].Y <= 140.0 && cand.Y - group[^1].Y >= 8.0;

                if (sameLeft && sameRight && gapReasonable)
                {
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

        if (options.IncludeImages)
        {
            foreach (var img in primitives.Images)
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

                    var para = BuildFlowingParagraph(
                        mainPart,
                        pItem.Lines,
                        pageW,
                        margins,
                        bodyFontSize,
                        verticalGapPt,
                        primitives.Hyperlinks,
                        dividerHex);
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

        if (IsLineCentered(prev, contentLeft, contentRight) || IsLineCentered(next, contentLeft, contentRight))
            return false;

        // If 2-column lines have completely disjoint horizontal spans, never merge across columns!
        if (prev.Right < next.Left - 8.0 || next.Right < prev.Left - 8.0)
            return false;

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

    private static Paragraph BuildFlowingParagraph(
        MainDocumentPart mainPart,
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        double pageW,
        PageMargins margins,
        double bodyFontSize,
        double verticalGapBeforePt,
        List<ExtractedHyperlink> pageHyperlinks,
        string? bottomDividerHex)
    {
        var first = lines[0];
        bool isRtl = first.IsRtl;
        double contentLeft = margins.Left;
        double contentRight = pageW - margins.Right;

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
        bool justified = !centered && lines.Count >= 2 && IsParagraphJustified(lines, contentLeft, contentRight);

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
            : (justified ? JustificationValues.Both : JustificationValues.Start);
        pPr.AppendChild(new Justification { Val = jcVal });

        int beforeTwips = (int)Math.Clamp(Math.Round(Math.Max(0, verticalGapBeforePt - 2.0) * TwipsPerPoint), 0, 480);
        pPr.AppendChild(new SpacingBetweenLines
        {
            Before = beforeTwips.ToString(CultureInfo.InvariantCulture),
            After = "80",
            Line = "276",
            LineRule = LineSpacingRuleValues.Auto
        });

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

        if (!centered)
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
                    para.AppendChild(BuildOpenXmlRun(r.Text, r, isRtl));
                }
            }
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

    private static Run BuildOpenXmlRun(
        string text,
        ArabicPdfTextNormalizer.ReconstructedTextRun style,
        bool paragraphIsRtl,
        bool forceHyperlinkStyle = false)
    {
        var rPr = new RunProperties();

        string fontName = style.FontName;
        rPr.AppendChild(new RunFonts
        {
            Ascii = fontName,
            HighAnsi = fontName,
            ComplexScript = ArabicPdfTextNormalizer.ContainsArabic(text) || style.IsRtl ? fontName : "Arial"
        });

        if (style.IsBold)
        {
            rPr.AppendChild(new Bold());
            rPr.AppendChild(new BoldComplexScript());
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
            rPr.AppendChild(new Color { Val = style.ColorHex });
        }

        int halfPoints = (int)Math.Clamp(Math.Round(style.FontSize * 2.0), 12, 192);
        string hpStr = halfPoints.ToString(CultureInfo.InvariantCulture);
        rPr.AppendChild(new FontSize { Val = hpStr });
        rPr.AppendChild(new FontSizeComplexScript { Val = hpStr });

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

                string? cellFill = FindCellBackgroundHex(primitives.ShadedBoxes, cLeft, cRight, rTop, rBot);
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
                        pPr.AppendChild(new SpacingBetweenLines { Before = "20", After = "20", Line = "240", LineRule = LineSpacingRuleValues.Auto });

                        var p = new Paragraph(pPr);
                        foreach (var run in cl.Runs)
                        {
                            p.AppendChild(BuildOpenXmlRun(run.Text, run, cl.IsRtl || isRtlTable));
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

    private static void EmitExactFramePage(
        MainDocumentPart mainPart,
        Body body,
        double pageW,
        double pageH,
        List<ArabicPdfTextNormalizer.ReconstructedLine> lines,
        List<ExtractedImageElement> images,
        PdfToWordOptions options,
        ref uint drawingIdCounter,
        ref int exportedParagraphs,
        ref int exportedImages)
    {
        if (options.IncludeImages)
        {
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

            var para = new Paragraph(pPr);
            foreach (var r in line.Runs)
            {
                para.AppendChild(BuildOpenXmlRun(r.Text, r, line.IsRtl));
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
            RelativeHeight = 1U,
            BehindDoc = true,
            Locked = false,
            LayoutInCell = true,
            AllowOverlap = true
        };

        return new Paragraph(
            new ParagraphProperties(new SpacingBetweenLines { Before = "0", After = "0" }),
            new Run(new Drawing(anchor)));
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
                        new RunFonts { Ascii = "Calibri", HighAnsi = "Calibri", ComplexScript = "Arial" },
                        new FontSize { Val = "22" },
                        new FontSizeComplexScript { Val = "22" })),
                new ParagraphPropertiesDefault(
                    new ParagraphPropertiesBaseStyle(
                        new SpacingBetweenLines { After = "120", Line = "276", LineRule = LineSpacingRuleValues.Auto }))));

        styles.AppendChild(CreateParagraphStyle("Normal", "Normal", isDefault: true, fontHalfPts: 22, bold: false));
        styles.AppendChild(CreateParagraphStyle("Heading1", "heading 1", isDefault: false, fontHalfPts: 36, bold: true));
        styles.AppendChild(CreateParagraphStyle("Heading2", "heading 2", isDefault: false, fontHalfPts: 28, bold: true));
        styles.AppendChild(CreateParagraphStyle("Heading3", "heading 3", isDefault: false, fontHalfPts: 24, bold: true));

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
}
