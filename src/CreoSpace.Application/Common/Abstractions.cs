namespace CreoSpace.Application.Common;

/// <summary>Real-time fan-out (implemented with SignalR in the API). Groups: o:{org}, m:{member}.</summary>
public interface IRealtimePublisher
{
    Task ToOrganisationAsync(Guid organisationId, string eventName, object payload);
    Task ToMemberAsync(Guid memberId, string eventName, object payload);
}

/// <summary>Mobile push (FCM / APNs). Default implementation logs; see HANDOVER.md to enable Firebase.</summary>
public interface IPushSender
{
    Task SendAsync(IReadOnlyList<string> deviceTokens, string title, string? body, string? deepLink, CancellationToken ct);
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct);
}

public static class RealtimeEvents
{
    /// <summary>Something on a board changed; open boards and calendars reload. Payload: <see cref="WorkChangedEvent"/>.</summary>
    public const string WorkChanged = "workChanged";
    public const string Notification = "notification";
}

/// <summary>Kind: "task", "shoot" or "reminder". Screens refresh rather than patch, so the payload stays small.</summary>
public sealed record WorkChangedEvent(string Kind, Guid Id, Guid? ChangedByMemberId);
