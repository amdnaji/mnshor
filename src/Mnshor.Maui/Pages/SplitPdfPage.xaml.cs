using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Mnshor.Engines;
using Mnshor.Maui.Services;
using Mnshor.Models;
using Mnshor.Services;

namespace Mnshor.Maui.Pages;

public sealed class SplitPageThumbItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private ImageSource? _thumbnail;

    public int PageNumber { get; init; }
    public bool IsRtl { get; init; } = true;
    public string Label => IsRtl ? $"صفحة {PageNumber}" : $"Page {PageNumber}";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BorderColor));
            OnPropertyChanged(nameof(BorderThickness));
        }
    }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set { _thumbnail = value; OnPropertyChanged(); }
    }

    public Color BorderColor => IsSelected ? Color.FromArgb("#D34535") : Color.FromArgb("#E8DCC8");
    public double BorderThickness => IsSelected ? 2.0 : 1.0;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class SplitPdfPage : ContentPage
{
    private readonly IPdfEngine _pdfEngine;
    private readonly INativePdfRenderer _renderer;
    private readonly IFileSaveService _fileSaver;
    private readonly IIncomingFileService _incomingFiles;
    private readonly ActiveDocumentService _activeDoc;
    private readonly PdfToolsMenuService _toolsMenu;
    private readonly LocalizationState _loc;

    private DocumentItem? _selectedDoc;
    private Guid _loadedDocVersionId;
    private readonly ObservableCollection<SplitPageThumbItem> _items = new();

    public SplitPdfPage(
        IPdfEngine pdfEngine,
        INativePdfRenderer renderer,
        IFileSaveService fileSaver,
        IIncomingFileService incomingFiles,
        ActiveDocumentService activeDoc,
        PdfToolsMenuService toolsMenu,
        LocalizationState loc)
    {
        InitializeComponent();
        _pdfEngine = pdfEngine;
        _renderer = renderer;
        _fileSaver = fileSaver;
        _incomingFiles = incomingFiles;
        _activeDoc = activeDoc;
        _toolsMenu = toolsMenu;
        _loc = loc;
        PagesGrid.ItemsSource = _items;
        _loc.OnChange += () => MainThread.BeginInvokeOnMainThread(ApplyLocalization);
        ApplyLocalization();
    }

    private void ApplyLocalization()
    {
        bool ar = _loc.IsRtl;
        FlowDirection = ar ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Title = ar ? "تقسيم PDF" : "Split PDF";
        PickBtn.Text = ar ? "اختيار ملف" : "Choose";
        EmptyHintLabel.Text = ar ? "اختر ملف PDF لتحديد الصفحات المراد استخراجها" : "Choose a PDF to select pages to extract";
        RangeTitleLabel.Text = ar ? "الصفحات:" : "Pages:";
        ExtractBtn.Text = ar ? "استخراج ومشاركة" : "Extract & Share";
        BurstBtn.Text = ar ? "فصل الكل (ZIP)" : "Burst (ZIP)";
        if (_selectedDoc == null)
        {
            FileNameLabel.Text = ar ? "لم يتم اختيار ملف PDF" : "No PDF selected";
            FileMetaLabel.Text = ar ? "اضغط اختيار ملف لعرض صفحاته" : "Tap Choose to preview pages";
        }
        else
        {
            FileMetaLabel.Text = ar
                ? $"{_selectedDoc.PageCount} صفحة · اضغط لتحديد الصفحات"
                : $"{_selectedDoc.PageCount} pages · Tap to select";
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ApplyLocalization();

        var incoming = _incomingFiles.ConsumePendingFile();
        if (incoming != null && incoming.Data.Length > 0)
        {
            var doc = _activeDoc.SetCurrent(incoming.FileName, incoming.Data);
            _loadedDocVersionId = doc.VersionId;
            await LoadDocumentAsync(doc.FileName, doc.Data);
            return;
        }

        var shared = _activeDoc.Current;
        if (shared != null && shared.VersionId != _loadedDocVersionId)
        {
            _loadedDocVersionId = shared.VersionId;
            await LoadDocumentAsync(shared.FileName, shared.Data);
        }
    }

    private async void OnPickPdfClicked(object? sender, EventArgs e)
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = _loc.IsRtl ? "اختر ملف PDF للتقسيم" : "Choose PDF to split",
                FileTypes = FilePickerFileType.Pdf
            });
            if (result == null) return;

            await using var stream = await result.OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            var doc = _activeDoc.SetCurrent(result.FileName, ms.ToArray());
            _loadedDocVersionId = doc.VersionId;
            await LoadDocumentAsync(doc.FileName, doc.Data);
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error", ex.Message, _loc.IsRtl ? "حسناً" : "OK");
        }
    }

    private async Task LoadDocumentAsync(string fileName, byte[] data)
    {
        int pages = _pdfEngine.GetPageCount(data);
        if (pages <= 0)
        {
            await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error",
                _loc.IsRtl ? "تعذر قراءة صفحات ملف PDF." : "Could not read PDF pages.",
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

        FileNameLabel.Text = fileName;
        ApplyLocalization();
        MoreBtn.IsVisible = true;
        ExtractBtn.IsEnabled = true;
        BurstBtn.IsEnabled = true;

        _items.Clear();
        for (int i = 1; i <= pages; i++)
        {
            _items.Add(new SplitPageThumbItem { PageNumber = i, IsRtl = _loc.IsRtl, IsSelected = i == 1 });
        }
        SyncRangeText();

        int maxAutoThumbs = Math.Min(pages, 40);
        for (int i = 1; i <= maxAutoThumbs; i++)
        {
            if (_selectedDoc?.Data != data) break;
            var thumb = await _renderer.RenderPageAsync(data, i, targetWidthPx: 320);
            if (thumb != null && i - 1 < _items.Count)
            {
                _items[i - 1].Thumbnail = ImageSource.FromStream(() => new MemoryStream(thumb.PngBytes));
            }
        }
    }

    private async void OnMoreMenuClicked(object? sender, EventArgs e)
    {
        await _toolsMenu.ShowMenuAsync(
            this,
            _selectedDoc?.FileName,
            currentRoute: "//split",
            activeFileName: _selectedDoc?.FileName,
            activePdfBytes: _selectedDoc?.Data,
            onOpenAnotherFile: () => OnPickPdfClicked(null, EventArgs.Empty));
    }

    private void OnPageThumbnailTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is SplitPageThumbItem item)
        {
            item.IsSelected = !item.IsSelected;
            SyncRangeText();
        }
    }

    private void SyncRangeText()
    {
        var selected = _items.Where(i => i.IsSelected).Select(i => i.PageNumber).OrderBy(n => n).ToList();
        RangeEntry.Text = string.Join(", ", selected);
    }

    private async void OnExtractClicked(object? sender, EventArgs e)
    {
        if (_selectedDoc == null) return;
        string range = RangeEntry.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(range))
        {
            await DisplayAlertAsync(_loc.IsRtl ? "تنبيه" : "Notice",
                _loc.IsRtl ? "الرجاء تحديد صفحة واحدة على الأقل." : "Select at least one page.",
                _loc.IsRtl ? "حسناً" : "OK");
            return;
        }

        ExtractBtn.IsEnabled = false;
        try
        {
            var result = await _pdfEngine.SplitRangeAsync(_selectedDoc, range);
            if (!result.Success)
            {
                await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error", result.ErrorMessage ?? "Split failed.", _loc.IsRtl ? "حسناً" : "OK");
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
            ExtractBtn.IsEnabled = true;
        }
    }

    private async void OnBurstZipClicked(object? sender, EventArgs e)
    {
        if (_selectedDoc == null) return;
        BurstBtn.IsEnabled = false;
        try
        {
            var result = await _pdfEngine.BurstToZipAsync(_selectedDoc);
            if (!result.Success)
            {
                await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error", result.ErrorMessage ?? "Burst failed.", _loc.IsRtl ? "حسناً" : "OK");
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
            BurstBtn.IsEnabled = true;
        }
    }
}
