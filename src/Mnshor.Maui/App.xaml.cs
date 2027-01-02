using Mnshor.Maui.Services;
using Mnshor.Services;

namespace Mnshor.Maui;

public partial class App : Application
{
    private readonly IIncomingFileService _incomingFiles;
    private readonly ThemeService _theme;

    public App(IIncomingFileService incomingFiles, ThemeService theme)
    {
        InitializeComponent();
        _incomingFiles = incomingFiles;
        _theme = theme;
        _theme.Initialize();
        _incomingFiles.FileReceived += OnIncomingFileReceived;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(new AppShell()) { Title = "Mnshor" };
    }

    private void OnIncomingFileReceived()
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (Shell.Current != null)
            {
                await Shell.Current.GoToAsync("//viewer");
            }
        });
    }
}
