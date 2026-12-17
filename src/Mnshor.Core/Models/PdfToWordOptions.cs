namespace Mnshor.Models;

public enum PdfToWordOutputFormat
{
    Docx = 0,
    Html = 1,
    Txt = 2
}

public enum PdfToWordLayoutMode
{
    FlowingEditable = 0,
    ExactFrames = 1
}

public enum PdfToWordDirectionMode
{
    Auto = 0,
    Rtl = 1,
    Ltr = 2
}

public enum PdfOcrMode
{
    Auto = 0,
    ForceAllPages = 1,
    Disabled = 2
}

public enum PdfOcrLanguage
{
    ArabicAndEnglish = 0,
    ArabicOnly = 1,
    EnglishOnly = 2
}

public sealed class PdfToWordOptions
{
    public PdfToWordOutputFormat OutputFormat { get; set; } = PdfToWordOutputFormat.Docx;

    public PdfToWordLayoutMode LayoutMode { get; set; } = PdfToWordLayoutMode.FlowingEditable;

    public PdfToWordDirectionMode DirectionMode { get; set; } = PdfToWordDirectionMode.Auto;

    public PdfOcrMode OcrMode { get; set; } = PdfOcrMode.Auto;

    public PdfOcrLanguage OcrLanguage { get; set; } = PdfOcrLanguage.ArabicAndEnglish;

    public bool DetectTables { get; set; } = true;

    public bool IncludeImages { get; set; } = true;

    public bool DetectHeadersAndFooters { get; set; } = true;

    public bool PreservePageBreaks { get; set; } = true;

    public HashSet<int> SelectedPages { get; set; } = new();

    public string CustomRange { get; set; } = string.Empty;

    public string GetTesseractLangCode() => OcrLanguage switch
    {
        PdfOcrLanguage.ArabicOnly => "ara",
        PdfOcrLanguage.EnglishOnly => "eng",
        _ => "ara+eng"
    };
}

public sealed class PdfToWordInspectionInfo
{
    public bool IsValid { get; init; }

    public string? ErrorMessage { get; init; }

    public int PageCount { get; init; }

    public int TextPageCount { get; init; }

    public int ScannedPageCount { get; init; }

    public int GarbledPageCount { get; init; }

    public int TotalExtractedWords { get; init; }

    public int DetectedTableCount { get; init; }

    public bool HasArabicContent { get; init; }

    public IReadOnlyList<int> ScannedPageNumbers { get; init; } = Array.Empty<int>();

    public IReadOnlyList<int> GarbledPageNumbers { get; init; } = Array.Empty<int>();
}

public sealed class PdfRenderedFallbackPage
{
    public required int PageNumber { get; init; }

    public required byte[] ImageBytes { get; init; }

    public string MimeType { get; init; } = "image/png";

    public double WidthPoints { get; init; }

    public double HeightPoints { get; init; }
}

public sealed class PdfOcrWord
{
    public string Text { get; set; } = string.Empty;

    public double LeftPt { get; set; }

    public double TopPt { get; set; }

    public double RightPt { get; set; }

    public double BottomPt { get; set; }

    public double Confidence { get; set; }
}

public sealed class PdfOcrLine
{
    public int BlockNum { get; set; }

    public int ParNum { get; set; }

    public int LineNum { get; set; }

    public double LeftPt { get; set; }

    public double TopPt { get; set; }

    public double RightPt { get; set; }

    public double BottomPt { get; set; }

    public double FontSizePt { get; set; } = 11.0;

    public double Confidence { get; set; }

    public List<PdfOcrWord> Words { get; set; } = new();
}

public sealed class PdfOcrPageResult
{
    public int PageNumber { get; set; }

    public double PageWidthPt { get; set; }

    public double PageHeightPt { get; set; }

    public double MeanConfidence { get; set; }

    public List<PdfOcrLine> Lines { get; set; } = new();
}
