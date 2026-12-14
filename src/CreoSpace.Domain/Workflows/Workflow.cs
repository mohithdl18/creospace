using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;

namespace CreoSpace.Domain.Workflows;

/// <summary>Broad bucket each stage belongs to; reports and "done" logic key off this, not stage names.</summary>
public enum StageCategory
{
    Backlog,
    ToDo,
    InProgress,
    Review,
    Done,
}

public class Workflow : OrgEntity
{
    public required string Name { get; set; }
    public string? Department { get; set; }
    public bool IsDefault { get; set; }

    /// <summary>When true, only explicitly defined transitions are allowed.</summary>
    public bool RestrictTransitions { get; set; }

    public List<WorkflowStage> Stages { get; set; } = [];
    public List<WorkflowTransition> Transitions { get; set; } = [];
}

public class WorkflowStage : OrgEntity
{
    public Guid WorkflowId { get; set; }
    public required string Name { get; set; }
    public int Order { get; set; }
    public StageCategory Category { get; set; }
    public int? WipLimit { get; set; }
    public string? Colour { get; set; }

    /// <summary>Creative (Tier 3) members may move their own tasks into this stage.</summary>
    public bool ExecutionTeamCanEnter { get; set; } = true;

    /// <summary>Entering this stage means the work is approved; requires ApproveDeliverables.</summary>
    public bool IsApprovalStage { get; set; }
}

public class WorkflowTransition : OrgEntity
{
    public Guid WorkflowId { get; set; }
    public Guid FromStageId { get; set; }
    public Guid ToStageId { get; set; }
    public AccountTier MinimumTier { get; set; } = AccountTier.Creative;
}

/// <summary>Pure transition rules, kept out of the persistence layer so they are unit-testable.</summary>
public static class TransitionRules
{
    public sealed record Context(
        Workflow Workflow,
        WorkflowStage From,
        WorkflowStage To,
        AccountTier Tier,
        bool CanMoveAnyTask,
        bool CanApprove,
        bool IsAssignee,
        int TasksAlreadyInTarget,
        bool OverrideWip);

    public static void Validate(Context c)
    {
        if (c.To.WorkflowId != c.Workflow.Id || c.From.WorkflowId != c.Workflow.Id)
            throw new DomainException(ErrorCodes.InvalidTransition, "Stage does not belong to this task's workflow.");

        if (c.From.Id == c.To.Id) return;

        if (!c.CanMoveAnyTask)
        {
            if (!c.IsAssignee)
                throw new ForbiddenException("You can only move tasks assigned to you.");
            if (!c.To.ExecutionTeamCanEnter)
                throw new DomainException(ErrorCodes.InvalidTransition, $"Your role cannot move tasks into '{c.To.Name}'.");
        }

        if (c.To.IsApprovalStage && !c.CanApprove)
            throw new ForbiddenException($"Moving into '{c.To.Name}' requires approval rights.");

        if (c.Workflow.RestrictTransitions)
        {
            var rule = c.Workflow.Transitions.FirstOrDefault(t => t.FromStageId == c.From.Id && t.ToStageId == c.To.Id);
            if (rule is null)
                throw new DomainException(ErrorCodes.InvalidTransition, $"'{c.From.Name}' → '{c.To.Name}' is not an allowed transition.");
            if ((int)c.Tier > (int)rule.MinimumTier)
                throw new ForbiddenException($"'{c.From.Name}' → '{c.To.Name}' requires a higher account tier.");
        }

        if (c.To.WipLimit is { } limit && c.TasksAlreadyInTarget >= limit && !c.OverrideWip)
            throw new DomainException(ErrorCodes.WipLimit, $"'{c.To.Name}' has reached its WIP limit of {limit}.");
    }
}

/// <summary>Built-in workflow templates seeded into each new organisation (§10, §15).</summary>
public static class WorkflowTemplates
{
    public sealed record StageTemplate(string Name, StageCategory Category, bool ExecutionTeamCanEnter = true, bool IsApproval = false, string? Colour = null);

    public static readonly StageTemplate[] Production =
    [
        new("Backlog", StageCategory.Backlog, false),
        new("To Do", StageCategory.ToDo),
        new("Planning", StageCategory.ToDo),
        new("Shoot Scheduled", StageCategory.ToDo, false),
        new("Production In Progress", StageCategory.InProgress),
        new("Ready for Editing", StageCategory.InProgress),
        new("Editing In Progress", StageCategory.InProgress),
        new("Internal Review", StageCategory.Review),
        new("Revision Required", StageCategory.InProgress, false),
        new("Client Review", StageCategory.Review, false),
        new("Approved", StageCategory.Done, false, true),
        new("Scheduled for Delivery", StageCategory.Done, false),
        new("Completed", StageCategory.Done, false),
    ];

    public static readonly StageTemplate[] PostProduction =
    [
        new("Raw Footage Received", StageCategory.ToDo),
        new("Assigned", StageCategory.ToDo, false),
        new("Editing", StageCategory.InProgress),
        new("First Cut", StageCategory.InProgress),
        new("Internal Review", StageCategory.Review),
        new("Revisions", StageCategory.InProgress, false),
        new("Client Review", StageCategory.Review, false),
        new("Approved", StageCategory.Done, false, true),
        new("Final Export", StageCategory.Done, false),
        new("Delivered", StageCategory.Done, false),
    ];

    public static readonly StageTemplate[] Design =
    [
        new("Backlog", StageCategory.Backlog, false),
        new("To Do", StageCategory.ToDo),
        new("Designing", StageCategory.InProgress),
        new("Internal Review", StageCategory.Review),
        new("Revision Required", StageCategory.InProgress, false),
        new("Client Review", StageCategory.Review, false),
        new("Approved", StageCategory.Done, false, true),
        new("Completed", StageCategory.Done, false),
    ];

    public static Workflow Build(string name, string? department, StageTemplate[] stages, bool isDefault)
    {
        var wf = new Workflow { Name = name, Department = department, IsDefault = isDefault };
        for (var i = 0; i < stages.Length; i++)
        {
            var s = stages[i];
            wf.Stages.Add(new WorkflowStage
            {
                WorkflowId = wf.Id,
                Name = s.Name,
                Order = i,
                Category = s.Category,
                ExecutionTeamCanEnter = s.ExecutionTeamCanEnter,
                IsApprovalStage = s.IsApproval,
                Colour = s.Colour,
            });
        }
        return wf;
    }
}
