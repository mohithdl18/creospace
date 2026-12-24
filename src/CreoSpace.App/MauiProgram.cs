using CreoSpace.App.Services;
using CreoSpace.UI.Services;
using Microsoft.Extensions.Logging;

namespace CreoSpace.App;

public static class MauiProgram
{
    /// <summary>
    /// API address. Set CreoApiUrl at build time for release builds, e.g.
    /// dotnet publish -f net10.0-android -c Release -p:CreoApiUrl=https://api.yourdomain.com
    /// </summary>
    internal static string ApiBaseUrl()
    {
        var configured = typeof(MauiProgram).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "CreoApiUrl")?.Value;
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
#if DEBUG
        // The Android emulator reaches the host machine on 10.0.2.2.
        return DeviceInfo.Platform == DevicePlatform.Android ? "http://10.0.2.2:5199" : "http://localhost:5199";
#else
        throw new InvalidOperationException("Release builds must set -p:CreoApiUrl=https://… (HTTPS required).");
#endif
    }

    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddSingleton<ITokenStore, SecureStorageTokenStore>();
        var apiUrl = ApiBaseUrl();
        // One-click updates, served by our own server (/updates/…). Register before AddCreoSpaceUi, which only adds a no-op updater when none exists.
#if WINDOWS
        builder.Services.AddSingleton<CreoSpace.UI.Services.IAppUpdater>(new CreoSpace.App.WinUI.WindowsAppUpdater($"{apiUrl.TrimEnd('/')}/updates/windows"));
#elif ANDROID
        builder.Services.AddSingleton<CreoSpace.UI.Services.IAppUpdater>(new AndroidAppUpdater(apiUrl));
        // Phone notifications are compulsory on Android (the app asks until they're allowed).
        builder.Services.AddSingleton<CreoSpace.UI.Services.IPhoneNotifications, AndroidPhoneNotifications>();
#endif
        builder.Services.AddCreoSpaceUi(apiUrl);

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif
        return builder.Build();
    }
}
