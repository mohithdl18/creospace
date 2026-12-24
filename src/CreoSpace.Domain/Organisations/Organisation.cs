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

    /// <summary>Last task number issued (T-001, T-002 …).</summary>
    public int TaskSequence { get; set; }
    public int ShootSequence { get; set; }
    public int ReminderSequence { get; set; }
}

/// <summary>Workspace-level configuration. Stored as an owned JSON column on Organisation.</summary>
public class OrganisationSettings
{
    /// <summary>Hour of the day (workspace time) when the daily reminders go out.</summary>
    public int DailyReminderHour { get; set; } = 9;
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
    /// <summary>Which board(s) they work on (Production, Post-production, both); Management for tiers 1–2.</summary>
    public WorkArea WorkArea { get; set; } = WorkArea.Both;
    public Guid? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public string? Designation { get; set; }
    public string? Specialisation { get; set; }
    public string? Phone { get; set; }
    public string? AvatarUrl { get; set; }
    public bool IsActive { get; set; } = true;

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
    public WorkArea WorkArea { get; set; } = WorkArea.Both;
    public Guid? DepartmentId { get; set; }
    public required string TokenHash { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? AcceptedAtUtc { get; set; }
    public Guid InvitedByMemberId { get; set; }
}
