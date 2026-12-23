using CreoSpace.UI.GraphQL;
using Microsoft.AspNetCore.SignalR.Client;
using StrawberryShake;

namespace CreoSpace.UI.Services;

/// <summary>Signed-in user, workspace and permissions, loaded once from the `me` query. The UI never decides access; it only hides what the server would refuse.</summary>
public sealed class AppState(ICreoSpaceClient client, AuthSession session)
{
    public IMe_Me? Me { get; private set; }
    public int UnreadNotifications { get; set; }
    public string? LoadError { get; private set; }
    public event Action? Changed;

    public bool Can(string permission) => Me?.Permissions.Contains(permission) == true;
    public string Tier => Me?.Member.Tier.ToString() ?? "";
    public bool IsCreative => Me?.Member.Tier == AccountTier.Creative;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        LoadError = null;
        var result = await client.Me.ExecuteAsync(ct);
        if (result.IsErrorResult())
        {
            LoadError = result.Errors.FirstOrDefault()?.Message ?? "Could not load your workspace.";
            if (!session.IsSignedIn) Me = null;
        }
        else
        {
            Me = result.Data!.Me;
            UnreadNotifications = result.Data.UnreadNotificationCount;
        }
        Changed?.Invoke();
    }

    public void Notify() => Changed?.Invoke();

    public void Clear()
    {
        Me = null;
        UnreadNotifications = 0;
        Changed?.Invoke();
    }
}

public sealed record WorkChangedEvent(string Kind, Guid Id, Guid? ChangedByMemberId);
public sealed record PresenceEvent(Guid MemberId, bool Online);
public sealed record RealtimeNotification(Guid Id, string Title, string? Body, string? DeepLink, string Category, bool IsPriority);

/// <summary>
/// One SignalR connection per app session with automatic reconnect. Boards, calendars and Production reload when
/// <see cref="WorkChanged"/> fires (someone changed a task, shoot or reminder) or after a reconnect.
/// </summary>
public sealed class RealtimeClient(ApiOptions api, AuthSession session) : IAsyncDisposable
{
    private HubConnection? _hub;

    public event Action<WorkChangedEvent>? WorkChanged;
    public event Action<RealtimeNotification>? NotificationReceived;
    public event Action<Guid, bool>? PresenceChanged;
    public event Action? Reconnected;
    public HubConnectionState State => _hub?.State ?? HubConnectionState.Disconnected;

    public async Task StartAsync()
    {
        if (_hub is not null) return;
        _hub = new HubConnectionBuilder()
            .WithUrl($"{api.BaseUrl.TrimEnd('/')}/hubs/realtime", o => o.AccessTokenProvider = session.GetAccessTokenAsync)
            .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)])
            .Build();

        _hub.On<WorkChangedEvent>("workChanged", e => WorkChanged?.Invoke(e));
        _hub.On<RealtimeNotification>("notification", n => NotificationReceived?.Invoke(n));
        _hub.On<PresenceEvent>("presence", p => PresenceChanged?.Invoke(p.MemberId, p.Online));
        _hub.Reconnected += _ => { Reconnected?.Invoke(); return Task.CompletedTask; };

        try { await _hub.StartAsync(); }
        catch (HttpRequestException) { /* offline; automatic reconnect only applies after a first connection, so retry on next screen load */ _hub = null; }
    }

    public async Task StopAsync()
    {
        if (_hub is null) return;
        await _hub.DisposeAsync();
        _hub = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}

public static class Format
{
    public static string Relative(DateTimeOffset at)
    {
        var d = DateTimeOffset.UtcNow - at;
        return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes}m ago" : d.TotalDays < 1 ? $"{(int)d.TotalHours}h ago" : $"{(int)d.TotalDays}d ago";
    }

    public static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

    /// <summary>"PartiallyOccupied", "PARTIALLY_OCCUPIED" and "partially_occupied" all become "Partially occupied".</summary>
    public static string Enum(object value)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(value.ToString() ?? "", "(?<=[a-z0-9])(?=[A-Z])", " ").Replace('_', ' ').Trim().ToLowerInvariant();
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }
}
