using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
using CreoSpace.UI.Services;
#if CREO_FCM
using Android.Gms.Extensions;
#endif

namespace CreoSpace.App;

/// <summary>
/// Android: notifications are compulsory (the app asks until they're allowed), shown on a high-priority channel.
/// With Firebase set up (google-services.json in the build), the phone also receives them when the app is closed.
/// Without it, they still appear on the phone while the app is running in the background.
/// </summary>
public sealed class AndroidPhoneNotifications : IPhoneNotifications
{
    public const string ChannelId = "creo_alerts";
    public const string LinkExtra = "creo_link";
    /// <summary>The key the server puts the in-app link under in a Firebase message.</summary>
    public const string FcmLinkKey = "deepLink";

    private static int s_nextId = 1000;
    private static string? s_pendingLink;
    private static Action<string>? s_open;
    private static Action<string>? s_token;

    /// <summary>Set by MainActivity on resume/pause.</summary>
    public static bool IsVisible { get; set; }

    private static Context Ctx => Android.App.Application.Context;

    public bool IsRequired => true;
    public UI.GraphQL.DevicePlatform Platform => UI.GraphQL.DevicePlatform.Android;
    public bool IsInForeground => IsVisible;

    public Task<bool> IsAllowedAsync() => Task.FromResult(NotificationManagerCompat.From(Ctx)!.AreNotificationsEnabled());

    public async Task<bool> RequestAsync()
    {
        EnsureChannel(Ctx);
        // Android 13+ asks with a system prompt; older versions allow by default unless switched off in settings.
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
            await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<Permissions.PostNotifications>());
        return NotificationManagerCompat.From(Ctx)!.AreNotificationsEnabled();
    }

    public void OpenSettings()
    {
        Intent intent;
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            intent = new Intent(Android.Provider.Settings.ActionAppNotificationSettings);
            intent.PutExtra(Android.Provider.Settings.ExtraAppPackage, Ctx.PackageName);
        }
        else
        {
            intent = new Intent(Android.Provider.Settings.ActionApplicationDetailsSettings, Android.Net.Uri.Parse("package:" + Ctx.PackageName));
        }
        intent.AddFlags(ActivityFlags.NewTask);
        Ctx.StartActivity(intent);
    }

    public async Task<string?> GetPushTokenAsync()
    {
#if CREO_FCM
        try
        {
#pragma warning disable CS0618 // still the supported way to get the FCM registration token in this binding
            var token = await Firebase.Messaging.FirebaseMessaging.Instance.GetToken().AsAsync<Java.Lang.String>();
#pragma warning restore CS0618
            return token?.ToString();
        }
        catch (Exception)
        {
            return null; // no Google Play services on this phone, or offline; live notifications still work while the app runs
        }
#else
        await Task.CompletedTask;
        return null;
#endif
    }

    public event Action<string>? TokenChanged { add => s_token += value; remove => s_token -= value; }
    internal static void RaiseToken(string token) => s_token?.Invoke(token);

    public void Show(string title, string? body, string? deepLink, bool important) => ShowNow(Ctx, title, body, deepLink);

    public event Action<string>? OpenRequested { add => s_open += value; remove => s_open -= value; }

    public string? TakePendingLink()
    {
        var link = s_pendingLink;
        s_pendingLink = null;
        return link;
    }

    /// <summary>MainActivity passes launch/tap intents here; a tapped notification opens its screen.</summary>
    public static void HandleIntent(Intent? intent)
    {
        if (intent is null) return;
        var link = intent.GetStringExtra(LinkExtra) ?? intent.GetStringExtra(FcmLinkKey);
        if (string.IsNullOrEmpty(link) || !link.StartsWith('/')) return; // in-app paths only
        intent.RemoveExtra(LinkExtra);
        intent.RemoveExtra(FcmLinkKey);
        if (s_open is { } open) open(link);
        else s_pendingLink = link; // the app is still starting; the layout picks it up
    }

    public static void EnsureChannel(Context ctx)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O) return;
        var manager = (NotificationManager?)ctx.GetSystemService(Context.NotificationService);
        if (manager is null || manager.GetNotificationChannel(ChannelId) is not null) return;
        var channel = new NotificationChannel(ChannelId, "Shoots, tasks and reminders", NotificationImportance.High)
        {
            Description = "Shoot call times, footage handovers, editing deadlines, post days and reminders.",
        };
        channel.EnableVibration(true);
        channel.EnableLights(true);
        manager.CreateNotificationChannel(channel);
    }

    public static void ShowNow(Context ctx, string title, string? body, string? deepLink)
    {
        if (!NotificationManagerCompat.From(ctx)!.AreNotificationsEnabled()) return;
        EnsureChannel(ctx);
        var id = Interlocked.Increment(ref s_nextId);
        var open = new Intent(ctx, typeof(MainActivity));
        open.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        if (deepLink is not null) open.PutExtra(LinkExtra, deepLink);
        var tap = PendingIntent.GetActivity(ctx, id, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        var notification = new NotificationCompat.Builder(ctx, ChannelId)
            .SetSmallIcon(Resource.Drawable.ic_stat_creo)!
            .SetColor(unchecked((int)0xFF111111))!
            .SetContentTitle(title)!
            .SetContentText(body ?? string.Empty)!
            .SetStyle(new NotificationCompat.BigTextStyle().BigText(body ?? string.Empty))!
            .SetPriority(NotificationCompat.PriorityHigh)!
            .SetCategory(NotificationCompat.CategoryReminder)!
            .SetAutoCancel(true)!
            .SetContentIntent(tap)!
            .Build()!;
        NotificationManagerCompat.From(ctx)!.Notify(id, notification);
    }
}

#if CREO_FCM
/// <summary>Receives Firebase messages. In the background Android shows them itself (on our channel); in front, the in-app toast does.</summary>
[Service(Exported = false)]
[IntentFilter(["com.google.firebase.MESSAGING_EVENT"])]
public sealed class CreoMessagingService : Firebase.Messaging.FirebaseMessagingService
{
#pragma warning disable CS0672, CS0618 // the binding marks it obsolete; Firebase still calls it when the token changes
    public override void OnNewToken(string token) => AndroidPhoneNotifications.RaiseToken(token);
#pragma warning restore CS0672, CS0618

    public override void OnMessageReceived(Firebase.Messaging.RemoteMessage message)
    {
        if (AndroidPhoneNotifications.IsVisible) return; // the open app already shows it
        var n = message.GetNotification();
        message.Data.TryGetValue(AndroidPhoneNotifications.FcmLinkKey, out var link);
        AndroidPhoneNotifications.ShowNow(this, n?.Title ?? "CREO SPACE", n?.Body, link);
    }
}
#endif
