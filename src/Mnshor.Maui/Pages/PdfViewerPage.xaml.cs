using Microsoft.Maui.Controls.Shapes;
using Mnshor.Maui.Services;
using Mnshor.Services;

namespace Mnshor.Maui.Pages;

public partial class PdfViewerPage : ContentPage
{
    private const string EnterFsPath = "M7,14H5v5h5v-2H7v-3zM5,10h2V7h3V5H5v5zM17,17h-3v2h5v-5h-2v3zM14,5v2h3v3h2V5h-5z";
    private const string ExitFsPath = "M5,16h3v3h2v-5H5v2zM8,8H5v2h5V5H8v3zM14,19h2v-3h3v-2h-5v5zM16,8V5h-2v5h5V8h-3z";

    private readonly IIncomingFileService _incomingFiles;
    private readonly ActiveDocumentService _activeDoc;
    private readonly PdfToolsMenuService _toolsMenu;
    private readonly LocalizationState _loc;

    private byte[]? _pdfBytes;
    private string _fileName = "document.pdf";
    private Guid _loadedDocVersionId;
    private int _pageCount;
    private int _currentPage = 1;
    private double _zoomScale = 1.0;
    private bool _isFullscreen;

    public PdfViewerPage(
        IIncomingFileService incomingFiles,
        ActiveDocumentService activeDoc,
        PdfToolsMenuService toolsMenu,
        LocalizationState loc)
    {
        InitializeComponent();
        _incomingFiles = incomingFiles;
        _activeDoc = activeDoc;
        _toolsMenu = toolsMenu;
        _loc = loc;

        PdfCanvas.PageChanged += OnCanvasPageChanged;
        PdfCanvas.ZoomChanged += OnCanvasZoomChanged;
        _loc.OnChange += () => MainThread.BeginInvokeOnMainThread(ApplyLocalization);
        ApplyLocalization();
    }

    private void ApplyLocalization()
    {
        bool ar = _loc.IsRtl;
        FlowDirection = ar ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Title = ar ? "عارض PDF" : "PDF Viewer";
        EmptyTitleLabel.Text = ar ? "افتح ملف PDF لعرضه" : "Open a PDF to view";
        EmptySubtitleLabel.Text = ar
            ? "عارض أصلي فائق السرعة مع تمرير وتكبير 120fps."
            : "Ultra-fast native viewer with smooth 2D scrolling & pinch zoom.";
        EmptyPickBtn.Text = ar ? "اختيار ملف PDF" : "Choose PDF";
    }

    public bool TryExitFullscreen()
    {
        if (!_isFullscreen) return false;
        SetFullscreen(false);
        return true;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ApplyLocalization();

        var incoming = _incomingFiles.ConsumePendingFile();
        if (incoming != null && incoming.Data.Length > 0)
        {
            var doc = _activeDoc.SetCurrent(incoming.FileName, incoming.Data);
            _loadedDocVersionId = doc.VersionId;
            LoadPdf(doc.FileName, doc.Data);
            return;
        }

        var shared = _activeDoc.Current;
        if (shared != null && shared.VersionId != _loadedDocVersionId)
        {
            _loadedDocVersionId = shared.VersionId;
            LoadPdf(shared.FileName, shared.Data);
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (_isFullscreen)
        {
            SetFullscreen(false);
        }
    }

    private async void OnPickPdfClicked(object? sender, EventArgs e)
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = _loc.IsRtl ? "اختر ملف PDF" : "Choose PDF",
                FileTypes = FilePickerFileType.Pdf
            });
            if (result == null) return;

            await using var stream = await result.OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            var doc = _activeDoc.SetCurrent(result.FileName, ms.ToArray());
            _loadedDocVersionId = doc.VersionId;
            LoadPdf(doc.FileName, doc.Data);
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error", ex.Message, _loc.IsRtl ? "حسناً" : "OK");
        }
    }

    private void LoadPdf(string fileName, byte[] data)
    {
        _fileName = fileName;
        _pdfBytes = data;
        _currentPage = 1;
        _zoomScale = 1.0;

        EmptyStatePanel.IsVisible = false;
        TopToolbar.IsVisible = true;
        PdfCanvas.IsVisible = true;
        ZoomLabel.Text = "100%";

        PdfCanvas.LoadDocument(data);
    }

    private void OnCanvasPageChanged(int currentPage, int totalPages)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _currentPage = currentPage;
            _pageCount = totalPages;
            PageIndicatorLabel.Text = $"{_currentPage} / {_pageCount}";
            PrevBtn.IsEnabled = _currentPage > 1;
            NextBtn.IsEnabled = _currentPage < _pageCount;
        });
    }

    private void OnCanvasZoomChanged(double scale)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _zoomScale = scale;
            ZoomLabel.Text = $"{Math.Round(_zoomScale * 100)}%";
        });
    }

    private void OnToggleFullscreenTapped(object? sender, TappedEventArgs e) => SetFullscreen(!_isFullscreen);

    private void SetFullscreen(bool enable)
    {
        _isFullscreen = enable;
        Shell.SetNavBarIsVisible(this, !enable);
        Shell.SetTabBarIsVisible(this, !enable);
        RootGrid.Padding = enable ? new Thickness(0, 2, 0, 0) : new Thickness(8, 6, 8, 4);
        RootGrid.RowSpacing = enable ? 2 : 6;

        var converter = new PathGeometryConverter();
        FullscreenIcon.Data = (Geometry?)converter.ConvertFromInvariantString(enable ? ExitFsPath : EnterFsPath);
    }

    private void OnPrevPageClicked(object? sender, EventArgs e) => PdfCanvas.JumpToPage(_currentPage - 1);
    private void OnNextPageClicked(object? sender, EventArgs e) => PdfCanvas.JumpToPage(_currentPage + 1);

    private async void OnJumpToPageTapped(object? sender, TappedEventArgs e)
    {
        if (_pageCount <= 1) return;
        bool ar = _loc.IsRtl;
        string? input = await DisplayPromptAsync(
            ar ? "الانتقال إلى صفحة" : "Go to Page",
            ar ? $"أدخل رقم الصفحة (1 - {_pageCount}):" : $"Enter page number (1 - {_pageCount}):",
            accept: ar ? "انتقال" : "Go",
            cancel: ar ? "إلغاء" : "Cancel",
            keyboard: Keyboard.Numeric,
            initialValue: _currentPage.ToString());

        if (int.TryParse(input, out int target))
        {
            PdfCanvas.JumpToPage(target);
        }
    }

    private void OnZoomInClicked(object? sender, EventArgs e) => PdfCanvas.SetZoom(Math.Min(3.5, Math.Round(_zoomScale + 0.25, 2)));
    private void OnZoomOutClicked(object? sender, EventArgs e) => PdfCanvas.SetZoom(Math.Max(1.0, Math.Round(_zoomScale - 0.25, 2)));
    private void OnResetZoomTapped(object? sender, TappedEventArgs e) => PdfCanvas.SetZoom(1.0);

    private async void OnMoreMenuClicked(object? sender, EventArgs e)
    {
        await _toolsMenu.ShowMenuAsync(
            this,
            _fileName,
            currentRoute: "//viewer",
            activeFileName: _fileName,
            activePdfBytes: _pdfBytes,
            beforeNavigate: () => { if (_isFullscreen) SetFullscreen(false); },
            onOpenAnotherFile: () => OnPickPdfClicked(null, EventArgs.Empty));
    }
}
