using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Mnshor.Engines;
using Mnshor.Models;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;
using Xunit;

namespace Mnshor.Tests;

public class PdfToWordTests
{
    static PdfToWordTests()
    {
        if (!OperatingSystem.IsWindows())
        {
            RegisterBundledWebFonts();
        }
        PdfSharp.Fonts.GlobalFontSettings.FontResolver ??= new SystemFontResolver();
    }

    private static void RegisterBundledWebFonts()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? fontsDir = null;
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Mnshor", "wwwroot", "fonts");
            if (Directory.Exists(candidate))
            {
                fontsDir = candidate;
                break;
            }
            dir = dir.Parent;
        }

        if (fontsDir == null) return;

        void TryRegister(string file, string family, bool isBold = false, bool isArabic = false)
        {
            var path = Path.Combine(fontsDir, file);
            if (File.Exists(path))
            {
                FontAssetRegistry.RegisterFont(
                    family,
                    File.ReadAllBytes(path),
                    isBold: isBold,
                    isArabic: isArabic,
                    aliases: ["Arial", "Segoe UI", "Calibri", "Tahoma", "arial.ttf", "segoeui.ttf"]);
            }
        }

        TryRegister("IBMPlexSansArabic-Regular.ttf", "IBM Plex Sans Arabic", isArabic: true);
        TryRegister("IBMPlexSansArabic-Bold.ttf", "IBM Plex Sans Arabic", isBold: true, isArabic: true);
    }

    private readonly LocalPdfToWordConverter _pdfToWord = new();
    private readonly LocalWordConverter _wordToPdf = new();

    [Fact]
    public void ArabicNormalizer_VisualPresentationFormsAndLtrNumbers_ReconstructsCleanLogicalText()
    {
        // Simulate visual coordinates on a PDF line (X=0 at left, X=500 at right):
        // Rightmost word: "منشور" in Presentation Forms-B (مـ U+FEE3, ـنـ U+FEE8, ـشـ U+FEB8, ـو U+FEEE, ر U+FEAD)
        // Middle LTR island: "2026" ('2' at X=370 .. '6' at X=394)
        // Leftmost Arabic ligature: "لا" (U+FEFB)
        var glyphs = new List<ArabicPdfTextNormalizer.PositionedGlyph>
        {
            // Leftmost: "لا" ligature
            new("\uFEFB", Left: 330, Right: 342, Bottom: 100, Top: 86, FontSize: 14, FontName: "ABCDEF+Cairo-Bold", IsBold: true, IsItalic: false, ColorHex: "000000"),

            // Middle LTR island: "2026" (stored left-to-right visually)
            new("2", Left: 370, Right: 377, Bottom: 100, Top: 86, FontSize: 14, FontName: "Cairo-Regular", IsBold: false, IsItalic: false, ColorHex: "000000"),
            new("0", Left: 377, Right: 384, Bottom: 100, Top: 86, FontSize: 14, FontName: "Cairo-Regular", IsBold: false, IsItalic: false, ColorHex: "000000"),
            new("2", Left: 384, Right: 391, Bottom: 100, Top: 86, FontSize: 14, FontName: "Cairo-Regular", IsBold: false, IsItalic: false, ColorHex: "000000"),
            new("6", Left: 391, Right: 398, Bottom: 100, Top: 86, FontSize: 14, FontName: "Cairo-Regular", IsBold: false, IsItalic: false, ColorHex: "000000"),

            // Rightmost Arabic word "منشور" stored in visual X coordinates (ر on left .. مـ on right)
            new("\uFEAD", Left: 430, Right: 437, Bottom: 100, Top: 86, FontSize: 14, FontName: "Cairo-Regular", IsBold: false, IsItalic: false, ColorHex: "000000"), // ر
            new("\uFEEE", Left: 438, Right: 445, Bottom: 100, Top: 86, FontSize: 14, FontName: "Cairo-Regular", IsBold: false, IsItalic: false, ColorHex: "000000"), // ـو
            new("\uFEB8", Left: 445, Right: 455, Bottom: 100, Top: 86, FontSize: 14, FontName: "Cairo-Regular", IsBold: false, IsItalic: false, ColorHex: "000000"), // ـشـ
            new("\uFEE8", Left: 455, Right: 462, Bottom: 100, Top: 86, FontSize: 14, FontName: "Cairo-Regular", IsBold: false, IsItalic: false, ColorHex: "000000"), // ـنـ
            new("\uFEE3", Left: 462, Right: 470, Bottom: 100, Top: 86, FontSize: 14, FontName: "Cairo-Regular", IsBold: false, IsItalic: false, ColorHex: "000000"), // مـ
            // Isolated Presentation Form Fatha (U+FE76) overlapping 'مـ' — must NOT inject FormKC U+0020 space!
            new("\uFE76", Left: 463, Right: 469, Bottom: 88, Top: 82, FontSize: 14, FontName: "Cairo-Regular", IsBold: false, IsItalic: false, ColorHex: "000000"),
            // Unmapped .notdef NUL glyph (0x00) emitted by Windows TrueType shapers — must be stripped cleanly!
            new("\0", Left: 470, Right: 470.5, Bottom: 100, Top: 86, FontSize: 14, FontName: "Cairo\0-Regular", IsBold: false, IsItalic: false, ColorHex: "000000")
        };

        var line = ArabicPdfTextNormalizer.ReconstructLine(glyphs);

        Assert.True(line.IsRtl);
        Assert.Equal("مَنشور 2026 لا", line.PlainText);
    }

    [Fact]
    public async Task RoundTrip_EnglishDocxToPdf_ThenPdfToWord_ReconstructsHeadingsParagraphsAndTable()
    {
        byte[] sourceDocx = BuildSampleDocx(
            headingText: "Annual Financial Report 2026",
            bodyText: "This confidential report is processed locally in memory without any cloud uploads.",
            isRtl: false,
            tableRows:
            [
                ["Department", "Budget", "Status"],
                ["Engineering", "$120,000", "Approved"],
                ["Security", "$85,000", "Completed"]
            ]);

        var pdfRes = await _wordToPdf.ConvertToPdfAsync(new DocumentItem
        {
            FileName = "Report.docx",
            Data = sourceDocx,
            Size = sourceDocx.Length
        });
        Assert.True(pdfRes.Success, pdfRes.ErrorMessage);

        var inspection = _pdfToWord.InspectPdf(pdfRes.OutputData);
        Assert.True(inspection.IsValid, inspection.ErrorMessage);
        Assert.Equal(1, inspection.PageCount);
        Assert.Equal(1, inspection.TextPageCount);
        Assert.Equal(0, inspection.ScannedPageCount);
        Assert.True(inspection.DetectedTableCount >= 1);

        var docxRes = await _pdfToWord.ConvertPdfToDocxAsync(new DocumentItem
        {
            FileName = "Report.pdf",
            Data = pdfRes.OutputData,
            Size = pdfRes.OutputData.Length
        });

        Assert.True(docxRes.Success, docxRes.ErrorMessage);
        Assert.Equal("Report.docx", docxRes.OutputFileName);
        Assert.True(docxRes.OutputData.Length > 1000);

        using var ms = new MemoryStream(docxRes.OutputData, writable: false);
        using var outDoc = WordprocessingDocument.Open(ms, isEditable: false);
        var body = outDoc.MainDocumentPart!.Document!.Body!;

        string allText = body.InnerText;
        Assert.Contains("Annual Financial Report 2026", allText);
        Assert.Contains("confidential report", allText);

        var tables = body.Elements<Table>().ToList();
        Assert.NotEmpty(tables);
        Assert.Contains("Engineering", tables[0].InnerText);
        Assert.Contains("Approved", tables[0].InnerText);
    }

    [Fact]
    public async Task ArabicPdf_WithTableAndNumbers_ProducesRtlBidiWordDocument()
    {
        byte[] arabicDocx = BuildSampleDocx(
            headingText: "اتفاقية مشروع منشور 2026",
            bodyText: "تتم معالجة جميع المستندات محليا داخل المتصفح بسرعة عالية.",
            isRtl: true,
            tableRows:
            [
                ["البند", "الكمية", "التكلفة"],
                ["الخوادم", "0", "مجاني"],
                ["الخصوصية", "100", "مضمونة"]
            ]);

        var pdfRes = await _wordToPdf.ConvertToPdfAsync(new DocumentItem
        {
            FileName = "ArabicContract.docx",
            Data = arabicDocx,
            Size = arabicDocx.Length
        });
        Assert.True(pdfRes.Success, pdfRes.ErrorMessage);

        var inspection = _pdfToWord.InspectPdf(pdfRes.OutputData);
        Assert.True(inspection.IsValid);
        Assert.True(inspection.HasArabicContent);

        var docxRes = await _pdfToWord.ConvertPdfToDocxAsync(new DocumentItem
        {
            FileName = "ArabicContract.pdf",
            Data = pdfRes.OutputData,
            Size = pdfRes.OutputData.Length
        });
        Assert.True(docxRes.Success, docxRes.ErrorMessage);

        using var ms = new MemoryStream(docxRes.OutputData, writable: false);
        using var outDoc = WordprocessingDocument.Open(ms, isEditable: false);
        var body = outDoc.MainDocumentPart!.Document!.Body!;

        // Verify BiDi tags exist on paragraphs and tables
        Assert.NotEmpty(body.Descendants<BiDi>());
        string fullText = body.InnerText;
        Assert.Contains("2026", fullText);
        Assert.Contains("منشور", fullText);

        var tables = body.Elements<Table>().ToList();
        Assert.NotEmpty(tables);
        Assert.NotNull(tables[0].GetFirstChild<TableProperties>()?.GetFirstChild<BiDiVisual>());
    }

    [Fact]
    public async Task ExactFramesMode_WithSelectedPageSubset_CreatesPositionedWordFrames()
    {
        using var pdf = new PdfDocument();
        for (int i = 1; i <= 3; i++)
        {
            var page = pdf.AddPage();
            using var gfx = XGraphics.FromPdfPage(page);
            var font = new XFont("Arial", 14, XFontStyleEx.Bold);
            gfx.DrawString($"Certificate Page {i}", font, XBrushes.Black, new XPoint(120, 150));
        }

        byte[] pdfBytes;
        using (var pdfMs = new MemoryStream())
        {
            pdf.Save(pdfMs, false);
            pdfBytes = pdfMs.ToArray();
        }

        var options = new PdfToWordOptions
        {
            LayoutMode = PdfToWordLayoutMode.ExactFrames,
            SelectedPages = [1, 3]
        };

        var res = await _pdfToWord.ConvertPdfToDocxAsync(
            new DocumentItem { FileName = "Cert.pdf", Data = pdfBytes, Size = pdfBytes.Length },
            options);

        Assert.True(res.Success, res.ErrorMessage);

        using var ms = new MemoryStream(res.OutputData, writable: false);
        using var outDoc = WordprocessingDocument.Open(ms, isEditable: false);
        var body = outDoc.MainDocumentPart!.Document!.Body!;

        Assert.NotEmpty(body.Descendants<FrameProperties>());
        Assert.Contains("Certificate Page 1", body.InnerText);
        Assert.DoesNotContain("Certificate Page 2", body.InnerText);
        Assert.Contains("Certificate Page 3", body.InnerText);
    }

    [Fact]
    public async Task ScannedImageOnlyPdf_DetectsScannedPageAndEmbedsImageIntoWord()
    {
        // Build a raster PNG in memory and embed into an image-only PDF page (0 text glyphs)
        byte[] pngBytes;
        using (var bmp = new SKBitmap(300, 200))
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(new SKColor(240, 245, 255));
            using var paint = new SKPaint { Color = new SKColor(30, 64, 175), IsAntialias = true };
            canvas.DrawRect(40, 40, 220, 120, paint);
            using var skImg = SKImage.FromBitmap(bmp);
            using var encoded = skImg.Encode(SKEncodedImageFormat.Png, 100);
            pngBytes = encoded.ToArray();
        }

        byte[] scannedPdfBytes;
        using (var pdf = new PdfDocument())
        {
            var page = pdf.AddPage();
            using var gfx = XGraphics.FromPdfPage(page);
            using var imgStream = new MemoryStream(pngBytes, writable: false);
            using var xImg = XImage.FromStream(imgStream);
            gfx.DrawImage(xImg, 50, 50, 400, 300);

            using var outPdf = new MemoryStream();
            pdf.Save(outPdf, false);
            scannedPdfBytes = outPdf.ToArray();
        }

        var inspection = _pdfToWord.InspectPdf(scannedPdfBytes);
        Assert.True(inspection.IsValid);
        Assert.Equal(1, inspection.ScannedPageCount);
        Assert.Contains(1, inspection.ScannedPageNumbers);

        var res = await _pdfToWord.ConvertPdfToDocxAsync(
            new DocumentItem { FileName = "Scanned.pdf", Data = scannedPdfBytes, Size = scannedPdfBytes.Length });

        Assert.True(res.Success, res.ErrorMessage);

        using var ms = new MemoryStream(res.OutputData, writable: false);
        using var outDoc = WordprocessingDocument.Open(ms, isEditable: false);
        Assert.Single(outDoc.MainDocumentPart!.ImageParts);
        Assert.NotEmpty(outDoc.MainDocumentPart.Document!.Body!.Descendants<Drawing>());
    }

    [Fact]
    public async Task SpatialOcrIngestion_ScannedArabicPage_ReconstructsHeadingTableAndSuppressesFullPageScanBitmap()
    {
        // Create a full-page scanned image-only PDF
        byte[] pngBytes;
        using (var bmp = new SKBitmap(595, 842))
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var skImg = SKImage.FromBitmap(bmp);
            using var encoded = skImg.Encode(SKEncodedImageFormat.Png, 100);
            pngBytes = encoded.ToArray();
        }

        byte[] scannedPdfBytes;
        using (var pdf = new PdfDocument())
        {
            var page = pdf.AddPage();
            using var gfx = XGraphics.FromPdfPage(page);
            using var imgStream = new MemoryStream(pngBytes, writable: false);
            using var xImg = XImage.FromStream(imgStream);
            gfx.DrawImage(xImg, 0, 0, page.Width.Point, page.Height.Point);

            using var outPdf = new MemoryStream();
            pdf.Save(outPdf, false);
            scannedPdfBytes = outPdf.ToArray();
        }

        var ocrPage = new PdfOcrPageResult
        {
            PageNumber = 1,
            PageWidthPt = 595,
            PageHeightPt = 842,
            MeanConfidence = 93,
            Lines =
            [
                new PdfOcrLine
                {
                    BlockNum = 1, ParNum = 1, LineNum = 1,
                    LeftPt = 200, RightPt = 400, TopPt = 60, BottomPt = 84, FontSizePt = 20, Confidence = 96,
                    Words =
                    [
                        new PdfOcrWord { Text = "تقرير", LeftPt = 350, RightPt = 400, TopPt = 60, BottomPt = 84, Confidence = 97 },
                        new PdfOcrWord { Text = "منشور", LeftPt = 285, RightPt = 340, TopPt = 60, BottomPt = 84, Confidence = 96 },
                        new PdfOcrWord { Text = "2026", LeftPt = 200, RightPt = 260, TopPt = 60, BottomPt = 84, Confidence = 95 }
                    ]
                },
                new PdfOcrLine
                {
                    BlockNum = 2, ParNum = 1, LineNum = 1,
                    LeftPt = 80, RightPt = 510, TopPt = 130, BottomPt = 144, FontSizePt = 11, Confidence = 94,
                    Words =
                    [
                        new PdfOcrWord { Text = "البند", LeftPt = 450, RightPt = 510, TopPt = 130, BottomPt = 144, Confidence = 95 },
                        new PdfOcrWord { Text = "الكمية", LeftPt = 280, RightPt = 340, TopPt = 130, BottomPt = 144, Confidence = 94 },
                        new PdfOcrWord { Text = "الحالة", LeftPt = 80, RightPt = 140, TopPt = 130, BottomPt = 144, Confidence = 93 }
                    ]
                },
                new PdfOcrLine
                {
                    BlockNum = 2, ParNum = 1, LineNum = 2,
                    LeftPt = 80, RightPt = 510, TopPt = 152, BottomPt = 166, FontSizePt = 11, Confidence = 93,
                    Words =
                    [
                        new PdfOcrWord { Text = "الخصوصية", LeftPt = 440, RightPt = 510, TopPt = 152, BottomPt = 166, Confidence = 94 },
                        new PdfOcrWord { Text = "100", LeftPt = 290, RightPt = 330, TopPt = 152, BottomPt = 166, Confidence = 95 },
                        new PdfOcrWord { Text = "ممتازة", LeftPt = 80, RightPt = 140, TopPt = 152, BottomPt = 166, Confidence = 92 }
                    ]
                },
                new PdfOcrLine
                {
                    BlockNum = 2, ParNum = 1, LineNum = 3,
                    LeftPt = 80, RightPt = 510, TopPt = 174, BottomPt = 188, FontSizePt = 11, Confidence = 93,
                    Words =
                    [
                        new PdfOcrWord { Text = "السرعة", LeftPt = 450, RightPt = 510, TopPt = 174, BottomPt = 188, Confidence = 94 },
                        new PdfOcrWord { Text = "200", LeftPt = 290, RightPt = 330, TopPt = 174, BottomPt = 188, Confidence = 93 },
                        new PdfOcrWord { Text = "فورية", LeftPt = 80, RightPt = 140, TopPt = 174, BottomPt = 188, Confidence = 92 }
                    ]
                }
            ]
        };

        var res = await _pdfToWord.ConvertPdfToDocxAsync(
            new DocumentItem { FileName = "ScannedArabic.pdf", Data = scannedPdfBytes, Size = scannedPdfBytes.Length },
            options: new PdfToWordOptions { LayoutMode = PdfToWordLayoutMode.FlowingEditable, DetectTables = true },
            ocrPageResults: [ocrPage]);

        Assert.True(res.Success, res.ErrorMessage);
        Assert.Contains("1 OCR page", res.Summary);

        using var ms = new MemoryStream(res.OutputData, writable: false);
        using var outDoc = WordprocessingDocument.Open(ms, isEditable: false);
        var body = outDoc.MainDocumentPart!.Document!.Body!;

        // Full-page scan bitmap should be suppressed once OCR extracted editable text
        Assert.Empty(outDoc.MainDocumentPart.ImageParts);
        Assert.Contains("تقرير منشور 2026", body.InnerText);
        Assert.NotEmpty(body.Descendants<BiDi>());

        // Borderless aligned OCR rows should be reconstructed into a real RTL Word table
        var tables = body.Elements<Table>().ToList();
        Assert.NotEmpty(tables);
        Assert.NotNull(tables[0].GetFirstChild<TableProperties>()?.GetFirstChild<BiDiVisual>());
        Assert.Contains("الخصوصية", tables[0].InnerText);
    }

    [Fact]
    public async Task MultiPagePdf_RepeatingHeadersAndFooters_ExtractsIntoOpenXmlHeaderAndFooterParts()
    {
        byte[] pdfBytes;
        using (var pdf = new PdfDocument())
        {
            var headerFont = new XFont("Arial", 9, XFontStyleEx.Regular);
            var bodyFont = new XFont("Arial", 12, XFontStyleEx.Regular);

            for (int p = 1; p <= 3; p++)
            {
                var page = pdf.AddPage();
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawString("Mnshor Confidential Header", headerFont, XBrushes.Gray, new XPoint(210, 35));
                gfx.DrawString($"Unique Body Paragraph for Section {p}.", bodyFont, XBrushes.Black, new XPoint(55, 160));
                gfx.DrawString($"Page {p} of 3", headerFont, XBrushes.Gray, new XPoint(260, page.Height.Point - 32));
            }

            using var outPdf = new MemoryStream();
            pdf.Save(outPdf, false);
            pdfBytes = outPdf.ToArray();
        }

        var res = await _pdfToWord.ConvertPdfToDocxAsync(
            new DocumentItem { FileName = "MultiPage.pdf", Data = pdfBytes, Size = pdfBytes.Length },
            new PdfToWordOptions { DetectHeadersAndFooters = true });

        Assert.True(res.Success, res.ErrorMessage);

        using var ms = new MemoryStream(res.OutputData, writable: false);
        using var outDoc = WordprocessingDocument.Open(ms, isEditable: false);

        var headerParts = outDoc.MainDocumentPart!.HeaderParts.ToList();
        Assert.Single(headerParts);
        Assert.Contains("Mnshor Confidential Header", headerParts[0].Header!.InnerText);

        var footerParts = outDoc.MainDocumentPart.FooterParts.ToList();
        Assert.Single(footerParts);
        Assert.Contains("PAGE", footerParts[0].Footer!.InnerXml);

        // Header should not be duplicated inside body paragraphs
        string bodyText = outDoc.MainDocumentPart.Document!.Body!.InnerText;
        Assert.DoesNotContain("Mnshor Confidential Header", bodyText);
        Assert.Contains("Unique Body Paragraph for Section 1", bodyText);
        Assert.Contains("Unique Body Paragraph for Section 3", bodyText);
    }

    [Fact]
    public async Task TwoColumnLayout_And_ExplicitUrlHyperlink_PreservesColumnReadingOrderAndClickableLink()
    {
        byte[] pdfBytes;
        using (var pdf = new PdfDocument())
        {
            var page = pdf.AddPage();
            using var gfx = XGraphics.FromPdfPage(page);
            var titleFont = new XFont("Arial", 18, XFontStyleEx.Bold);
            var bodyFont = new XFont("Arial", 11, XFontStyleEx.Regular);

            gfx.DrawString("Two Column Research Brief", titleFont, XBrushes.Black, new XPoint(160, 70));

            // Left column (X = 50..250)
            gfx.DrawString("LeftCol Line One alpha beta gamma delta.", bodyFont, XBrushes.Black, new XPoint(50, 140));
            gfx.DrawString("LeftCol Line Two epsilon zeta eta theta.", bodyFont, XBrushes.Black, new XPoint(50, 162));
            gfx.DrawString("LeftCol Line Three iota kappa lambda mu.", bodyFont, XBrushes.Black, new XPoint(50, 184));
            gfx.DrawString("LeftCol Line Four nu xi omicron pi rho.", bodyFont, XBrushes.Black, new XPoint(50, 206));

            // Right column (X = 330..535)
            gfx.DrawString("RightCol Line One first second third fourth.", bodyFont, XBrushes.Black, new XPoint(330, 140));
            gfx.DrawString("RightCol Line Two fifth sixth seventh eighth.", bodyFont, XBrushes.Black, new XPoint(330, 162));
            gfx.DrawString("RightCol Line Three ninth tenth eleventh.", bodyFont, XBrushes.Black, new XPoint(330, 184));
            gfx.DrawString("https://mnshor.ai", bodyFont, XBrushes.Blue, new XPoint(330, 206));

            using var outPdf = new MemoryStream();
            pdf.Save(outPdf, false);
            pdfBytes = outPdf.ToArray();
        }

        var res = await _pdfToWord.ConvertPdfToDocxAsync(
            new DocumentItem { FileName = "TwoCol.pdf", Data = pdfBytes, Size = pdfBytes.Length },
            new PdfToWordOptions { DetectTables = true });

        Assert.True(res.Success, res.ErrorMessage);

        using var ms = new MemoryStream(res.OutputData, writable: false);
        using var outDoc = WordprocessingDocument.Open(ms, isEditable: false);
        var body = outDoc.MainDocumentPart!.Document!.Body!;
        string text = body.InnerText;

        int leftEndIdx = text.IndexOf("LeftCol Line Four", StringComparison.Ordinal);
        int rightStartIdx = text.IndexOf("RightCol Line One", StringComparison.Ordinal);
        Assert.True(leftEndIdx >= 0 && rightStartIdx > leftEndIdx,
            $"Expected all Left Column lines before Right Column lines. Actual text: {text}");

        var links = body.Descendants<Hyperlink>().ToList();
        Assert.NotEmpty(links);
        Assert.Contains(outDoc.MainDocumentPart.HyperlinkRelationships, r => r.Uri.AbsoluteUri.StartsWith("https://mnshor.ai"));
    }

    private static byte[] BuildSampleDocx(
        string headingText,
        string bodyText,
        bool isRtl,
        string[][] tableRows)
    {
        using var ms = new MemoryStream();
        using (var wordDoc = WordprocessingDocument.Create(ms, DocumentFormat.OpenXml.WordprocessingDocumentType.Document, true))
        {
            var mainPart = wordDoc.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());

            var hPr = new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" });
            if (isRtl) hPr.AppendChild(new BiDi());
            var hRunPr = new RunProperties(new Bold(), new FontSize { Val = "36" });
            body.AppendChild(new Paragraph(hPr, new Run(hRunPr, new Text(headingText))));

            var bPr = new ParagraphProperties();
            if (isRtl) bPr.AppendChild(new BiDi());
            body.AppendChild(new Paragraph(bPr, new Run(new RunProperties(new FontSize { Val = "24" }), new Text(bodyText))));

            var tbl = new Table(
                new TableProperties(
                    new TableBorders(
                        new TopBorder { Val = BorderValues.Single, Size = 6, Color = "334155" },
                        new BottomBorder { Val = BorderValues.Single, Size = 6, Color = "334155" },
                        new LeftBorder { Val = BorderValues.Single, Size = 6, Color = "334155" },
                        new RightBorder { Val = BorderValues.Single, Size = 6, Color = "334155" },
                        new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "94A3B8" },
                        new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "94A3B8" })));

            foreach (var rowCells in tableRows)
            {
                var tr = new TableRow();
                foreach (var cellText in rowCells)
                {
                    var tcPr = new TableCellProperties(new TableCellWidth { Width = "2400", Type = TableWidthUnitValues.Dxa });
                    var cpPr = new ParagraphProperties();
                    if (isRtl) cpPr.AppendChild(new BiDi());
                    tr.AppendChild(new TableCell(tcPr, new Paragraph(cpPr, new Run(new Text(cellText)))));
                }
                tbl.AppendChild(tr);
            }

            body.AppendChild(tbl);
            mainPart.Document.Save();
        }

        return ms.ToArray();
    }
}
