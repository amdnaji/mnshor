using Mnshor.Models;

namespace Mnshor.Engines;

[Flags]
public enum FontCategory
{
    None = 0,
    Core = 1,
    Arabic = 2,
    Signature = 4,
    Mono = 8,
    Emoji = 16,
    All = Core | Arabic | Signature | Mono | Emoji
}

/// <summary>
/// Platform-agnostic provider for loading font assets (via HttpClient in Blazor WASM,
/// AppPackage in future .NET MAUI, or OS font directories on Desktop/Tests).
/// </summary>
public interface IFontAssetProvider
{
    Task EnsureCategoryLoadedAsync(FontCategory category, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default no-op provider for Desktop / Unit Test environments where OS fonts are directly accessible.
/// </summary>
public sealed class DefaultFontAssetProvider : IFontAssetProvider
{
    public Task EnsureCategoryLoadedAsync(FontCategory category, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
