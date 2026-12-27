using Mnshor.Services;

namespace Mnshor.UI.Services;

public sealed record ToolCatalogItem(
    string Route,
    string TitleKey,
    string DescKey,
    string CategoryKey,
    string AccentColor,
    string AccentBg,
    string IconSvg,
    string[] Keywords);

public static class ToolCatalog
{
    public static IReadOnlyList<ToolCatalogItem> All { get; } =
    [
        new("merge", "MergePdfTitle", "MergePdfDesc", "SearchCatOrganize", "#2563EB", "#EFF6FF",
            "<path d=\"M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z\"></path><polyline points=\"14 2 14 8 20 8\"></polyline><line x1=\"12\" y1=\"18\" x2=\"12\" y2=\"12\"></line><line x1=\"9\" y1=\"15\" x2=\"15\" y2=\"15\"></line>",
            ["merge", "combine", "join", "concat", "pdf", "دمج", "جمع", "توحيد"]),
        new("split", "SplitPdfTitle", "SplitPdfDesc", "SearchCatOrganize", "#2563EB", "#EFF6FF",
            "<circle cx=\"6\" cy=\"6\" r=\"3\"></circle><circle cx=\"6\" cy=\"18\" r=\"3\"></circle><line x1=\"20\" y1=\"4\" x2=\"8.12\" y2=\"15.88\"></line><line x1=\"14.47\" y1=\"14.48\" x2=\"20\" y2=\"20\"></line><line x1=\"8.12\" y1=\"8.12\" x2=\"12\" y2=\"12\"></line>",
            ["split", "extract", "separate", "cut", "burst", "تقسيم", "فصل", "استخراج"]),
        new("rotate", "RotatePdfTitle", "RotatePdfDesc", "SearchCatOrganize", "#2563EB", "#EFF6FF",
            "<path d=\"M21 12a9 9 0 0 0-9-9 9.75 9.75 0 0 0-6.74 2.74L3 8\"></path><path d=\"M3 3v5h5\"></path><path d=\"M3 12a9 9 0 0 0 9 9 9.75 9.75 0 0 0 6.74-2.74L21 16\"></path><path d=\"M21 21v-5h-5\"></path>",
            ["rotate", "turn", "orientation", "landscape", "portrait", "تدوير", "لف"]),
        new("remove-pages", "RemovePagesTitle", "RemovePagesDesc", "SearchCatOrganize", "#DC2626", "#FEF2F2",
            "<polyline points=\"3 6 5 6 21 6\"></polyline><path d=\"M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2\"></path><line x1=\"10\" y1=\"11\" x2=\"10\" y2=\"17\"></line><line x1=\"14\" y1=\"11\" x2=\"14\" y2=\"17\"></line>",
            ["remove", "delete", "drop", "pages", "حذف", "إزالة", "صفحات"]),
        new("reorder", "ReorderPdfTitle", "ReorderPdfDesc", "SearchCatOrganize", "#2563EB", "#EFF6FF",
            "<polyline points=\"16 3 21 3 21 8\"></polyline><line x1=\"4\" y1=\"20\" x2=\"21\" y2=\"3\"></line><polyline points=\"21 16 21 21 16 21\"></polyline><line x1=\"15\" y1=\"15\" x2=\"21\" y2=\"21\"></line><line x1=\"4\" y1=\"4\" x2=\"9\" y2=\"9\"></line>",
            ["reorder", "reverse", "sort", "rearrange", "order", "ترتيب", "عكس", "تنظيم"]),
        new("crop", "CropPdfTitle", "CropPdfDesc", "SearchCatOrganize", "#2563EB", "#EFF6FF",
            "<path d=\"M6 2v14a2 2 0 0 0 2 2h14\"></path><path d=\"M18 22V8a2 2 0 0 0-2-2H2\"></path>",
            ["crop", "trim", "margins", "cut", "resize", "cropbox", "قص", "اقتصاص", "هوامش", "تحديد"]),
        new("redact", "RedactPdfTitle", "RedactPdfDesc", "SearchCatSecurity", "#B91C1C", "#FEF2F2",
            "<path d=\"M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z\"></path><line x1=\"9\" y1=\"9\" x2=\"15\" y2=\"15\"></line><line x1=\"15\" y1=\"9\" x2=\"9\" y2=\"15\"></line>",
            ["redact", "redaction", "censor", "blackout", "pii", "gdpr", "hipaa", "compliance", "sanitize", "blur", "hide", "mask", "sensitive", "privacy", "حجب", "طمس", "تعتيم", "إخفاء", "تغطية", "حساس", "خصوصية"]),
        new("sign", "SignPdfTitle", "SignPdfDesc", "SearchCatEdit", "#2563EB", "#EFF6FF",
            "<path d=\"M12 20h9\"></path><path d=\"M16.5 3.5a2.121 2.121 0 0 1 3 3L7 19l-4 1 1-4L16.5 3.5z\"></path>",
            ["sign", "signature", "initials", "stamp", "draw", "توقيع", "إمضاء", "ختم"]),
        new("watermark", "WatermarkPdfTitle", "WatermarkPdfDesc", "SearchCatEdit", "#2563EB", "#EFF6FF",
            "<path d=\"M12 2.69l5.66 5.66a8 8 0 1 1-11.31 0z\"></path>",
            ["watermark", "stamp", "logo", "text", "علامة مائية", "شعار"]),
        new("page-numbers", "PageNumbersTitle", "PageNumbersDesc", "SearchCatEdit", "#0D9488", "#F0FDFA",
            "<path d=\"M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z\"></path><polyline points=\"14 2 14 8 20 8\"></polyline><line x1=\"9\" y1=\"15\" x2=\"15\" y2=\"15\"></line><line x1=\"12\" y1=\"12\" x2=\"12\" y2=\"18\"></line>",
            ["page numbers", "numbering", "paginate", "footer", "header", "ترقيم", "أرقام الصفحات"]),
        new("metadata", "MetadataPdfTitle", "MetadataPdfDesc", "SearchCatSecurity", "#2563EB", "#EFF6FF",
            "<path d=\"M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z\"></path>",
            ["metadata", "properties", "sanitize", "author", "title", "exif", "privacy", "البيانات الوصفية", "تنظيف", "خصوصية"]),
        new("protect", "ProtectPdfTitle", "ProtectPdfDesc", "SearchCatSecurity", "#B45309", "#FFFBEB",
            "<rect x=\"3\" y=\"11\" width=\"18\" height=\"11\" rx=\"2\" ry=\"2\"></rect><path d=\"M7 11V7a5 5 0 0 1 10 0v4\"></path>",
            ["protect", "encrypt", "password", "lock", "aes", "security", "حماية", "تشفير", "كلمة مرور", "قفل"]),
        new("unlock", "UnlockPdfTitle", "UnlockPdfDesc", "SearchCatSecurity", "#0369A1", "#F0F9FF",
            "<rect x=\"3\" y=\"11\" width=\"18\" height=\"11\" rx=\"2\" ry=\"2\"></rect><path d=\"M7 11V7a5 5 0 0 1 9.9-1\"></path>",
            ["unlock", "decrypt", "remove password", "unprotect", "فك حماية", "فك تشفير", "فتح"]),
        new("compress", "CompressPdfTitle", "CompressPdfDesc", "SearchCatOptimize", "#059669", "#ECFDF5",
            "<polyline points=\"4 14 10 14 10 20\"></polyline><polyline points=\"20 10 14 10 14 4\"></polyline><line x1=\"14\" y1=\"10\" x2=\"21\" y2=\"3\"></line><line x1=\"3\" y1=\"21\" x2=\"10\" y2=\"14\"></line>",
            ["compress", "shrink", "reduce", "optimize", "size", "ضغط", "تقليل الحجم", "تصغير"]),
        new("pdf-to-word", "PdfToWordTitle", "PdfToWordDesc", "SearchCatConvert", "#1D4ED8", "#EFF6FF",
            "<path d=\"M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z\"></path><polyline points=\"14 2 14 8 20 8\"></polyline><polyline points=\"9 13 12 16 15 13\"></polyline><line x1=\"12\" y1=\"10\" x2=\"12\" y2=\"16\"></line>",
            ["pdf to word", "pdf to docx", "docx", "word", "editable", "وورد", "تحويل pdf إلى وورد", "تحويل لوورد"]),
        new("pdf-to-html", "PdfToHtmlTitle", "PdfToHtmlDesc", "SearchCatConvert", "#EA580C", "#FFF7ED",
            "<polyline points=\"16 18 22 12 16 6\"></polyline><polyline points=\"8 6 2 12 8 18\"></polyline>",
            ["pdf to html", "html", "web", "webpage", "تحويل pdf إلى html", "صفحة ويب"]),
        new("pdf-to-txt", "PdfToTxtTitle", "PdfToTxtDesc", "SearchCatConvert", "#0F766E", "#F0FDFA",
            "<path d=\"M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z\"></path><polyline points=\"14 2 14 8 20 8\"></polyline><line x1=\"16\" y1=\"13\" x2=\"8\" y2=\"13\"></line><line x1=\"16\" y1=\"17\" x2=\"8\" y2=\"17\"></line><line x1=\"10\" y1=\"9\" x2=\"8\" y2=\"9\"></line>",
            ["pdf to txt", "pdf to text", "txt", "text", "extract text", "نص", "استخراج نص", "تحويل pdf إلى نص"]),
        new("pdf-to-images", "PdfToImagesTitle", "PdfToImagesDesc", "SearchCatConvert", "#0891B2", "#ECFEFF",
            "<rect x=\"3\" y=\"3\" width=\"18\" height=\"18\" rx=\"2\" ry=\"2\"></rect><circle cx=\"8.5\" cy=\"8.5\" r=\"1.5\"></circle><polyline points=\"21 15 16 10 5 21\"></polyline>",
            ["pdf to images", "jpg", "png", "webp", "export", "extract images", "صور", "تحويل لصور"]),
        new("word-to-pdf", "WordToPdfTitle", "WordToPdfDesc", "SearchCatConvert", "#2563EB", "#EFF6FF",
            "<path d=\"M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z\"></path><polyline points=\"14 2 14 8 20 8\"></polyline><line x1=\"16\" y1=\"13\" x2=\"8\" y2=\"13\"></line><line x1=\"16\" y1=\"17\" x2=\"8\" y2=\"17\"></line><polyline points=\"10 9 9 9 8 9\"></polyline>",
            ["word", "docx", "doc", "convert", "وورد", "تحويل"]),
        new("excel-markdown-to-pdf", "ExcelMarkdownTitle", "ExcelMarkdownDesc", "SearchCatConvert", "#059669", "#ECFDF5",
            "<rect x=\"3\" y=\"3\" width=\"18\" height=\"18\" rx=\"2\" ry=\"2\"></rect><line x1=\"3\" y1=\"9\" x2=\"21\" y2=\"9\"></line><line x1=\"3\" y1=\"15\" x2=\"21\" y2=\"15\"></line><line x1=\"9\" y1=\"3\" x2=\"9\" y2=\"21\"></line><line x1=\"15\" y1=\"3\" x2=\"15\" y2=\"21\"></line>",
            ["excel", "xlsx", "spreadsheet", "markdown", "md", "csv", "إكسل", "جداول", "ماركداون"]),
        new("powerpoint-pdf", "PowerPointPdfTitle", "PowerPointPdfDesc", "SearchCatConvert", "#D97706", "#FEF3C7",
            "<rect x=\"2\" y=\"3\" width=\"20\" height=\"14\" rx=\"2\" ry=\"2\"></rect><line x1=\"8\" y1=\"21\" x2=\"16\" y2=\"21\"></line><line x1=\"12\" y1=\"17\" x2=\"12\" y2=\"21\"></line>",
            ["powerpoint", "pptx", "slides", "presentation", "باوربوينت", "عرض تقديمي", "شرائح"]),
        new("images-to-pdf", "ImagesToPdfTitle", "ImagesToPdfDesc", "SearchCatConvert", "#7C3AED", "#F5F3FF",
            "<path d=\"M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z\"></path><polyline points=\"14 2 14 8 20 8\"></polyline><circle cx=\"10\" cy=\"13\" r=\"1.5\"></circle><polyline points=\"18 18 14 14 8 20\"></polyline>",
            ["images to pdf", "jpg", "png", "webp", "photos", "pictures", "صور إلى pdf", "دمج صور"]),
        new("privacy", "SearchPrivacyPageTitle", "SearchPrivacyPageDesc", "SearchCatInfo", "#475569", "#F1F5F9",
            "<rect x=\"3\" y=\"11\" width=\"18\" height=\"11\" rx=\"2\" ry=\"2\"></rect><path d=\"M7 11V7a5 5 0 0 1 10 0v4\"></path>",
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
            var descEn = TranslationDictionary.Get(item.DescKey, LocalizationState.DefaultCulture);
            var descAr = TranslationDictionary.Get(item.DescKey, LocalizationState.SecondCulture);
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

                if (descEn.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    descAr.Contains(term, StringComparison.OrdinalIgnoreCase))
                    termScore = Math.Max(termScore, 45);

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
