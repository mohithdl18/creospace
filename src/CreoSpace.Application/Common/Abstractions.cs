namespace CreoSpace.Application.Common;

/// <summary>Real-time fan-out (implemented with SignalR in the API). Groups: o:{org}, p:{project}, m:{member}.</summary>
public interface IRealtimePublisher
{
    Task ToOrganisationAsync(Guid organisationId, string eventName, object payload);
    Task ToProjectAsync(Guid projectId, string eventName, object payload);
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
    public const string TaskCreated = "taskCreated";
    public const string TaskUpdated = "taskUpdated";
    public const string TaskMoved = "taskMoved";
    public const string CommentAdded = "commentAdded";
    public const string Notification = "notification";
    public const string ShootChanged = "shootChanged";
    public const string EditingChanged = "editingChanged";
    public const string DeliverableChanged = "deliverableChanged";
}

/// <summary>Payload pushed on board changes. Clients patch one card instead of reloading the board.</summary>
public sealed record TaskChangedEvent(Guid TaskId, string Key, Guid ProjectId, Guid StageId, double Rank, long Version, Guid? AssigneeId, string ChangedBy);
