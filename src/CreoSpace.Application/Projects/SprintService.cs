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

namespace CreoSpace.Application.Projects;

public sealed record SprintInput(Guid ProjectId, string Name, string? Goal, DateOnly StartDate, DateOnly EndDate, int? CapacityPoints);

public sealed record BurnPoint(DateOnly Date, int RemainingPoints, int CompletedPoints, double IdealRemaining);

public sealed record SprintReport(
    Guid SprintId,
    string Name,
    SprintState State,
    DateOnly StartDate,
    DateOnly EndDate,
    int TotalPoints,
    int CompletedPoints,
    int TotalTasks,
    int DoneTasks,
    int UnestimatedTasks,
    IReadOnlyList<BurnPoint> Burndown);

public sealed record VelocityPoint(Guid SprintId, string Name, int CommittedPoints, int CompletedPoints);

/// <summary>
/// Backlog ordering and optional Scrum (§12). Projects opt in with UsesSprints; continuous production
/// projects never see sprint rules.
/// </summary>
public sealed class SprintService(AppDbContext db, AccessGuard guard, NotificationService notifications, TimeProvider clock)
{
    public async Task<Sprint> CreateAsync(SprintInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageSprints);
        var project = await guard.GetProjectAsync(input.ProjectId, ct);
        if (!project.UsesSprints) throw new ValidationException("Turn on sprints for this project first (Project settings → Use sprints).");
        Validate(input);
        var sprint = new Sprint { ProjectId = project.Id, Name = input.Name.Trim() };
        Apply(sprint, input);
        db.Sprints.Add(sprint);
        await db.SaveChangesAsync(ct);
        return sprint;
    }

    public async Task<Sprint> UpdateAsync(Guid id, SprintInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageSprints);
        var sprint = await GetAsync(id, ct);
        if (sprint.State == SprintState.Completed) throw new ValidationException("Completed sprints can't be edited.");
        Validate(input);
        sprint.Name = input.Name.Trim();
        Apply(sprint, input);
        await db.SaveChangesAsync(ct);
        return sprint;
    }

    public async Task<Sprint> StartAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageSprints);
        var sprint = await GetAsync(id, ct);
        if (sprint.State != SprintState.Planned) throw new ValidationException("Only a planned sprint can be started.");
        if (await db.Sprints.AnyAsync(s => s.ProjectId == sprint.ProjectId && s.State == SprintState.Active, ct))
            throw new ConflictException("This project already has an active sprint. Complete it first.");
        if (!await db.Tasks.AnyAsync(t => t.SprintId == id, ct))
            throw new ValidationException("Add at least one task to the sprint before starting it.");

        sprint.State = SprintState.Active;
        await db.SaveChangesAsync(ct);
        await SnapshotAsync(sprint, ct);

        var people = await db.Tasks.Where(t => t.SprintId == id && t.AssigneeId != null).Select(t => t.AssigneeId!.Value).Distinct().ToListAsync(ct);
        await notifications.NotifyAsync(people.Select(p => new NotifyRequest(p, NotificationCategory.Sprint, $"Sprint started: {sprint.Name}",
            sprint.Goal, "/backlog", $"sprint-start:{sprint.Id}:{p}")), ct);
        return sprint;
    }

    /// <summary>Completes the active sprint. Unfinished work moves to the chosen planned sprint, or back to the backlog.</summary>
    public async Task<Sprint> CompleteAsync(Guid id, Guid? moveIncompleteToSprintId, CancellationToken ct)
    {
        guard.Require(Permission.ManageSprints);
        var sprint = await GetAsync(id, ct);
        if (sprint.State != SprintState.Active) throw new ValidationException("Only the active sprint can be completed.");
        if (moveIncompleteToSprintId is { } target &&
            !await db.Sprints.AnyAsync(s => s.Id == target && s.ProjectId == sprint.ProjectId && s.State == SprintState.Planned, ct))
            throw new ValidationException("Unfinished work can only move to a planned sprint in the same project.");

        await SnapshotAsync(sprint, ct); // final numbers for velocity

        var unfinished = await db.Tasks.Where(t => t.SprintId == id && t.Stage!.Category != StageCategory.Done).ToListAsync(ct);
        foreach (var t in unfinished)
        {
            t.SprintId = moveIncompleteToSprintId;
            db.TaskHistory.Add(new TaskHistory { TaskId = t.Id, ActorMemberId = db.Actor.MemberId, Field = "Sprint", OldValue = sprint.Name, NewValue = moveIncompleteToSprintId is null ? "Backlog" : "Next sprint", AtUtc = Now });
        }
        sprint.State = SprintState.Completed;
        sprint.CompletedAtUtc = Now;
        await db.SaveChangesAsync(ct);
        return sprint;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageSprints);
        var sprint = await GetAsync(id, ct);
        if (sprint.State != SprintState.Planned) throw new ValidationException("Only planned sprints can be deleted.");
        await db.Tasks.Where(t => t.SprintId == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.SprintId, (Guid?)null), ct);
        db.Sprints.Remove(sprint);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Move tasks into a sprint (or back to the backlog with null). Done tasks are left where they are.</summary>
    public async Task<int> MoveTasksAsync(IReadOnlyList<Guid> taskIds, Guid? sprintId, CancellationToken ct)
    {
        guard.Require(Permission.EditAnyTask);
        if (taskIds.Count is 0 or > 200) throw new ValidationException("Select between 1 and 200 tasks.");
        var tasks = await guard.Tasks().Where(t => taskIds.Contains(t.Id)).ToListAsync(ct);
        if (tasks.Count != taskIds.Distinct().Count()) throw new NotFoundException("Task", "one or more");
        if (sprintId is { } sid)
        {
            var sprint = await GetAsync(sid, ct);
            if (sprint.State == SprintState.Completed) throw new ValidationException("Can't add tasks to a completed sprint.");
            if (tasks.Any(t => t.ProjectId != sprint.ProjectId)) throw new ValidationException("Tasks must belong to the sprint's project.");
        }
        foreach (var t in tasks.Where(t => t.SprintId != sprintId))
        {
            db.TaskHistory.Add(new TaskHistory { TaskId = t.Id, ActorMemberId = db.Actor.MemberId, Field = "Sprint", OldValue = t.SprintId?.ToString(), NewValue = sprintId?.ToString() ?? "Backlog", AtUtc = Now });
            t.SprintId = sprintId;
        }
        await db.SaveChangesAsync(ct);
        return tasks.Count;
    }

    /// <summary>Drag-and-drop backlog ordering; touches only the moved row.</summary>
    public async Task<WorkTask> ReorderBacklogAsync(Guid taskId, Guid? beforeTaskId, Guid? afterTaskId, CancellationToken ct)
    {
        guard.Require(Permission.EditAnyTask);
        var task = await guard.GetTaskAsync(taskId, ct);
        double? before = beforeTaskId is { } b ? await db.Tasks.Where(t => t.Id == b && t.ProjectId == task.ProjectId).Select(t => (double?)t.BacklogRank).FirstOrDefaultAsync(ct) : null;
        double? after = afterTaskId is { } a ? await db.Tasks.Where(t => t.Id == a && t.ProjectId == task.ProjectId).Select(t => (double?)t.BacklogRank).FirstOrDefaultAsync(ct) : null;
        task.BacklogRank = Ranking.Between(before, after);
        await db.SaveChangesAsync(ct);
        return task;
    }

    public async Task<SprintReport> ReportAsync(Guid sprintId, CancellationToken ct)
    {
        var sprint = await GetAsync(sprintId, ct);
        var tasks = await db.Tasks.Where(t => t.SprintId == sprintId)
            .Select(t => new { Points = t.StoryPoints, Done = t.Stage!.Category == StageCategory.Done }).ToListAsync(ct);
        var total = tasks.Sum(t => t.Points ?? 0);
        var completed = tasks.Where(t => t.Done).Sum(t => t.Points ?? 0);

        var snapshots = await db.SprintSnapshots.Where(s => s.SprintId == sprintId).OrderBy(s => s.Date).ToListAsync(ct);
        var today = DateOnly.FromDateTime(Now);
        var lastDay = sprint.State == SprintState.Completed ? snapshots.LastOrDefault()?.Date ?? sprint.EndDate : (today < sprint.EndDate ? today : sprint.EndDate);
        var days = Math.Max(1, sprint.EndDate.DayNumber - sprint.StartDate.DayNumber);
        var committed = snapshots.FirstOrDefault()?.TotalPoints ?? total;

        var burn = new List<BurnPoint>();
        for (var d = sprint.StartDate; d <= sprint.EndDate; d = d.AddDays(1))
        {
            var ideal = Math.Round(committed * (1 - (double)(d.DayNumber - sprint.StartDate.DayNumber) / days), 1);
            var firstData = snapshots.FirstOrDefault()?.Date ?? today;
            if (d > lastDay || d < firstData || sprint.State == SprintState.Planned) { burn.Add(new BurnPoint(d, -1, -1, ideal)); continue; } // -1 = no data
            var snap = snapshots.LastOrDefault(s => s.Date <= d);
            var (t, c) = d == today && sprint.State == SprintState.Active ? (total, completed) : snap is null ? (total, 0) : (snap.TotalPoints, snap.CompletedPoints);
            burn.Add(new BurnPoint(d, t - c, c, ideal));
        }

        return new SprintReport(sprint.Id, sprint.Name, sprint.State, sprint.StartDate, sprint.EndDate, total, completed,
            tasks.Count, tasks.Count(t => t.Done), tasks.Count(t => t.Points is null), burn);
    }

    public async Task<IReadOnlyList<VelocityPoint>> VelocityAsync(Guid projectId, CancellationToken ct)
    {
        await guard.GetProjectAsync(projectId, ct);
        var sprints = await db.Sprints.Where(s => s.ProjectId == projectId && s.State == SprintState.Completed)
            .OrderByDescending(s => s.EndDate).Take(8).ToListAsync(ct);
        var ids = sprints.Select(s => s.Id).ToList();
        var snaps = await db.SprintSnapshots.Where(s => ids.Contains(s.SprintId)).ToListAsync(ct);
        return sprints.OrderBy(s => s.EndDate).Select(s =>
        {
            var mine = snaps.Where(x => x.SprintId == s.Id).OrderBy(x => x.Date).ToList();
            return new VelocityPoint(s.Id, s.Name, mine.FirstOrDefault()?.TotalPoints ?? 0, mine.LastOrDefault()?.CompletedPoints ?? 0);
        }).ToList();
    }

    /// <summary>Upserts today's burndown snapshot. Called on start/complete and daily by a background job.</summary>
    public async Task SnapshotAsync(Sprint sprint, CancellationToken ct)
    {
        var date = DateOnly.FromDateTime(Now);
        var stats = await db.Tasks.Where(t => t.SprintId == sprint.Id)
            .GroupBy(_ => 1)
            .Select(g => new { Total = g.Sum(t => t.StoryPoints ?? 0), Done = g.Where(t => t.Stage!.Category == StageCategory.Done).Sum(t => t.StoryPoints ?? 0) })
            .FirstOrDefaultAsync(ct);
        var snap = await db.SprintSnapshots.FirstOrDefaultAsync(s => s.SprintId == sprint.Id && s.Date == date, ct);
        if (snap is null) db.SprintSnapshots.Add(snap = new SprintSnapshot { SprintId = sprint.Id, Date = date });
        snap.TotalPoints = stats?.Total ?? 0;
        snap.CompletedPoints = stats?.Done ?? 0;
        await db.SaveChangesAsync(ct);
    }

    private async Task<Sprint> GetAsync(Guid id, CancellationToken ct)
    {
        var sprint = await db.Sprints.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Sprint", id);
        if (!await guard.Projects().AnyAsync(p => p.Id == sprint.ProjectId, ct)) throw new NotFoundException("Sprint", id);
        return sprint;
    }

    private static void Validate(SprintInput i)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) throw new ValidationException("Sprint name is required.");
        if (i.EndDate <= i.StartDate) throw new ValidationException("Sprint end date must be after the start date.");
        if (i.EndDate.DayNumber - i.StartDate.DayNumber > 56) throw new ValidationException("Sprints can be at most 8 weeks long.");
        if (i.CapacityPoints is < 0) throw new ValidationException("Capacity can't be negative.");
    }

    private static void Apply(Sprint s, SprintInput i)
    {
        s.Goal = i.Goal;
        s.StartDate = i.StartDate;
        s.EndDate = i.EndDate;
        s.CapacityPoints = i.CapacityPoints;
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;
}
