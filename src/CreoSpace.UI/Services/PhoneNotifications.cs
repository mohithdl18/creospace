using CreoSpace.UI.GraphQL;

namespace CreoSpace.UI.Services;

/// <summary>
/// Phone notifications. On Android they are compulsory: the app asks for permission and won't continue without it.
/// The browser preview and the Windows app use <see cref="NoPhoneNotifications"/> (nothing to ask).
/// </summary>
public interface IPhoneNotifications
{
    /// <summary>True where notifications are compulsory (the Android app).</summary>
    bool IsRequired { get; }
    DevicePlatform Platform { get; }

    /// <summary>Whether the system currently lets this app show notifications.</summary>
    Task<bool> IsAllowedAsync();
    /// <summary>Shows the system permission prompt (where the system still allows asking). Returns the result.</summary>
    Task<bool> RequestAsync();
    /// <summary>Opens this app's notification settings, for when the prompt was turned down for good.</summary>
    void OpenSettings();

    /// <summary>Push token for this phone, or null when push (Firebase) isn't set up in this build.</summary>
    Task<string?> GetPushTokenAsync();
    /// <summary>Raised when the push service hands out a new token (re-register it with the server).</summary>
    event Action<string>? TokenChanged;

    /// <summary>Shows a notification in the phone's notification shade (used while the app is running).</summary>
    void Show(string title, string? body, string? deepLink, bool important);
    /// <summary>True while the app is on screen (no need for a phone notification then; the in-app toast shows).</summary>
    bool IsInForeground { get; }

    /// <summary>Raised when someone taps one of our notifications; the argument is the in-app link.</summary>
    event Action<string>? OpenRequested;
    /// <summary>A link from a tapped notification that arrived before the app was ready (cold start).</summary>
    string? TakePendingLink();
}

public sealed class NoPhoneNotifications : IPhoneNotifications
{
    public bool IsRequired => false;
    public DevicePlatform Platform => DevicePlatform.Windows;
    public Task<bool> IsAllowedAsync() => Task.FromResult(true);
    public Task<bool> RequestAsync() => Task.FromResult(true);
    public void OpenSettings() { }
    public Task<string?> GetPushTokenAsync() => Task.FromResult<string?>(null);
    public event Action<string>? TokenChanged { add { } remove { } }
    public void Show(string title, string? body, string? deepLink, bool important) { }
    public bool IsInForeground => true;
    public event Action<string>? OpenRequested { add { } remove { } }
    public string? TakePendingLink() => null;
}
