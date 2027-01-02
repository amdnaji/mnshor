#if ANDROID
using Android.Content;
using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
using Android.Views;
using Android.Widget;
using Microsoft.Maui.Handlers;
using Mnshor.Maui.Controls;

namespace Mnshor.Maui.Platforms.Android.Controls;

public sealed class NativePdfCanvasHandler : ViewHandler<NativePdfCanvas, NativeAndroidPdfView>
{
    public static readonly IPropertyMapper<NativePdfCanvas, NativePdfCanvasHandler> Mapper =
        new PropertyMapper<NativePdfCanvas, NativePdfCanvasHandler>(ViewMapper);

    public NativePdfCanvasHandler() : base(Mapper) { }

    protected override NativeAndroidPdfView CreatePlatformView()
    {
        return new NativeAndroidPdfView(Context);
    }

    protected override void ConnectHandler(NativeAndroidPdfView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.BindVirtualView(VirtualView);
    }

    protected override void DisconnectHandler(NativeAndroidPdfView platformView)
    {
        platformView.UnbindVirtualView();
        platformView.DisposeDocument();
        base.DisconnectHandler(platformView);
    }
}

/// <summary>
/// Pure hardware-accelerated Android View rendering PDF pages directly from PdfRenderer Bitmaps
/// onto Canvas with native OverScroller 2D fling, focal-point ScaleGestureDetector pinch zoom,
/// and Double-Tap zoom. Zero PNG encoding, zero CollectionView, zero ScrollView nesting — 120fps.
/// </summary>
public sealed class NativeAndroidPdfView : global::Android.Views.View
{
    private const float MinZoom = 1.0f;
    private const float MaxZoom = 3.5f;
    private const int MaxCachedPages = 7;

    private readonly GestureDetector _gestureDetector;
    private readonly ScaleGestureDetector _scaleDetector;
    private readonly OverScroller _scroller;

    private readonly global::Android.Graphics.Paint _bgPaint = new() { Color = global::Android.Graphics.Color.ParseColor("#EFE6D5") };
    private readonly global::Android.Graphics.Paint _pagePaint = new() { Color = global::Android.Graphics.Color.White };
    private readonly global::Android.Graphics.Paint _borderPaint = new() { Color = global::Android.Graphics.Color.ParseColor("#D8CCB8"), StrokeWidth = 2f };
    private readonly global::Android.Graphics.Paint _bitmapPaint = new(PaintFlags.FilterBitmap | PaintFlags.AntiAlias);
    private readonly global::Android.Graphics.RectF _drawRect = new();

    private readonly object _renderLock = new();
    private readonly Dictionary<int, Bitmap> _bitmapCache = new();
    private readonly LinkedList<int> _lruOrder = new();
    private readonly HashSet<int> _inFlightPages = new();

    private NativePdfCanvas? _virtualView;
    private Java.IO.File? _tempFile;
    private ParcelFileDescriptor? _pfd;
    private PdfRenderer? _renderer;
    private CancellationTokenSource? _docCts;

    private int _pageCount;
    private float _pageAspect = 1.294f; // height / width (updated from page 1)
    private float _pageGapPx;

    // 2D Camera State (in unscaled/screen pixel space)
    private float _zoom = 1.0f;
    private float _offsetX; // 0 .. maxOffsetX
    private float _offsetY; // 0 .. maxOffsetY
    private int _lastReportedPage = -1;

    public NativeAndroidPdfView(Context context) : base(context)
    {
        _pageGapPx = 10f * (Resources?.DisplayMetrics?.Density ?? 2.5f);
        _scroller = new OverScroller(context);
        _gestureDetector = new GestureDetector(context, new GestureListener(this));
        _scaleDetector = new ScaleGestureDetector(context, new ScaleListener(this));

        var theme = IPlatformApplication.Current?.Services.GetService<Mnshor.Maui.Services.ThemeService>();
        if (theme != null)
        {
            UpdateThemeBackground(theme.IsDark);
            theme.ThemeChanged += () => MainThread.BeginInvokeOnMainThread(() => UpdateThemeBackground(theme.IsDark));
        }
    }

    private void UpdateThemeBackground(bool isDark)
    {
        _bgPaint.Color = global::Android.Graphics.Color.ParseColor(isDark ? "#120C09" : "#EFE6D5");
        Invalidate();
    }

    public void BindVirtualView(NativePdfCanvas view)
    {
        _virtualView = view;
        view.DocumentRequested += OnDocumentRequested;
        view.JumpPageRequested += OnJumpPageRequested;
        view.SetZoomRequested += OnSetZoomRequested;

        if (view.LastDocumentBytes is { Length: > 0 } pending)
        {
            _ = LoadDocumentAsync(pending);
        }
    }

    public void UnbindVirtualView()
    {
        if (_virtualView == null) return;
        _virtualView.DocumentRequested -= OnDocumentRequested;
        _virtualView.JumpPageRequested -= OnJumpPageRequested;
        _virtualView.SetZoomRequested -= OnSetZoomRequested;
        _virtualView = null;
    }

    private void OnDocumentRequested(byte[] pdfBytes)
    {
        _ = LoadDocumentAsync(pdfBytes);
    }

    private void OnJumpPageRequested(int page1Based)
    {
        if (_pageCount <= 0 || Width <= 0) return;
        _scroller.ForceFinished(true);
        int idx = Math.Clamp(page1Based - 1, 0, _pageCount - 1);
        float pageStep = GetScaledPageHeight() + _pageGapPx;
        _offsetY = idx * pageStep;
        ClampOffsets();
        ReportCurrentPage();
        Invalidate();
    }

    private void OnSetZoomRequested(double scale)
    {
        float target = Math.Clamp((float)scale, MinZoom, MaxZoom);
        SetZoomAtFocalPoint(target, Width * 0.5f, Height * 0.5f);
    }

    private async Task LoadDocumentAsync(byte[] pdfBytes)
    {
        DisposeDocument();
        if (pdfBytes.Length == 0) return;

        var cts = new CancellationTokenSource();
        _docCts = cts;
        var token = cts.Token;

        try
        {
            await Task.Run(() =>
            {
                var path = System.IO.Path.Combine(FileSystem.CacheDirectory, $"native_pdf_{Guid.NewGuid():N}.pdf");
                File.WriteAllBytes(path, pdfBytes);
                var file = new Java.IO.File(path);
                var pfd = ParcelFileDescriptor.Open(file, ParcelFileMode.ReadOnly);
                if (pfd == null)
                {
                    TryDelete(file);
                    return;
                }

                var renderer = new PdfRenderer(pfd);
                float aspect = 1.294f;
                if (renderer.PageCount > 0)
                {
                    using var firstPage = renderer.OpenPage(0);
                    if (firstPage.Width > 0 && firstPage.Height > 0)
                    {
                        aspect = firstPage.Height / (float)firstPage.Width;
                    }
                }

                lock (_renderLock)
                {
                    if (token.IsCancellationRequested)
                    {
                        renderer.Close();
                        renderer.Dispose();
                        pfd.Close();
                        pfd.Dispose();
                        TryDelete(file);
                        return;
                    }

                    _tempFile = file;
                    _pfd = pfd;
                    _renderer = renderer;
                    _pageCount = renderer.PageCount;
                    _pageAspect = aspect;
                }
            }, token);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (token.IsCancellationRequested) return;
                _zoom = 1.0f;
                _offsetX = 0f;
                _offsetY = 0f;
                _lastReportedPage = -1;
                _virtualView?.RaiseZoomChanged(1.0);
                ReportCurrentPage();
                Invalidate();
            });
        }
        catch
        {
        }
    }

    private float GetScaledPageWidth() => Math.Max(1f, Width * _zoom);
    private float GetScaledPageHeight() => GetScaledPageWidth() * _pageAspect;

    private float GetTotalContentHeight()
    {
        if (_pageCount <= 0) return 0f;
        return _pageCount * GetScaledPageHeight() + Math.Max(0, _pageCount - 1) * _pageGapPx;
    }

    private float MaxOffsetX => Math.Max(0f, GetScaledPageWidth() - Width);
    private float MaxOffsetY => Math.Max(0f, GetTotalContentHeight() - Height);

    private void ClampOffsets()
    {
        _offsetX = Math.Clamp(_offsetX, 0f, MaxOffsetX);
        _offsetY = Math.Clamp(_offsetY, 0f, MaxOffsetY);
    }

    private void SetZoomAtFocalPoint(float newZoom, float focusX, float focusY)
    {
        newZoom = Math.Clamp(newZoom, MinZoom, MaxZoom);
        if (MathF.Abs(newZoom - _zoom) < 0.002f) return;

        float ratio = newZoom / _zoom;
        _offsetX = (_offsetX + focusX) * ratio - focusX;
        _offsetY = (_offsetY + focusY) * ratio - focusY;
        _zoom = newZoom;

        if (_zoom <= 1.01f)
        {
            _zoom = 1.0f;
            _offsetX = 0f;
        }

        ClampOffsets();
        _virtualView?.RaiseZoomChanged(_zoom);
        ReportCurrentPage();
        Invalidate();
    }

    private void ReportCurrentPage()
    {
        if (_pageCount <= 0 || Width <= 0) return;
        float step = GetScaledPageHeight() + _pageGapPx;
        if (step <= 1f) return;

        int centerIndex = Math.Clamp((int)((_offsetY + Height * 0.4f) / step), 0, _pageCount - 1);
        int page1Based = centerIndex + 1;
        if (page1Based != _lastReportedPage)
        {
            _lastReportedPage = page1Based;
            _virtualView?.RaisePageChanged(page1Based, _pageCount);
        }
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        ClampOffsets();
        Invalidate();
    }

    public override void ComputeScroll()
    {
        if (_scroller.ComputeScrollOffset())
        {
            _offsetX = _scroller.CurrX;
            _offsetY = _scroller.CurrY;
            ClampOffsets();
            ReportCurrentPage();
            PostInvalidateOnAnimation();
        }
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null) return false;

        bool scaleHandled = _scaleDetector.OnTouchEvent(e);
        bool gestureHandled = !_scaleDetector.IsInProgress && _gestureDetector.OnTouchEvent(e);
        return scaleHandled || gestureHandled || true;
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);

        canvas.DrawRect(0, 0, Width, Height, _bgPaint);
        if (_pageCount <= 0 || Width <= 0 || Height <= 0) return;

        float pageW = GetScaledPageWidth();
        float pageH = GetScaledPageHeight();
        float step = pageH + _pageGapPx;

        int firstVisible = Math.Clamp((int)(_offsetY / step), 0, _pageCount - 1);
        int lastVisible = Math.Clamp((int)((_offsetY + Height) / step), 0, _pageCount - 1);

        for (int i = firstVisible; i <= lastVisible; i++)
        {
            float left = -_offsetX;
            float top = i * step - _offsetY;
            _drawRect.Set(left, top, left + pageW, top + pageH);

            // Crisp white paper sheet
            canvas.DrawRect(_drawRect, _pagePaint);

            Bitmap? bmp = TryGetCachedBitmap(i);
            if (bmp != null && !bmp.IsRecycled)
            {
                canvas.DrawBitmap(bmp, null, _drawRect, _bitmapPaint);
            }
            else
            {
                RequestPageRender(i);
            }
        }

        // Pre-render 1 page ahead & behind for instant scrolling
        if (lastVisible + 1 < _pageCount) RequestPageRender(lastVisible + 1);
        if (firstVisible - 1 >= 0) RequestPageRender(firstVisible - 1);
    }

    private Bitmap? TryGetCachedBitmap(int pageIndex)
    {
        lock (_renderLock)
        {
            if (_bitmapCache.TryGetValue(pageIndex, out var bmp))
            {
                _lruOrder.Remove(pageIndex);
                _lruOrder.AddLast(pageIndex);
                return bmp;
            }
            return null;
        }
    }

    private void RequestPageRender(int pageIndex)
    {
        var token = _docCts?.Token ?? CancellationToken.None;
        lock (_renderLock)
        {
            if (_renderer == null || _bitmapCache.ContainsKey(pageIndex) || !_inFlightPages.Add(pageIndex))
                return;
        }

        int renderWidth = Math.Clamp((int)(Width * 1.6f), 900, 1800);

        _ = Task.Run(() =>
        {
            try
            {
                if (token.IsCancellationRequested) return;
                Bitmap? bitmap = null;

                lock (_renderLock)
                {
                    if (_renderer == null || token.IsCancellationRequested || pageIndex < 0 || pageIndex >= _renderer.PageCount)
                        return;

                    using var page = _renderer.OpenPage(pageIndex);
                    float scale = renderWidth / (float)Math.Max(1, page.Width);
                    int w = Math.Max(1, (int)Math.Round(page.Width * scale));
                    int h = Math.Max(1, (int)Math.Round(page.Height * scale));

                    bitmap = Bitmap.CreateBitmap(w, h, Bitmap.Config.Argb8888!);
                    if (bitmap != null)
                    {
                        using var c = new Canvas(bitmap);
                        c.DrawColor(global::Android.Graphics.Color.White);
                        page.Render(bitmap, null, null, PdfRenderMode.ForDisplay);
                    }
                }

                if (bitmap == null) return;

                lock (_renderLock)
                {
                    if (token.IsCancellationRequested)
                    {
                        bitmap.Recycle();
                        bitmap.Dispose();
                        return;
                    }

                    _bitmapCache[pageIndex] = bitmap;
                    _lruOrder.AddLast(pageIndex);

                    while (_lruOrder.Count > MaxCachedPages)
                    {
                        int oldest = _lruOrder.First!.Value;
                        _lruOrder.RemoveFirst();
                        if (_bitmapCache.Remove(oldest, out var oldBmp))
                        {
                            oldBmp.Recycle();
                            oldBmp.Dispose();
                        }
                    }
                }

                PostInvalidate();
            }
            catch
            {
            }
            finally
            {
                lock (_renderLock)
                {
                    _inFlightPages.Remove(pageIndex);
                }
            }
        }, token);
    }

    public void DisposeDocument()
    {
        _docCts?.Cancel();
        _docCts?.Dispose();
        _docCts = null;

        lock (_renderLock)
        {
            foreach (var bmp in _bitmapCache.Values)
            {
                try { bmp.Recycle(); bmp.Dispose(); } catch { }
            }
            _bitmapCache.Clear();
            _lruOrder.Clear();
            _inFlightPages.Clear();

            try { _renderer?.Close(); _renderer?.Dispose(); } catch { }
            try { _pfd?.Close(); _pfd?.Dispose(); } catch { }
            if (_tempFile != null) TryDelete(_tempFile);

            _renderer = null;
            _pfd = null;
            _tempFile = null;
            _pageCount = 0;
        }
    }

    private static void TryDelete(Java.IO.File file)
    {
        try { if (file.Exists()) file.Delete(); } catch { }
    }

    private sealed class GestureListener : GestureDetector.SimpleOnGestureListener
    {
        private readonly NativeAndroidPdfView _view;
        public GestureListener(NativeAndroidPdfView view) => _view = view;

        public override bool OnDown(MotionEvent e)
        {
            _view._scroller.ForceFinished(true);
            return true;
        }

        public override bool OnScroll(MotionEvent? e1, MotionEvent e2, float distanceX, float distanceY)
        {
            _view._offsetX += distanceX;
            _view._offsetY += distanceY;
            _view.ClampOffsets();
            _view.ReportCurrentPage();
            _view.Invalidate();
            return true;
        }

        public override bool OnFling(MotionEvent? e1, MotionEvent e2, float velocityX, float velocityY)
        {
            _view._scroller.ForceFinished(true);
            _view._scroller.Fling(
                startX: (int)_view._offsetX,
                startY: (int)_view._offsetY,
                velocityX: (int)-velocityX,
                velocityY: (int)-velocityY,
                minX: 0,
                maxX: (int)_view.MaxOffsetX,
                minY: 0,
                maxY: (int)_view.MaxOffsetY);
            _view.PostInvalidateOnAnimation();
            return true;
        }

        public override bool OnDoubleTap(MotionEvent e)
        {
            float targetZoom = _view._zoom > 1.15f ? 1.0f : 2.0f;
            _view.SetZoomAtFocalPoint(targetZoom, e.GetX(), e.GetY());
            return true;
        }
    }

    private sealed class ScaleListener : ScaleGestureDetector.SimpleOnScaleGestureListener
    {
        private readonly NativeAndroidPdfView _view;
        public ScaleListener(NativeAndroidPdfView view) => _view = view;

        public override bool OnScale(ScaleGestureDetector detector)
        {
            if (detector == null) return false;
            float next = _view._zoom * detector.ScaleFactor;
            _view.SetZoomAtFocalPoint(next, detector.FocusX, detector.FocusY);
            return true;
        }

        public override void OnScaleEnd(ScaleGestureDetector detector)
        {
            if (_view._zoom < 1.05f)
            {
                _view.SetZoomAtFocalPoint(1.0f, _view.Width * 0.5f, _view.Height * 0.5f);
            }
        }
    }
}
#endif
