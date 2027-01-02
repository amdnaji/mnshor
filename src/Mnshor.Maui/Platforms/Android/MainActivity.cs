using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Mnshor.Services;

namespace Mnshor.Maui;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    Icon = "@mipmap/appicon",
    RoundIcon = "@mipmap/appicon_round",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter(
    [Intent.ActionView],
    Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataMimeType = "application/pdf")]
[IntentFilter(
    [Intent.ActionSend],
    Categories = [Intent.CategoryDefault],
    DataMimeType = "application/pdf")]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        var theme = IPlatformApplication.Current?.Services.GetService<Mnshor.Maui.Services.ThemeService>();
        theme?.ApplyTheme(persist: false);

        HandleIncomingPdfIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleIncomingPdfIntent(intent);
    }

    private void HandleIncomingPdfIntent(Intent? intent)
    {
        if (intent == null)
            return;

        Android.Net.Uri? uri = intent.Action switch
        {
            Intent.ActionView => intent.Data,
            Intent.ActionSend => OperatingSystem.IsAndroidVersionAtLeast(33)
                ? intent.GetParcelableExtra(Intent.ExtraStream, Java.Lang.Class.FromType(typeof(Android.Net.Uri))) as Android.Net.Uri
#pragma warning disable CA1422
                : intent.GetParcelableExtra(Intent.ExtraStream) as Android.Net.Uri,
#pragma warning restore CA1422
            _ => null
        };

        if (uri == null)
            return;

        try
        {
            using var inputStream = ContentResolver?.OpenInputStream(uri);
            if (inputStream == null)
                return;

            using var ms = new MemoryStream();
            inputStream.CopyTo(ms);
            var bytes = ms.ToArray();
            if (bytes.Length == 0)
                return;

            var fileName = ResolveDisplayName(uri) ?? "document.pdf";
            var incomingService = IPlatformApplication.Current?.Services.GetService<IIncomingFileService>();
            incomingService?.SetPendingFile(fileName, bytes);
        }
        catch
        {
            // Ignore unreadable external URIs safely
        }
    }

    private string? ResolveDisplayName(Android.Net.Uri uri)
    {
        try
        {
            using var cursor = ContentResolver?.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
            if (cursor != null && cursor.MoveToFirst())
            {
                var idx = cursor.GetColumnIndex(IOpenableColumns.DisplayName);
                if (idx >= 0)
                    return cursor.GetString(idx);
            }
        }
        catch
        {
        }

        return uri.LastPathSegment;
    }
}
