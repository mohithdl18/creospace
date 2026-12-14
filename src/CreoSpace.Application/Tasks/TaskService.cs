using CreoSpace.Application.Automation;
using CreoSpace.Application.Common;
using CreoSpace.Application.Notifications;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Tasks;

public sealed record CreateTaskInput(
    Guid ProjectId,
    string Title,
    string? Description,
    Guid? TaskTypeId,
    Guid? StageId,
    Guid? AssigneeId,
    Guid? ParentTaskId,
    Guid? EpicId,
    Guid? SprintId,
    Priority? Priority,
    DateOnly? StartDate,
    DateOnly? DueDate,
    decimal? EstimatedHours,
    int? StoryPoints,
    IReadOnlyList<string>? Labels,
    IReadOnlyList<string>? Checklist);

/// <summary>Null fields are left unchanged. Restricted fields require EditAnyTask (Tier 1/2).</summary>
public sealed record UpdateTaskInput(
    string? Title = null,
    string? Description = null,
    Guid? TaskTypeId = null,
    Priority? Priority = null,
    DateOnly? StartDate = null,
    DateOnly? DueDate = null,
    bool ClearDueDate = false,
    decimal? EstimatedHours = null,
    int? StoryPoints = null,
    Guid? EpicId = null,
    Guid? SprintId = null,
    bool ClearSprint = false,
    IReadOnlyList<string>? Labels = null,
    bool? IsBlocked = null,
    string? BlockedReason = null);

public sealed record MoveTaskInput(Guid TaskId, Guid ToStageId, Guid? BeforeTaskId, Guid? AfterTaskId, long? ExpectedVersion, bool OverrideWipLimit = false);

public sealed class TaskService(
    AppDbContext db,
    AccessGuard guard,
    NotificationService notifications,
    IRealtimePublisher realtime,
    AutomationEngine automation,
    TimeProvider clock)
{
    public IQueryable<WorkTask> Query() => guard.Tasks();

    public async Task<WorkTask> CreateAsync(CreateTaskInput input, CancellationToken ct)
    {
        guard.Require(Permission.CreateTasks);
        var project = await guard.GetProjectAsync(input.ProjectId, ct);
        return await CreateCoreAsync(project, input, ct);
    }

    /// <summary>Creation without the caller permission check; used by automations running as the system actor.</summary>
    public async Task<WorkTask> CreateCoreAsync(Project project, CreateTaskInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Title)) throw new ValidationException("Task title is required.");
        if (input.Title.Length > 300) throw new ValidationException("Task title must be 300 characters or fewer.");
        if (input.StartDate is { } s && input.DueDate is { } d && d < s) throw new ValidationException("Due date cannot be before the start date.");

        var stages = await db.WorkflowStages.Where(st => st.WorkflowId == project.WorkflowId).OrderBy(st => st.Order).ToListAsync(ct);
        var stage = input.StageId is { } sid
            ? stages.FirstOrDefault(st => st.Id == sid) ?? throw new ValidationException("Stage does not belong to the project's workflow.")
            : stages.FirstOrDefault(st => st.Category != StageCategory.Backlog) ?? stages.First();

        var typeId = input.TaskTypeId
                     ?? await db.TaskTypes.Where(t => t.Name == "General task").Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct)
                     ?? await db.TaskTypes.Select(t => t.Id).FirstAsync(ct);
        if (input.TaskTypeId is { } tt && !await db.TaskTypes.AnyAsync(t => t.Id == tt, ct)) throw new ValidationException("Task type not found.");

        if (input.AssigneeId is { } aid && !await db.Members.AnyAsync(m => m.Id == aid && m.IsActive, ct))
            throw new ValidationException("Assignee not found or inactive.");
        if (input.ParentTaskId is { } pid && !await db.Tasks.AnyAsync(t => t.Id == pid && t.ProjectId == project.Id, ct))
            throw new ValidationException("Parent task must be in the same project.");

        var maxRank = await db.Tasks.Where(t => t.ProjectId == project.Id && t.StageId == stage.Id).MaxAsync(t => (double?)t.Rank, ct);
        var maxBacklog = await db.Tasks.Where(t => t.ProjectId == project.Id).MaxAsync(t => (double?)t.BacklogRank, ct);
        var number = await db.NextTaskNumberAsync(project.Id, ct);

        var task = new WorkTask
        {
            Number = number,
            Key = WorkTask.FormatKey(project.Key, number),
            Title = input.Title.Trim(),
            Description = input.Description,
            ProjectId = project.Id,
            ClientId = project.ClientId,
            TaskTypeId = typeId,
            StageId = stage.Id,
            Rank = Ranking.Between(maxRank, null),
            BacklogRank = Ranking.Between(maxBacklog, null),
            AssigneeId = input.AssigneeId,
            ReporterId = db.Actor.MemberId,
            ParentTaskId = input.ParentTaskId,
            EpicId = input.EpicId,
            SprintId = input.SprintId,
            Priority = input.Priority ?? Priority.Medium,
            StartDate = input.StartDate,
            DueDate = input.DueDate,
            EstimatedHours = input.EstimatedHours,
            StoryPoints = input.StoryPoints,
            Labels = input.Labels?.ToList() ?? [],
        };
        var i = 0;
        foreach (var text in input.Checklist ?? []) task.Checklist.Add(new ChecklistItem { TaskId = task.Id, Text = text, Order = i++ });

        db.Tasks.Add(task);
        History(task.Id, "Created", null, task.Key);
        await db.SaveChangesAsync(ct);

        await realtime.ToProjectAsync(project.Id, RealtimeEvents.TaskCreated, ToEvent(task));
        if (task.AssigneeId is { } assignee)
            await notifications.NotifyAsync(new NotifyRequest(assignee, NotificationCategory.Assignment,
                $"New task: {task.Key}", task.Title, $"/tasks/{task.Key}", $"assign:{task.Id}:{assignee}"), ct);
        return task;
    }

    public async Task<WorkTask> UpdateAsync(Guid id, UpdateTaskInput input, long? expectedVersion, CancellationToken ct)
    {
        var task = await guard.GetTaskAsync(id, ct);
        var canEditAny = guard.Has(Permission.EditAnyTask);
        var isAssignee = task.AssigneeId == db.Actor.MemberId;

        var restricted = input.Title is not null || input.Description is not null || input.TaskTypeId is not null
                         || input.Priority is not null || input.StartDate is not null || input.DueDate is not null || input.ClearDueDate
                         || input.EstimatedHours is not null || input.StoryPoints is not null || input.EpicId is not null
                         || input.SprintId is not null || input.ClearSprint || input.Labels is not null;
        if (restricted && !canEditAny)
            throw new ForbiddenException("Only managers can change task details, priorities or deadlines. Request an extension instead.");
        if (!canEditAny && !(isAssignee && guard.Has(Permission.UpdateOwnTask)))
            throw new ForbiddenException("You can only update tasks assigned to you.");
        if ((input.DueDate is not null || input.ClearDueDate) && !guard.Has(Permission.ChangeDeadlines))
            throw new ForbiddenException();

        if (expectedVersion is { } v) db.Entry(task).Property(t => t.Version).OriginalValue = v;

        if (input.Title is { } title)
        {
            if (string.IsNullOrWhiteSpace(title)) throw new ValidationException("Task title is required.");
            Track(task, "Title", task.Title, title.Trim()); task.Title = title.Trim();
        }
        if (input.Description is not null) task.Description = input.Description;
        if (input.TaskTypeId is { } typeId) task.TaskTypeId = typeId;
        if (input.Priority is { } p) { Track(task, "Priority", task.Priority, p); task.Priority = p; }
        if (input.StartDate is { } sd) task.StartDate = sd;
        if (input.ClearDueDate) { Track(task, "DueDate", task.DueDate, null); task.DueDate = null; }
        else if (input.DueDate is { } dd) { Track(task, "DueDate", task.DueDate, dd); task.DueDate = dd; }
        if (task.StartDate is { } s2 && task.DueDate is { } d2 && d2 < s2) throw new ValidationException("Due date cannot be before the start date.");
        if (input.EstimatedHours is { } eh) { if (eh < 0) throw new ValidationException("Estimate cannot be negative."); task.EstimatedHours = eh; }
        if (input.StoryPoints is { } sp) task.StoryPoints = sp;
        if (input.EpicId is { } epic) task.EpicId = epic;
        if (input.ClearSprint) task.SprintId = null; else if (input.SprintId is { } sprint) task.SprintId = sprint;
        if (input.Labels is { } labels) task.Labels = labels.ToList();
        if (input.IsBlocked is { } blocked && blocked != task.IsBlocked)
        {
            Track(task, "Blocked", task.IsBlocked, blocked);
            task.IsBlocked = blocked;
            task.BlockedReason = blocked ? input.BlockedReason : null;
            task.BlockedAtUtc = blocked ? Now : null;
        }

        await SaveAsync(ct);
        await realtime.ToProjectAsync(task.ProjectId, RealtimeEvents.TaskUpdated, ToEvent(task));

        if (input.IsBlocked == true)
            await NotifyManagerAsync(task, NotificationCategory.Assignment, $"{task.Key} is blocked", task.BlockedReason, $"blocked:{task.Id}:{Now:yyyyMMddHHmm}", ct);
        return task;
    }

    /// <summary>Drag-and-drop move: validates the transition server-side, re-ranks, saves with concurrency check, then broadcasts.</summary>
    public async Task<WorkTask> MoveAsync(MoveTaskInput input, CancellationToken ct)
    {
        var task = await guard.GetTaskAsync(input.TaskId, ct);
        var project = await db.Projects.FirstAsync(p => p.Id == task.ProjectId, ct);
        var workflow = await db.Workflows.Include(w => w.Stages).Include(w => w.Transitions)
            .FirstAsync(w => w.Id == project.WorkflowId, ct);
        var from = workflow.Stages.First(s => s.Id == task.StageId);
        var to = workflow.Stages.FirstOrDefault(s => s.Id == input.ToStageId)
                 ?? throw new DomainException(ErrorCodes.InvalidTransition, "Stage does not belong to this task's workflow.");

        var inTarget = from.Id == to.Id ? 0 : await db.Tasks.CountAsync(t => t.ProjectId == task.ProjectId && t.StageId == to.Id, ct);
        var canMoveAny = guard.Has(Permission.MoveAnyTask);
        if (!canMoveAny && !guard.Has(Permission.MoveOwnTask)) throw new ForbiddenException();
        if (input.OverrideWipLimit && !guard.Has(Permission.OverrideScheduleConflicts))
            throw new ForbiddenException("Only workspace owners can override WIP limits.");

        TransitionRules.Validate(new TransitionRules.Context(
            workflow, from, to, guard.IsSystem ? AccountTier.Owner : guard.Tier, canMoveAny,
            guard.Has(Permission.ApproveDeliverables), task.AssigneeId == db.Actor.MemberId, inTarget, input.OverrideWipLimit));

        if (input.ExpectedVersion is { } v) db.Entry(task).Property(t => t.Version).OriginalValue = v;

        double? before = input.BeforeTaskId is { } b
            ? await db.Tasks.Where(t => t.Id == b && t.StageId == to.Id).Select(t => (double?)t.Rank).FirstOrDefaultAsync(ct) : null;
        double? after = input.AfterTaskId is { } a
            ? await db.Tasks.Where(t => t.Id == a && t.StageId == to.Id).Select(t => (double?)t.Rank).FirstOrDefaultAsync(ct) : null;
        if (before is null && after is null && input.BeforeTaskId is null && input.AfterTaskId is null)
            before = await db.Tasks.Where(t => t.ProjectId == task.ProjectId && t.StageId == to.Id && t.Id != task.Id).MaxAsync(t => (double?)t.Rank, ct);
        task.Rank = Ranking.Between(before, after);

        var stageChanged = from.Id != to.Id;
        if (stageChanged)
        {
            Track(task, "Stage", from.Name, to.Name);
            task.StageId = to.Id;
            ApplyStageSideEffects(task, from, to);
        }
        if (input.OverrideWipLimit) db.PendingAuditReason = "WIP limit overridden";

        await SaveAsync(ct);
        await realtime.ToProjectAsync(task.ProjectId, RealtimeEvents.TaskMoved, ToEvent(task));

        if (stageChanged)
        {
            await automation.OnTaskEnteredStageAsync(task, to, ct);
            if (to.Category == StageCategory.Done && task.ParentTaskId is { } parentId)
                await automation.OnSubtaskCompletedAsync(parentId, ct);
        }
        return task;
    }

    private void ApplyStageSideEffects(WorkTask task, WorkflowStage from, WorkflowStage to)
    {
        if (to.Category == StageCategory.Review && task.ApprovalStatus != ApprovalStatus.Approved)
            task.ApprovalStatus = ApprovalStatus.PendingReview;
        if (to.IsApprovalStage) task.ApprovalStatus = ApprovalStatus.Approved;
        if (from.Category == StageCategory.Review && to.Category is StageCategory.InProgress or StageCategory.ToDo)
        {
            task.ApprovalStatus = ApprovalStatus.RevisionRequested;
            task.RevisionCount++;
        }
        task.CompletedAtUtc = to.Category == StageCategory.Done ? task.CompletedAtUtc ?? Now : null;
    }

    public async Task<WorkTask> AssignAsync(Guid taskId, Guid? memberId, CancellationToken ct)
    {
        guard.Require(Permission.AssignTasks);
        var task = await guard.GetTaskAsync(taskId, ct);
        if (memberId is { } mid && !await db.Members.AnyAsync(m => m.Id == mid && m.IsActive, ct))
            throw new ValidationException("Member not found or inactive.");
        if (task.AssigneeId == memberId) return task;

        var previous = task.AssigneeId;
        Track(task, "Assignee", previous, memberId);
        task.AssigneeId = memberId;
        await SaveAsync(ct);
        await realtime.ToProjectAsync(task.ProjectId, RealtimeEvents.TaskUpdated, ToEvent(task));

        var notes = new List<NotifyRequest>();
        if (memberId is { } newId)
            notes.Add(new(newId, NotificationCategory.Assignment, $"Assigned to you: {task.Key}", task.Title, $"/tasks/{task.Key}", $"assign:{task.Id}:{newId}:{Now.Ticks}"));
        if (previous is { } oldId)
            notes.Add(new(oldId, NotificationCategory.Assignment, $"{task.Key} was reassigned", task.Title, $"/tasks/{task.Key}", $"unassign:{task.Id}:{oldId}:{Now.Ticks}"));
        await notifications.NotifyAsync(notes, ct);
        return task;
    }

    public async Task<TaskComment> AddCommentAsync(Guid taskId, string body, Guid? parentCommentId, IReadOnlyList<Guid>? mentions, CancellationToken ct)
    {
        var task = await guard.GetTaskAsync(taskId, ct);
        if (string.IsNullOrWhiteSpace(body)) throw new ValidationException("Comment cannot be empty.");
        if (body.Length > 10_000) throw new ValidationException("Comment is too long.");

        var mentioned = mentions?.Distinct().ToList() ?? [];
        if (mentioned.Count > 0 && await db.Members.CountAsync(m => mentioned.Contains(m.Id), ct) != mentioned.Count)
            throw new ValidationException("A mentioned member was not found.");

        var comment = new TaskComment { TaskId = task.Id, AuthorId = guard.MemberId, Body = body.Trim(), ParentCommentId = parentCommentId, MentionedMemberIds = mentioned };
        db.TaskComments.Add(comment);
        await db.SaveChangesAsync(ct);
        await realtime.ToProjectAsync(task.ProjectId, RealtimeEvents.CommentAdded, new { TaskId = task.Id, CommentId = comment.Id });

        var watchers = await db.TaskCollaborators.Where(c => c.TaskId == task.Id).Select(c => c.MemberId).ToListAsync(ct);
        var notes = mentioned.Select(m => new NotifyRequest(m, NotificationCategory.Mention, $"You were mentioned on {task.Key}", Trim(body), $"/tasks/{task.Key}", $"mention:{comment.Id}:{m}"))
            .Concat(watchers.Concat(task.AssigneeId is { } a ? [a] : []).Except(mentioned)
                .Select(m => new NotifyRequest(m, NotificationCategory.Assignment, $"New comment on {task.Key}", Trim(body), $"/tasks/{task.Key}", $"comment:{comment.Id}:{m}")));
        await notifications.NotifyAsync(notes, ct);
        return comment;
    }

    public async Task<TimeLog> LogTimeAsync(Guid taskId, DateOnly date, decimal hours, string? note, CancellationToken ct)
    {
        var task = await guard.GetTaskAsync(taskId, ct);
        if (task.AssigneeId != db.Actor.MemberId && !guard.Has(Permission.EditAnyTask))
            throw new ForbiddenException("You can only log time on tasks assigned to you.");
        if (hours is <= 0 or > 24) throw new ValidationException("Hours must be between 0 and 24.");

        var log = new TimeLog { TaskId = taskId, MemberId = guard.MemberId, Date = date, Hours = hours, Note = note };
        db.TimeLogs.Add(log);
        task.LoggedHours += hours;
        await SaveAsync(ct);
        return log;
    }

    public async Task<ChecklistItem> SetChecklistItemAsync(Guid taskId, Guid? itemId, string? text, bool? isDone, CancellationToken ct)
    {
        var task = await guard.GetTaskAsync(taskId, ct);
        var canEditAny = guard.Has(Permission.EditAnyTask);
        if (!canEditAny && task.AssigneeId != db.Actor.MemberId) throw new ForbiddenException("You can only update checklists on your own tasks.");

        ChecklistItem item;
        if (itemId is null)
        {
            if (!canEditAny) throw new ForbiddenException("Only managers can add checklist items.");
            if (string.IsNullOrWhiteSpace(text)) throw new ValidationException("Checklist text is required.");
            var order = await db.ChecklistItems.Where(c => c.TaskId == taskId).MaxAsync(c => (int?)c.Order, ct) ?? -1;
            item = new ChecklistItem { TaskId = taskId, Text = text.Trim(), Order = order + 1 };
            db.ChecklistItems.Add(item);
        }
        else
        {
            item = await db.ChecklistItems.FirstOrDefaultAsync(c => c.Id == itemId && c.TaskId == taskId, ct)
                   ?? throw new NotFoundException("Checklist item", itemId);
            if (text is not null)
            {
                if (!canEditAny) throw new ForbiddenException("Only managers can edit checklist text.");
                item.Text = text.Trim();
            }
            if (isDone is { } done) item.IsDone = done;
        }
        await db.SaveChangesAsync(ct);
        await realtime.ToProjectAsync(task.ProjectId, RealtimeEvents.TaskUpdated, ToEvent(task));
        return item;
    }

    /// <summary>Tier 3 cannot change deadlines; they ask the project manager instead (§5).</summary>
    public async Task RequestExtensionAsync(Guid taskId, DateOnly requestedDate, string reason, CancellationToken ct)
    {
        var task = await guard.GetTaskAsync(taskId, ct);
        if (task.AssigneeId != db.Actor.MemberId) throw new ForbiddenException("Only the assignee can request an extension.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("Please give a reason.");
        History(task.Id, "ExtensionRequested", task.DueDate?.ToString("yyyy-MM-dd"), requestedDate.ToString("yyyy-MM-dd"));
        await db.SaveChangesAsync(ct);
        await NotifyManagerAsync(task, NotificationCategory.Deadline, $"Extension requested on {task.Key}",
            $"Requested {requestedDate:dd MMM}: {reason}", $"ext:{task.Id}:{requestedDate:yyyyMMdd}", ct);
    }

    /// <summary>Anyone who can see a task may watch it to receive comment notifications.</summary>
    public async Task<bool> SetWatchingAsync(Guid taskId, bool watch, CancellationToken ct)
    {
        var task = await guard.GetTaskAsync(taskId, ct);
        var me = guard.MemberId;
        var existing = await db.TaskCollaborators.FirstOrDefaultAsync(c => c.TaskId == task.Id && c.MemberId == me, ct);
        if (watch && existing is null) db.TaskCollaborators.Add(new TaskCollaborator { TaskId = task.Id, MemberId = me, Role = CollaboratorRole.Watcher });
        else if (!watch && existing is { Role: CollaboratorRole.Watcher }) db.TaskCollaborators.Remove(existing);
        await db.SaveChangesAsync(ct);
        return watch;
    }

    public async Task DeleteAsync(Guid taskId, CancellationToken ct)
    {
        guard.Require(Permission.DeleteTasks);
        var task = await guard.GetTaskAsync(taskId, ct);
        db.Tasks.Remove(task);
        await db.SaveChangesAsync(ct);
        await realtime.ToProjectAsync(task.ProjectId, RealtimeEvents.TaskUpdated, ToEvent(task) with { StageId = Guid.Empty });
    }

    public IQueryable<TaskHistory> History(Guid taskId) => db.TaskHistory.Where(h => guard.Tasks().Any(t => t.Id == taskId) && h.TaskId == taskId);

    private async Task NotifyManagerAsync(WorkTask task, NotificationCategory cat, string title, string? body, string key, CancellationToken ct)
    {
        var pm = await db.Projects.Where(p => p.Id == task.ProjectId).Select(p => p.ProjectManagerId).FirstOrDefaultAsync(ct);
        if (pm is { } id) await notifications.NotifyAsync(new NotifyRequest(id, cat, title, body, $"/tasks/{task.Key}", key), ct);
    }

    private void Track(WorkTask task, string field, object? oldValue, object? newValue)
    {
        if (Equals(oldValue, newValue)) return;
        History(task.Id, field, oldValue?.ToString(), newValue?.ToString());
    }

    private void History(Guid taskId, string field, string? oldValue, string? newValue) =>
        db.TaskHistory.Add(new TaskHistory { TaskId = taskId, ActorMemberId = db.Actor.MemberId, Field = field, OldValue = oldValue, NewValue = newValue, AtUtc = Now });

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("This task was changed by someone else. Your board has been refreshed; please try again."); }
    }

    private TaskChangedEvent ToEvent(WorkTask t) =>
        new(t.Id, t.Key, t.ProjectId, t.StageId, t.Rank, t.Version, t.AssigneeId, db.Actor.MemberId?.ToString() ?? "system");

    private static string Trim(string s) => s.Length <= 140 ? s : s[..137] + "…";
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
}
