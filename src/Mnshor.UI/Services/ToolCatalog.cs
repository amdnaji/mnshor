using Mnshor.Services;

namespace Mnshor.UI.Services;

public sealed record ToolCatalogItem(
    string Route,
    string TitleKey,
    string CategoryKey,
    string AccentColor,
    string AccentBg,
    string[] Keywords);

public static class ToolCatalog
{
    public static IReadOnlyList<ToolCatalogItem> All { get; } =
    [
        new("merge", "MergePdfTitle", "SearchCatOrganize", "#2563EB", "#EFF6FF",
            ["merge", "combine", "join", "concat", "pdf", "دمج", "جمع", "توحيد"]),
        new("split", "SplitPdfTitle", "SearchCatOrganize", "#2563EB", "#EFF6FF",
            ["split", "extract", "separate", "cut", "burst", "تقسيم", "فصل", "استخراج"]),
        new("rotate", "RotatePdfTitle", "SearchCatOrganize", "#2563EB", "#EFF6FF",
            ["rotate", "turn", "orientation", "landscape", "portrait", "تدوير", "لف"]),
        new("remove-pages", "RemovePagesTitle", "SearchCatOrganize", "#DC2626", "#FEF2F2",
            ["remove", "delete", "drop", "pages", "حذف", "إزالة", "صفحات"]),
        new("reorder", "ReorderPdfTitle", "SearchCatOrganize", "#2563EB", "#EFF6FF",
            ["reorder", "reverse", "sort", "rearrange", "order", "ترتيب", "عكس", "تنظيم"]),
        new("blur", "BlurPdfTitle", "SearchCatSecurity", "#7C3AED", "#F5F3FF",
            ["blur", "redact", "hide", "censor", "mask", "pixelate", "blackout", "sensitive", "privacy", "تعتيم", "طمس", "إخفاء", "تغطية", "حساس"]),
        new("sign", "SignPdfTitle", "SearchCatEdit", "#2563EB", "#EFF6FF",
            ["sign", "signature", "initials", "stamp", "draw", "توقيع", "إمضاء", "ختم"]),
        new("watermark", "WatermarkPdfTitle", "SearchCatEdit", "#2563EB", "#EFF6FF",
            ["watermark", "stamp", "logo", "text", "علامة مائية", "شعار"]),
        new("page-numbers", "PageNumbersTitle", "SearchCatEdit", "#0D9488", "#F0FDFA",
            ["page numbers", "numbering", "paginate", "footer", "header", "ترقيم", "أرقام الصفحات"]),
        new("metadata", "MetadataPdfTitle", "SearchCatSecurity", "#2563EB", "#EFF6FF",
            ["metadata", "properties", "sanitize", "author", "title", "exif", "privacy", "البيانات الوصفية", "تنظيف", "خصوصية"]),
        new("protect", "ProtectPdfTitle", "SearchCatSecurity", "#B45309", "#FFFBEB",
            ["protect", "encrypt", "password", "lock", "aes", "security", "حماية", "تشفير", "كلمة مرور", "قفل"]),
        new("unlock", "UnlockPdfTitle", "SearchCatSecurity", "#0369A1", "#F0F9FF",
            ["unlock", "decrypt", "remove password", "unprotect", "فك حماية", "فك تشفير", "فتح"]),
        new("compress", "CompressPdfTitle", "SearchCatOptimize", "#059669", "#ECFDF5",
            ["compress", "shrink", "reduce", "optimize", "size", "ضغط", "تقليل الحجم", "تصغير"]),
        new("word-to-pdf", "WordToPdfTitle", "SearchCatConvert", "#2563EB", "#EFF6FF",
            ["word", "docx", "doc", "convert", "وورد", "تحويل"]),
        new("excel-markdown-to-pdf", "ExcelMarkdownTitle", "SearchCatConvert", "#059669", "#ECFDF5",
            ["excel", "xlsx", "spreadsheet", "markdown", "md", "csv", "إكسل", "جداول", "ماركداون"]),
        new("powerpoint-pdf", "PowerPointPdfTitle", "SearchCatConvert", "#D97706", "#FEF3C7",
            ["powerpoint", "pptx", "slides", "presentation", "باوربوينت", "عرض تقديمي", "شرائح"]),
        new("pdf-to-images", "PdfToImagesTitle", "SearchCatConvert", "#0891B2", "#ECFEFF",
            ["pdf to images", "jpg", "png", "webp", "export", "extract images", "صور", "تحويل لصور"]),
        new("images-to-pdf", "ImagesToPdfTitle", "SearchCatConvert", "#7C3AED", "#F5F3FF",
            ["images to pdf", "jpg", "png", "webp", "photos", "pictures", "صور إلى pdf", "دمج صور"]),
        new("privacy", "SearchPrivacyPageTitle", "SearchCatInfo", "#475569", "#F1F5F9",
            ["privacy", "security", "offline", "local", "zero uploads", "الخصوصية", "الأمان", "محلي"])
    ];

    public static IReadOnlyList<ToolCatalogItem> Search(string? query, LocalizationState loc)
    {
        if (string.IsNullOrWhiteSpace(query))
            return All;

        var trimmed = query.Trim();
        var terms = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var scored = new List<(ToolCatalogItem Item, int Score)>();

        foreach (var item in All)
        {
            var titleCurrent = loc[item.TitleKey];
            var titleEn = TranslationDictionary.Get(item.TitleKey, LocalizationState.DefaultCulture);
            var titleAr = TranslationDictionary.Get(item.TitleKey, LocalizationState.SecondCulture);
            var categoryCurrent = loc[item.CategoryKey];

            bool allMatch = true;
            int score = 0;

            foreach (var term in terms)
            {
                int termScore = 0;

                if (titleCurrent.StartsWith(term, StringComparison.OrdinalIgnoreCase))
                    termScore = Math.Max(termScore, 100);
                else if (titleCurrent.Contains(term, StringComparison.OrdinalIgnoreCase))
                    termScore = Math.Max(termScore, 80);

                if (titleEn.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    titleAr.Contains(term, StringComparison.OrdinalIgnoreCase))
                    termScore = Math.Max(termScore, 70);

                if (item.Route.Contains(term, StringComparison.OrdinalIgnoreCase))
                    termScore = Math.Max(termScore, 60);

                if (categoryCurrent.Contains(term, StringComparison.OrdinalIgnoreCase))
                    termScore = Math.Max(termScore, 40);

                foreach (var kw in item.Keywords)
                {
                    if (kw.StartsWith(term, StringComparison.OrdinalIgnoreCase))
                        termScore = Math.Max(termScore, 65);
                    else if (kw.Contains(term, StringComparison.OrdinalIgnoreCase))
                        termScore = Math.Max(termScore, 50);
                }

                if (termScore == 0)
                {
                    allMatch = false;
                    break;
                }

                score += termScore;
            }

            if (allMatch)
            {
                scored.Add((item, score));
            }
        }

        return scored
            .OrderByDescending(x => x.Score)
            .Select(x => x.Item)
            .ToList();
    }
}
