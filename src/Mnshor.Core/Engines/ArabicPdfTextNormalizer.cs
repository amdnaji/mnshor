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
    /// Normalizes a single PDF glyph string to canonical Unicode while avoiding FormKC's
    /// space-injection bug on Presentation Form harakat (U+FE70..U+FE7F -> U+0020 + haraka)
    /// and stripping illegal XML 1.0 control characters (e.g., 0x00 .notdef glyphs).
    /// </summary>
    public static string NormalizeGlyphText(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        raw = StripInvalidXmlChars(raw);
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        // Handle Arabic Presentation Forms-B isolated/medial tashkeel (U+FE70..U+FE7F)
        // which FormKC decomposes into ' ' (U+0020) or 'ـ' (U+0640) + combining mark.
        if (raw.Length == 1 && raw[0] >= '\uFE70' && raw[0] <= '\uFE7F')
        {
            string decomposed = raw.Normalize(NormalizationForm.FormKC);
            var sbHarakat = new StringBuilder(decomposed.Length);
            foreach (char ch in decomposed)
            {
                if (ch != ' ' && ch != '\u0640')
                    sbHarakat.Append(ch);
            }
            return sbHarakat.ToString();
        }

        // Normalize Latin typographic ligatures (U+FB00..U+FB06: ff, fi, fl, ffi, ffl)
        // and Arabic Presentation Forms A & B (U+FB50..U+FDFF, U+FE70..U+FEFF)
        bool needsNormalize = false;
        foreach (char ch in raw)
        {
            if ((ch >= '\uFB00' && ch <= '\uFDFF') ||
                (ch >= '\uFE70' && ch <= '\uFEFF') ||
                ch == '\u00AD' || ch == '\uFEFF')
            {
                needsNormalize = true;
                break;
            }
        }

        if (!needsNormalize)
            return raw;

        string normalized = raw.Normalize(NormalizationForm.FormKC);
        if (normalized.IndexOfAny(['\u00AD', '\uFEFF']) >= 0)
        {
            normalized = normalized.Replace("\u00AD", string.Empty).Replace("\uFEFF", string.Empty);
        }

        return StripInvalidXmlChars(normalized);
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

        if (baseGlyphs.Count == 0 && combiningMarks.Count > 0)
        {
            baseGlyphs.AddRange(combiningMarks);
            combiningMarks.Clear();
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

        // Build styled runs by merging adjacent compatible tokens
        var runs = BuildStyledRuns(orderedTokens, isRtlLine);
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

    private static bool IsPureTashkeelGlyph(string s)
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
    }

    private sealed class VisualToken
    {
        public List<GlyphWithMark> Glyphs { get; } = new();
        public TokenBidiKind Kind { get; set; }
        public double Left => Glyphs[0].Glyph.Left;
        public double Right => Glyphs[^1].Glyph.Right;
        public double AvgFontSize { get; set; }
    }

    private static List<VisualToken> GroupIntoVisualTokens(
        List<PositionedGlyph> sortedLeftToRight,
        string?[] attachedMarks)
    {
        var items = new List<GlyphWithMark>(sortedLeftToRight.Count);
        for (int i = 0; i < sortedLeftToRight.Count; i++)
        {
            var g = sortedLeftToRight[i];
            if (string.IsNullOrWhiteSpace(g.Text))
            {
                // Explicit space glyph acts as a separator through coordinate gap naturally,
                // so we skip pure whitespace glyphs to rely on true spatial gaps + joining forms.
                continue;
            }

            var join = GetPresentationJoiningForm(g.Text);
            string norm = NormalizeGlyphText(g.Text);
            if (string.IsNullOrWhiteSpace(norm))
                continue;

            items.Add(new GlyphWithMark
            {
                Glyph = g,
                PreNormJoining = join,
                NormalizedText = norm,
                AttachedHarakat = attachedMarks[i]
            });
        }

        var tokens = new List<VisualToken>();
        if (items.Count == 0)
            return tokens;

        var current = new VisualToken();
        current.Glyphs.Add(items[0]);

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
                else
                {
                    // Calibrated threshold for Arabic word space (avoids splitting after ر ز و د ا)
                    splitWord = gap > fontSize * 0.23;
                }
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

            current.Glyphs.Add(currRight);
        }

        FinalizeVisualToken(current);
        tokens.Add(current);
        return tokens;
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
        bool isRtlLine)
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

                runs.Add(CreateRun(sb.ToString(), currentStyle, currentRtl));
                sb.Clear();
                currentStyle = next.StyleRef;
                currentRtl = next.IsRtlRun;
                sb.Append(next.Text);
            }
        }

        if (sb.Length > 0)
        {
            runs.Add(CreateRun(sb.ToString(), currentStyle, currentRtl));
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

        // Check if '(' appears AFTER ')' in logical token sequence (which indicates the PDF already
        // stored logical '(' on the right and ')' on the left, so our visual mirror inverted them).
        int openIdx = -1, closeIdx = -1;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Text == "(" && openIdx < 0) openIdx = i;
            if (tokens[i].Text == ")" && closeIdx < 0) closeIdx = i;
        }

        if (closeIdx >= 0 && openIdx > closeIdx)
        {
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Text is "(" or ")" or "[" or "]" or "{" or "}" or "«" or "»")
                {
                    var t = tokens[i];
                    tokens[i] = (MirrorVisualBracketsIfNeeded(t.Text), t.StyleRef, t.IsRtlRun);
                }
            }
        }
    }

    private static ReconstructedTextRun CreateRun(string text, PositionedGlyph style, bool isRtl)
    {
        return new ReconstructedTextRun
        {
            Text = text,
            FontSize = Math.Max(6.0, Math.Round(style.FontSize * 2.0) / 2.0),
            FontName = CleanPdfFontName(style.FontName, isRtl),
            IsBold = style.IsBold,
            IsItalic = style.IsItalic,
            ColorHex = string.IsNullOrWhiteSpace(style.ColorHex) ? "000000" : style.ColorHex,
            IsRtl = isRtl
        };
    }

    public static string CleanPdfFontName(string? rawFontName, bool isArabic)
    {
        rawFontName = StripInvalidXmlChars(rawFontName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(rawFontName))
            return isArabic ? "Arial" : "Calibri";

        string name = rawFontName.Trim();

        // Strip 6-letter subset prefix (e.g., "ABCDEF+Cairo-Bold" -> "Cairo-Bold")
        int plusIdx = name.IndexOf('+');
        if (plusIdx == 6 && plusIdx + 1 < name.Length)
        {
            name = name[(plusIdx + 1)..];
        }

        // Strip common style suffixes (",Bold", "-BoldMT", "-Regular", "PSMT")
        string[] suffixes =
        [
            ",BoldItalic", "-BoldItalicMT", "-BoldItalic",
            ",Bold", "-BoldMT", "-Bold",
            ",Italic", "-ItalicMT", "-Italic", "-Oblique",
            "-Regular", "PSMT", "MT"
        ];

        foreach (var suffix in suffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && name.Length > suffix.Length + 2)
            {
                name = name[..^suffix.Length];
                break;
            }
        }

        name = name.Replace('-', ' ').Trim();

        // Map internal PDF / Skia / LaTeX font names to universally available Word fonts
        if (name.StartsWith("CIDFont", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Identity", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("F1", StringComparison.OrdinalIgnoreCase) ||
            name.Length <= 2)
        {
            return isArabic ? "Arial" : "Calibri";
        }

        if (name.Contains("Times", StringComparison.OrdinalIgnoreCase))
            return "Times New Roman";
        if (name.Contains("Arial", StringComparison.OrdinalIgnoreCase) || name.Contains("Helvetica", StringComparison.OrdinalIgnoreCase))
            return "Arial";
        if (name.Contains("Courier", StringComparison.OrdinalIgnoreCase) || name.Contains("Consolas", StringComparison.OrdinalIgnoreCase))
            return "Consolas";
        if (name.Contains("Segoe", StringComparison.OrdinalIgnoreCase))
            return "Segoe UI";
        if (name.Contains("Calibri", StringComparison.OrdinalIgnoreCase))
            return "Calibri";
        if (name.Contains("Tahoma", StringComparison.OrdinalIgnoreCase))
            return "Tahoma";

        return name;
    }
}
