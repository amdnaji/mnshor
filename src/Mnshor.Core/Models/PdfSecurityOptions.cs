namespace Mnshor.Models;

public enum PdfEncryptionAlgorithm
{
    Aes256, // PDF 2.0 (V5) — strongest modern standard
    Aes128  // PDF 1.6 (V4 AES) — broad legacy viewer compatibility
}

public sealed class PdfSecurityInspection
{
    public bool IsValidPdf { get; set; }
    public bool IsEncrypted { get; set; }
    public bool RequiresUserPassword { get; set; }
    public bool HasOwnerRestrictionsOnly { get; set; }
    public int PageCount { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class PdfProtectOptions
{
    /// <summary>Password required to open/view the PDF.</summary>
    public string UserPassword { get; set; } = string.Empty;

    /// <summary>Optional separate password required to change permissions. Defaults to UserPassword if blank.</summary>
    public string OwnerPassword { get; set; } = string.Empty;

    public PdfEncryptionAlgorithm Algorithm { get; set; } = PdfEncryptionAlgorithm.Aes256;

    // Document permissions (enforced when OwnerPassword is set)
    public bool PermitPrint { get; set; } = true;
    public bool PermitFullQualityPrint { get; set; } = true;
    public bool PermitExtractContent { get; set; } = false;
    public bool PermitModifyDocument { get; set; } = false;
    public bool PermitAnnotations { get; set; } = false;
    public bool PermitFormsFill { get; set; } = true;
    public bool PermitAssembleDocument { get; set; } = false;
}
