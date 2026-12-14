using CreoSpace.UI;
using Microsoft.AspNetCore.Components.WebView.Maui;

namespace CreoSpace.App;

/// <summary>Hosts the shared Razor UI (CreoSpace.UI) in a native BlazorWebView on every platform.</summary>
public sealed class MainPage : ContentPage
{
    public MainPage()
    {
        BackgroundColor = Color.FromArgb("#F2F3F5");
        var webView = new BlazorWebView { HostPage = "wwwroot/index.html" };
        webView.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(CreoApp) });
        webView.BlazorWebViewInitialized += (_, e) => NgrokCompat.Apply(e, MauiProgram.ApiBaseUrl());
        Content = webView;
        // Let the web content draw edge-to-edge; creo.css applies safe-area insets.
        Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.Page.SetUseSafeArea(this, false);
    }
}
