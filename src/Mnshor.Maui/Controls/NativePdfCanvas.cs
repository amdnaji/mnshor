namespace Mnshor.Maui.Controls;

/// <summary>
/// Hardware-accelerated native PDF canvas control (backed by Android Canvas + PdfRenderer + OverScroller).
/// Zero CollectionView, zero ScrollView nesting, zero PNG encode/decode overhead — true 120fps 2D pan and zoom.
/// </summary>
public sealed class NativePdfCanvas : View
{
    public event Action<int, int>? PageChanged;
    public event Action<double>? ZoomChanged;
    public event Action<byte[]>? DocumentRequested;
    public event Action<int>? JumpPageRequested;
    public event Action<double>? SetZoomRequested;

    public int CurrentPage { get; private set; } = 1;
    public int PageCount { get; private set; }
    public double ZoomScale { get; private set; } = 1.0;
    internal byte[]? LastDocumentBytes { get; private set; }

    public void LoadDocument(byte[] pdfBytes)
    {
        LastDocumentBytes = pdfBytes;
        DocumentRequested?.Invoke(pdfBytes);
    }
    public void JumpToPage(int page1Based) => JumpPageRequested?.Invoke(page1Based);
    public void SetZoom(double scale) => SetZoomRequested?.Invoke(scale);

    internal void RaisePageChanged(int currentPage, int totalPages)
    {
        CurrentPage = currentPage;
        PageCount = totalPages;
        PageChanged?.Invoke(currentPage, totalPages);
    }

    internal void RaiseZoomChanged(double scale)
    {
        ZoomScale = scale;
        ZoomChanged?.Invoke(scale);
    }
}
