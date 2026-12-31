using Mnshor.Services;

namespace Mnshor.Maui.Services;

/// <summary>
/// Saves generated files into app cache and opens the native Android Share Sheet
/// so users can save to Downloads/Drive or share directly via WhatsApp/Email.
/// </summary>
public sealed class MauiFileSaveService : IFileSaveService
{
    public async Task SaveFileAsync(string fileName, string contentType, byte[] data, CancellationToken cancellationToken = default)
    {
        var safeName = string.IsNullOrWhiteSpace(fileName) ? "mnshor-output.pdf" : Path.GetFileName(fileName);
        var tempPath = Path.Combine(FileSystem.CacheDirectory, safeName);

        await File.WriteAllBytesAsync(tempPath, data, cancellationToken);

        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = safeName,
                File = new ShareFile(tempPath, contentType)
            });
        });
    }
}
