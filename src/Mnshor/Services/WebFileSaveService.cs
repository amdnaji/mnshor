using Microsoft.JSInterop;

namespace Mnshor.Services;

/// <summary>
/// Blazor WebAssembly implementation of IFileSaveService using browser Blob downloads.
/// </summary>
public sealed class WebFileSaveService : IFileSaveService
{
    private readonly IJSRuntime _js;

    public WebFileSaveService(IJSRuntime js)
    {
        _js = js;
    }

    public async Task SaveFileAsync(string fileName, string contentType, byte[] data, CancellationToken cancellationToken = default)
    {
        await _js.InvokeVoidAsync("mnshor.downloadFileFromByteArray", cancellationToken, fileName, contentType, data);
    }
}
