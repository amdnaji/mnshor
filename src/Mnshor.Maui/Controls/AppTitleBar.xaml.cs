using Microsoft.Maui.Controls.Shapes;
using Mnshor.Maui.Services;
using Mnshor.Services;

namespace Mnshor.Maui.Controls;

public partial class AppTitleBar : ContentView
{
    private const string MoonPath = "M12,3a9,9 0 1,0 9,9c0,-0.46 -0.04,-0.92 -0.1,-1.36a5.389,5.389 0 0,1 -4.4,2.26 5.403,5.403 0 0,1 -3.14,-9.8c-0.44,-0.06 -0.9,-0.1 -1.36,-0.1z";
    private const string SunPath = "M12,7a5,5 0 1,0 0,10 5,5 0 0,0 0,-10zM11,1h2v3h-2zM11,20h2v3h-2zM4.22,5.64l1.42,-1.42 2.12,2.12 -1.42,1.42zM16.24,17.66l1.42,-1.42 2.12,2.12 -1.42,1.42zM1,11h3v2H1zM20,11h3v2h-3zM4.22,18.36l2.12,-2.12 1.42,1.42 -2.12,2.12zM16.24,6.34l2.12,-2.12 1.42,1.42 -2.12,2.12z";

    private string _currentRoute = "home";

    public AppTitleBar()
    {
        InitializeComponent();

        var services = IPlatformApplication.Current?.Services;
        var loc = services?.GetService<LocalizationState>();
        var theme = services?.GetService<ThemeService>();

        if (loc != null)
        {
            loc.OnChange += () => MainThread.BeginInvokeOnMainThread(Refresh);
        }
        if (theme != null)
        {
            theme.ThemeChanged += () => MainThread.BeginInvokeOnMainThread(Refresh);
        }

        Refresh();
    }

    public void UpdateRoute(string route)
    {
        _currentRoute = route;
        Refresh();
    }

    public void Refresh()
    {
        var services = IPlatformApplication.Current?.Services;
        var loc = services?.GetService<LocalizationState>();
        var theme = services?.GetService<ThemeService>();

        bool ar = loc?.IsRtl ?? true;
        bool isDark = theme?.IsDark ?? false;

        FlowDirection = ar ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        LangButton.Text = ar ? "EN" : "عربي";

        var converter = new PathGeometryConverter();
        ThemeIconPath.Data = (Geometry?)converter.ConvertFromInvariantString(isDark ? SunPath : MoonPath);

        string normalized = (_currentRoute ?? string.Empty).Trim('/').ToLowerInvariant();
        bool isHome = string.IsNullOrEmpty(normalized) || normalized.EndsWith("home");

        LogoBorder.IsVisible = isHome;
        PageTitleLabel.IsVisible = !isHome;

        if (!isHome)
        {
            PageTitleLabel.Text = normalized switch
            {
                var r when r.EndsWith("viewer") => ar ? "عارض PDF" : "PDF Viewer",
                var r when r.EndsWith("sign") => ar ? "توقيع PDF" : "Sign PDF",
                var r when r.EndsWith("split") => ar ? "تقسيم PDF" : "Split PDF",
                var r when r.EndsWith("merge") => ar ? "دمج PDF" : "Merge PDF",
                _ => ar ? "مَنشُور" : "Mnshor"
            };
        }
    }

    private void OnToggleThemeTapped(object? sender, TappedEventArgs e)
    {
        var theme = IPlatformApplication.Current?.Services.GetService<ThemeService>();
        theme?.Toggle();
    }

    private void OnToggleLanguageClicked(object? sender, EventArgs e)
    {
        var loc = IPlatformApplication.Current?.Services.GetService<LocalizationState>();
        loc?.ToggleLanguage();
        if (Shell.Current is AppShell shell)
        {
            shell.ApplyLocalization();
        }
    }
}
