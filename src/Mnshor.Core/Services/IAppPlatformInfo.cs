namespace Mnshor.Services;

/// <summary>
/// Exposes basic host platform metadata so shared UI components can adapt
/// (e.g., hiding PWA install prompts and showing mobile-focused home layout in .NET MAUI).
/// </summary>
public interface IAppPlatformInfo
{
    bool IsNativeApp { get; }
}

public sealed class DefaultAppPlatformInfo : IAppPlatformInfo
{
    public bool IsNativeApp => false;
}
