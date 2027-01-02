namespace Mnshor.Maui.Services;

public sealed class ThemeService
{
    private const string PrefKey = "mnshor_theme_mode";

    public bool IsDark { get; private set; }
    public event Action? ThemeChanged;

    public void Initialize()
    {
        var saved = Preferences.Default.Get(PrefKey, string.Empty);
        if (saved == "dark")
        {
            IsDark = true;
        }
        else if (saved == "light")
        {
            IsDark = false;
        }
        else
        {
            IsDark = Application.Current?.RequestedTheme == AppTheme.Dark;
        }

        ApplyTheme(persist: false);
    }

    public void Toggle()
    {
        IsDark = !IsDark;
        ApplyTheme(persist: true);
    }

    public void ApplyTheme(bool persist = true)
    {
        if (persist)
        {
            Preferences.Default.Set(PrefKey, IsDark ? "dark" : "light");
        }

        var app = Application.Current;
        if (app == null) return;

        app.UserAppTheme = IsDark ? AppTheme.Dark : AppTheme.Light;

        var res = app.Resources;
        if (IsDark)
        {
            // Rich Warm Espresso-Bronze Dark Palette (from favicon.svg)
            res["M3Primary"] = Color.FromArgb("#E6B66E");
            res["M3OnPrimary"] = Color.FromArgb("#2E1B0F");
            res["M3PrimaryContainer"] = Color.FromArgb("#4A331C");
            res["M3OnPrimaryContainer"] = Color.FromArgb("#FBE8C2");

            res["M3Secondary"] = Color.FromArgb("#D7C2A6");
            res["M3SecondaryContainer"] = Color.FromArgb("#3A2B1F");
            res["M3OnSecondaryContainer"] = Color.FromArgb("#F5ECE0");

            res["M3Surface"] = Color.FromArgb("#1A120D");
            res["M3OnSurface"] = Color.FromArgb("#F5ECE0");
            res["M3OnSurfaceVariant"] = Color.FromArgb("#C8B59E");

            res["M3SurfaceContainerLowest"] = Color.FromArgb("#241A13");
            res["M3SurfaceContainerLow"] = Color.FromArgb("#291E16");
            res["M3SurfaceContainer"] = Color.FromArgb("#30231A");
            res["M3SurfaceContainerHigh"] = Color.FromArgb("#3A2B20");

            res["M3Outline"] = Color.FromArgb("#69523F");
            res["M3OutlineVariant"] = Color.FromArgb("#423125");

            res["M3Error"] = Color.FromArgb("#F28B82");
            res["M3ErrorContainer"] = Color.FromArgb("#4C211D");

            // Brighter luminous Prism Tab Accents on Espresso
            res["TabSign"] = Color.FromArgb("#F5B64C");
            res["TabSignBg"] = Color.FromArgb("#2EF5B64C");
            res["TabViewer"] = Color.FromArgb("#4CC38A");
            res["TabViewerBg"] = Color.FromArgb("#294CC38A");
            res["TabSplit"] = Color.FromArgb("#EF6B5B");
            res["TabSplitBg"] = Color.FromArgb("#29EF6B5B");
            res["TabMerge"] = Color.FromArgb("#5698EA");
            res["TabMergeBg"] = Color.FromArgb("#295698EA");

            res["AccentGold"] = Color.FromArgb("#E6B66E");
            res["BgPrimary"] = Color.FromArgb("#1A120D");
            res["BgCard"] = Color.FromArgb("#241A13");
            res["BgElevated"] = Color.FromArgb("#30231A");
            res["BgStage"] = Color.FromArgb("#120C09");
            res["BorderSubtle"] = Color.FromArgb("#423125");
            res["TextPrimary"] = Color.FromArgb("#F5ECE0");
            res["TextMuted"] = Color.FromArgb("#C8B59E");
        }
        else
        {
            // Light Warm Parchment Palette (from favicon.svg)
            res["M3Primary"] = Color.FromArgb("#8B5A3C");
            res["M3OnPrimary"] = Color.FromArgb("#FFFFFF");
            res["M3PrimaryContainer"] = Color.FromArgb("#FBE8C2");
            res["M3OnPrimaryContainer"] = Color.FromArgb("#3F2313");

            res["M3Secondary"] = Color.FromArgb("#765840");
            res["M3SecondaryContainer"] = Color.FromArgb("#F3E8D6");
            res["M3OnSecondaryContainer"] = Color.FromArgb("#3F2313");

            res["M3Surface"] = Color.FromArgb("#FDFBF6");
            res["M3OnSurface"] = Color.FromArgb("#2E1B0F");
            res["M3OnSurfaceVariant"] = Color.FromArgb("#765F4C");

            res["M3SurfaceContainerLowest"] = Color.FromArgb("#FFFFFF");
            res["M3SurfaceContainerLow"] = Color.FromArgb("#FAF4E8");
            res["M3SurfaceContainer"] = Color.FromArgb("#F4ECE0");
            res["M3SurfaceContainerHigh"] = Color.FromArgb("#EDE2D1");

            res["M3Outline"] = Color.FromArgb("#C9B79E");
            res["M3OutlineVariant"] = Color.FromArgb("#E8DCC8");

            res["M3Error"] = Color.FromArgb("#B3261E");
            res["M3ErrorContainer"] = Color.FromArgb("#F9DEDC");

            res["TabSign"] = Color.FromArgb("#D9901E");
            res["TabSignBg"] = Color.FromArgb("#1FD9901E");
            res["TabViewer"] = Color.FromArgb("#2F8F64");
            res["TabViewerBg"] = Color.FromArgb("#1A2F8F64");
            res["TabSplit"] = Color.FromArgb("#D34535");
            res["TabSplitBg"] = Color.FromArgb("#1AD34535");
            res["TabMerge"] = Color.FromArgb("#256BBE");
            res["TabMergeBg"] = Color.FromArgb("#1A256BBE");

            res["AccentGold"] = Color.FromArgb("#D4A359");
            res["BgPrimary"] = Color.FromArgb("#FDFBF6");
            res["BgCard"] = Color.FromArgb("#FFFFFF");
            res["BgElevated"] = Color.FromArgb("#F4ECE0");
            res["BgStage"] = Color.FromArgb("#EFE6D5");
            res["BorderSubtle"] = Color.FromArgb("#E8DCC8");
            res["TextPrimary"] = Color.FromArgb("#2E1B0F");
            res["TextMuted"] = Color.FromArgb("#765F4C");
        }

        UpdateAndroidSystemBars();
        ThemeChanged?.Invoke();
    }

    private void UpdateAndroidSystemBars()
    {
#if ANDROID
        try
        {
            var activity = Platform.CurrentActivity;
            if (activity?.Window is not { } window) return;

            var statusHex = IsDark ? "#291E16" : "#FAF4E8";
            var navHex = IsDark ? "#30231A" : "#F4ECE0";
            var bgHex = IsDark ? "#1A120D" : "#FDFBF6";

#pragma warning disable CA1422
            window.SetStatusBarColor(Android.Graphics.Color.ParseColor(statusHex));
            window.SetNavigationBarColor(Android.Graphics.Color.ParseColor(navHex));
#pragma warning restore CA1422
            window.SetBackgroundDrawable(new Android.Graphics.Drawables.ColorDrawable(Android.Graphics.Color.ParseColor(bgHex)));

            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var controller = window.InsetsController;
                if (controller != null)
                {
                    int mask = (int)(Android.Views.WindowInsetsControllerAppearance.LightStatusBars |
                                     Android.Views.WindowInsetsControllerAppearance.LightNavigationBars);
                    controller.SetSystemBarsAppearance(IsDark ? 0 : mask, mask);
                }
            }
        }
        catch
        {
        }
#endif
    }
}
