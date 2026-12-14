using Microsoft.AspNetCore.Components.WebView;

namespace CreoSpace.App;

/// <summary>
/// ngrok's free plan puts a "you are about to visit…" page in front of browser requests. The app's own API calls
/// (GraphQL, SignalR, uploads, updates) come from .NET, not the browser, so they're unaffected. But review images and
/// videos load inside the web view. This lets those through. It only does anything when the server is on an ngrok address.
/// </summary>
internal static class NgrokCompat
{
    public static bool IsNgrok(string apiBaseUrl) =>
        Uri.TryCreate(apiBaseUrl, UriKind.Absolute, out var u) &&
        new[] { ".ngrok-free.app", ".ngrok-free.dev", ".ngrok.app", ".ngrok.dev", ".ngrok.io" }
            .Any(d => u.Host.EndsWith(d, StringComparison.OrdinalIgnoreCase));

    public static void Apply(BlazorWebViewInitializedEventArgs e, string apiBaseUrl)
    {
        if (!IsNgrok(apiBaseUrl)) return;
#if WINDOWS
        // WebView2 can add a header to matching requests, so only requests to our server change.
        var core = e.WebView.CoreWebView2;
        var prefix = apiBaseUrl.TrimEnd('/') + "/";
        core.AddWebResourceRequestedFilter(prefix + "*", Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
        {
            if (args.Request.Uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                args.Request.Headers.SetHeader("ngrok-skip-browser-warning", "1");
        };
#elif ANDROID
        // Android's WebView can't add headers to image and video requests; ngrok also skips the page for
        // non-browser user agents. (Side effect while on ngrok: YouTube embeds may ask to open in the browser.)
        e.WebView.Settings.UserAgentString = $"CreoSpace/{AppInfo.Current.VersionString} (Android)";
#endif
    }
}
