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
    public void ArabicNormalizer_ExplicitNarrowSpaces_UrlAndPhoneAndBrackets_PreservesCleanLogicalOrder()
    {
        // 1. Narrow explicit space glyphs between Arabic words (HRSD-style tight metrics) must NOT be dropped
        var narrowSpaceGlyphs = new List<ArabicPdfTextNormalizer.PositionedGlyph>
        {
            // Visual LTR: "الرقمي" on left, explicit narrow space, "التحول" on right
            new("ي", 62.69, 74.05, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("م", 73.26, 83.21, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("ق", 82.57, 89.17, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("ر", 89.71, 95.98, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("ل", 95.29, 98.53, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("ا", 101.29, 105.14, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new(" ", 103.43, 106.54, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("ل", 107.30, 115.16, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("و", 116.78, 123.84, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("ح", 123.14, 133.07, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("ت", 132.48, 138.19, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("ل", 137.54, 140.78, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF"),
            new("ا", 143.57, 144.72, 68.2, 50.2, 18, "ABCDEE+HRSD-Regular", false, false, "FFFFFF")
        };
        var spaceLine = ArabicPdfTextNormalizer.ReconstructLine(narrowSpaceGlyphs);
        Assert.Equal("التحول الرقمي", spaceLine.PlainText);
        Assert.Equal("Segoe UI", spaceLine.Runs[0].FontName);
        Assert.Equal(100, spaceLine.Runs[0].WidthScalePercent);

        // 2. Arabic label + colon + URL must NOT merge or reverse the URL
        var urlGlyphs = new List<ArabicPdfTextNormalizer.PositionedGlyph>();
        string url = "https://masar.sa/Login";
        double x = 200;
        foreach (char c in url)
        {
            urlGlyphs.Add(new(c.ToString(), x, x + 5.0, 100, 86, 14, "Arial", false, false, "0563C1"));
            x += 5.5;
        }
        // Tight colon + Arabic word "الرابط" immediately to the right
        urlGlyphs.Add(new(":", x + 0.5, x + 2.0, 100, 86, 12, "Arial", false, false, "000000"));
        x += 3.0;
        foreach (char c in "طبارلا")
        {
            urlGlyphs.Add(new(c.ToString(), x, x + 5.0, 100, 86, 12, "Arial", false, false, "000000"));
            x += 5.2;
        }
        var urlLine = ArabicPdfTextNormalizer.ReconstructLine(urlGlyphs);
        Assert.Contains("https://masar.sa/Login", urlLine.PlainText);
        Assert.Contains("الرابط:", urlLine.PlainText);

        // 3. Logical PDF brackets around Arabic word must stay balanced "(توثيق)"
        var bracketGlyphs = new List<ArabicPdfTextNormalizer.PositionedGlyph>
        {
            new(")", 269.4, 273.5, 454.9, 428.9, 26, "Arial", false, false, "FFFFFF"),
            new("ق", 274.4, 287.7, 454.9, 428.9, 26, "Arial", false, false, "FFFFFF"),
            new("ي", 286.2, 294.5, 454.9, 428.9, 26, "Arial", false, false, "FFFFFF"),
            new("ث", 293.1, 298.8, 454.9, 428.9, 26, "Arial", false, false, "FFFFFF"),
            new("و", 300.4, 310.6, 454.9, 428.9, 26, "Arial", false, false, "FFFFFF"),
            new("ت", 309.2, 314.9, 454.9, 428.9, 26, "Arial", false, false, "FFFFFF"),
            new("(", 315.7, 319.8, 454.9, 428.9, 26, "Arial", false, false, "FFFFFF")
        };
        var bracketLine = ArabicPdfTextNormalizer.ReconstructLine(bracketGlyphs);
        Assert.Equal("(توثيق)", bracketLine.PlainText);

        // 4. Smart dynamic font classification across diverse PDF font families
        Assert.Equal("Segoe UI", ArabicPdfTextNormalizer.ResolveFontProfile("ABCDEE+HRSD-Regular", isArabic: true).FontName);
        Assert.Equal("Simplified Arabic", ArabicPdfTextNormalizer.ResolveFontProfile("ABCDEF+Amiri-Regular", isArabic: true).FontName);
        Assert.Equal("Dubai", ArabicPdfTextNormalizer.ResolveFontProfile("ABCDEF+Dubai-Medium", isArabic: true).FontName);
        Assert.Equal("Times New Roman", ArabicPdfTextNormalizer.ResolveFontProfile("ABCDEF+MinionPro-Regular", isArabic: false).FontName);
        Assert.Equal("Arial Narrow", ArabicPdfTextNormalizer.ResolveFontProfile("ABCDEF+RobotoCondensed-Regular", isArabic: false).FontName);
        Assert.Equal("Consolas", ArabicPdfTextNormalizer.ResolveFontProfile("ABCDEF+JetBrainsMono-Regular", isArabic: false).FontName);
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

    [Fact]
    public async Task ExportToHtmlAndTxt_ArabicPdfWithTable_ProducesStandaloneHtmlAndCleanUtf8Text()
    {
        byte[] arabicDocx = BuildSampleDocx(
            headingText: "تقرير مشروع منشور 2026",
            bodyText: "تصدير سريع وآمن إلى HTML و TXT محلياً.",
            isRtl: true,
            tableRows:
            [
                ["البند", "القيمة"],
                ["السرعة", "فورية"],
                ["الخصوصية", "100%"]
            ]);

        var pdfRes = await _wordToPdf.ConvertToPdfAsync(new DocumentItem
        {
            FileName = "ExportTest.docx",
            Data = arabicDocx,
            Size = arabicDocx.Length
        });
        Assert.True(pdfRes.Success, pdfRes.ErrorMessage);

        var pdfDoc = new DocumentItem
        {
            FileName = "ExportTest.pdf",
            Data = pdfRes.OutputData,
            Size = pdfRes.OutputData.Length
        };

        // 1. Standalone HTML export
        var htmlRes = await _pdfToWord.ConvertPdfToDocxAsync(
            pdfDoc,
            new PdfToWordOptions { OutputFormat = PdfToWordOutputFormat.Html, DetectTables = true });

        Assert.True(htmlRes.Success, htmlRes.ErrorMessage);
        Assert.Equal("ExportTest.html", htmlRes.OutputFileName);
        Assert.StartsWith("text/html", htmlRes.ContentType);

        string html = System.Text.Encoding.UTF8.GetString(htmlRes.OutputData);
        Assert.Contains("<!DOCTYPE html>", html);
        Assert.Contains("dir=\"rtl\"", html);
        Assert.Contains("منشور", html);
        Assert.Contains("<table", html);
        Assert.Contains("الخصوصية", html);

        // 2. Plain Text (.txt) export
        var txtRes = await _pdfToWord.ConvertPdfToDocxAsync(
            pdfDoc,
            new PdfToWordOptions { OutputFormat = PdfToWordOutputFormat.Txt, DetectTables = true });

        Assert.True(txtRes.Success, txtRes.ErrorMessage);
        Assert.Equal("ExportTest.txt", txtRes.OutputFileName);
        Assert.StartsWith("text/plain", txtRes.ContentType);

        string txt = System.Text.Encoding.UTF8.GetString(txtRes.OutputData);
        Assert.Contains("منشور", txt);
        Assert.Contains("2026", txt);
        Assert.Contains("الخصوصية", txt);
        Assert.Contains("\t", txt);
    }

    [Fact]
    public async Task AutoRotatedSidewaysOcrScan_SwapsPageToLandscapeAndClearsUnrotatedScanImage()
    {
        // Portrait A4 PDF (595 x 842) containing a full-page sideways scanned certificate image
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

        // PaddleOCR auto-rotated the sideways scan 270°, swapping dimensions to Landscape (842 x 595)
        var rotatedOcrPage = new PdfOcrPageResult
        {
            PageNumber = 1,
            PageWidthPt = 842,
            PageHeightPt = 595,
            MeanConfidence = 95,
            Lines =
            [
                new PdfOcrLine
                {
                    BlockNum = 1, ParNum = 1, LineNum = 1,
                    LeftPt = 280, RightPt = 560, TopPt = 90, BottomPt = 118, FontSizePt = 22, Confidence = 96,
                    Words =
                    [
                        new PdfOcrWord { Text = "شهادة", LeftPt = 480, RightPt = 560, TopPt = 90, BottomPt = 118, Confidence = 97 },
                        new PdfOcrWord { Text = "تقدير", LeftPt = 390, RightPt = 470, TopPt = 90, BottomPt = 118, Confidence = 96 },
                        new PdfOcrWord { Text = "١٤٤٨", LeftPt = 280, RightPt = 360, TopPt = 90, BottomPt = 118, Confidence = 95 }
                    ]
                }
            ]
        };

        var res = await _pdfToWord.ConvertPdfToDocxAsync(
            new DocumentItem { FileName = "SidewaysCert.pdf", Data = scannedPdfBytes, Size = scannedPdfBytes.Length },
            options: new PdfToWordOptions { LayoutMode = PdfToWordLayoutMode.FlowingEditable },
            ocrPageResults: [rotatedOcrPage]);

        Assert.True(res.Success, res.ErrorMessage);

        using var ms = new MemoryStream(res.OutputData, writable: false);
        using var outDoc = WordprocessingDocument.Open(ms, isEditable: false);
        var body = outDoc.MainDocumentPart!.Document!.Body!;

        // Unrotated sideways scan bitmap MUST be cleared (not left behind!)
        Assert.Empty(outDoc.MainDocumentPart.ImageParts);
        Assert.Contains("شهادة تقدير ١٤٤٨", body.InnerText);

        // Word section should be Landscape
        var pgSz = body.Descendants<DocumentFormat.OpenXml.Wordprocessing.PageSize>().Last();
        Assert.Equal(PageOrientationValues.Landscape, pgSz.Orient?.Value);
    }

    [Fact]
    public async Task ContrastInvariant_WhiteTextOnDarkBanner_PreservesShadingAndNeverEmitsInvisibleWhiteText()
    {
        byte[] pdfBytes;
        using (var pdf = new PdfDocument())
        {
            var page = pdf.AddPage();
            using var gfx = XGraphics.FromPdfPage(page);
            var font = new XFont("Arial", 13, XFontStyleEx.Bold);

            // 1. White text inside a dark gray banner box -> must emit <w:shd> + white text
            gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(120, 120, 120)), 60, 80, 220, 28);
            gfx.DrawString("Dark Banner Header", font, XBrushes.White, new XPoint(80, 99));

            // 2. White text on bare white background -> contrast invariant must clamp color to dark slate!
            gfx.DrawString("Bare White Text", font, XBrushes.White, new XPoint(80, 160));

            using var outPdf = new MemoryStream();
            pdf.Save(outPdf, false);
            pdfBytes = outPdf.ToArray();
        }

        var res = await _pdfToWord.ConvertPdfToDocxAsync(
            new DocumentItem { FileName = "Contrast.pdf", Data = pdfBytes, Size = pdfBytes.Length });

        Assert.True(res.Success, res.ErrorMessage);

        using var ms = new MemoryStream(res.OutputData, writable: false);
        using var outDoc = WordprocessingDocument.Open(ms, isEditable: false);
        var paragraphs = outDoc.MainDocumentPart!.Document!.Body!.Elements<Paragraph>().ToList();

        var bannerPara = paragraphs.First(p => p.InnerText.Contains("Dark Banner Header"));
        var bannerShd = bannerPara.ParagraphProperties?.GetFirstChild<DocumentFormat.OpenXml.Wordprocessing.Shading>();
        Assert.NotNull(bannerShd);
        Assert.False(string.IsNullOrWhiteSpace(bannerShd.Fill?.Value));

        var barePara = paragraphs.First(p => p.InnerText.Contains("Bare White Text"));
        var bareColor = barePara.Descendants<Color>().FirstOrDefault()?.Val?.Value;
        Assert.NotEqual("FFFFFF", bareColor, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void AiVisionClient_ParseStructuredPageJson_HandlesMarkdownFencesAndNormalizesHexAndSpans()
    {
        const string rawLlmOutput = """
            Here is the extracted page JSON:
            ```json
            {
              "direction": "rtl",
              "elements": [
                { "type": "banner", "text": "الموضوع", "fillHex": "#7f7f7f", "textHex": "#fff", "align": "start" },
                { "type": "table", "direction": "rtl", "bordered": true, "rows": [
                  [
                    { "text": "الاسم", "bold": true, "fillHex": "#d9d9d9", "colSpan": 2, "rowSpan": 1 }
                  ],
                  [
                    { "text": "ايمن خلف الحسيني", "colSpan": 1, "rowSpan": 2 },
                    { "text": "4420085", "colSpan": 1, "rowSpan": 1 }
                  ]
                ]}
              ]
            }
            ```
            """;

        var parsed = LocalAiVisionClient.ParseStructuredPageJson(rawLlmOutput, pageNumber: 1, pageWidthPt: 595, pageHeightPt: 842);

        Assert.Equal("rtl", parsed.Direction);
        Assert.Equal(2, parsed.Elements.Count);
        Assert.Equal("7F7F7F", parsed.Elements[0].FillHex);
        Assert.Equal("FFFFFF", parsed.Elements[0].TextHex);
        Assert.Equal(2, parsed.Elements[1].Rows[0][0].ColSpan);
        Assert.Equal(2, parsed.Elements[1].Rows[1][0].RowSpan);
    }

    [Fact]
    public async Task AiStructuredPage_BuildsNativeRtlWordDocxHtmlAndTxt_WithBannersAndMergedTableCells()
    {
        byte[] dummyPdfBytes;
        using (var pdf = new PdfDocument())
        {
            pdf.AddPage();
            using var msPdf = new MemoryStream();
            pdf.Save(msPdf, false);
            dummyPdfBytes = msPdf.ToArray();
        }

        var aiPage = new AiStructuredPage
        {
            PageNumber = 1,
            PageWidthPt = 595.28,
            PageHeightPt = 841.89,
            Direction = "rtl",
            Elements =
            [
                new AiDocumentElement { Type = "banner", Text = "الموضوع", FillHex = "7F7F7F", TextHex = "FFFFFF" },
                new AiDocumentElement { Type = "paragraph", Text = "طلب موافقة ابتعاث الخاص بـ ايمن خلف محمد الحسيني" },
                new AiDocumentElement
                {
                    Type = "table",
                    Direction = "rtl",
                    Bordered = true,
                    Rows =
                    [
                        [
                            new AiTableCell { Text = "تفاصيل مقدم الطلب", Bold = true, FillHex = "D9D9D9", ColSpan = 2 }
                        ],
                        [
                            new AiTableCell { Text = "الاسم", Bold = true, FillHex = "E2E8F0", RowSpan = 2 },
                            new AiTableCell { Text = "ايمن خلف الحسيني" }
                        ],
                        [
                            new AiTableCell { Text = "الرقم الوظيفي: 4420085" }
                        ]
                    ]
                }
            ]
        };

        var docItem = new DocumentItem { FileName = "Scholarship.pdf", Data = dummyPdfBytes, Size = dummyPdfBytes.Length };

        // 1. DOCX
        var docxRes = await _pdfToWord.ConvertPdfToDocxAsync(
            docItem,
            new PdfToWordOptions { OutputFormat = PdfToWordOutputFormat.Docx },
            aiStructuredPages: [aiPage]);
        Assert.True(docxRes.Success, docxRes.ErrorMessage);

        using (var ms = new MemoryStream(docxRes.OutputData, writable: false))
        using (var outDoc = WordprocessingDocument.Open(ms, isEditable: false))
        {
            var body = outDoc.MainDocumentPart!.Document!.Body!;
            Assert.Contains("طلب موافقة ابتعاث", body.InnerText);
            Assert.NotEmpty(body.Descendants<DocumentFormat.OpenXml.Wordprocessing.Shading>().Where(s => s.Fill?.Value == "7F7F7F"));
            Assert.NotEmpty(body.Descendants<BiDiVisual>());
            Assert.Contains(body.Descendants<GridSpan>(), gs => gs.Val?.Value == 2);
            Assert.Contains(body.Descendants<VerticalMerge>(), vm => vm.Val?.Value == MergedCellValues.Restart);
            Assert.Contains(body.Descendants<VerticalMerge>(), vm => vm.Val?.Value == MergedCellValues.Continue);
        }

        // 2. HTML
        var htmlRes = await _pdfToWord.ConvertPdfToDocxAsync(
            docItem,
            new PdfToWordOptions { OutputFormat = PdfToWordOutputFormat.Html },
            aiStructuredPages: [aiPage]);
        Assert.True(htmlRes.Success, htmlRes.ErrorMessage);
        string html = System.Text.Encoding.UTF8.GetString(htmlRes.OutputData);
        Assert.Contains("colspan=\"2\"", html);
        Assert.Contains("rowspan=\"2\"", html);
        Assert.Contains("#7F7F7F", html);

        // 3. TXT
        var txtRes = await _pdfToWord.ConvertPdfToDocxAsync(
            docItem,
            new PdfToWordOptions { OutputFormat = PdfToWordOutputFormat.Txt },
            aiStructuredPages: [aiPage]);
        Assert.True(txtRes.Success, txtRes.ErrorMessage);
        string txt = System.Text.Encoding.UTF8.GetString(txtRes.OutputData);
        Assert.Contains("موافقة ابتعاث", txt);
        Assert.Contains("4420085", txt);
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
