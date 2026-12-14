using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Workflows;

namespace CreoSpace.Domain.Projects;

public enum ProjectStatus
{
    Planning,
    Active,
    OnHold,
    Completed,
    Cancelled,
    Archived,
}

public enum Priority
{
    Lowest = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Urgent = 4,
}

public enum ProjectVisibility
{
    /// <summary>Visible to Owner and Manager tiers; Creative members see it only if they are members.</summary>
    Organisation,
    /// <summary>Visible only to Owners and explicit project members.</summary>
    MembersOnly,
}

public class Project : OrgEntity
{
    /// <summary>Upper-case key used for task ids, e.g. "CR" gives CR-001.</summary>
    public required string Key { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }

    public Guid? ClientId { get; set; }
    public Client? Client { get; set; }

    public Guid? ProjectManagerId { get; set; }
    public Member? ProjectManager { get; set; }

    public Guid WorkflowId { get; set; }
    public Workflow? Workflow { get; set; }

    public DateOnly? StartDate { get; set; }
    public DateOnly? Deadline { get; set; }
    public Priority Priority { get; set; } = Priority.Medium;
    public ProjectStatus Status { get; set; } = ProjectStatus.Active;
    public ProjectVisibility Visibility { get; set; } = ProjectVisibility.Organisation;

    /// <summary>Opt-in Scrum. Continuous production projects leave this off (§12).</summary>
    public bool UsesSprints { get; set; }

    /// <summary>Last issued task number. Incremented atomically in SQL.</summary>
    public int TaskSequence { get; set; }

    public List<ProjectMember> Members { get; set; } = [];
    public List<Milestone> Milestones { get; set; } = [];
}

public enum ProjectRole
{
    Member,
    Lead,
    Viewer,
}

public class ProjectMember : OrgEntity
{
    public Guid ProjectId { get; set; }
    public Guid MemberId { get; set; }
    public Member? Member { get; set; }
    public ProjectRole Role { get; set; } = ProjectRole.Member;
}

public class Milestone : OrgEntity
{
    public Guid ProjectId { get; set; }
    public required string Name { get; set; }
    public DateOnly? DueDate { get; set; }
    public bool IsCompleted { get; set; }
}

public class Epic : OrgEntity
{
    public Guid ProjectId { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public string Colour { get; set; } = "#D4FF00";
}

public enum SprintState
{
    Planned,
    Active,
    Completed,
}

public class Sprint : OrgEntity
{
    public Guid ProjectId { get; set; }
    public required string Name { get; set; }
    public string? Goal { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public SprintState State { get; set; } = SprintState.Planned;
    public int? CapacityPoints { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
}

/// <summary>Daily snapshot used for burndown / burnup / velocity charts.</summary>
public class SprintSnapshot : OrgEntity
{
    public Guid SprintId { get; set; }
    public DateOnly Date { get; set; }
    public int TotalPoints { get; set; }
    public int CompletedPoints { get; set; }
}

public class Label : OrgEntity
{
    public required string Name { get; set; }
    public string Colour { get; set; } = "#737373";
}
