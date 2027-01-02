using Mnshor.Services;

namespace Mnshor.Maui.Pages;

public partial class HomePage : ContentPage
{
    private readonly LocalizationState _loc;

    public HomePage(LocalizationState loc)
    {
        InitializeComponent();
        _loc = loc;
        _loc.OnChange += OnLanguageChanged;
        ApplyLocalization();
    }

    private void OnLanguageChanged()
    {
        MainThread.BeginInvokeOnMainThread(ApplyLocalization);
    }

    private void ApplyLocalization()
    {
        bool ar = _loc.IsRtl;
        FlowDirection = ar ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Title = ar ? "مَنشُور" : "Mnshor";
        ViewerBadgeLabel.Text = ar ? "الأداة الرئيسية" : "Primary";
        ViewerTitleLabel.Text = ar ? "عارض PDF" : "PDF Viewer";
        ViewerDescLabel.Text = ar
            ? "قراءة أصلية سريعة بتمرير عمودي متواصل ووضع ملء الشاشة والتكبير."
            : "Fast native reading with continuous vertical scrolling, fullscreen, and zoom.";
        SignTitleLabel.Text = ar ? "توقيع PDF" : "Sign PDF";
        SignDescLabel.Text = ar ? "رسم أو كتابة التوقيع" : "Draw or type signature";
        SplitTitleLabel.Text = ar ? "تقسيم PDF" : "Split PDF";
        SplitDescLabel.Text = ar ? "استخراج صفحات أو فصل" : "Extract pages or burst ZIP";
        MergeTitleLabel.Text = ar ? "دمج PDF" : "Merge PDF";
        MergeDescLabel.Text = ar ? "اختر عدة ملفات ورتّبها ثم ادمجها في ملف واحد" : "Combine & reorder multiple PDFs into one";
    }

    private async void OnOpenSignTapped(object? sender, TappedEventArgs e)
        => await Shell.Current.GoToAsync("//sign");

    private async void OnOpenViewerTapped(object? sender, TappedEventArgs e)
        => await Shell.Current.GoToAsync("//viewer");

    private async void OnOpenSplitTapped(object? sender, TappedEventArgs e)
        => await Shell.Current.GoToAsync("//split");

    private async void OnOpenMergeTapped(object? sender, TappedEventArgs e)
        => await Shell.Current.GoToAsync("//merge");
}
