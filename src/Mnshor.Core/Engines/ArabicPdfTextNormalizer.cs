using System.Globalization;
using System.Text;

namespace Mnshor.Engines;

/// <summary>
/// Reconstructs logical Unicode text (especially Arabic RTL + mixed English/numeric LTR islands)
/// from visual PDF glyph coordinates, normalizing Arabic Presentation Forms (A & B),
/// eliminating phantom intra-word spaces, preserving harakat/tashkeel, and fixing visual brackets.
/// </summary>
public static class ArabicPdfTextNormalizer
{
    public enum ArabicJoiningForm
    {
        None = 0,
        Isolated = 1,
        Final = 2,
        Initial = 3,
        Medial = 4
    }

    public readonly record struct PositionedGlyph(
        string Text,
        double Left,
        double Right,
        double Bottom,
        double Top,
        double FontSize,
        string FontName,
        bool IsBold,
        bool IsItalic,
        string ColorHex);

    public sealed class ReconstructedTextRun
    {
        public required string Text { get; init; }
        public required double FontSize { get; init; }
        public required string FontName { get; init; }
        public required bool IsBold { get; init; }
        public required bool IsItalic { get; init; }
        public required string ColorHex { get; init; }
        public required bool IsRtl { get; init; }
        /// <summary>
        /// Horizontal character width scaling percentage (68..100) for substituted narrow/condensed fonts
        /// (e.g. HRSD -> Tahoma), matching the original PDF's exact glyph density via OpenXML &lt;w:w&gt;.
        /// </summary>
        public int WidthScalePercent { get; init; } = 100;
    }

    public sealed class ReconstructedLine
    {
        public required string PlainText { get; init; }
        public required IReadOnlyList<ReconstructedTextRun> Runs { get; init; }
        public required bool IsRtl { get; init; }
        public required double Left { get; init; }
        public required double Right { get; init; }
        public required double Bottom { get; init; }
        public required double Top { get; init; }
        public required double DominantFontSize { get; init; }
        public required bool DominantBold { get; init; }
    }

    public static bool ContainsArabic(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (IsArabicChar(c))
                return true;
        }
        return false;
    }

    public static bool IsArabicChar(char c) =>
        (c >= '\u0600' && c <= '\u06FF') ||
        (c >= '\u0750' && c <= '\u077F') ||
        (c >= '\u08A0' && c <= '\u08FF') ||
        (c >= '\uFB50' && c <= '\uFDFF') ||
        (c >= '\uFE70' && c <= '\uFEFF');

    public static bool IsArabicTashkeel(char c) =>
        (c >= '\u064B' && c <= '\u065F') ||
        c == '\u0670' ||
        (c >= '\u06D6' && c <= '\u06ED') ||
        (c >= '\uFE70' && c <= '\uFE7F');

    private static bool IsArabicIndicDigit(char c) =>
        (c >= '\u0660' && c <= '\u0669') ||
        (c >= '\u06F0' && c <= '\u06F9');

    private static bool IsAsciiDigitOrLatin(char c) =>
        (c >= '0' && c <= '9') ||
        (c >= 'A' && c <= 'Z') ||
        (c >= 'a' && c <= 'z');

    /// <summary>
    /// Detects the Presentation Form joining state BEFORE Unicode FormKC normalization.
    /// Initial/Medial forms connect to the next logical Arabic letter and therefore can NEVER end a word.
    /// </summary>
    public static ArabicJoiningForm GetPresentationJoiningForm(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return ArabicJoiningForm.None;

        char c = raw[0];

        // Presentation Forms-B (U+FE80..U+FEFC)
        if (c >= '\uFE80' && c <= '\uFEFC')
        {
            // Lam-Alef ligatures (FEF5..FEFC) are either Isolated or Final (never connect forward)
            if (c >= '\uFEF5' && c <= '\uFEFC')
            {
                return ((c - '\uFEF5') % 2 == 0) ? ArabicJoiningForm.Isolated : ArabicJoiningForm.Final;
            }

            // Standard 4-form letters vs 2-form right-joining letters in FE80..FEF4
            return GetFe80JoiningForm(c);
        }

        return ArabicJoiningForm.None;
    }

    private static ArabicJoiningForm GetFe80JoiningForm(char c)
    {
        // Hamza isolated
        if (c == '\uFE80') return ArabicJoiningForm.Isolated;

        // 2-form letters (Isolated, Final): Alef-Madda, Alef-Hamza, Waw-Hamza, Alef-Hamza-Below, Alef,
        // Teh-Marbuta, Dal, Thal, Reh, Zain, Waw, Alef-Maksura
        ReadOnlySpan<(char Start, int Count)> groups =
        [
            ('\uFE81', 2), // Alef Madda
            ('\uFE83', 2), // Alef Hamza Above
            ('\uFE85', 2), // Waw Hamza
            ('\uFE87', 2), // Alef Hamza Below
            ('\uFE89', 4), // Yeh Hamza
            ('\uFE8D', 2), // Alef
            ('\uFE8F', 4), // Beh
            ('\uFE93', 2), // Teh Marbuta
            ('\uFE95', 4), // Teh
            ('\uFE99', 4), // Theh
            ('\uFE9D', 4), // Jeem
            ('\uFEA1', 4), // Hah
            ('\uFEA5', 4), // Khah
            ('\uFEA9', 2), // Dal
            ('\uFEAB', 2), // Thal
            ('\uFEAD', 2), // Reh
            ('\uFEAF', 2), // Zain
            ('\uFEB1', 4), // Seen
            ('\uFEB5', 4), // Sheen
            ('\uFEB9', 4), // Sad
            ('\uFEBD', 4), // Dad
            ('\uFEC1', 4), // Tah
            ('\uFEC5', 4), // Zah
            ('\uFEC9', 4), // Ain
            ('\uFECD', 4), // Ghain
            ('\uFED1', 4), // Feh
            ('\uFED5', 4), // Qaf
            ('\uFED9', 4), // Kaf
            ('\uFEDD', 4), // Lam
            ('\uFEE1', 4), // Meem
            ('\uFEE5', 4), // Noon
            ('\uFEE9', 4), // Heh
            ('\uFEED', 2), // Waw
            ('\uFEEF', 2), // Alef Maksura
            ('\uFEF1', 4)  // Yeh
        ];

        foreach (var (start, count) in groups)
        {
            if (c >= start && c < start + count)
            {
                int offset = c - start;
                return offset switch
                {
                    0 => ArabicJoiningForm.Isolated,
                    1 => ArabicJoiningForm.Final,
                    2 => ArabicJoiningForm.Initial,
                    3 => ArabicJoiningForm.Medial,
                    _ => ArabicJoiningForm.None
                };
            }
        }

        return ArabicJoiningForm.None;
    }

    public static string StripInvalidXmlChars(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        bool hasInvalid = false;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if ((c < 0x20 && c != '\t' && c != '\n' && c != '\r') ||
                c == '\uFFFE' || c == '\uFFFF' ||
                (char.IsSurrogate(c) && !(i + 1 < input.Length && char.IsSurrogatePair(input, i))) ||
                (char.IsLowSurrogate(c) && !(i > 0 && char.IsSurrogatePair(input, i - 1))))
            {
                hasInvalid = true;
                break;
            }
        }

        if (!hasInvalid)
            return input;

        var sb = new StringBuilder(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (char.IsHighSurrogate(c) && i + 1 < input.Length && char.IsLowSurrogate(input[i + 1]))
            {
                sb.Append(c);
                sb.Append(input[++i]);
            }
            else if (!char.IsSurrogate(c) &&
                     (c >= 0x20 || c == '\t' || c == '\n' || c == '\r') &&
                     c != '\uFFFE' && c != '\uFFFF')
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Normalizes a single PDF glyph string to canonical Unicode using pure-C# lookup tables
    /// (100% Blazor WebAssembly safe — avoids NormalizationForm.FormKC which throws
    /// Argument_UnsupportedNormalizationFormInBrowser in browser runtimes), avoids FormKC's
    /// space-injection bug on Presentation Form harakat (U+FE70..U+FE7F), and strips illegal XML chars.
    /// </summary>
    public static string NormalizeGlyphText(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        raw = StripInvalidXmlChars(raw);
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        bool needsNormalize = false;
        foreach (char ch in raw)
        {
            if ((ch >= '\uE000' && ch <= '\uF8FF') ||
                (ch >= '\uFB00' && ch <= '\uFDFF') ||
                (ch >= '\uFE70' && ch <= '\uFEFF') ||
                ch == '\u00AD')
            {
                needsNormalize = true;
                break;
            }
        }

        if (!needsNormalize)
            return raw;

        var sb = new StringBuilder(raw.Length + 4);
        foreach (char ch in raw)
        {
            // Strip soft hyphens, BOM, and Private Use Area icon-font glyphs (Material Icons, FontAwesome, etc.)
            if (ch == '\u00AD' || ch == '\uFEFF' || (ch >= '\uE000' && ch <= '\uF8FF'))
                continue;

            if (TryMapPresentationFormOrLigature(ch, out string? mapped))
            {
                sb.Append(mapped);
            }
            else
            {
                sb.Append(ch);
            }
        }

        return StripInvalidXmlChars(sb.ToString());
    }

    private static bool TryMapPresentationFormOrLigature(char ch, out string mapped)
    {
        // 1. Latin typographic ligatures (U+FB00..U+FB06)
        if (ch >= '\uFB00' && ch <= '\uFB06')
        {
            mapped = ch switch
            {
                '\uFB00' => "ff",
                '\uFB01' => "fi",
                '\uFB02' => "fl",
                '\uFB03' => "ffi",
                '\uFB04' => "ffl",
                '\uFB05' => "st",
                '\uFB06' => "st",
                _ => string.Empty
            };
            return true;
        }

        // 2. Arabic Presentation Forms-B tashkeel (U+FE70..U+FE7F) -> pure combining haraka without space/tatweel
        if (ch >= '\uFE70' && ch <= '\uFE7F')
        {
            mapped = ch switch
            {
                '\uFE70' or '\uFE71' => "\u064B", // Fathatan
                '\uFE72' => "\u064C",             // Dammatan
                '\uFE73' => "\u0640",             // Tail fragment
                '\uFE74' => "\u064D",             // Kasratan
                '\uFE76' or '\uFE77' => "\u064E", // Fatha
                '\uFE78' or '\uFE79' => "\u064F", // Damma
                '\uFE7A' or '\uFE7B' => "\u0650", // Kasra
                '\uFE7C' or '\uFE7D' => "\u0651", // Shadda
                '\uFE7E' or '\uFE7F' => "\u0652", // Sukun
                _ => string.Empty
            };
            return true;
        }

        // 3. Arabic Presentation Forms-B letters & Lam-Alef ligatures (U+FE80..U+FEFC)
        if (ch >= '\uFE80' && ch <= '\uFEFC')
        {
            mapped = ch switch
            {
                '\uFE80' => "\u0621",                                           // ء
                >= '\uFE81' and <= '\uFE82' => "\u0622",                        // آ
                >= '\uFE83' and <= '\uFE84' => "\u0623",                        // أ
                >= '\uFE85' and <= '\uFE86' => "\u0624",                        // ؤ
                >= '\uFE87' and <= '\uFE88' => "\u0625",                        // إ
                >= '\uFE89' and <= '\uFE8C' => "\u0626",                        // ئ
                >= '\uFE8D' and <= '\uFE8E' => "\u0627",                        // ا
                >= '\uFE8F' and <= '\uFE92' => "\u0628",                        // ب
                >= '\uFE93' and <= '\uFE94' => "\u0629",                        // ة
                >= '\uFE95' and <= '\uFE98' => "\u062A",                        // ت
                >= '\uFE99' and <= '\uFE9C' => "\u062B",                        // ث
                >= '\uFE9D' and <= '\uFEA0' => "\u062C",                        // ج
                >= '\uFEA1' and <= '\uFEA4' => "\u062D",                        // ح
                >= '\uFEA5' and <= '\uFEA8' => "\u062E",                        // خ
                >= '\uFEA9' and <= '\uFEAA' => "\u062F",                        // د
                >= '\uFEAB' and <= '\uFEAC' => "\u0630",                        // ذ
                >= '\uFEAD' and <= '\uFEAE' => "\u0631",                        // ر
                >= '\uFEAF' and <= '\uFEB0' => "\u0632",                        // ز
                >= '\uFEB1' and <= '\uFEB4' => "\u0633",                        // س
                >= '\uFEB5' and <= '\uFEB8' => "\u0634",                        // ش
                >= '\uFEB9' and <= '\uFEBC' => "\u0635",                        // ص
                >= '\uFEBD' and <= '\uFEC0' => "\u0636",                        // ض
                >= '\uFEC1' and <= '\uFEC4' => "\u0637",                        // ط
                >= '\uFEC5' and <= '\uFEC8' => "\u0638",                        // ظ
                >= '\uFEC9' and <= '\uFECC' => "\u0639",                        // ع
                >= '\uFECD' and <= '\uFED0' => "\u063A",                        // غ
                >= '\uFED1' and <= '\uFED4' => "\u0641",                        // ف
                >= '\uFED5' and <= '\uFED8' => "\u0642",                        // ق
                >= '\uFED9' and <= '\uFEDC' => "\u0643",                        // ك
                >= '\uFEDD' and <= '\uFEE0' => "\u0644",                        // ل
                >= '\uFEE1' and <= '\uFEE4' => "\u0645",                        // م
                >= '\uFEE5' and <= '\uFEE8' => "\u0646",                        // ن
                >= '\uFEE9' and <= '\uFEEC' => "\u0647",                        // ه
                >= '\uFEED' and <= '\uFEEE' => "\u0648",                        // و
                >= '\uFEEF' and <= '\uFEF0' => "\u0649",                        // ى
                >= '\uFEF1' and <= '\uFEF4' => "\u064A",                        // ي
                >= '\uFEF5' and <= '\uFEF6' => "\u0644\u0622",                  // لآ
                >= '\uFEF7' and <= '\uFEF8' => "\u0644\u0623",                  // لأ
                >= '\uFEF9' and <= '\uFEFA' => "\u0644\u0625",                  // لإ
                >= '\uFEFB' and <= '\uFEFC' => "\u0644\u0627",                  // لا
                _ => string.Empty
            };
            return mapped.Length > 0;
        }

        // 4. Complete Unicode Arabic Presentation Forms-A decomposition (U+FB50..U+FDFF)
        if (ch >= '\uFB50' && ch <= '\uFDFF')
        {
            return ArabicPresentationFormsTable.TryMap(ch, out mapped);
        }

        mapped = string.Empty;
        return false;
    }

    /// <summary>
    /// Reconstructs a single horizontal visual line of PDF glyphs into logical reading order,
    /// handling RTL Arabic, LTR islands (numbers, dates, English terms), word spacing, and styled runs.
    /// </summary>
    public static ReconstructedLine ReconstructLine(
        IReadOnlyList<PositionedGlyph> lineGlyphs,
        Models.PdfToWordDirectionMode directionOverride = Models.PdfToWordDirectionMode.Auto)
    {
        if (lineGlyphs.Count == 0)
        {
            return new ReconstructedLine
            {
                PlainText = string.Empty,
                Runs = Array.Empty<ReconstructedTextRun>(),
                IsRtl = directionOverride == Models.PdfToWordDirectionMode.Rtl,
                Left = 0,
                Right = 0,
                Bottom = 0,
                Top = 0,
                DominantFontSize = 11,
                DominantBold = false
            };
        }

        // Separate zero-width / combining harakat marks from base glyphs so harakat attach cleanly
        var baseGlyphs = new List<PositionedGlyph>(lineGlyphs.Count);
        var combiningMarks = new List<PositionedGlyph>();

        foreach (var g in lineGlyphs)
        {
            if (string.IsNullOrEmpty(g.Text))
                continue;

            if (IsPureTashkeelGlyph(g.Text))
                combiningMarks.Add(g);
            else
                baseGlyphs.Add(g);
        }

        // If a line contains ONLY combining marks/tashkeel with no base letters, skip it
        if (baseGlyphs.Count == 0)
        {
            return new ReconstructedLine
            {
                PlainText = string.Empty,
                Runs = Array.Empty<ReconstructedTextRun>(),
                IsRtl = directionOverride == Models.PdfToWordDirectionMode.Rtl,
                Left = 0,
                Right = 0,
                Bottom = 0,
                Top = 0,
                DominantFontSize = 11,
                DominantBold = false
            };
        }

        // Sort base glyphs strictly from Left to Right (visual X ascending)
        baseGlyphs.Sort(static (a, b) =>
        {
            double centerA = (a.Left + a.Right) * 0.5;
            double centerB = (b.Left + b.Right) * 0.5;
            return centerA.CompareTo(centerB);
        });

        // Attach combining harakat marks to their nearest overlapping base Arabic glyph
        var attachedMarks = new string?[baseGlyphs.Count];
        foreach (var mark in combiningMarks)
        {
            string normMark = NormalizeGlyphText(mark.Text);
            if (string.IsNullOrEmpty(normMark))
                continue;

            double markCenter = (mark.Left + mark.Right) * 0.5;
            int bestIdx = -1;
            double bestDist = double.MaxValue;

            for (int i = 0; i < baseGlyphs.Count; i++)
            {
                var bg = baseGlyphs[i];
                if (!ContainsArabic(bg.Text))
                    continue;

                double dist = markCenter < bg.Left
                    ? bg.Left - markCenter
                    : (markCenter > bg.Right ? markCenter - bg.Right : 0);

                if (dist < bestDist && dist <= Math.Max(bg.FontSize * 0.85, 8.0))
                {
                    bestDist = dist;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0)
            {
                attachedMarks[bestIdx] = (attachedMarks[bestIdx] ?? string.Empty) + normMark;
            }
        }

        // Determine line base direction (RTL vs LTR)
        int arabicCount = 0;
        int latinCount = 0;
        double minLeft = double.MaxValue, maxRight = double.MinValue;
        double minBottom = double.MaxValue, maxTop = double.MinValue;
        double weightedFontSize = 0;
        int totalChars = 0;
        int boldChars = 0;

        foreach (var g in baseGlyphs)
        {
            if (g.Left < minLeft) minLeft = g.Left;
            if (g.Right > maxRight) maxRight = g.Right;
            if (g.Bottom < minBottom) minBottom = g.Bottom;
            if (g.Top > maxTop) maxTop = g.Top;

            foreach (char ch in g.Text)
            {
                if (char.IsWhiteSpace(ch)) continue;
                totalChars++;
                weightedFontSize += g.FontSize;
                if (g.IsBold) boldChars++;

                if (IsArabicChar(ch) && !IsArabicIndicDigit(ch))
                    arabicCount++;
                else if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z'))
                    latinCount++;
            }
        }

        bool isRtlLine = directionOverride switch
        {
            Models.PdfToWordDirectionMode.Rtl => true,
            Models.PdfToWordDirectionMode.Ltr => false,
            _ => arabicCount > 0 && arabicCount >= latinCount * 0.35
        };

        // Group visual LTR base glyphs into contiguous visual tokens (words/clusters) first
        var visualWords = GroupIntoVisualTokens(baseGlyphs, attachedMarks);

        // Reorder tokens & intra-token glyphs according to BiDi rules
        var orderedTokens = OrderVisualTokensLogically(visualWords, isRtlLine);

        // Compute average glyph width-per-em on this line so substituted condensed fonts (e.g. HRSD)
        // preserve their exact horizontal visual proportion in Word via <w:w w:val="..."/>.
        double widthPerEmSum = 0;
        int widthPerEmCount = 0;
        foreach (var g in baseGlyphs)
        {
            if (string.IsNullOrWhiteSpace(g.Text) || g.FontSize <= 0) continue;
            double gw = g.Right - g.Left;
            if (gw > 0.2)
            {
                widthPerEmSum += gw / g.FontSize;
                widthPerEmCount++;
            }
        }
        double avgWidthPerEm = widthPerEmCount > 0 ? widthPerEmSum / widthPerEmCount : 0.50;

        // Build styled runs by merging adjacent compatible tokens
        var runs = BuildStyledRuns(orderedTokens, isRtlLine, avgWidthPerEm);
        var fullTextBuilder = new StringBuilder();
        foreach (var r in runs)
        {
            fullTextBuilder.Append(r.Text);
        }

        double domSize = totalChars > 0 ? Math.Round(weightedFontSize / totalChars * 2.0) / 2.0 : baseGlyphs[0].FontSize;
        bool domBold = totalChars > 0 && boldChars * 2 >= totalChars;

        return new ReconstructedLine
        {
            PlainText = fullTextBuilder.ToString().Trim(),
            Runs = runs,
            IsRtl = isRtlLine,
            Left = minLeft == double.MaxValue ? 0 : minLeft,
            Right = maxRight == double.MinValue ? 0 : maxRight,
            Bottom = minBottom == double.MaxValue ? 0 : minBottom,
            Top = maxTop == double.MinValue ? 0 : maxTop,
            DominantFontSize = domSize,
            DominantBold = domBold
        };
    }

    public static bool IsPureTashkeelGlyph(string s)
    {
        foreach (char c in s)
        {
            if (!IsArabicTashkeel(c))
                return false;
        }
        return s.Length > 0;
    }

    private enum TokenBidiKind
    {
        Neutral = 0,
        Rtl = 1,
        Ltr = 2
    }

    private sealed class GlyphWithMark
    {
        public required PositionedGlyph Glyph { get; init; }
        public required ArabicJoiningForm PreNormJoining { get; init; }
        public required string NormalizedText { get; init; }
        public string? AttachedHarakat { get; init; }
        public bool PrecededByExplicitSpace { get; init; }
    }

    private sealed class VisualToken
    {
        public List<GlyphWithMark> Glyphs { get; } = new();
        public TokenBidiKind Kind { get; set; }
        public bool HasArabic { get; set; }
        public bool HasLtr { get; set; }
        public double Left => Glyphs[0].Glyph.Left;
        public double Right => Glyphs[^1].Glyph.Right;
        public double AvgFontSize { get; set; }
    }

    private static List<VisualToken> GroupIntoVisualTokens(
        List<PositionedGlyph> sortedLeftToRight,
        string?[] attachedMarks)
    {
        var items = new List<GlyphWithMark>(sortedLeftToRight.Count);
        bool pendingExplicitSpace = false;

        for (int i = 0; i < sortedLeftToRight.Count; i++)
        {
            var g = sortedLeftToRight[i];
            if (string.IsNullOrWhiteSpace(g.Text))
            {
                // Track explicit PDF space glyphs as strong word-break signals (crucial for
                // Arabic fonts like HRSD/Cairo/Tajawal whose space width is narrower than 0.23*em).
                pendingExplicitSpace = true;
                continue;
            }

            var join = GetPresentationJoiningForm(g.Text);
            string norm = NormalizeGlyphText(g.Text);
            if (string.IsNullOrWhiteSpace(norm))
            {
                pendingExplicitSpace = true;
                continue;
            }

            items.Add(new GlyphWithMark
            {
                Glyph = g,
                PreNormJoining = join,
                NormalizedText = norm,
                AttachedHarakat = attachedMarks[i],
                PrecededByExplicitSpace = pendingExplicitSpace
            });
            pendingExplicitSpace = false;
        }

        var tokens = new List<VisualToken>();
        if (items.Count == 0)
            return tokens;

        var current = new VisualToken();
        AddGlyphToToken(current, items[0]);

        for (int i = 1; i < items.Count; i++)
        {
            var prevLeft = items[i - 1]; // Visually to the LEFT
            var currRight = items[i];    // Visually to the RIGHT

            double fontSize = Math.Max(6.0, (prevLeft.Glyph.FontSize + currRight.Glyph.FontSize) * 0.5);
            double gap = currRight.Glyph.Left - prevLeft.Glyph.Right;

            bool prevHasArabic = ContainsArabic(prevLeft.NormalizedText) && !AllArabicIndicDigits(prevLeft.NormalizedText);
            bool currHasArabic = ContainsArabic(currRight.NormalizedText) && !AllArabicIndicDigits(currRight.NormalizedText);
            bool prevIsNumberOrLatin = HasLtrStrongOrDigits(prevLeft.NormalizedText);
            bool currIsNumberOrLatin = HasLtrStrongOrDigits(currRight.NormalizedText);
            bool currIsNeutral = !currHasArabic && !currIsNumberOrLatin;

            bool splitWord;

            // Whole-word spatial boxes (e.g. from Tesseract OCR TSV) are already segmented words
            bool bothMultiCharWords = prevLeft.NormalizedText.Length > 1 && currRight.NormalizedText.Length > 1 &&
                                      prevLeft.PreNormJoining == ArabicJoiningForm.None &&
                                      currRight.PreNormJoining == ArabicJoiningForm.None;

            if (bothMultiCharWords && gap > -fontSize * 0.15)
            {
                splitWord = true;
            }
            else if (prevHasArabic && currHasArabic)
            {
                // In visual LTR order for Arabic: currRight is read BEFORE prevLeft!
                // Therefore, if currRight is Initial/Medial OR prevLeft is Final/Medial,
                // they are cursively connected and CANNOT have a word space between them!
                bool cursivelyConnected =
                    currRight.PreNormJoining is ArabicJoiningForm.Initial or ArabicJoiningForm.Medial ||
                    prevLeft.PreNormJoining is ArabicJoiningForm.Final or ArabicJoiningForm.Medial;

                if (cursivelyConnected && gap < fontSize * 0.45)
                {
                    splitWord = false;
                }
                else if (currRight.PrecededByExplicitSpace)
                {
                    splitWord = true;
                }
                else
                {
                    // Calibrated threshold for Arabic word space (avoids splitting after ر ز و د ا)
                    splitWord = gap > fontSize * 0.23;
                }
            }
            else if ((currHasArabic && current.HasLtr) || (currIsNumberOrLatin && current.HasArabic))
            {
                // STRICT script boundary: NEVER merge Arabic and Latin/Digits into the same token!
                // (Prevents RTL reversal of URLs like https://... or phone numbers like 19911 adjacent to Arabic + ':')
                splitWord = true;
            }
            else if (currRight.PrecededByExplicitSpace)
            {
                splitWord = true;
            }
            else if (currIsNeutral && current.HasLtr &&
                     currRight.NormalizedText is ":" or ";" or "،" or "؛" &&
                     i + 1 < items.Count &&
                     ContainsArabic(items[i + 1].NormalizedText) &&
                     !AllArabicIndicDigits(items[i + 1].NormalizedText))
            {
                // Keep Arabic trailing colon/punctuation attached to the Arabic word, not the preceding LTR URL/number
                splitWord = true;
            }
            else if (prevHasArabic != currHasArabic && (prevIsNumberOrLatin || currIsNumberOrLatin))
            {
                // Transition between Arabic script and Latin/Numbers -> separate BiDi token!
                splitWord = true;
            }
            else
            {
                // Latin / Numeric / Punctuation spacing
                splitWord = gap > fontSize * 0.21;
            }

            if (splitWord)
            {
                FinalizeVisualToken(current);
                tokens.Add(current);
                current = new VisualToken();
            }

            AddGlyphToToken(current, currRight);
        }

        FinalizeVisualToken(current);
        tokens.Add(current);
        return tokens;
    }

    private static void AddGlyphToToken(VisualToken token, GlyphWithMark item)
    {
        token.Glyphs.Add(item);
        if (ContainsArabic(item.NormalizedText) && !AllArabicIndicDigits(item.NormalizedText))
            token.HasArabic = true;
        if (HasLtrStrongOrDigits(item.NormalizedText))
            token.HasLtr = true;
    }

    private static void FinalizeVisualToken(VisualToken token)
    {
        int rtl = 0, ltr = 0;
        double fontSum = 0;
        foreach (var g in token.Glyphs)
        {
            fontSum += g.Glyph.FontSize;
            foreach (char c in g.NormalizedText)
            {
                if (IsArabicIndicDigit(c) || IsAsciiDigitOrLatin(c))
                    ltr++;
                else if (IsArabicChar(c))
                    rtl++;
            }
        }

        token.AvgFontSize = fontSum / Math.Max(1, token.Glyphs.Count);
        token.Kind = rtl > 0 ? TokenBidiKind.Rtl : (ltr > 0 ? TokenBidiKind.Ltr : TokenBidiKind.Neutral);
    }

    private static bool AllArabicIndicDigits(string s)
    {
        foreach (char c in s)
        {
            if (!IsArabicIndicDigit(c)) return false;
        }
        return s.Length > 0;
    }

    private static bool HasLtrStrongOrDigits(string s)
    {
        foreach (char c in s)
        {
            if (IsAsciiDigitOrLatin(c) || IsArabicIndicDigit(c))
                return true;
        }
        return false;
    }

    private static List<(string Text, PositionedGlyph StyleRef, bool IsRtlRun)> OrderVisualTokensLogically(
        List<VisualToken> visualLeftToRightTokens,
        bool isRtlLine)
    {
        var result = new List<(string Text, PositionedGlyph StyleRef, bool IsRtlRun)>(visualLeftToRightTokens.Count);
        if (visualLeftToRightTokens.Count == 0)
            return result;

        if (!isRtlLine)
        {
            // Base LTR line: walk Left-to-Right, reversing any contiguous RTL phrase
            int i = 0;
            while (i < visualLeftToRightTokens.Count)
            {
                if (visualLeftToRightTokens[i].Kind == TokenBidiKind.Rtl)
                {
                    int start = i;
                    int end = i;
                    while (end + 1 < visualLeftToRightTokens.Count &&
                           (visualLeftToRightTokens[end + 1].Kind == TokenBidiKind.Rtl ||
                            (visualLeftToRightTokens[end + 1].Kind == TokenBidiKind.Neutral &&
                             end + 2 < visualLeftToRightTokens.Count &&
                             visualLeftToRightTokens[end + 2].Kind == TokenBidiKind.Rtl)))
                    {
                        end++;
                    }

                    for (int k = end; k >= start; k--)
                    {
                        result.Add(RenderTokenText(visualLeftToRightTokens[k], reverseGlyphsForRtl: true));
                    }
                    i = end + 1;
                }
                else
                {
                    result.Add(RenderTokenText(visualLeftToRightTokens[i], reverseGlyphsForRtl: false));
                    i++;
                }
            }
        }
        else
        {
            // Base RTL line: walk Right-to-Left (from highest X to lowest X),
            // keeping LTR islands (numbers, dates like 2026/12/16, English terms) in Left-to-Right order!
            int i = visualLeftToRightTokens.Count - 1;
            while (i >= 0)
            {
                if (visualLeftToRightTokens[i].Kind == TokenBidiKind.Ltr)
                {
                    int end = i;
                    int start = i;
                    while (start - 1 >= 0 &&
                           (visualLeftToRightTokens[start - 1].Kind == TokenBidiKind.Ltr ||
                            (visualLeftToRightTokens[start - 1].Kind == TokenBidiKind.Neutral &&
                             IsNumericOrCodeSeparator(visualLeftToRightTokens[start - 1]) &&
                             start - 2 >= 0 &&
                             visualLeftToRightTokens[start - 2].Kind == TokenBidiKind.Ltr)))
                    {
                        start--;
                    }

                    for (int k = start; k <= end; k++)
                    {
                        result.Add(RenderTokenText(visualLeftToRightTokens[k], reverseGlyphsForRtl: false));
                    }
                    i = start - 1;
                }
                else
                {
                    result.Add(RenderTokenText(visualLeftToRightTokens[i], reverseGlyphsForRtl: true));
                    i--;
                }
            }
        }

        return result;
    }

    private static bool IsNumericOrCodeSeparator(VisualToken token)
    {
        if (token.Glyphs.Count != 1) return false;
        string t = token.Glyphs[0].NormalizedText;
        return t is "/" or "-" or "." or ":" or "," or "%" or "@";
    }

    private static (string Text, PositionedGlyph StyleRef, bool IsRtlRun) RenderTokenText(
        VisualToken token,
        bool reverseGlyphsForRtl)
    {
        var sb = new StringBuilder();
        bool isRtl = token.Kind == TokenBidiKind.Rtl || (token.Kind == TokenBidiKind.Neutral && reverseGlyphsForRtl);

        if (reverseGlyphsForRtl)
        {
            // Check if a single glyph already holds a full word vs individual positioned glyphs
            for (int i = token.Glyphs.Count - 1; i >= 0; i--)
            {
                var g = token.Glyphs[i];
                string txt = isRtl ? MirrorVisualBracketsIfNeeded(g.NormalizedText) : g.NormalizedText;
                sb.Append(txt);
                if (!string.IsNullOrEmpty(g.AttachedHarakat))
                    sb.Append(g.AttachedHarakat);
            }
        }
        else
        {
            for (int i = 0; i < token.Glyphs.Count; i++)
            {
                var g = token.Glyphs[i];
                sb.Append(g.NormalizedText);
                if (!string.IsNullOrEmpty(g.AttachedHarakat))
                    sb.Append(g.AttachedHarakat);
            }
        }

        return (sb.ToString(), token.Glyphs[0].Glyph, isRtl);
    }

    private static string MirrorVisualBracketsIfNeeded(string s)
    {
        if (s.Length != 1) return s;
        return s[0] switch
        {
            ')' => "(",
            '(' => ")",
            ']' => "[",
            '[' => "]",
            '}' => "{",
            '{' => "}",
            '»' => "«",
            '«' => "»",
            _ => s
        };
    }

    private static List<ReconstructedTextRun> BuildStyledRuns(
        List<(string Text, PositionedGlyph StyleRef, bool IsRtlRun)> logicalTokens,
        bool isRtlLine,
        double avgWidthPerEm = 0.50)
    {
        var runs = new List<ReconstructedTextRun>();
        if (logicalTokens.Count == 0)
            return runs;

        // Fix paired brackets if the PDF already stored logical brackets (avoid double-mirroring):
        // After mirroring single brackets, verify balanced parentheses; if unbalanced in reverse, restore.
        EnsureBalancedPairedBrackets(logicalTokens, isRtlLine);

        var sb = new StringBuilder();
        var currentStyle = logicalTokens[0].StyleRef;
        bool currentRtl = logicalTokens[0].IsRtlRun;
        sb.Append(logicalTokens[0].Text);

        for (int i = 1; i < logicalTokens.Count; i++)
        {
            var prev = logicalTokens[i - 1];
            var next = logicalTokens[i];

            bool attachWithoutSpace = ShouldAttachPunctuationWithoutSpace(prev.Text, next.Text);

            bool sameStyle =
                next.IsRtlRun == currentRtl &&
                Math.Abs(next.StyleRef.FontSize - currentStyle.FontSize) <= 0.6 &&
                next.StyleRef.IsBold == currentStyle.IsBold &&
                next.StyleRef.IsItalic == currentStyle.IsItalic &&
                string.Equals(next.StyleRef.ColorHex, currentStyle.ColorHex, StringComparison.OrdinalIgnoreCase);

            if (sameStyle)
            {
                if (!attachWithoutSpace)
                    sb.Append(' ');
                sb.Append(next.Text);
            }
            else
            {
                if (!attachWithoutSpace)
                    sb.Append(' ');

                runs.Add(CreateRun(sb.ToString(), currentStyle, currentRtl, avgWidthPerEm));
                sb.Clear();
                currentStyle = next.StyleRef;
                currentRtl = next.IsRtlRun;
                sb.Append(next.Text);
            }
        }

        if (sb.Length > 0)
        {
            runs.Add(CreateRun(sb.ToString(), currentStyle, currentRtl, avgWidthPerEm));
        }

        return runs;
    }

    private static bool ShouldAttachPunctuationWithoutSpace(string prev, string next)
    {
        if (string.IsNullOrEmpty(prev) || string.IsNullOrEmpty(next))
            return false;

        // Closing punctuation attaches to preceding word
        if (next is "." or "," or "،" or "؛" or ":" or "!" or "?" or "؟" or ")" or "]" or "}" or "»" or "%")
            return true;

        // Opening punctuation attaches to following word
        if (prev is "(" or "[" or "{" or "«" or "#" or "$" or "€")
            return true;

        return false;
    }

    private static void EnsureBalancedPairedBrackets(
        List<(string Text, PositionedGlyph StyleRef, bool IsRtlRun)> tokens,
        bool isRtlLine)
    {
        if (!isRtlLine) return;

        // Scan character-by-character across all RTL tokens in logical order.
        // If ')' appears before '(' (e.g., ")توثيق(" because the PDF already stored logical
        // brackets and MirrorVisualBracketsIfNeeded inverted them), restore all paired brackets.
        int firstOpenPos = -1, firstClosePos = -1;
        int charOffset = 0;
        bool hasLeadingCloseBeforeLetter = false;
        bool hasTrailingOpenAfterLetter = false;

        for (int i = 0; i < tokens.Count; i++)
        {
            if (!tokens[i].IsRtlRun)
            {
                charOffset += tokens[i].Text.Length + 1;
                continue;
            }

            string txt = tokens[i].Text;
            for (int c = 0; c < txt.Length; c++)
            {
                char ch = txt[c];
                if (ch == '(')
                {
                    if (firstOpenPos < 0) firstOpenPos = charOffset + c;
                    if (c > 0 && IsArabicChar(txt[c - 1]))
                        hasTrailingOpenAfterLetter = true;
                }
                else if (ch == ')')
                {
                    if (firstClosePos < 0) firstClosePos = charOffset + c;
                    if (c + 1 < txt.Length && IsArabicChar(txt[c + 1]))
                        hasLeadingCloseBeforeLetter = true;
                }
            }
            charOffset += txt.Length + 1;
        }

        bool needsFlip =
            (firstClosePos >= 0 && firstOpenPos > firstClosePos) ||
            (firstClosePos >= 0 && firstOpenPos < 0 && hasLeadingCloseBeforeLetter) ||
            (firstOpenPos >= 0 && firstClosePos < 0 && hasTrailingOpenAfterLetter);

        if (needsFlip)
        {
            for (int i = 0; i < tokens.Count; i++)
            {
                if (!tokens[i].IsRtlRun) continue;
                var t = tokens[i];
                if (t.Text.IndexOfAny(['(', ')', '[', ']', '{', '}', '«', '»']) >= 0)
                {
                    var sb = new StringBuilder(t.Text.Length);
                    foreach (char ch in t.Text)
                    {
                        sb.Append(MirrorVisualBracketsIfNeeded(ch.ToString()));
                    }
                    tokens[i] = (sb.ToString(), t.StyleRef, t.IsRtlRun);
                }
            }
        }
    }

    public readonly record struct ResolvedFontInfo(
        string FontName,
        bool WasSubstituted,
        double BaselineWidthPerEm,
        string FamilyKind, // "swiss", "roman", "modern"
        bool IsFixedPitch);

    private static ReconstructedTextRun CreateRun(string text, PositionedGlyph style, bool isRtl, double avgWidthPerEm = 0.50)
    {
        bool hasArabic = isRtl || ContainsArabic(text);
        var fontInfo = ResolveFontProfile(style.FontName, hasArabic);

        int widthScalePct = 100;
        if (fontInfo.WasSubstituted && avgWidthPerEm > 0.15 && avgWidthPerEm < fontInfo.BaselineWidthPerEm * 0.95)
        {
            int computed = (int)Math.Round(avgWidthPerEm / fontInfo.BaselineWidthPerEm * 100.0);
            if (computed <= 94)
            {
                widthScalePct = Math.Clamp(computed, 70, 94);
            }
        }

        return new ReconstructedTextRun
        {
            Text = text,
            FontSize = Math.Max(6.0, Math.Round(style.FontSize * 2.0) / 2.0),
            FontName = fontInfo.FontName,
            IsBold = style.IsBold,
            IsItalic = style.IsItalic,
            ColorHex = string.IsNullOrWhiteSpace(style.ColorHex) ? "000000" : style.ColorHex,
            IsRtl = isRtl,
            WidthScalePercent = widthScalePct
        };
    }

    public static string CleanPdfFontName(string? rawFontName, bool isArabic)
        => ResolveFontProfile(rawFontName, isArabic).FontName;

    public static ResolvedFontInfo ResolveFontProfile(string? rawFontName, bool isArabic)
    {
        rawFontName = StripInvalidXmlChars(rawFontName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(rawFontName))
        {
            return isArabic
                ? new ResolvedFontInfo("Tahoma", true, 0.50, "swiss", false)
                : new ResolvedFontInfo("Calibri", true, 0.50, "swiss", false);
        }

        string name = rawFontName.Trim();

        // Strip 6-letter subset prefix (e.g., "ABCDEF+Cairo-Bold" -> "Cairo-Bold")
        int plusIdx = name.IndexOf('+');
        if (plusIdx == 6 && plusIdx + 1 < name.Length)
        {
            name = name[(plusIdx + 1)..];
        }

        // Strip common weight/style suffixes so family matching is clean
        string[] suffixes =
        [
            ",BoldItalic", "-BoldItalicMT", "-BoldItalic", "-SemiBoldItalic", "-MediumItalic",
            ",Bold", "-BoldMT", "-Bold", "-SemiBold", "-DemiBold", "-ExtraBold", "-Black", "-Heavy",
            ",Italic", "-ItalicMT", "-Italic", "-Oblique", "-LightItalic",
            "-Regular", "-Medium", "-Light", "-Thin", "-Book", "-Roman", "PSMT", "MT"
        ];

        foreach (var suffix in suffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && name.Length > suffix.Length + 2)
            {
                name = name[..^suffix.Length];
                break;
            }
        }

        name = name.Replace('-', ' ').Replace('_', ' ').Trim();

        // 1. Internal / unnamed PDF font IDs (CIDFont, Identity, F1, etc.)
        if (name.StartsWith("CIDFont", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Identity", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("F1", StringComparison.OrdinalIgnoreCase) ||
            name.Length <= 2)
        {
            return isArabic
                ? new ResolvedFontInfo("Tahoma", true, 0.50, "swiss", false)
                : new ResolvedFontInfo("Calibri", true, 0.50, "swiss", false);
        }

        // 2. Exact universal Windows / Office fonts (preserve directly at 100% scale)
        if (name.Contains("Times", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Times New Roman", false, 0.47, "roman", false);
        if (name.Contains("Arial Narrow", StringComparison.OrdinalIgnoreCase) || name.Contains("ArialNarrow", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Arial Narrow", false, 0.40, "swiss", false);
        if (name.Contains("Arial", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Arial", false, 0.52, "swiss", false);
        if (name.Contains("Calibri", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Calibri", false, 0.50, "swiss", false);
        if (name.Contains("Tahoma", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Tahoma", false, 0.50, "swiss", false);
        if (name.Contains("Segoe", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Segoe UI", false, 0.50, "swiss", false);
        if (name.Contains("Consolas", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Consolas", false, 0.56, "modern", true);
        if (name.Contains("Courier", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Courier New", false, 0.60, "modern", true);
        if (name.Contains("Simplified Arabic", StringComparison.OrdinalIgnoreCase) || name.Contains("SimplifiedArabic", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Simplified Arabic", false, 0.46, "roman", false);
        if (name.Contains("Traditional Arabic", StringComparison.OrdinalIgnoreCase) || name.Contains("TraditionalArabic", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Traditional Arabic", false, 0.46, "roman", false);
        if (name.Contains("Sakkal Majalla", StringComparison.OrdinalIgnoreCase) || name.Contains("SakkalMajalla", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Sakkal Majalla", false, 0.44, "roman", false);
        if (name.Contains("Dubai", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Dubai", false, 0.48, "swiss", false);
        if (name.Contains("Cambria", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Cambria", false, 0.48, "roman", false);
        if (name.Contains("Georgia", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Georgia", false, 0.50, "roman", false);
        if (name.Contains("Verdana", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Verdana", false, 0.55, "swiss", false);
        if (name.Contains("Garamond", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Garamond", false, 0.45, "roman", false);
        if (name.Contains("Palatino", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Palatino Linotype", false, 0.49, "roman", false);
        if (name.Contains("Trebuchet", StringComparison.OrdinalIgnoreCase))
            return new ResolvedFontInfo("Trebuchet MS", false, 0.50, "swiss", false);

        // 3. Smart typographic classification for embedded/custom PDF fonts (with automatic <w:w> metric scaling)
        if (ContainsAny(name, "Mono", "Code", "Menlo", "Monaco", "Inconsolata", "Hack", "JetBrains", "FiraMono", "Typewriter", "CMTT"))
        {
            return new ResolvedFontInfo("Consolas", true, 0.56, "modern", true);
        }

        if (!isArabic && ContainsAny(name, "Condensed", "Narrow", "Cond"))
        {
            return new ResolvedFontInfo("Arial Narrow", true, 0.40, "swiss", false);
        }

        if (isArabic && ContainsAny(name, "Naskh", "Amiri", "Scheherazade", "Geeza", "Lateef", "Harmattan", "Mirza", "Aref", "Lotus", "Yakout", "Badr", "Nazanin", "Zar", "Serif", "Traditional", "Simplified"))
        {
            return new ResolvedFontInfo("Simplified Arabic", true, 0.46, "roman", false);
        }

        if (!isArabic && ContainsAny(name, "Serif", "Minion", "Baskerville", "Caslon", "Bookman", "Century", "Charter", "Merriweather", "Playfair", "Lora", "Crimson", "CMR", "CMBX", "CMTI", "NimbusRom"))
        {
            return new ResolvedFontInfo("Times New Roman", true, 0.47, "roman", false);
        }

        if (!isArabic && ContainsAny(name, "Helvetica", "NimbusSan", "LiberationSans", "FreeSans", "Univers"))
        {
            return new ResolvedFontInfo("Arial", true, 0.52, "swiss", false);
        }

        // Default modern sans-serif fallback (e.g. HRSD, Cairo, Tajawal, DIN Next, GE SS, Roboto, Inter, Open Sans)
        return isArabic
            ? new ResolvedFontInfo("Tahoma", true, 0.50, "swiss", false)
            : new ResolvedFontInfo("Calibri", true, 0.50, "swiss", false);
    }

    private static bool ContainsAny(string source, params string[] needles)
    {
        foreach (var n in needles)
        {
            if (source.Contains(n, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
