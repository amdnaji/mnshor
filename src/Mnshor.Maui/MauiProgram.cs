using Mnshor.Engines;
using Mnshor.Maui.Controls;
using Mnshor.Maui.Pages;
using Mnshor.Maui.Services;
using Mnshor.Services;

namespace Mnshor.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureMauiHandlers(handlers =>
            {
#if ANDROID
                handlers.AddHandler<NativePdfCanvas, Platforms.Android.Controls.NativePdfCanvasHandler>();
#endif
            })
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("IBMPlexSansArabic-Regular.ttf", "IBMPlexArabic");
                fonts.AddFont("IBMPlexSansArabic-Bold.ttf", "IBMPlexArabicBold");
            });

        // Native platform services
        builder.Services.AddSingleton<IFontAssetProvider, MauiFontAssetProvider>();
        builder.Services.AddSingleton<INativePdfRenderer, NativePdfRenderService>();
        builder.Services.AddSingleton<IFileSaveService, MauiFileSaveService>();
        builder.Services.AddSingleton<IIncomingFileService, InMemoryIncomingFileService>();

        // Shared 100% local in-memory document engine from Mnshor.Core
        builder.Services.AddSingleton<LocalizationState>();
        builder.Services.AddSingleton<ThemeService>();
        builder.Services.AddSingleton<ActiveDocumentService>();
        builder.Services.AddSingleton<PdfToolsMenuService>();
        builder.Services.AddSingleton<IPdfEngine, FastPdfEngine>();
        builder.Services.AddSingleton<OsFontService>();

        // Native pages
        builder.Services.AddTransient<HomePage>();
        builder.Services.AddTransient<PdfViewerPage>();
        builder.Services.AddTransient<SignPdfPage>();
        builder.Services.AddTransient<SplitPdfPage>();
        builder.Services.AddTransient<MergePdfPage>();

        PdfSharp.Fonts.GlobalFontSettings.FontResolver ??= new SystemFontResolver();

        return builder.Build();
    }
}
