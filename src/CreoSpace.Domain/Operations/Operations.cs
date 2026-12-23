using CreoSpace.Domain.Common;

namespace CreoSpace.Domain.Operations;

public enum NotificationCategory
{
    /// <summary>A task was given to you.</summary>
    Assignment,
    /// <summary>A task is due or overdue (editing reminders).</summary>
    Deadline,
    /// <summary>A shoot was scheduled, changed, cancelled, or is coming up.</summary>
    Schedule,
    /// <summary>A managerial reminder is due.</summary>
    Reminder,
    /// <summary>Footage from a shoot was handed over.</summary>
    Data,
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
    /// <summary>"Logo", "Brand guidelines", "Fonts", "Photos" … free text, used to group a client's assets.</summary>
    public string? Category { get; set; }
    /// <summary>Every file belongs to a client (client assets and logos).</summary>
    public Guid? ClientId { get; set; }
    public string? Sha256 { get; set; }
}
