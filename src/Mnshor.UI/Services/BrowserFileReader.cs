using System.Diagnostics;
using Microsoft.AspNetCore.Components.Forms;

namespace Mnshor.Services;

public sealed class FileUploadProgressState
{
    public bool IsUploading { get; set; }
    public string FileName { get; set; } = string.Empty;
    public int Percent { get; set; }
    public long BytesRead { get; set; }
    public long TotalBytes { get; set; }
    public int FileIndex { get; set; } = 1;
    public int TotalFiles { get; set; } = 1;

    public string FormattedTransferred => TotalBytes > 0
        ? $"{BrowserFileReader.FormatBytes(BytesRead)} / {BrowserFileReader.FormatBytes(TotalBytes)}"
        : BrowserFileReader.FormatBytes(BytesRead);

    public void Reset()
    {
        IsUploading = false;
        FileName = string.Empty;
        Percent = 0;
        BytesRead = 0;
        TotalBytes = 0;
        FileIndex = 1;
        TotalFiles = 1;
    }
}

/// <summary>
/// Reads an IBrowserFile into a byte[] in chunks while emitting smooth, throttled progress updates
/// so Blazor WebAssembly can repaint the upload progress bar without freezing the UI thread.
/// </summary>
public static class BrowserFileReader
{
    private const int ChunkSize = 256 * 1024; // 256 KB chunks

    public static async Task<byte[]> ReadWithProgressAsync(
        IBrowserFile file,
        long maxAllowedSize,
        FileUploadProgressState state,
        Func<Task> notifyStateChanged,
        int fileIndex = 1,
        int totalFiles = 1,
        CancellationToken cancellationToken = default)
    {
        long totalBytes = file.Size;
        state.IsUploading = true;
        state.FileName = file.Name;
        state.TotalBytes = totalBytes;
        state.BytesRead = 0;
        state.Percent = 0;
        state.FileIndex = fileIndex;
        state.TotalFiles = Math.Max(1, totalFiles);

        await notifyStateChanged();
        await Task.Yield();

        int initialCapacity = totalBytes > 0 && totalBytes <= int.MaxValue ? (int)totalBytes : 64 * 1024;
        using var ms = new MemoryStream(initialCapacity);
        using var stream = file.OpenReadStream(maxAllowedSize: maxAllowedSize, cancellationToken: cancellationToken);

        var buffer = new byte[ChunkSize];
        long bytesRead = 0;
        int lastReportedPct = -1;
        var sw = Stopwatch.StartNew();
        long lastNotifyMs = 0;

        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
        {
            ms.Write(buffer, 0, read);
            bytesRead += read;

            int pct = totalBytes > 0
                ? (int)Math.Clamp(Math.Round((bytesRead * 100.0) / totalBytes), 0, 100)
                : 50;

            long nowMs = sw.ElapsedMilliseconds;
            if (pct != lastReportedPct && (nowMs - lastNotifyMs >= 35 || pct - lastReportedPct >= 5 || pct == 100))
            {
                lastReportedPct = pct;
                lastNotifyMs = nowMs;
                state.BytesRead = bytesRead;
                state.Percent = pct;
                await notifyStateChanged();
                await Task.Yield();
            }
        }

        state.BytesRead = bytesRead;
        state.Percent = 100;
        await notifyStateChanged();

        return ms.ToArray();
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:F1} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:F1} MB";
        return $"{mb / 1024.0:F2} GB";
    }
}
