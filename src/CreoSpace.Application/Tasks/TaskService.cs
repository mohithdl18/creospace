using CreoSpace.Application.Common;
using CreoSpace.Application.Notifications;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Tasks;

public sealed record CreateTaskInput(
    string Title,
    TaskPhase Phase,
    string? Description = null,
    Guid? ClientId = null,
    TaskStage? Stage = null,
    Guid? AssigneeId = null,
    DateOnly? DueDate = null,
    Priority? Priority = null,
    Guid? ShootId = null,
    string? Link = null);

/// <summary>Full replacement of the editable fields. Tier 3 may only change Description and Link on their own tasks.</summary>
public sealed record UpdateTaskInput(
    string Title,
    string? Description,
    Guid? ClientId,
    Guid? AssigneeId,
    DateOnly? DueDate,
    Priority Priority,
    string? Link);

/// <summary>Drop a card into a column, between two neighbours (either may be null for top/bottom).</summary>
public sealed record MoveTaskInput(Guid TaskId, TaskStage Stage, Guid? AboveTaskId = null, Guid? BelowTaskId = null);

public sealed class TaskService(AppDbContext db, AccessGuard guard, NotificationService notifications, IRealtimePublisher realtime)
{
    public IQueryable<WorkTask> Query() => guard.Tasks();

    public async Task<WorkTask> CreateAsync(CreateTaskInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageTasks);
        return await CreateCoreAsync(input, ct);
    }

    /// <summary>Also used by the shoot service (as the signed-in manager, or the system for automatic steps).</summary>
    internal async Task<WorkTask> CreateCoreAsync(CreateTaskInput input, CancellationToken ct)
    {
        var title = Required(input.Title);
        var stage = input.Stage ?? TaskStages.First(input.Phase);
        if (TaskStages.PhaseOf(stage) != input.Phase) throw new ValidationException("That column belongs to the other board.");
        await ValidateRefsAsync(input.ClientId, input.AssigneeId, input.Phase, ct);
        if (input.ShootId is { } sid && !await db.Shoots.AnyAsync(s => s.Id == sid, ct)) throw new NotFoundException("Shoot", sid);

        var number = await db.NextTaskNumberAsync(ct);
        var top = await db.Tasks.Where(t => t.Phase == input.Phase && t.Stage == stage).MinAsync(t => (double?)t.Rank, ct);
        var task = new WorkTask
        {
            Key = $"T-{number:000}",
            Title = title,
            Description = Clean(input.Description),
            ClientId = input.ClientId,
            Phase = input.Phase,
            Stage = stage,
            Rank = Ranking.Between(null, top),
            AssigneeId = input.AssigneeId,
            DueDate = input.DueDate,
            Priority = input.Priority ?? Priority.Medium,
            ShootId = input.ShootId,
            Link = CleanUrl(input.Link),
            CompletedAtUtc = TaskStages.IsFinal(stage) ? DateTime.UtcNow : null,
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync(ct);

        if (task.AssigneeId is { } who) await NotifyAssignedAsync(task, who, ct);
        await PublishAsync(task.Id);
        return task;
    }

    public async Task<WorkTask> UpdateAsync(Guid id, UpdateTaskInput input, long? expectedVersion, CancellationToken ct)
    {
        var task = await guard.GetTaskAsync(id, ct);
        if (expectedVersion is { } v) db.Entry(task).Property(t => t.Version).OriginalValue = v;

        if (guard.Has(Permission.ManageTasks))
        {
            await ValidateRefsAsync(input.ClientId, input.AssigneeId, task.Phase, ct);
            var previousAssignee = task.AssigneeId;
            task.Title = Required(input.Title);
            task.ClientId = input.ClientId;
            task.AssigneeId = input.AssigneeId;
            task.DueDate = input.DueDate;
            task.Priority = input.Priority;
            task.Description = Clean(input.Description);
            task.Link = CleanUrl(input.Link);
            await SaveAsync(ct);
            if (task.AssigneeId is { } who && who != previousAssignee) await NotifyAssignedAsync(task, who, ct);
        }
        else
        {
            RequireOwn(task);
            task.Description = Clean(input.Description);
            task.Link = CleanUrl(input.Link);
            await SaveAsync(ct);
        }

        await PublishAsync(task.Id);
        return task;
    }

    public async Task<WorkTask> MoveAsync(MoveTaskInput input, CancellationToken ct)
    {
        var task = await guard.GetTaskAsync(input.TaskId, ct);
        if (!guard.Has(Permission.ManageTasks)) RequireOwn(task);
        if (TaskStages.PhaseOf(input.Stage) != task.Phase) throw new ValidationException("A card can't move to the other board.");

        double? above = input.AboveTaskId is { } a ? await db.Tasks.Where(t => t.Id == a).Select(t => (double?)t.Rank).FirstOrDefaultAsync(ct) : null;
        double? below = input.BelowTaskId is { } b ? await db.Tasks.Where(t => t.Id == b).Select(t => (double?)t.Rank).FirstOrDefaultAsync(ct) : null;
        if (above is null && below is null)
            above = await db.Tasks.Where(t => t.Phase == task.Phase && t.Stage == input.Stage && t.Id != task.Id).MaxAsync(t => (double?)t.Rank, ct);

        var enteredReview = input.Stage == TaskStage.Review && task.Stage != TaskStage.Review;
        task.Stage = input.Stage;
        task.Rank = Ranking.Between(above, below);
        task.CompletedAtUtc = TaskStages.IsFinal(task.Stage) ? task.CompletedAtUtc ?? DateTime.UtcNow : null;
        await SaveAsync(ct);

        if (enteredReview) await NotifyCreatorAsync(task, "Ready for review", ct);
        await PublishAsync(task.Id);
        return task;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageTasks);
        var task = await guard.GetTaskAsync(id, ct);
        db.Tasks.Remove(task); // soft delete (kept in the audit trail)
        await db.SaveChangesAsync(ct);
        await PublishAsync(id);
    }

    private void RequireOwn(WorkTask task)
    {
        guard.Require(Permission.UpdateOwnTask);
        if (task.AssigneeId != guard.MemberId) throw new ForbiddenException("You can only change tasks assigned to you.");
    }

    private async Task ValidateRefsAsync(Guid? clientId, Guid? assigneeId, TaskPhase phase, CancellationToken ct)
    {
        if (clientId is { } c && !await db.Clients.AnyAsync(x => x.Id == c, ct)) throw new NotFoundException("Client", c);
        if (assigneeId is { } m) await EnsureCanWorkOnAsync(db, m, phase, ct);
    }

    /// <summary>The person must be active, and (for tier 3) their role must include this board.</summary>
    public static async Task EnsureCanWorkOnAsync(AppDbContext db, Guid memberId, TaskPhase phase, CancellationToken ct)
    {
        var who = await db.Members.Where(x => x.Id == memberId && x.IsActive).Select(x => new { x.DisplayName, x.Tier, x.WorkArea }).FirstOrDefaultAsync(ct)
                  ?? throw new ValidationException("That person isn't an active member of this workspace.");
        if (!TeamRoles.Covers(who.Tier, who.WorkArea, phase))
        {
            var board = phase == TaskPhase.Production ? "Production" : "Post-production";
            throw new ValidationException($"{who.DisplayName} is in {TeamRoles.Label(TeamRoles.Of(who.Tier, who.WorkArea))}, not {board}. Choose someone else, or change their role on the Team page.");
        }
    }

    private Task NotifyAssignedAsync(WorkTask task, Guid memberId, CancellationToken ct) =>
        notifications.NotifyAsync(new NotifyRequest(memberId, NotificationCategory.Assignment,
            $"New task: {task.Title}",
            $"{task.Key} · {(task.Phase == TaskPhase.Production ? "Production" : "Post-production")} · {TaskStages.Label(task.Stage)}" + (task.DueDate is { } d ? $" · due {d:d MMM}" : ""),
            $"/tasks?task={task.Id}", $"assigned:{task.Id}:{memberId}"), ct);

    private async Task NotifyCreatorAsync(WorkTask task, string what, CancellationToken ct)
    {
        if (task.CreatedByUserId is not { } userId) return;
        var creator = await db.Members.Where(m => m.UserId == userId && m.IsActive).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);
        if (creator is { } id)
            await notifications.NotifyAsync(new NotifyRequest(id, NotificationCategory.Deadline, $"{what}: {task.Title}", task.Key,
                $"/tasks?task={task.Id}", $"review:{task.Id}:{DateTime.UtcNow:yyyyMMddHHmm}"), ct);
    }

    private Task PublishAsync(Guid id) =>
        realtime.ToOrganisationAsync(guard.OrganisationId, RealtimeEvents.WorkChanged, new WorkChangedEvent("task", id, db.Actor.MemberId));

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("Someone else changed this task. Reload and try again."); }
    }

    internal static string Required(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ValidationException("Title is required.");
        var t = title.Trim();
        return t.Length <= 300 ? t : throw new ValidationException("Title is too long (300 characters max).");
    }

    internal static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Links must be http(s); "drive.google.com/…" without a scheme is accepted and given https://.</summary>
    public static string? CleanUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.Trim();
        if (!u.Contains("://")) u = "https://" + u;
        if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !uri.Host.Contains('.'))
            throw new ValidationException($"'{url}' isn't a valid web link.");
        return u.Length <= 1000 ? u : throw new ValidationException("Link is too long.");
    }
}
