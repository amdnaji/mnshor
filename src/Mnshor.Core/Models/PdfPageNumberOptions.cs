using System.Text;

namespace Mnshor.Models;

public enum PageNumberPosition
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomCenter,
    BottomRight
}

public enum PageNumberMargin
{
    Small,       // 8 pt vertical / 14 pt horizontal
    Recommended, // 14 pt vertical / 24 pt horizontal
    Big          // 26 pt vertical / 40 pt horizontal
}

public enum PageNumberFormatPreset
{
    NumberOnly, // {n}
    PageN,      // Page {n} / صفحة {n}
    PageNOfP,   // Page {n} of {p} / صفحة {n} من {p}
    NSlashP,    // {n} / {p}
    Custom      // User-defined template with {n} and {p}
}

public sealed class PdfPageNumberOptions
{
    public bool FirstPageIsCover { get; set; } = false;
    public PageNumberPosition Position { get; set; } = PageNumberPosition.BottomCenter;
    public PageNumberMargin Margin { get; set; } = PageNumberMargin.Recommended;

    public int FirstNumber { get; set; } = 1;
    public int FromPage { get; set; } = 1;
    public int? ToPage { get; set; } = null; // null = last page

    public PageNumberFormatPreset FormatPreset { get; set; } = PageNumberFormatPreset.NumberOnly;
    public string CustomTemplate { get; set; } = "Page {n} of {p}";
    public bool UseArabicIndicDigits { get; set; } = false;

    public string FontFamily { get; set; } = "Segoe UI";
    public float FontSize { get; set; } = 12f;
    public bool IsBold { get; set; } = false;
    public bool IsItalic { get; set; } = false;
    public bool IsUnderline { get; set; } = false;
    public string TextColorHex { get; set; } = "#1E293B";
    public int OpacityPercent { get; set; } = 100;

    public double GetVerticalMarginPoints() => Margin switch
    {
        PageNumberMargin.Small => 8.0,
        PageNumberMargin.Big => 26.0,
        _ => 14.0
    };

    public double GetHorizontalMarginPoints() => Margin switch
    {
        PageNumberMargin.Small => 14.0,
        PageNumberMargin.Big => 40.0,
        _ => 24.0
    };

    public double GetMarginPoints() => GetVerticalMarginPoints();

    public string FormatLabel(int displayNumber, int totalPages, bool preferArabicPreset = false)
    {
        string template = FormatPreset switch
        {
            PageNumberFormatPreset.NumberOnly => "{n}",
            PageNumberFormatPreset.PageN => preferArabicPreset ? "صفحة {n}" : "Page {n}",
            PageNumberFormatPreset.PageNOfP => preferArabicPreset ? "صفحة {n} من {p}" : "Page {n} of {p}",
            PageNumberFormatPreset.NSlashP => "{n} / {p}",
            PageNumberFormatPreset.Custom => string.IsNullOrWhiteSpace(CustomTemplate) ? "{n}" : CustomTemplate,
            _ => "{n}"
        };

        string nStr = displayNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string pStr = totalPages.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (UseArabicIndicDigits)
        {
            nStr = ToArabicIndicDigits(nStr);
            pStr = ToArabicIndicDigits(pStr);
        }

        return template.Replace("{n}", nStr, StringComparison.OrdinalIgnoreCase)
                       .Replace("{p}", pStr, StringComparison.OrdinalIgnoreCase);
    }

    public static string ToArabicIndicDigits(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (c >= '0' && c <= '9')
                sb.Append((char)('\u0660' + (c - '0')));
            else
                sb.Append(c);
        }
        return sb.ToString();
    }
}
