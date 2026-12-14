using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Tasks;

namespace CreoSpace.Domain.Scheduling;

public enum ShootStatus
{
    Tentative,
    Planning,
    Confirmed,
    Scheduled,
    InProgress,
    Completed,
    Postponed,
    Cancelled,
}

public enum ShootType
{
    Photoshoot,
    VideoShoot,
    PhotoAndVideo,
    Event,
    Interview,
    Other,
}

public class Shoot : OrgEntity
{
    public required string Code { get; set; }
    public required string Title { get; set; }
    public Guid? ClientId { get; set; }
    public Client? Client { get; set; }
    public Guid? ProjectId { get; set; }
    public Project? Project { get; set; }
    /// <summary>The production task this shoot fulfils, if any.</summary>
    public Guid? TaskId { get; set; }
    public WorkTask? Task { get; set; }

    public ShootType Type { get; set; } = ShootType.VideoShoot;
    public ShootStatus Status { get; set; } = ShootStatus.Tentative;

    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public DateTime? ReportingTimeUtc { get; set; }

    public string? Location { get; set; }
    public string? LocationMapUrl { get; set; }
    public string? Brief { get; set; }
    public string? TalentDetails { get; set; }
    public string? ShotList { get; set; }
    public string? StoryboardUrl { get; set; }
    public string? SpecialInstructions { get; set; }
    public string? TransportDetails { get; set; }
    public string? InternalComments { get; set; }
    public List<string> ReferenceImageUrls { get; set; } = [];
    public List<ChecklistEntry> ProductionChecklist { get; set; } = [];

    public List<ShootCrewAssignment> Crew { get; set; } = [];
    public List<EquipmentBooking> Equipment { get; set; } = [];

    public DateTime? CompletedAtUtc { get; set; }
    public string? OverrideReason { get; set; }

    /// <summary>The window used for clash checks: reporting time (if earlier) to end.</summary>
    public DateTime BlockStartUtc => ReportingTimeUtc is { } r && r < StartUtc ? r : StartUtc;

    public bool IsActiveForScheduling => Status is not (ShootStatus.Cancelled or ShootStatus.Postponed);
}

public class ChecklistEntry
{
    public required string Text { get; set; }
    public bool IsDone { get; set; }
}

public enum CrewRole
{
    Cinematographer,
    Photographer,
    CreativeDirector,
    ProductionCoordinator,
    Assistant,
    Other,
}

public class ShootCrewAssignment : OrgEntity
{
    public Guid ShootId { get; set; }
    public Shoot? Shoot { get; set; }
    public Guid MemberId { get; set; }
    public Member? Member { get; set; }
    public CrewRole Role { get; set; }
}

public class Equipment : OrgEntity
{
    public required string Name { get; set; }
    public string? Category { get; set; }
    public string? SerialNumber { get; set; }
    public bool IsActive { get; set; } = true;
}

public class EquipmentBooking : OrgEntity
{
    public Guid EquipmentId { get; set; }
    public Equipment? Equipment { get; set; }
    public Guid? ShootId { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public string? Purpose { get; set; }
}

public enum EditingStatus
{
    RawFootageReceived,
    Assigned,
    Editing,
    FirstCut,
    InternalReview,
    Revisions,
    ClientReview,
    Approved,
    FinalExport,
    Delivered,
}

/// <summary>
/// Post-production booking. Linked 1:1 to a WorkTask so board, calendar and editor schedule
/// all read the same record (§13: no disconnected duplicate schedules).
/// </summary>
public class EditingAssignment : OrgEntity
{
    public required string Code { get; set; }
    public Guid TaskId { get; set; }
    public WorkTask? Task { get; set; }
    public Guid? ShootId { get; set; }
    public Shoot? Shoot { get; set; }
    public Guid? EditorId { get; set; }
    public Member? Editor { get; set; }

    public required string DeliverableTitle { get; set; }
    public string? EditingType { get; set; }
    public string? OutputFormat { get; set; }
    public string? AspectRatio { get; set; }
    public int? ExpectedDurationSeconds { get; set; }
    public string? RawFootageUrl { get; set; }
    public string? ReferenceUrl { get; set; }
    public string? Instructions { get; set; }
    public DateTime? StartUtc { get; set; }
    public DateTime? DeadlineUtc { get; set; }
    public decimal? EstimatedHours { get; set; }
    public EditingStatus Status { get; set; } = EditingStatus.RawFootageReceived;
    public string? FinalOutputUrl { get; set; }

    /// <summary>Idempotency key so automation re-runs never create a second edit for one shoot.</summary>
    public string? SourceKey { get; set; }
}

public enum LeaveType
{
    Leave,
    Sick,
    Unavailable,
    Holiday,
}

public class EmployeeLeave : OrgEntity
{
    public Guid MemberId { get; set; }
    public Member? Member { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public LeaveType Type { get; set; }
    public string? Note { get; set; }
}

public enum CalendarEventType
{
    ClientMeeting,
    InternalMeeting,
    ReviewSession,
    ContentDelivery,
    Deadline,
    Other,
}

/// <summary>Stand-alone calendar items. Shoots, edits, leave and task dates are NOT copied here; the calendar query unions them.</summary>
public class CalendarEvent : OrgEntity
{
    public required string Title { get; set; }
    public CalendarEventType Type { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public bool AllDay { get; set; }
    public string? Location { get; set; }
    public string? Instructions { get; set; }
    public Guid? ClientId { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? TaskId { get; set; }
    public string? Recurrence { get; set; }
    public int? ReminderMinutesBefore { get; set; }
    public List<Guid> ParticipantIds { get; set; } = [];
}
