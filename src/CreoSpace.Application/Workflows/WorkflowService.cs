using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Workflows;

public sealed record StageInput(string Name, StageCategory Category, int? WipLimit, bool ExecutionTeamCanEnter, bool IsApprovalStage, string? Colour);

/// <summary>Owner-only configuration of workflows, stages, task types and epics (§10, §11).</summary>
public sealed class WorkflowService(AppDbContext db, AccessGuard guard)
{
    public async Task<Workflow> CreateAsync(string name, string? department, string template, CancellationToken ct)
    {
        guard.Require(Permission.ManageWorkflows);
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Workflow name is required.");
        var stages = template.ToLowerInvariant() switch
        {
            "production" => WorkflowTemplates.Production,
            "postproduction" => WorkflowTemplates.PostProduction,
            "design" => WorkflowTemplates.Design,
            "blank" => new WorkflowTemplates.StageTemplate[] { new("To Do", StageCategory.ToDo), new("In Progress", StageCategory.InProgress), new("Done", StageCategory.Done, false) },
            _ => throw new ValidationException("Template must be production, postproduction, design or blank."),
        };
        var wf = WorkflowTemplates.Build(name.Trim(), department, stages, isDefault: false);
        db.Workflows.Add(wf);
        await db.SaveChangesAsync(ct);
        return wf;
    }

    public async Task<Workflow> UpdateAsync(Guid id, string name, string? department, bool? isDefault, bool? restrictTransitions, CancellationToken ct)
    {
        guard.Require(Permission.ManageWorkflows);
        var wf = await db.Workflows.FirstOrDefaultAsync(w => w.Id == id, ct) ?? throw new NotFoundException("Workflow", id);
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Workflow name is required.");
        wf.Name = name.Trim();
        wf.Department = department;
        if (restrictTransitions is { } r) wf.RestrictTransitions = r;
        if (isDefault == true && !wf.IsDefault)
        {
            foreach (var other in await db.Workflows.Where(w => w.IsDefault).ToListAsync(ct)) other.IsDefault = false;
            wf.IsDefault = true;
        }
        await db.SaveChangesAsync(ct);
        return wf;
    }

    public async Task<WorkflowStage> AddStageAsync(Guid workflowId, StageInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageWorkflows);
        if (!await db.Workflows.AnyAsync(w => w.Id == workflowId, ct)) throw new NotFoundException("Workflow", workflowId);
        Validate(input);
        var order = await db.WorkflowStages.Where(s => s.WorkflowId == workflowId).MaxAsync(s => (int?)s.Order, ct) ?? -1;
        var stage = new WorkflowStage { WorkflowId = workflowId, Name = input.Name.Trim(), Order = order + 1 };
        Apply(stage, input);
        db.WorkflowStages.Add(stage);
        await db.SaveChangesAsync(ct);
        return stage;
    }

    public async Task<WorkflowStage> UpdateStageAsync(Guid stageId, StageInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageWorkflows);
        var stage = await db.WorkflowStages.FirstOrDefaultAsync(s => s.Id == stageId, ct) ?? throw new NotFoundException("Stage", stageId);
        Validate(input);
        stage.Name = input.Name.Trim();
        Apply(stage, input);
        await db.SaveChangesAsync(ct);
        return stage;
    }

    public async Task<IReadOnlyList<WorkflowStage>> ReorderStagesAsync(Guid workflowId, IReadOnlyList<Guid> orderedStageIds, CancellationToken ct)
    {
        guard.Require(Permission.ManageWorkflows);
        var stages = await db.WorkflowStages.Where(s => s.WorkflowId == workflowId).ToListAsync(ct);
        if (stages.Count != orderedStageIds.Count || stages.Any(s => !orderedStageIds.Contains(s.Id)))
            throw new ValidationException("Send every stage of the workflow exactly once.");
        foreach (var s in stages) s.Order = orderedStageIds.ToList().IndexOf(s.Id);
        await db.SaveChangesAsync(ct);
        return stages.OrderBy(s => s.Order).ToList();
    }

    /// <summary>Deleting a stage that still holds tasks requires a destination stage; nothing is orphaned.</summary>
    public async Task DeleteStageAsync(Guid stageId, Guid? moveTasksToStageId, CancellationToken ct)
    {
        guard.Require(Permission.ManageWorkflows);
        var stage = await db.WorkflowStages.FirstOrDefaultAsync(s => s.Id == stageId, ct) ?? throw new NotFoundException("Stage", stageId);
        var remaining = await db.WorkflowStages.CountAsync(s => s.WorkflowId == stage.WorkflowId && s.Id != stageId, ct);
        if (remaining == 0) throw new ValidationException("A workflow needs at least one stage.");

        var taskCount = await db.Tasks.CountAsync(t => t.StageId == stageId, ct);
        if (taskCount > 0)
        {
            if (moveTasksToStageId is not { } target || !await db.WorkflowStages.AnyAsync(s => s.Id == target && s.WorkflowId == stage.WorkflowId && s.Id != stageId, ct))
                throw new ValidationException($"{taskCount} task(s) are in '{stage.Name}'. Choose another stage of this workflow to move them to.");
            await db.Tasks.Where(t => t.StageId == stageId).ExecuteUpdateAsync(s => s.SetProperty(t => t.StageId, target), ct);
        }
        await db.WorkflowTransitions.Where(t => t.FromStageId == stageId || t.ToStageId == stageId).ExecuteDeleteAsync(ct);
        db.WorkflowStages.Remove(stage);
        await db.SaveChangesAsync(ct);
    }

    public async Task<TaskType> SaveTaskTypeAsync(Guid? id, string name, string? icon, CancellationToken ct)
    {
        guard.Require(Permission.ManageTaskTypes);
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Task type name is required.");
        var trimmed = name.Trim();
        if (await db.TaskTypes.AnyAsync(t => t.Name.ToLower() == trimmed.ToLower() && t.Id != id, ct))
            throw new ConflictException($"A task type called '{trimmed}' already exists.");
        TaskType type;
        if (id is { } existing)
        {
            type = await db.TaskTypes.FirstOrDefaultAsync(t => t.Id == existing, ct) ?? throw new NotFoundException("Task type", existing);
            type.Name = trimmed;
        }
        else
        {
            type = new TaskType { Name = trimmed };
            db.TaskTypes.Add(type);
        }
        if (icon is not null) type.Icon = icon;
        await db.SaveChangesAsync(ct);
        return type;
    }

    public async Task DeleteTaskTypeAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageTaskTypes);
        var type = await db.TaskTypes.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Task type", id);
        if (type.IsSystem) throw new ValidationException("Built-in task types can be renamed but not deleted.");
        if (await db.Tasks.AnyAsync(t => t.TaskTypeId == id, ct)) throw new ValidationException("This task type is in use. Rename it instead.");
        db.TaskTypes.Remove(type);
        await db.SaveChangesAsync(ct);
    }

    public async Task<Epic> SaveEpicAsync(Guid? id, Guid projectId, string name, string? description, string? colour, CancellationToken ct)
    {
        guard.Require(Permission.ManageProjects);
        await guard.GetProjectAsync(projectId, ct);
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Epic name is required.");
        Epic epic;
        if (id is { } existing)
            epic = await db.Epics.FirstOrDefaultAsync(e => e.Id == existing && e.ProjectId == projectId, ct) ?? throw new NotFoundException("Epic", existing);
        else
            db.Epics.Add(epic = new Epic { ProjectId = projectId, Name = name.Trim() });
        epic.Name = name.Trim();
        epic.Description = description;
        if (colour is { Length: 7 } c && c[0] == '#') epic.Colour = c;
        await db.SaveChangesAsync(ct);
        return epic;
    }

    private static void Validate(StageInput i)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) throw new ValidationException("Stage name is required.");
        if (i.WipLimit is < 1) throw new ValidationException("WIP limit must be at least 1, or empty for no limit.");
        if (i.IsApprovalStage && i.ExecutionTeamCanEnter) throw new ValidationException("Approval stages can't be entered by the creative team.");
    }

    private static void Apply(WorkflowStage s, StageInput i)
    {
        s.Category = i.Category;
        s.WipLimit = i.WipLimit;
        s.ExecutionTeamCanEnter = i.ExecutionTeamCanEnter;
        s.IsApprovalStage = i.IsApprovalStage;
        s.Colour = i.Colour;
    }
}
