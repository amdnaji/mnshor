#if ANDROID
using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
#endif
using System.Security.Cryptography;

namespace Mnshor.Maui.Services;

/// <summary>
/// Platform-native PDF page rasterizer using Android.Graphics.Pdf.PdfRenderer.
/// Caches the open PdfRenderer and temp file for the active document so scrolling large PDFs
/// (e.g., 900+ pages / 20+ MB) never rewrites the file to disk on every page render.
/// </summary>
public sealed class NativePdfRenderService : INativePdfRenderer, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

#if ANDROID
    private string? _cachedKey;
    private Java.IO.File? _cachedTempFile;
    private ParcelFileDescriptor? _cachedPfd;
    private PdfRenderer? _cachedRenderer;
#endif

    public async Task<int> GetPageCountAsync(byte[] pdfData, CancellationToken cancellationToken = default)
    {
        if (pdfData.Length == 0)
            return 0;

#if ANDROID
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                var renderer = EnsureRendererOpen(pdfData);
                return renderer?.PageCount ?? 0;
            }, cancellationToken);
        }
        catch
        {
            ResetCache();
            return 0;
        }
        finally
        {
            _gate.Release();
        }
#else
        await Task.CompletedTask;
        return 0;
#endif
    }

    public async Task<RenderedPdfPage?> RenderPageAsync(byte[] pdfData, int pageNumber1Based, int targetWidthPx = 1080, CancellationToken cancellationToken = default)
    {
        if (pdfData.Length == 0)
            return null;

#if ANDROID
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                var renderer = EnsureRendererOpen(pdfData);
                if (renderer == null || renderer.PageCount == 0)
                    return null;

                var index = Math.Clamp(pageNumber1Based - 1, 0, renderer.PageCount - 1);
                using var page = renderer.OpenPage(index);

                float scale = targetWidthPx / (float)Math.Max(1, page.Width);
                int width = Math.Max(1, (int)Math.Round(page.Width * scale));
                int height = Math.Max(1, (int)Math.Round(page.Height * scale));

                using var bitmap = Bitmap.CreateBitmap(width, height, Bitmap.Config.Argb8888!);
                if (bitmap == null) return null;

                using (var canvas = new Canvas(bitmap))
                {
                    canvas.DrawColor(Android.Graphics.Color.White);
                }

                page.Render(bitmap, null, null, PdfRenderMode.ForDisplay);

                using var ms = new MemoryStream();
                bitmap.Compress(Bitmap.CompressFormat.Png!, 90, ms);
                return new RenderedPdfPage(ms.ToArray(), width, height);
            }, cancellationToken);
        }
        catch (System.OperationCanceledException)
        {
            throw;
        }
        catch
        {
            ResetCache();
            return null;
        }
        finally
        {
            _gate.Release();
        }
#else
        await Task.CompletedTask;
        return null;
#endif
    }

#if ANDROID
    private PdfRenderer? EnsureRendererOpen(byte[] pdfData)
    {
        var key = ComputeDocumentKey(pdfData);
        if (_cachedRenderer != null && _cachedKey == key)
        {
            return _cachedRenderer;
        }

        ResetCache();

        var path = System.IO.Path.Combine(FileSystem.CacheDirectory, $"mnshor_active_{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdfData);
        var tempFile = new Java.IO.File(path);

        var pfd = ParcelFileDescriptor.Open(tempFile, ParcelFileMode.ReadOnly);
        if (pfd == null)
        {
            TryDelete(tempFile);
            return null;
        }

        try
        {
            var renderer = new PdfRenderer(pfd);
            _cachedKey = key;
            _cachedTempFile = tempFile;
            _cachedPfd = pfd;
            _cachedRenderer = renderer;
            return renderer;
        }
        catch
        {
            pfd.Close();
            pfd.Dispose();
            TryDelete(tempFile);
            return null;
        }
    }

    private static string ComputeDocumentKey(byte[] data)
    {
        // Fast content fingerprint: length + SHA-256 of first & last 4 KB (sub-millisecond even on 100 MB PDFs)
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(BitConverter.GetBytes(data.Length));

        int headLen = Math.Min(4096, data.Length);
        sha.AppendData(data, 0, headLen);

        if (data.Length > 4096)
        {
            int tailLen = Math.Min(4096, data.Length - headLen);
            sha.AppendData(data, data.Length - tailLen, tailLen);
        }

        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private void ResetCache()
    {
        try { _cachedRenderer?.Close(); } catch { }
        try { _cachedRenderer?.Dispose(); } catch { }
        try { _cachedPfd?.Close(); } catch { }
        try { _cachedPfd?.Dispose(); } catch { }
        if (_cachedTempFile != null)
        {
            TryDelete(_cachedTempFile);
        }

        _cachedRenderer = null;
        _cachedPfd = null;
        _cachedTempFile = null;
        _cachedKey = null;
    }

    private static void TryDelete(Java.IO.File file)
    {
        try
        {
            if (file.Exists())
                file.Delete();
        }
        catch
        {
        }
    }
#endif

    public void Dispose()
    {
#if ANDROID
        ResetCache();
#endif
        _gate.Dispose();
    }
}
