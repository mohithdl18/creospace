using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Workflows;

namespace CreoSpace.Domain.Tasks;

public class TaskType : OrgEntity
{
    public required string Name { get; set; }
    public string Icon { get; set; } = "task";
    public bool IsSystem { get; set; }

    public static readonly string[] Defaults =
    [
        "Photography", "Videography", "Video editing", "AI video production", "Graphic design",
        "Motion graphics", "Scriptwriting", "Content planning", "Social media", "Website development",
        "Campaign management", "Client meeting", "Internal meeting", "General task",
    ];
}

public enum ApprovalStatus
{
    NotSubmitted,
    PendingReview,
    RevisionRequested,
    Approved,
}

/// <summary>
/// A task / issue. Named WorkTask to avoid clashing with System.Threading.Tasks.Task;
/// exposed as "Task" in GraphQL. Subtasks are WorkTasks with a ParentTaskId.
/// Every board, list, calendar and timeline view reads these same rows (§9).
/// </summary>
public class WorkTask : OrgEntity
{
    public int Number { get; set; }
    /// <summary>Denormalised "CR-001" for search and display; set once at creation.</summary>
    public required string Key { get; set; }

    public required string Title { get; set; }
    public string? Description { get; set; }

    public Guid ProjectId { get; set; }
    public Project? Project { get; set; }
    public Guid? ClientId { get; set; }
    public Client? Client { get; set; }

    public Guid TaskTypeId { get; set; }
    public TaskType? TaskType { get; set; }

    public Guid? ParentTaskId { get; set; }
    public WorkTask? ParentTask { get; set; }
    public Guid? EpicId { get; set; }
    public Epic? Epic { get; set; }
    public Guid? SprintId { get; set; }
    public Sprint? Sprint { get; set; }
    public Guid? DepartmentId { get; set; }

    public Guid StageId { get; set; }
    public WorkflowStage? Stage { get; set; }
    /// <summary>Fractional rank inside a stage column; lets one card move without renumbering the column.</summary>
    public double Rank { get; set; }
    /// <summary>Position in the project backlog.</summary>
    public double BacklogRank { get; set; }

    public Guid? AssigneeId { get; set; }
    public Member? Assignee { get; set; }
    public Guid? ReporterId { get; set; }

    public Priority Priority { get; set; } = Priority.Medium;
    public DateOnly? StartDate { get; set; }
    public DateOnly? DueDate { get; set; }
    public decimal? EstimatedHours { get; set; }
    public decimal LoggedHours { get; set; }
    public int? StoryPoints { get; set; }

    public bool IsBlocked { get; set; }
    public string? BlockedReason { get; set; }
    public DateTime? BlockedAtUtc { get; set; }

    public ApprovalStatus ApprovalStatus { get; set; } = ApprovalStatus.NotSubmitted;
    public int RevisionCount { get; set; }
    public DateTime? CompletedAtUtc { get; set; }

    /// <summary>Free-form custom field values keyed by field definition id.</summary>
    public Dictionary<string, string> CustomFields { get; set; } = [];
    public List<string> Labels { get; set; } = [];

    /// <summary>Recurrence rule (RFC 5545 subset: FREQ=WEEKLY|MONTHLY;INTERVAL=n). Processed by a Quartz job.</summary>
    public string? Recurrence { get; set; }

    public List<TaskCollaborator> Collaborators { get; set; } = [];
    public List<ChecklistItem> Checklist { get; set; } = [];

    public static string FormatKey(string projectKey, int number) => $"{projectKey}-{number:000}";
}

public enum CollaboratorRole
{
    Collaborator,
    Watcher,
}

public class TaskCollaborator : OrgEntity
{
    public Guid TaskId { get; set; }
    public Guid MemberId { get; set; }
    public Member? Member { get; set; }
    public CollaboratorRole Role { get; set; }
}

public class ChecklistItem : OrgEntity
{
    public Guid TaskId { get; set; }
    public required string Text { get; set; }
    public bool IsDone { get; set; }
    public int Order { get; set; }
}

public enum DependencyType
{
    /// <summary>This task cannot start until the other is done.</summary>
    BlockedBy,
    RelatesTo,
}

public class TaskDependency : OrgEntity
{
    public Guid TaskId { get; set; }
    public Guid DependsOnTaskId { get; set; }
    public DependencyType Type { get; set; } = DependencyType.BlockedBy;
}

public class TaskComment : OrgEntity
{
    public Guid TaskId { get; set; }
    public Guid AuthorId { get; set; }
    public Member? Author { get; set; }
    public Guid? ParentCommentId { get; set; }
    public required string Body { get; set; }
    public List<Guid> MentionedMemberIds { get; set; } = [];
    public DateTime? EditedAtUtc { get; set; }
}

public class TaskAttachment : OrgEntity
{
    public Guid TaskId { get; set; }
    public Guid FileAssetId { get; set; }
}

/// <summary>Field-level history for important task changes (§11).</summary>
public class TaskHistory : OrgEntity
{
    public Guid TaskId { get; set; }
    public Guid? ActorMemberId { get; set; }
    public required string Field { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public DateTime AtUtc { get; set; }
}

public class TimeLog : OrgEntity
{
    public Guid TaskId { get; set; }
    public Guid MemberId { get; set; }
    public DateOnly Date { get; set; }
    public decimal Hours { get; set; }
    public string? Note { get; set; }
}

/// <summary>Fractional ranking helpers for drag-and-drop ordering.</summary>
public static class Ranking
{
    public const double Step = 1024;

    public static double Between(double? before, double? after) => (before, after) switch
    {
        (null, null) => Step,
        (null, { } a) => a - Step,
        ({ } b, null) => b + Step,
        ({ } b, { } a) => (b + a) / 2,
    };
}
