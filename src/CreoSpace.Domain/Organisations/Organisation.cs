using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;

namespace CreoSpace.Domain.Organisations;

/// <summary>An agency workspace. The tenant root; not itself organisation-scoped.</summary>
public class Organisation : Entity, IAuditable, ISoftDeletable
{
    public required string Name { get; set; }
    public required string Slug { get; set; }
    public string TimeZoneId { get; set; } = "Asia/Kolkata";
    public string? LogoUrl { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }

    public OrganisationSettings Settings { get; set; } = new();
}

/// <summary>Workspace-level configuration. Stored as an owned JSON column on Organisation.</summary>
public class OrganisationSettings
{
    /// <summary>Minimum gap required between two shoots for the same crew member.</summary>
    public int ShootBufferMinutes { get; set; } = 60;

    /// <summary>Block (true) or merely warn (false) when a schedule conflict is detected.</summary>
    public bool BlockOnScheduleConflict { get; set; } = true;

    /// <summary>Default daily working capacity used for workload when an employee has none set.</summary>
    public decimal DefaultDailyCapacityHours { get; set; } = 8;

    /// <summary>Utilisation above this percentage is flagged as overloaded.</summary>
    public int OverloadThresholdPercent { get; set; } = 100;

    public bool BlockOnEditorOverload { get; set; } = false;
}

/// <summary>
/// A person's membership in one organisation. A login (AppUser) can belong to several workspaces;
/// tier, department and capacity live here so they are per-workspace.
/// </summary>
public class Member : OrgEntity
{
    public Guid UserId { get; set; }
    public required string DisplayName { get; set; }
    public required string Email { get; set; }
    public string EmployeeCode { get; set; } = "";
    public AccountTier Tier { get; set; } = AccountTier.Creative;
    public Guid? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public string? Designation { get; set; }
    public string? Specialisation { get; set; }
    public string? Phone { get; set; }
    public string? AvatarUrl { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Days this person works. Monday–Saturday by default (common for Indian agencies).</summary>
    public List<DayOfWeek> WorkingDays { get; set; } =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday];

    public TimeOnly WorkdayStart { get; set; } = new(10, 0);
    public TimeOnly WorkdayEnd { get; set; } = new(19, 0);
    public decimal DailyCapacityHours { get; set; } = 8;
}

public class Department : OrgEntity
{
    public required string Name { get; set; }
    public string? Description { get; set; }

    public static readonly string[] Defaults =
    [
        "Management", "Production", "Post-Production", "Creative", "Graphic Design",
        "Social Media", "Digital Marketing", "Website Development",
    ];
}

/// <summary>A pending invitation. Only the SHA-256 hash of the token is stored.</summary>
public class Invitation : OrgEntity
{
    public required string Email { get; set; }
    public required string DisplayName { get; set; }
    public AccountTier Tier { get; set; }
    public Guid? DepartmentId { get; set; }
    public required string TokenHash { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? AcceptedAtUtc { get; set; }
    public Guid InvitedByMemberId { get; set; }
}
