using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Production;

namespace CreoSpace.Domain.Tasks;

/// <summary>The two boards on the Tasks screen.</summary>
public enum TaskPhase
{
    Production,
    PostProduction,
}

/// <summary>
/// Board columns. Production: Schedule → Moodboard → Done → Data handover.
/// Post-production: Assigned → Editing → Review → Ready to post → Done.
/// Numbers are stable (stored in the database); 0–9 belong to Production and 10–19 to Post-production.
/// </summary>
public enum TaskStage
{
    Schedule = 0,
    Moodboard = 1,
    ShootDone = 2,
    DataHandover = 3,

    Assigned = 10,
    Editing = 11,
    Review = 12,
    ReadyToPost = 13,
    Posted = 14,
}

public enum Priority
{
    Low,
    Medium,
    High,
    Urgent,
}

public static class TaskStages
{
    public static readonly IReadOnlyList<TaskStage> Production = [TaskStage.Schedule, TaskStage.Moodboard, TaskStage.ShootDone, TaskStage.DataHandover];
    public static readonly IReadOnlyList<TaskStage> PostProduction = [TaskStage.Assigned, TaskStage.Editing, TaskStage.Review, TaskStage.ReadyToPost, TaskStage.Posted];

    public static IReadOnlyList<TaskStage> For(TaskPhase phase) => phase == TaskPhase.Production ? Production : PostProduction;
    public static TaskPhase PhaseOf(TaskStage stage) => (int)stage < 10 ? TaskPhase.Production : TaskPhase.PostProduction;
    public static TaskStage First(TaskPhase phase) => For(phase)[0];
    /// <summary>The last column of each board counts as finished.</summary>
    public static bool IsFinal(TaskStage stage) => stage is TaskStage.DataHandover or TaskStage.Posted;

    public static string Label(TaskStage stage) => stage switch
    {
        TaskStage.Schedule => "Schedule",
        TaskStage.Moodboard => "Moodboard",
        TaskStage.ShootDone => "Done",
        TaskStage.DataHandover => "Data handover",
        TaskStage.Assigned => "Assigned",
        TaskStage.Editing => "Editing",
        TaskStage.Review => "Review",
        TaskStage.ReadyToPost => "Ready to post",
        TaskStage.Posted => "Done",
        _ => stage.ToString(),
    };
}

/// <summary>A card on the Production or Post-production board.</summary>
public class WorkTask : OrgEntity
{
    /// <summary>Workspace-wide number shown on cards, e.g. T-042.</summary>
    public required string Key { get; set; }
    public required string Title { get; set; }
    public string? Description { get; set; }

    public Guid? ClientId { get; set; }
    public Client? Client { get; set; }

    public TaskPhase Phase { get; set; }
    public TaskStage Stage { get; set; }
    /// <summary>Order inside a column (smaller = higher).</summary>
    public double Rank { get; set; }

    public Guid? AssigneeId { get; set; }
    public Member? Assignee { get; set; }

    public DateOnly? DueDate { get; set; }
    public Priority Priority { get; set; } = Priority.Medium;

    /// <summary>Set when the card belongs to a scheduled shoot.</summary>
    public Guid? ShootId { get; set; }
    public Shoot? Shoot { get; set; }

    /// <summary>Moodboard, footage folder, edit or posted link — whatever this stage produces.</summary>
    public string? Link { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
}

/// <summary>Spaced ranks so a card can be dropped between two others without renumbering the column.</summary>
public static class Ranking
{
    public const double Step = 1024;

    public static double Between(double? above, double? below) => (above, below) switch
    {
        (null, null) => Step,
        (null, { } b) => b - Step,
        ({ } a, null) => a + Step,
        ({ } a, { } b) => (a + b) / 2,
    };
}
