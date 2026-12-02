namespace Mnshor.Models;

public enum PdfCompressionLevel
{
    HighQuality, // Less compression, best visual quality
    Recommended, // Balanced quality and strong compression
    Extreme,     // Maximum compression, smallest size
    Custom       // User-defined JPEG quality & max resolution
}

public sealed class PdfCompressionOptions
{
    public PdfCompressionLevel Level { get; set; } = PdfCompressionLevel.Recommended;

    /// <summary>JPEG quality (35..95) used when Level == Custom.</summary>
    public int CustomJpegQuality { get; set; } = 72;

    /// <summary>Max pixel dimension on longest edge when Level == Custom (0 = keep original resolution).</summary>
    public int CustomMaxImageDimension { get; set; } = 1600;

    /// <summary>Remove legacy embedded /Thumb page thumbnails.</summary>
    public bool RemoveThumbnails { get; set; } = true;

    /// <summary>Strip PDF info dictionary & XMP /Metadata stream for extra savings & privacy.</summary>
    public bool RemoveMetadata { get; set; } = false;

    /// <summary>Convert embedded raster images to crisp 8-bit grayscale (great for scanned books/docs).</summary>
    public bool ConvertImagesToGrayscale { get; set; } = false;

    public int GetEffectiveJpegQuality() => Level switch
    {
        PdfCompressionLevel.HighQuality => 86,
        PdfCompressionLevel.Extreme => 52,
        PdfCompressionLevel.Custom => Math.Clamp(CustomJpegQuality, 35, 95),
        _ => 72
    };

    public int GetEffectiveMaxImageDimension() => Level switch
    {
        PdfCompressionLevel.HighQuality => 2200,
        PdfCompressionLevel.Extreme => 1100,
        PdfCompressionLevel.Custom => CustomMaxImageDimension <= 0 ? 0 : Math.Clamp(CustomMaxImageDimension, 400, 4000),
        _ => 1600
    };
}

public sealed class PdfFileCompressionStats
{
    public string FileName { get; set; } = string.Empty;
    public int PageCount { get; set; }
    public long OriginalBytes { get; set; }
    public long CompressedBytes { get; set; }
    public long SavedBytes => Math.Max(0, OriginalBytes - CompressedBytes);
    public double SavingsPercent => OriginalBytes > 0
        ? Math.Max(0.0, (OriginalBytes - CompressedBytes) * 100.0 / OriginalBytes)
        : 0.0;
    public int TotalImagesFound { get; set; }
    public int ImagesOptimized { get; set; }
    public int ImagesSkipped { get; set; }
    public bool WasAlreadyOptimized { get; set; }
}

public sealed class PdfCompressionReport
{
    public long OriginalBytes { get; set; }
    public long CompressedBytes { get; set; }
    public long SavedBytes => Math.Max(0, OriginalBytes - CompressedBytes);
    public double SavingsPercent => OriginalBytes > 0
        ? Math.Max(0.0, (OriginalBytes - CompressedBytes) * 100.0 / OriginalBytes)
        : 0.0;
    public int TotalImagesFound { get; set; }
    public int ImagesOptimized { get; set; }
    public int ImagesSkipped { get; set; }
    public bool WasAlreadyOptimized { get; set; }
    public List<PdfFileCompressionStats> FileReports { get; set; } = new();
}
