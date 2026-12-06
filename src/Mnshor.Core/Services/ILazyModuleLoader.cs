using System.Reflection;

namespace Mnshor.Services;

/// <summary>
/// Platform-agnostic lazy assembly loader for heavy document modules (OpenXML, OfficeIMO).
/// In Blazor WebAssembly, downloads deferred assemblies on demand.
/// In future .NET MAUI Blazor Hybrid, acts as a no-op since assemblies are local.
/// </summary>
public interface ILazyModuleLoader
{
    Task<IEnumerable<Assembly>> LoadAssembliesForRouteAsync(string routePath);
}

public sealed class NoOpLazyModuleLoader : ILazyModuleLoader
{
    public Task<IEnumerable<Assembly>> LoadAssembliesForRouteAsync(string routePath)
        => Task.FromResult<IEnumerable<Assembly>>(Array.Empty<Assembly>());
}
