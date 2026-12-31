using Mnshor.Maui.Pages;
using Mnshor.Maui.Services;
using Mnshor.Services;

namespace Mnshor.Maui;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        ApplyLocalization();
        ApplyThemeColors();
        Navigated += OnShellNavigated;

        var theme = IPlatformApplication.Current?.Services.GetService<ThemeService>();
        if (theme != null)
        {
            theme.ThemeChanged += () => MainThread.BeginInvokeOnMainThread(ApplyThemeColors);
        }
    }

    private void OnShellNavigated(object? sender, ShellNavigatedEventArgs e)
    {
        SharedTitleBar.UpdateRoute(e.Current?.Location?.OriginalString ?? "home");
    }

    public void ApplyThemeColors()
    {
        var theme = IPlatformApplication.Current?.Services.GetService<ThemeService>();
        bool dark = theme?.IsDark ?? false;

        BackgroundColor = Color.FromArgb(dark ? "#1A120D" : "#FDFBF6");
        Shell.SetBackgroundColor(this, Color.FromArgb(dark ? "#291E16" : "#FAF4E8"));
        Shell.SetForegroundColor(this, Color.FromArgb(dark ? "#F5ECE0" : "#2E1B0F"));
        Shell.SetTitleColor(this, Color.FromArgb(dark ? "#F5ECE0" : "#2E1B0F"));
        Shell.SetTabBarBackgroundColor(this, Color.FromArgb(dark ? "#30231A" : "#F4ECE0"));
        Shell.SetTabBarForegroundColor(this, Color.FromArgb(dark ? "#E6B66E" : "#8B5A3C"));
        Shell.SetTabBarTitleColor(this, Color.FromArgb(dark ? "#FBE8C2" : "#3F2313"));
        Shell.SetTabBarUnselectedColor(this, Color.FromArgb(dark ? "#C8B59E" : "#765F4C"));
    }

    public void ApplyLocalization()
    {
        var loc = IPlatformApplication.Current?.Services.GetService<LocalizationState>();
        bool ar = loc?.IsRtl ?? true;

        FlowDirection = ar ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        HomeTab.Title = ar ? "الرئيسية" : "Home";
        SignTab.Title = ar ? "توقيع" : "Sign";
        ViewerTab.Title = ar ? "عرض" : "View";
        SplitTab.Title = ar ? "تقسيم" : "Split";
        MergeTab.Title = ar ? "دمج" : "Merge";
        SharedTitleBar.Refresh();
    }

    protected override bool OnBackButtonPressed()
    {
        if (CurrentPage is SignPdfPage signPage && signPage.TryCloseOverlay())
        {
            return true;
        }
        if (CurrentPage is PdfViewerPage viewerPage && viewerPage.TryExitFullscreen())
        {
            return true;
        }

        var currentRoute = CurrentState?.Location?.OriginalString ?? string.Empty;
        if (!string.IsNullOrEmpty(currentRoute) &&
            !currentRoute.EndsWith("/home", StringComparison.OrdinalIgnoreCase) &&
            !currentRoute.Equals("home", StringComparison.OrdinalIgnoreCase))
        {
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                await GoToAsync("//home");
            });
            return true;
        }

        return base.OnBackButtonPressed();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ApplyThemeColors();

        var incoming = IPlatformApplication.Current?.Services.GetService<IIncomingFileService>();
        if (incoming?.PeekPendingFile() != null)
        {
            await GoToAsync("//viewer");
        }
    }
}
