using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Mnshor.Components;
using Mnshor.Engines;
using Mnshor.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<Routes>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddSingleton(sp => new HttpClient
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress)
});

// Platform-specific WebAssembly providers (replaced by native implementations in Mnshor.Maui host)
builder.Services.AddSingleton<IFontAssetProvider, WebFontAssetProvider>();
builder.Services.AddScoped<ILazyModuleLoader, WasmLazyModuleLoader>();
builder.Services.AddScoped<IFileSaveService, WebFileSaveService>();
builder.Services.AddSingleton<IAppPlatformInfo, DefaultAppPlatformInfo>();
builder.Services.AddSingleton<IIncomingFileService, InMemoryIncomingFileService>();

// High-Performance 100% In-Memory Document Services
builder.Services.AddScoped<LocalizationState>();
builder.Services.AddSingleton<IPdfEngine, FastPdfEngine>();
builder.Services.AddSingleton<IWordConverter, LocalWordConverter>();
builder.Services.AddSingleton<IPdfToWordConverter, LocalPdfToWordConverter>();
builder.Services.AddScoped<IAiVisionClient, LocalAiVisionClient>();
builder.Services.AddSingleton<ISpreadsheetMarkdownConverter, LocalSpreadsheetMarkdownConverter>();
builder.Services.AddSingleton<IPowerPointConverter, LocalPowerPointConverter>();
builder.Services.AddSingleton<IPdfImageConverter, LocalPdfImageConverter>();
builder.Services.AddSingleton<OsFontService>();

PdfSharp.Fonts.GlobalFontSettings.FontResolver ??= new SystemFontResolver();

await builder.Build().RunAsync();
