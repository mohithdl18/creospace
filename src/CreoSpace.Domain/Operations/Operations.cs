using CreoSpace.Domain.Common;

namespace CreoSpace.Domain.Operations;

public enum NotificationCategory
{
    Assignment,
    Deadline,
    Schedule,
    Review,
    Mention,
    Announcement,
    Conflict,
    Sprint,
    System,
}

public class Notification : OrgEntity
{
    public Guid RecipientMemberId { get; set; }
    public NotificationCategory Category { get; set; }
    public required string Title { get; set; }
    public string? Body { get; set; }
    /// <summary>App route to open, e.g. /tasks/CR-001.</summary>
    public string? DeepLink { get; set; }
    public bool IsPriority { get; set; }
    public DateTime? ReadAtUtc { get; set; }
    /// <summary>Unique per recipient; prevents the same event notifying twice.</summary>
    public required string DedupeKey { get; set; }
}

public class NotificationPreference : OrgEntity
{
    public Guid MemberId { get; set; }
    public NotificationCategory Category { get; set; }
    public bool InApp { get; set; } = true;
    public bool Push { get; set; } = true;
}

public enum DevicePlatform
{
    Android,
    iOS,
    Windows,
    MacCatalyst,
}

public class DeviceRegistration : OrgEntity
{
    public Guid MemberId { get; set; }
    public DevicePlatform Platform { get; set; }
    public required string PushToken { get; set; }
    public DateTime LastSeenUtc { get; set; }
}

public enum AutomationTrigger
{
    ShootCompleted,
    TaskEnteredStage,
    RevisionRequested,
    DeadlineApproaching,
    TaskOverdue,
    AllSubtasksCompleted,
    DeliverableApproved,
    Schedule,
    TaskBlockedFor,
}

public enum AutomationAction
{
    CreateEditingTask,
    NotifyProjectManager,
    NotifyAssignee,
    MoveToStage,
    CompleteParentTask,
    CreateRecurringTask,
    SendSummary,
    Escalate,
}

/// <summary>Trigger → Conditions → Actions (§20). Conditions/params are JSON so rules stay configurable.</summary>
public class AutomationRule : OrgEntity
{
    public required string Name { get; set; }
    public bool IsEnabled { get; set; } = true;
    public AutomationTrigger Trigger { get; set; }
    /// <summary>JSON, e.g. {"stageName":"Internal Review","taskType":"Videography"}.</summary>
    public string ConditionsJson { get; set; } = "{}";
    public AutomationAction Action { get; set; }
    public string ActionParamsJson { get; set; } = "{}";
    /// <summary>Quartz cron expression for scheduled triggers.</summary>
    public string? Cron { get; set; }
    public int MaxRetries { get; set; } = 3;
}

public enum AutomationRunStatus
{
    Succeeded,
    Failed,
    Skipped,
}

public class AutomationExecutionLog : OrgEntity
{
    public Guid RuleId { get; set; }
    /// <summary>Unique with RuleId: the same trigger event never runs a rule twice.</summary>
    public required string IdempotencyKey { get; set; }
    public AutomationRunStatus Status { get; set; }
    public int Attempt { get; set; } = 1;
    public int Depth { get; set; }
    public string? Error { get; set; }
    public string? ResultJson { get; set; }
    public DateTime RanAtUtc { get; set; }
}

public class AuditLog : Entity, IOrganisationScoped
{
    public Guid OrganisationId { get; set; }
    public Guid? UserId { get; set; }
    public required string EntityType { get; set; }
    public Guid EntityId { get; set; }
    public required string Action { get; set; }
    public string? ChangesJson { get; set; }
    public string? Reason { get; set; }
    public string? IpAddress { get; set; }
    public DateTime AtUtc { get; set; }
}

public enum StorageKind
{
    Local,
    ExternalLink,
}

public class FileAsset : OrgEntity
{
    public required string FileName { get; set; }
    public string? ContentType { get; set; }
    public long SizeBytes { get; set; }
    public StorageKind Storage { get; set; }
    /// <summary>Storage-provider key for uploaded files, or the URL for external links.</summary>
    public required string Location { get; set; }
    public string? Category { get; set; }
    public Guid? ClientId { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? TaskId { get; set; }
    public int VersionNumber { get; set; } = 1;
    public Guid? PreviousVersionId { get; set; }
    public string? Sha256 { get; set; }
}

/// <summary>A named set of screen filters a person saved (or shared with the workspace).</summary>
public class SavedView : OrgEntity
{
    public Guid MemberId { get; set; }
    /// <summary>Screen key, e.g. "board", "myTasks", "calendar", "files".</summary>
    public required string Page { get; set; }
    public required string Name { get; set; }
    /// <summary>Opaque JSON owned by the screen (filters, project, view mode).</summary>
    public string StateJson { get; set; } = "{}";
    public bool IsShared { get; set; }
}

/// <summary>Nightly count of open tasks per project stage; feeds the cumulative flow diagram.</summary>
public class StageSnapshot : OrgEntity
{
    public DateOnly Date { get; set; }
    public Guid ProjectId { get; set; }
    public Guid StageId { get; set; }
    public required string StageName { get; set; }
    public int StageOrder { get; set; }
    public Workflows.StageCategory Category { get; set; }
    public int TaskCount { get; set; }
}
