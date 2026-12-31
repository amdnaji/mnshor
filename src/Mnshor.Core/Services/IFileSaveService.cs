namespace Mnshor.Services;

/// <summary>
/// Platform-agnostic service for saving or sharing generated files.
/// In Blazor WebAssembly, triggers a browser Blob download.
/// In .NET MAUI (Android), writes to cache/Downloads and invokes the native Share Sheet.
/// </summary>
public interface IFileSaveService
{
    Task SaveFileAsync(string fileName, string contentType, byte[] data, CancellationToken cancellationToken = default);
}
