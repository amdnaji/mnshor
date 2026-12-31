using Microsoft.Maui.Layouts;
using Mnshor.Engines;
using Mnshor.Maui.Controls;
using Mnshor.Maui.Services;
using Mnshor.Models;
using Mnshor.Services;

namespace Mnshor.Maui.Pages;

public partial class SignPdfPage : ContentPage
{
    private const double BadgePad = 10.0;

    private readonly IPdfEngine _pdfEngine;
    private readonly INativePdfRenderer _renderer;
    private readonly OsFontService _fontService;
    private readonly IFontAssetProvider _fontProvider;
    private readonly IFileSaveService _fileSaver;
    private readonly IIncomingFileService _incomingFiles;
    private readonly ActiveDocumentService _activeDoc;
    private readonly PdfToolsMenuService _toolsMenu;
    private readonly LocalizationState _loc;

    private readonly SignatureCanvasDrawable _padDrawable = new();

    private DocumentItem? _selectedDoc;
    private Guid _loadedDocVersionId;
    private int _currentPage = 1;
    private int _pageCount;

    // Exact rendered PDF page aspect ratio so PageSurface matches the real PDF edges 1:1
    private double _pagePixelWidth = 595;
    private double _pagePixelHeight = 842;
    private double _fittedSurfaceWidth;
    private double _fittedSurfaceHeight;

    private byte[]? _signaturePngBytes;
    private double _sigAspectRatio = 3.0;
    private double _sigXNorm = 0.36;
    private double _sigYNorm = 0.58;
    private double _sigWidthNorm = 0.28;
    private SignPageScope _pageScope = SignPageScope.SpecificPage;
    private string _selectedInkHex = "#0F172A";
    private bool _isDrawMode = true;

    private bool _isDraggingSignature;
    private long _lastDragEndTicks;
    private double _dragStartX;
    private double _dragStartY;

    public SignPdfPage(
        IPdfEngine pdfEngine,
        INativePdfRenderer renderer,
        OsFontService fontService,
        IFontAssetProvider fontProvider,
        IFileSaveService fileSaver,
        IIncomingFileService incomingFiles,
        ActiveDocumentService activeDoc,
        PdfToolsMenuService toolsMenu,
        LocalizationState loc)
    {
        InitializeComponent();
        _pdfEngine = pdfEngine;
        _renderer = renderer;
        _fontService = fontService;
        _fontProvider = fontProvider;
        _fileSaver = fileSaver;
        _incomingFiles = incomingFiles;
        _activeDoc = activeDoc;
        _toolsMenu = toolsMenu;
        _loc = loc;

        SignaturePadView.Drawable = _padDrawable;
        FontPicker.ItemsSource = new List<string>
        {
            "IBM Plex Sans Arabic",
            "Amiri",
            "Great Vibes",
            "Allura",
            "Pacifico"
        };
        FontPicker.SelectedIndex = 0;
        _loc.OnChange += () => MainThread.BeginInvokeOnMainThread(ApplyLocalization);
        ApplyLocalization();
    }

    private void ApplyLocalization()
    {
        bool ar = _loc.IsRtl;
        FlowDirection = ar ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Title = ar ? "توقيع PDF" : "Sign PDF";
        EmptyTitleLabel.Text = ar ? "وقّع أي مستند PDF محلياً" : "Sign any PDF locally";
        EmptySubtitleLabel.Text = ar
            ? "ارسم توقيعك بإصبعك أو اكتبه بخطوط عربية وإنجليزية، ثم اسحبه مباشرة على الصفحة."
            : "Draw with your finger or type in Arabic/English fonts, then drag directly onto the page.";
        EmptyPickBtn.Text = ar ? "اختيار ملف PDF للتوقيع" : "Choose PDF to Sign";
        EditSigBtn.Text = _signaturePngBytes == null
            ? (ar ? "+ توقيع" : "+ Sign")
            : (ar ? "تعديل" : "Edit");
        SizeLabel.Text = ar ? "حجم التوقيع" : "Size";
        ScopeCurrentBtn.Text = ar ? "الصفحة الحالية" : "Current Page";
        ScopeAllBtn.Text = ar ? "جميع الصفحات" : "All Pages";
        ExportBtn.Text = ar ? "اعتماد التوقيع ومشاركة الملف" : "Apply & Share PDF";
        SheetTitleLabel.Text = ar ? "إنشاء توقيعك" : "Create Signature";
        DrawModeBtn.Text = ar ? "رسم بالإصبع" : "Draw";
        TypeModeBtn.Text = ar ? "كتابة نص" : "Type";
        ClearBtn.Text = ar ? "مسح" : "Clear";
        TypeNameEntry.Placeholder = ar ? "الاسم الأول الاسم الأخير" : "First Name Last Name";
        if (string.IsNullOrWhiteSpace(TypeNameEntry.Text) ||
            TypeNameEntry.Text == "الاسم الأول الاسم الأخير" ||
            TypeNameEntry.Text == "First Name Last Name")
        {
            TypeNameEntry.Text = ar ? "الاسم الأول الاسم الأخير" : "First Name Last Name";
        }
        FontPicker.Title = ar ? "اختر الخط" : "Choose Font";
        ApplySigBtn.Text = ar ? "وضع التوقيع على الصفحة" : "Place on Page";
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ApplyLocalization();

        // Hide EmptyState synchronously BEFORE any await so there is ZERO flash when handing off a PDF
        var incoming = _incomingFiles.ConsumePendingFile();
        var shared = _activeDoc.Current;
        bool willLoadDoc = (incoming != null && incoming.Data.Length > 0) ||
                           (shared != null && shared.VersionId != _loadedDocVersionId);

        if (willLoadDoc)
        {
            EmptyStatePanel.IsVisible = false;
            TopBar.IsVisible = true;
            StageBorder.IsVisible = true;
            BottomPanel.IsVisible = true;
            LoadingIndicator.IsVisible = true;
            LoadingIndicator.IsRunning = true;
        }

        await _fontProvider.EnsureCategoryLoadedAsync(FontCategory.Core | FontCategory.Arabic | FontCategory.Signature);

        if (incoming != null && incoming.Data.Length > 0)
        {
            var doc = _activeDoc.SetCurrent(incoming.FileName, incoming.Data);
            _loadedDocVersionId = doc.VersionId;
            await LoadPdfAsync(doc.FileName, doc.Data);
            return;
        }

        if (shared != null && shared.VersionId != _loadedDocVersionId)
        {
            _loadedDocVersionId = shared.VersionId;
            await LoadPdfAsync(shared.FileName, shared.Data);
        }
    }

    private async void OnPickPdfClicked(object? sender, EventArgs e)
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = _loc.IsRtl ? "اختر ملف PDF للتوقيع" : "Choose PDF to sign",
                FileTypes = FilePickerFileType.Pdf
            });
            if (result == null) return;

            await using var stream = await result.OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            var doc = _activeDoc.SetCurrent(result.FileName, ms.ToArray());
            _loadedDocVersionId = doc.VersionId;
            await LoadPdfAsync(doc.FileName, doc.Data);
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error", ex.Message, _loc.IsRtl ? "حسناً" : "OK");
        }
    }

    private async Task LoadPdfAsync(string fileName, byte[] data)
    {
        int pages = _pdfEngine.GetPageCount(data);
        if (pages <= 0)
        {
            await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error",
                _loc.IsRtl ? "تعذر قراءة ملف PDF المحدد." : "Could not read the selected PDF.",
                _loc.IsRtl ? "حسناً" : "OK");
            return;
        }

        _selectedDoc = new DocumentItem
        {
            FileName = fileName,
            ContentType = "application/pdf",
            Size = data.Length,
            PageCount = pages,
            Data = data
        };
        _pageCount = pages;
        _currentPage = 1;

        EmptyStatePanel.IsVisible = false;
        TopBar.IsVisible = true;
        StageBorder.IsVisible = true;
        BottomPanel.IsVisible = true;

        await RenderCurrentPageAsync();

        if (_signaturePngBytes == null)
        {
            SignatureStudioModal.IsVisible = true;
        }
    }

    private async Task RenderCurrentPageAsync()
    {
        if (_selectedDoc == null) return;
        LoadingIndicator.IsVisible = true;
        LoadingIndicator.IsRunning = true;
        try
        {
            var rendered = await _renderer.RenderPageAsync(_selectedDoc.Data, _currentPage, targetWidthPx: 1100);
            if (rendered != null)
            {
                _pagePixelWidth = Math.Max(1, rendered.Width);
                _pagePixelHeight = Math.Max(1, rendered.Height);
                PdfPageImage.Source = ImageSource.FromStream(() => new MemoryStream(rendered.PngBytes));
            }
            PageLabel.Text = $"{_currentPage} / {_pageCount}";
            PrevBtn.IsEnabled = _currentPage > 1;
            NextBtn.IsEnabled = _currentPage < _pageCount;
            FitPageSurfaceToStage();
            UpdateOverlayBounds();
        }
        finally
        {
            LoadingIndicator.IsRunning = false;
            LoadingIndicator.IsVisible = false;
        }
    }

    private void OnStageSizeChanged(object? sender, EventArgs e)
    {
        FitPageSurfaceToStage();
        UpdateOverlayBounds();
    }

    /// <summary>
    /// Sizes PageSurface to the exact fitted aspect ratio of the current PDF page so
    /// OverlayCanvas coordinates match FastPdfEngine page coordinates 1:1 with zero drift.
    /// </summary>
    private void FitPageSurfaceToStage()
    {
        double availW = StageBorder.Width - 14;
        double availH = StageBorder.Height - 14;
        if (availW <= 20 || availH <= 20 || _pagePixelWidth <= 0 || _pagePixelHeight <= 0)
            return;

        double pageAspect = _pagePixelWidth / _pagePixelHeight;
        double stageAspect = availW / availH;

        if (pageAspect > stageAspect)
        {
            _fittedSurfaceWidth = availW;
            _fittedSurfaceHeight = availW / pageAspect;
        }
        else
        {
            _fittedSurfaceHeight = availH;
            _fittedSurfaceWidth = availH * pageAspect;
        }

        PageSurface.WidthRequest = _fittedSurfaceWidth;
        PageSurface.HeightRequest = _fittedSurfaceHeight;
    }

    private async void OnPrevPageClicked(object? sender, EventArgs e) => await GoToPageAsync(_currentPage - 1);
    private async void OnNextPageClicked(object? sender, EventArgs e) => await GoToPageAsync(_currentPage + 1);

    private bool CanSwipePage()
    {
        if (_isDraggingSignature) return false;
        long elapsedMs = (Environment.TickCount64 - _lastDragEndTicks);
        return elapsedMs > 300;
    }

    private async void OnSwipePrevPage(object? sender, SwipedEventArgs e)
    {
        if (!CanSwipePage()) return;
        await GoToPageAsync(_currentPage - 1);
    }

    private async void OnSwipeNextPage(object? sender, SwipedEventArgs e)
    {
        if (!CanSwipePage()) return;
        await GoToPageAsync(_currentPage + 1);
    }

    private void OnScopeCurrentClicked(object? sender, EventArgs e)
    {
        _pageScope = SignPageScope.SpecificPage;
        ScopeCurrentBtn.Style = (Style)Application.Current!.Resources["M3FilledButton"];
        ScopeAllBtn.Style = (Style)Application.Current!.Resources["M3TonalButton"];
    }

    private void OnScopeAllClicked(object? sender, EventArgs e)
    {
        _pageScope = SignPageScope.AllPages;
        ScopeAllBtn.Style = (Style)Application.Current!.Resources["M3FilledButton"];
        ScopeCurrentBtn.Style = (Style)Application.Current!.Resources["M3TonalButton"];
    }

    private async Task GoToPageAsync(int page)
    {
        int target = Math.Clamp(page, 1, Math.Max(1, _pageCount));
        if (target == _currentPage) return;
        _currentPage = target;
        await RenderCurrentPageAsync();
    }

    private async void OnJumpToPageTapped(object? sender, TappedEventArgs e) => await PromptJumpToPageAsync();

    private async Task PromptJumpToPageAsync()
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
            await GoToPageAsync(target);
        }
    }

    private async void OnMoreMenuClicked(object? sender, EventArgs e)
    {
        await _toolsMenu.ShowMenuAsync(
            this,
            _selectedDoc?.FileName,
            currentRoute: "//sign",
            activeFileName: _selectedDoc?.FileName,
            activePdfBytes: _selectedDoc?.Data,
            onOpenAnotherFile: () => OnPickPdfClicked(null, EventArgs.Empty));
    }

    private void UpdateOverlayBounds()
    {
        if (_signaturePngBytes == null || _fittedSurfaceWidth <= 20 || _fittedSurfaceHeight <= 20)
            return;

        double sigW = _fittedSurfaceWidth * _sigWidthNorm;
        double sigH = Math.Max(22, sigW / Math.Max(0.5, _sigAspectRatio));

        double maxX = Math.Max(0, _fittedSurfaceWidth - sigW);
        double maxY = Math.Max(0, _fittedSurfaceHeight - sigH);

        double sigX = Math.Clamp(_sigXNorm * _fittedSurfaceWidth, 0, maxX);
        double sigY = Math.Clamp(_sigYNorm * _fittedSurfaceHeight, 0, maxY);

        _sigXNorm = sigX / _fittedSurfaceWidth;
        _sigYNorm = sigY / _fittedSurfaceHeight;

        // Keep LayoutBounds anchored at (0,0) and position purely via TranslationX/Y
        // so dragging NEVER triggers an Android layout pass or screen jump!
        AbsoluteLayout.SetLayoutBounds(
            SignatureOverlay,
            new Rect(0, 0, sigW + BadgePad * 2, sigH + BadgePad * 2));
        AbsoluteLayout.SetLayoutFlags(SignatureOverlay, AbsoluteLayoutFlags.None);
        SignatureOverlay.TranslationX = sigX - BadgePad;
        SignatureOverlay.TranslationY = sigY - BadgePad;
        SignatureOverlay.IsVisible = true;
    }

    private void OnSignaturePanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (_fittedSurfaceWidth <= 20 || _fittedSurfaceHeight <= 20) return;

        double sigW = _fittedSurfaceWidth * _sigWidthNorm;
        double sigH = Math.Max(22, sigW / Math.Max(0.5, _sigAspectRatio));
        double maxX = Math.Max(0, _fittedSurfaceWidth - sigW);
        double maxY = Math.Max(0, _fittedSurfaceHeight - sigH);

        switch (e.StatusType)
        {
            case GestureStatus.Started:
                _isDraggingSignature = true;
                _dragStartX = _sigXNorm * _fittedSurfaceWidth;
                _dragStartY = _sigYNorm * _fittedSurfaceHeight;
                break;

            case GestureStatus.Running:
                _isDraggingSignature = true;
                double nextX = Math.Clamp(_dragStartX + e.TotalX, 0, maxX);
                double nextY = Math.Clamp(_dragStartY + e.TotalY, 0, maxY);
                SignatureOverlay.TranslationX = nextX - BadgePad;
                SignatureOverlay.TranslationY = nextY - BadgePad;
                _sigXNorm = nextX / _fittedSurfaceWidth;
                _sigYNorm = nextY / _fittedSurfaceHeight;
                break;

            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                _isDraggingSignature = false;
                _lastDragEndTicks = Environment.TickCount64;
                break;
        }
    }

    private void OnRemoveSignatureTapped(object? sender, TappedEventArgs e)
    {
        _signaturePngBytes = null;
        SignaturePreviewImage.Source = null;
        SignatureOverlay.IsVisible = false;
        ExportBtn.IsEnabled = false;
        ApplyLocalization();
    }

    private void OnSignatureSizeChanged(object? sender, ValueChangedEventArgs e)
    {
        _sigWidthNorm = Math.Clamp(e.NewValue, 0.12, 0.58);
        SizePercentLabel.Text = $"{Math.Round(_sigWidthNorm * 100)}%";
        UpdateOverlayBounds();
    }

    public bool TryCloseOverlay()
    {
        if (SignatureStudioModal.IsVisible)
        {
            SignatureStudioModal.IsVisible = false;
            return true;
        }
        return false;
    }

    private void OnOpenPadClicked(object? sender, EventArgs e) => SignatureStudioModal.IsVisible = true;
    private void OnClosePadClicked(object? sender, EventArgs e) => SignatureStudioModal.IsVisible = false;

    private void OnSelectDrawModeClicked(object? sender, EventArgs e)
    {
        _isDrawMode = true;
        DrawPanel.IsVisible = true;
        TypePanel.IsVisible = false;
        DrawModeBtn.Style = (Style)Application.Current!.Resources["M3FilledButton"];
        TypeModeBtn.Style = (Style)Application.Current!.Resources["M3TonalButton"];
    }

    private void OnSelectTypeModeClicked(object? sender, EventArgs e)
    {
        _isDrawMode = false;
        DrawPanel.IsVisible = false;
        TypePanel.IsVisible = true;
        TypeModeBtn.Style = (Style)Application.Current!.Resources["M3FilledButton"];
        DrawModeBtn.Style = (Style)Application.Current!.Resources["M3TonalButton"];
    }

    private void OnPadStartInteraction(object? sender, TouchEventArgs e)
    {
        if (e.Touches.Length > 0)
        {
            _padDrawable.StartStroke(e.Touches[0]);
            SignaturePadView.Invalidate();
        }
    }

    private void OnPadDragInteraction(object? sender, TouchEventArgs e)
    {
        if (e.Touches.Length > 0)
        {
            _padDrawable.AddPoint(e.Touches[0]);
            SignaturePadView.Invalidate();
        }
    }

    private void OnPadEndInteraction(object? sender, TouchEventArgs e) => SignaturePadView.Invalidate();

    private void OnClearPadClicked(object? sender, EventArgs e)
    {
        _padDrawable.Clear();
        SignaturePadView.Invalidate();
    }

    private void OnInkColorTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is string hex)
        {
            _selectedInkHex = hex;
            _padDrawable.InkColor = Color.FromArgb(hex);
            SignaturePadView.Invalidate();
        }
    }

    private async void OnApplySignatureClicked(object? sender, EventArgs e)
    {
        if (_isDrawMode)
        {
            var exported = _padDrawable.ExportTransparentPng();
            if (exported == null)
            {
                await DisplayAlertAsync(_loc.IsRtl ? "تنبيه" : "Notice",
                    _loc.IsRtl ? "الرجاء رسم توقيعك أولاً." : "Please draw your signature first.",
                    _loc.IsRtl ? "حسناً" : "OK");
                return;
            }
            _signaturePngBytes = exported.Value.PngBytes;
            _sigAspectRatio = exported.Value.AspectRatio;
        }
        else
        {
            string text = TypeNameEntry.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(text))
            {
                await DisplayAlertAsync(_loc.IsRtl ? "تنبيه" : "Notice",
                    _loc.IsRtl ? "الرجاء كتابة اسمك أولاً." : "Please type your name first.",
                    _loc.IsRtl ? "حسناً" : "OK");
                return;
            }
            string fontFamily = FontPicker.SelectedItem?.ToString() ?? "IBM Plex Sans Arabic";
            var rendered = _fontService.RenderTextSignatureToPng(
                text: text,
                fontFamily: fontFamily,
                colorHex: _selectedInkHex,
                fontSizePt: 48f);
            _signaturePngBytes = rendered.PngBytes;
            _sigAspectRatio = rendered.AspectRatio;
        }

        // Place comfortably in lower-center on first placement
        _sigXNorm = 0.36;
        _sigYNorm = 0.58;

        SignaturePreviewImage.Source = ImageSource.FromStream(() => new MemoryStream(_signaturePngBytes));
        SignatureStudioModal.IsVisible = false;
        ExportBtn.IsEnabled = _selectedDoc != null;
        ApplyLocalization();
        FitPageSurfaceToStage();
        UpdateOverlayBounds();
    }

    private async void OnExportSignedPdfClicked(object? sender, EventArgs e)
    {
        if (_selectedDoc == null || _signaturePngBytes == null)
            return;

        ExportBtn.IsEnabled = false;
        try
        {
            var options = new PdfSignOptions
            {
                Fields =
                [
                    new PdfSignatureField
                    {
                        FieldType = SignFieldType.Signature,
                        RenderedPngBytes = _signaturePngBytes,
                        XPercent = _sigXNorm,
                        YPercent = _sigYNorm,
                        WidthPercent = _sigWidthNorm,
                        AspectRatio = _sigAspectRatio,
                        TargetPage = _currentPage,
                        PageScope = _pageScope,
                        OpacityPercent = 100
                    }
                ]
            };

            var result = await _pdfEngine.SignPdfAsync(_selectedDoc, options);
            if (!result.Success)
            {
                await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error", result.ErrorMessage ?? "Signing failed.", _loc.IsRtl ? "حسناً" : "OK");
                return;
            }

            await _fileSaver.SaveFileAsync(result.OutputFileName, result.ContentType, result.OutputData);
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error", ex.Message, _loc.IsRtl ? "حسناً" : "OK");
        }
        finally
        {
            ExportBtn.IsEnabled = _signaturePngBytes != null;
        }
    }
}
