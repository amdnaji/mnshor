using System.Collections.ObjectModel;
using Mnshor.Engines;
using Mnshor.Maui.Services;
using Mnshor.Models;
using Mnshor.Services;

namespace Mnshor.Maui.Pages;

public sealed class MergeFileRow
{
    public required DocumentItem Document { get; init; }
    public bool IsRtl { get; init; } = true;
    public string FileName => Document.FileName;
    public string MetaText => IsRtl
        ? $"{Document.PageCount} صفحة · {Document.FormattedSize}"
        : $"{Document.PageCount} pages · {Document.FormattedSize}";
}

public partial class MergePdfPage : ContentPage
{
    private readonly IPdfEngine _pdfEngine;
    private readonly IFileSaveService _fileSaver;
    private readonly IIncomingFileService _incomingFiles;
    private readonly ActiveDocumentService _activeDoc;
    private readonly PdfToolsMenuService _toolsMenu;
    private readonly LocalizationState _loc;
    private readonly ObservableCollection<MergeFileRow> _rows = new();

    public MergePdfPage(
        IPdfEngine pdfEngine,
        IFileSaveService fileSaver,
        IIncomingFileService incomingFiles,
        ActiveDocumentService activeDoc,
        PdfToolsMenuService toolsMenu,
        LocalizationState loc)
    {
        InitializeComponent();
        _pdfEngine = pdfEngine;
        _fileSaver = fileSaver;
        _incomingFiles = incomingFiles;
        _activeDoc = activeDoc;
        _toolsMenu = toolsMenu;
        _loc = loc;
        FilesList.ItemsSource = _rows;
        _loc.OnChange += () => MainThread.BeginInvokeOnMainThread(ApplyLocalization);
        ApplyLocalization();
    }

    private void ApplyLocalization()
    {
        bool ar = _loc.IsRtl;
        FlowDirection = ar ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Title = ar ? "دمج PDF" : "Merge PDF";
        SubtitleLabel.Text = ar ? "رتّب الملفات ثم ادمجها في ملف واحد." : "Reorder files and merge them into one PDF.";
        AddBtn.Text = ar ? "+ إضافة" : "+ Add";
        EmptyHintLabel.Text = ar ? "اضغط «+ إضافة» لاختيار ملفات PDF" : "Tap \"+ Add\" to choose PDF files";
        MergeBtn.Text = ar ? "دمج ومشاركة الملف النهائي" : "Merge & Share PDF";
        RefreshSummary();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ApplyLocalization();

        var incoming = _incomingFiles.ConsumePendingFile();
        if (incoming != null && incoming.Data.Length > 0)
        {
            _activeDoc.SetCurrent(incoming.FileName, incoming.Data);
            AddDocumentIfNotDuplicate(incoming.FileName, incoming.Data);
            return;
        }

        if (_rows.Count == 0 && _activeDoc.Current is { } shared)
        {
            AddDocumentIfNotDuplicate(shared.FileName, shared.Data);
        }
    }

    private async void OnAddFilesClicked(object? sender, EventArgs e)
    {
        try
        {
            var picked = await FilePicker.Default.PickMultipleAsync(new PickOptions
            {
                PickerTitle = _loc.IsRtl ? "اختر ملفات PDF للدمج" : "Choose PDF files to merge",
                FileTypes = FilePickerFileType.Pdf
            });
            if (picked == null) return;

            foreach (var file in picked)
            {
                await using var stream = await file.OpenReadAsync();
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                var bytes = ms.ToArray();
                if (_activeDoc.Current == null)
                {
                    _activeDoc.SetCurrent(file.FileName, bytes);
                }
                AddDocument(file.FileName, bytes);
            }
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error", ex.Message, _loc.IsRtl ? "حسناً" : "OK");
        }
    }

    private void AddDocumentIfNotDuplicate(string fileName, byte[] data)
    {
        if (_rows.Any(r => r.Document.FileName == fileName && r.Document.Size == data.Length))
            return;
        AddDocument(fileName, data);
    }

    private void AddDocument(string fileName, byte[] data)
    {
        int pages = _pdfEngine.GetPageCount(data);
        if (pages <= 0) return;

        _rows.Add(new MergeFileRow
        {
            IsRtl = _loc.IsRtl,
            Document = new DocumentItem
            {
                FileName = fileName,
                ContentType = "application/pdf",
                Size = data.Length,
                PageCount = pages,
                Data = data
            }
        });
        RefreshSummary();
    }

    private void OnMoveUpClicked(object? sender, EventArgs e)
    {
        if ((sender as Button)?.CommandParameter is not MergeFileRow row) return;
        int idx = _rows.IndexOf(row);
        if (idx > 0)
        {
            _rows.Move(idx, idx - 1);
        }
    }

    private void OnMoveDownClicked(object? sender, EventArgs e)
    {
        if ((sender as Button)?.CommandParameter is not MergeFileRow row) return;
        int idx = _rows.IndexOf(row);
        if (idx >= 0 && idx < _rows.Count - 1)
        {
            _rows.Move(idx, idx + 1);
        }
    }

    private void OnRemoveClicked(object? sender, EventArgs e)
    {
        if ((sender as Button)?.CommandParameter is not MergeFileRow row) return;
        _rows.Remove(row);
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        int totalPages = _rows.Sum(r => r.Document.PageCount);
        bool ar = _loc.IsRtl;
        SummaryLabel.Text = _rows.Count == 0
            ? (ar ? "أضف ملفي PDF أو أكثر لدمجها" : "Add two or more PDFs to merge")
            : (ar ? $"{_rows.Count} ملفات · {totalPages} صفحة إجمالاً" : $"{_rows.Count} files · {totalPages} pages total");
        MoreBtn.IsVisible = _rows.Count > 0;
        MergeBtn.IsEnabled = _rows.Count >= 2;
    }

    private async void OnMoreMenuClicked(object? sender, EventArgs e)
    {
        var first = _rows.FirstOrDefault()?.Document;
        await _toolsMenu.ShowMenuAsync(
            this,
            _loc.IsRtl ? "الخدمات" : "Tools",
            currentRoute: "//merge",
            activeFileName: first?.FileName,
            activePdfBytes: first?.Data,
            onOpenAnotherFile: () => OnAddFilesClicked(null, EventArgs.Empty));
    }

    private async void OnMergeClicked(object? sender, EventArgs e)
    {
        if (_rows.Count < 2) return;
        MergeBtn.IsEnabled = false;
        try
        {
            var docs = _rows.Select(r => r.Document).ToList();
            var result = await _pdfEngine.MergeAsync(docs);
            if (!result.Success)
            {
                await DisplayAlertAsync(_loc.IsRtl ? "خطأ" : "Error", result.ErrorMessage ?? "Merge failed.", _loc.IsRtl ? "حسناً" : "OK");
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
            MergeBtn.IsEnabled = _rows.Count >= 2;
        }
    }
}
