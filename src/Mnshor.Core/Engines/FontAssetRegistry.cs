using System.Collections.Concurrent;
using Mnshor.Models;
using SkiaSharp;

namespace Mnshor.Engines;

/// <summary>
/// Central in-memory font registry shared across PDFsharp, SkiaSharp, HarfBuzz, and all document engines.
/// Allows Blazor WebAssembly (HttpClient) and future .NET MAUI (AppPackage) to register bundled TTF/OTF bytes
/// without accessing OS font directories.
/// </summary>
public static class FontAssetRegistry
{
    public sealed record RegisteredFontEntry(
        string FamilyName,
        string DisplayName,
        byte[] Bytes,
        bool IsBold,
        bool IsItalic,
        bool IsArabic,
        bool IsSignature,
        bool IsMono,
        bool IsEmoji,
        string[] Aliases);

    private static readonly ConcurrentDictionary<string, RegisteredFontEntry> Entries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte[]> AliasBytes = new(StringComparer.OrdinalIgnoreCase);

    public static bool HasRegisteredFonts => !Entries.IsEmpty;

    private static string BuildKey(string familyName, bool isBold, bool isItalic)
        => $"{familyName.Trim()}|{(isBold ? "B" : "R")}|{(isItalic ? "I" : "U")}";

    public static void RegisterFont(
        string familyName,
        byte[] fontBytes,
        bool isBold = false,
        bool isItalic = false,
        bool isArabic = false,
        bool isSignature = false,
        bool isMono = false,
        bool isEmoji = false,
        string? displayName = null,
        string[]? aliases = null)
    {
        if (string.IsNullOrWhiteSpace(familyName) || fontBytes == null || fontBytes.Length == 0)
            return;

        string key = BuildKey(familyName, isBold, isItalic);
        var entry = new RegisteredFontEntry(
            FamilyName: familyName.Trim(),
            DisplayName: string.IsNullOrWhiteSpace(displayName) ? familyName.Trim() : displayName.Trim(),
            Bytes: fontBytes,
            IsBold: isBold,
            IsItalic: isItalic,
            IsArabic: isArabic,
            IsSignature: isSignature,
            IsMono: isMono,
            IsEmoji: isEmoji,
            Aliases: aliases ?? []);

        Entries[key] = entry;
        AliasBytes[familyName.Trim()] = fontBytes;

        if (aliases != null)
        {
            foreach (var alias in aliases)
            {
                if (!string.IsNullOrWhiteSpace(alias))
                {
                    AliasBytes[alias.Trim()] = fontBytes;
                }
            }
        }
    }

    public static byte[]? TryGetFontBytes(string faceOrFamilyName, bool isBold = false, bool isItalic = false)
    {
        if (Entries.IsEmpty)
            return null;

        string lookup = (faceOrFamilyName ?? string.Empty).Trim();

        // 1. Exact family + style match
        if (Entries.TryGetValue(BuildKey(lookup, isBold, isItalic), out var exact))
            return exact.Bytes;

        // 2. Direct alias or filename match (e.g., "arial.ttf", "segoeui.ttf")
        if (AliasBytes.TryGetValue(lookup, out var aliased))
            return aliased;

        // 3. Regular variant of same family
        if (Entries.TryGetValue(BuildKey(lookup, false, false), out var regular))
            return regular.Bytes;

        // 4. Fallback to first Core/Latin regular or bold font
        var fallback = Entries.Values.FirstOrDefault(e => !e.IsSignature && !e.IsEmoji && !e.IsMono && e.IsBold == isBold && e.IsItalic == isItalic)
            ?? Entries.Values.FirstOrDefault(e => !e.IsSignature && !e.IsEmoji && !e.IsMono)
            ?? Entries.Values.FirstOrDefault();

        return fallback?.Bytes;
    }

    public static SKTypeface? TryResolveTypeface(
        string? familyName,
        bool isBold = false,
        bool isItalic = false,
        bool requiresArabicGlyphs = false,
        bool isMono = false,
        bool isEmoji = false)
    {
        if (Entries.IsEmpty)
            return null;

        RegisteredFontEntry? match = null;

        if (isEmoji)
        {
            match = Entries.Values.FirstOrDefault(e => e.IsEmoji);
        }
        else if (isMono)
        {
            match = Entries.Values.FirstOrDefault(e => e.IsMono && e.IsBold == isBold)
                ?? Entries.Values.FirstOrDefault(e => e.IsMono);
        }
        else if (!string.IsNullOrWhiteSpace(familyName))
        {
            string requested = familyName.Trim();
            if (Entries.TryGetValue(BuildKey(requested, isBold, isItalic), out var exact)
                && (!requiresArabicGlyphs || exact.IsArabic))
            {
                match = exact;
            }
            else if (Entries.TryGetValue(BuildKey(requested, false, false), out var reg)
                && (!requiresArabicGlyphs || reg.IsArabic))
            {
                match = reg;
            }
            else
            {
                match = Entries.Values.FirstOrDefault(e =>
                    e.Aliases.Any(a => a.Equals(requested, StringComparison.OrdinalIgnoreCase))
                    && (!requiresArabicGlyphs || e.IsArabic)
                    && e.IsBold == isBold);
            }
        }

        if (match == null && requiresArabicGlyphs)
        {
            match = Entries.Values.FirstOrDefault(e => e.IsArabic && e.IsBold == isBold && !e.IsSignature)
                ?? Entries.Values.FirstOrDefault(e => e.IsArabic);
        }

        match ??= Entries.Values.FirstOrDefault(e => !e.IsSignature && !e.IsEmoji && !e.IsMono && e.IsBold == isBold && e.IsItalic == isItalic)
            ?? Entries.Values.FirstOrDefault(e => !e.IsSignature && !e.IsEmoji && !e.IsMono)
            ?? Entries.Values.FirstOrDefault();

        if (match == null)
            return null;

        // Return a fresh caller-owned SKTypeface from the cached in-memory bytes (safe for 'using' disposal).
        using var data = SKData.CreateCopy(match.Bytes);
        return SKTypeface.FromData(data);
    }

    public static IReadOnlyList<string> GetRegisteredFamilies()
    {
        return Entries.Values
            .Where(e => !e.IsEmoji)
            .Select(e => e.FamilyName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<OsFontDescriptor> GetSignatureDescriptors()
    {
        return Entries.Values
            .Where(e => e.IsSignature && !e.IsBold && !e.IsItalic)
            .GroupBy(e => e.FamilyName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(e => new OsFontDescriptor
            {
                FamilyName = e.FamilyName,
                DisplayName = e.DisplayName,
                Category = OsFontCategory.SignatureScript
            })
            .ToList();
    }

    public static IReadOnlyList<OsFontDescriptor> GetArabicDescriptors()
    {
        return Entries.Values
            .Where(e => e.IsArabic && !e.IsBold && !e.IsItalic)
            .GroupBy(e => e.FamilyName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(e => new OsFontDescriptor
            {
                FamilyName = e.FamilyName,
                DisplayName = e.DisplayName,
                Category = OsFontCategory.ArabicCalligraphy
            })
            .ToList();
    }
}
