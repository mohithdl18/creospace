using CreoSpace.Application.Common;
using CreoSpace.Application.Notifications;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Scheduling;

public sealed record EditingUpdateInput(
    Guid? EditorId,
    string? EditingType,
    string? OutputFormat,
    string? AspectRatio,
    int? ExpectedDurationSeconds,
    string? RawFootageUrl,
    string? ReferenceUrl,
    string? Instructions,
    DateTime? StartUtc,
    DateTime? DeadlineUtc,
    decimal? EstimatedHours,
    EditingStatus? Status,
    string? FinalOutputUrl,
    bool AcknowledgeOverload = false);

public sealed record MemberWorkload(
    Guid MemberId,
    string DisplayName,
    string? Department,
    decimal CapacityHours,
    decimal CommittedHours,
    decimal LeaveHours,
    int ActiveTasks,
    int OverdueTasks,
    double UtilisationPercent,
    string State);

/// <summary>
/// Workload is computed from estimated hours of open tasks spread over their start→due window,
/// shoots on the calendar, and leave; not from task counts (§15).
/// </summary>
public sealed class WorkloadService(AppDbContext db, AccessGuard guard, TimeProvider clock)
{
    public async Task<IReadOnlyList<MemberWorkload>> ForRangeAsync(DateOnly from, DateOnly to, Guid? departmentId, IReadOnlyList<Guid>? memberIds, CancellationToken ct)
    {
        if (to < from) throw new ValidationException("Range end must be after start.");
        if (to.DayNumber - from.DayNumber > 92) throw new ValidationException("Range cannot exceed 92 days.");

        var restrictToSelf = !guard.Has(Permission.ViewWorkload);
        var members = db.Members.Where(m => m.IsActive);
        if (restrictToSelf) members = members.Where(m => m.Id == guard.MemberId);
        if (departmentId is { } d) members = members.Where(m => m.DepartmentId == d);
        if (memberIds is { Count: > 0 }) members = members.Where(m => memberIds.Contains(m.Id));
        var people = await members.Include(m => m.Department).ToListAsync(ct);
        var ids = people.Select(p => p.Id).ToList();

        var fromUtc = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toUtc = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

        var tasks = await db.Tasks
            .Where(t => t.AssigneeId != null && ids.Contains(t.AssigneeId.Value) && t.Stage!.Category != StageCategory.Done
                        && (t.DueDate == null || t.DueDate >= from) && (t.StartDate == null || t.StartDate <= to))
            .Select(t => new { t.AssigneeId, t.StartDate, t.DueDate, t.EstimatedHours, t.LoggedHours })
            .ToListAsync(ct);
        var shoots = await db.ShootCrew
            .Where(c => ids.Contains(c.MemberId) && c.Shoot!.StartUtc < toUtc && c.Shoot.EndUtc > fromUtc
                        && c.Shoot.Status != ShootStatus.Cancelled && c.Shoot.Status != ShootStatus.Postponed)
            .Select(c => new { c.MemberId, c.Shoot!.StartUtc, c.Shoot.EndUtc })
            .ToListAsync(ct);
        var leave = await db.Leave.Where(l => ids.Contains(l.MemberId) && l.StartUtc < toUtc && l.EndUtc > fromUtc).ToListAsync(ct);
        var threshold = await db.Organisations.Where(o => o.Id == guard.OrganisationId).Select(o => o.Settings.OverloadThresholdPercent).FirstAsync(ct);

        var result = new List<MemberWorkload>();
        foreach (var m in people)
        {
            var workingDays = Days(from, to).Where(day => m.WorkingDays.Contains(day.DayOfWeek)).ToList();
            var leaveDays = workingDays.Count(day => leave.Any(l => l.MemberId == m.Id
                                                                    && l.StartUtc < day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
                                                                    && l.EndUtc > day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
            var leaveHours = leaveDays * m.DailyCapacityHours;
            var capacity = workingDays.Count * m.DailyCapacityHours - leaveHours;

            decimal committed = 0;
            var mine = tasks.Where(t => t.AssigneeId == m.Id).ToList();
            foreach (var t in mine)
            {
                var remaining = Math.Max(0, (t.EstimatedHours ?? 0) - t.LoggedHours);
                if (remaining == 0) continue;
                // Spread remaining effort evenly across the task's window, then take the share inside the range.
                var start = t.StartDate is { } s && s > today ? s : today;
                var end = t.DueDate is { } dd && dd >= start ? dd : start;
                var span = end.DayNumber - start.DayNumber + 1;
                var overlap = Math.Max(0, Math.Min(end.DayNumber, to.DayNumber) - Math.Max(start.DayNumber, from.DayNumber) + 1);
                committed += remaining * overlap / span;
            }
            committed += (decimal)shoots.Where(s => s.MemberId == m.Id)
                .Sum(s => (Min(s.EndUtc, toUtc) - Max(s.StartUtc, fromUtc)).TotalHours);

            var utilisation = capacity <= 0 ? (committed > 0 ? 999 : 0) : Math.Round((double)(committed / capacity * 100), 1);
            var state = utilisation > threshold ? "Overloaded" : utilisation >= 60 ? "PartiallyOccupied" : "Available";
            if (capacity <= 0 && committed == 0) state = "Unavailable";

            result.Add(new MemberWorkload(m.Id, m.DisplayName, m.Department?.Name, Math.Round(capacity, 1), Math.Round(committed, 1),
                Math.Round(leaveHours, 1), mine.Count, mine.Count(t => t.DueDate < today), utilisation, state));
        }
        return result.OrderByDescending(r => r.UtilisationPercent).ToList();
    }

    private static IEnumerable<DateOnly> Days(DateOnly from, DateOnly to)
    {
        for (var d = from; d <= to; d = d.AddDays(1)) yield return d;
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
}

public sealed class EditingService(
    AppDbContext db,
    AccessGuard guard,
    WorkloadService workload,
    NotificationService notifications,
    IRealtimePublisher realtime)
{
    public IQueryable<EditingAssignment> Query() => guard.Edits();

    public async Task<EditingAssignment> UpdateAsync(Guid id, EditingUpdateInput input, long? expectedVersion, CancellationToken ct)
    {
        var edit = await guard.Edits().Include(e => e.Task).FirstOrDefaultAsync(e => e.Id == id, ct)
                   ?? throw new NotFoundException("Editing assignment", id);
        var isManager = guard.Has(Permission.ManageEditingSchedule);
        var isEditor = edit.EditorId == db.Actor.MemberId;

        if (!isManager)
        {
            var onlyEditorFields = input.EditorId is null && input.DeadlineUtc is null && input.StartUtc is null && input.EstimatedHours is null
                                   && input.EditingType is null && input.OutputFormat is null && input.AspectRatio is null && input.Instructions is null;
            if (!isEditor || !onlyEditorFields)
                throw new ForbiddenException("Editors can update status and output links on their own assignments only.");
            if (input.Status is EditingStatus.Approved)
                throw new ForbiddenException("You cannot approve your own work.");
        }
        if (expectedVersion is { } v) db.Entry(edit).Property(e => e.Version).OriginalValue = v;

        var previousEditor = edit.EditorId;
        if (input.EditorId is { } editorId && editorId != edit.EditorId)
        {
            if (!await db.Members.AnyAsync(m => m.Id == editorId && m.IsActive, ct)) throw new ValidationException("Editor not found or inactive.");
            await CheckOverloadAsync(editorId, input, edit, ct);
            edit.EditorId = editorId;
            edit.Task!.AssigneeId = editorId;
            if (edit.Status == EditingStatus.RawFootageReceived) edit.Status = EditingStatus.Assigned;
        }

        if (input.DeadlineUtc is { } dl)
        {
            if (dl.Kind != DateTimeKind.Utc) throw new ValidationException("Deadline must be in UTC.");
            edit.DeadlineUtc = dl;
            edit.Task!.DueDate = DateOnly.FromDateTime(dl);
        }
        if (input.StartUtc is { } st) { edit.StartUtc = st; edit.Task!.StartDate = DateOnly.FromDateTime(st); }
        if (input.EstimatedHours is { } eh) { edit.EstimatedHours = eh; edit.Task!.EstimatedHours = eh; }
        edit.EditingType = input.EditingType ?? edit.EditingType;
        edit.OutputFormat = input.OutputFormat ?? edit.OutputFormat;
        edit.AspectRatio = input.AspectRatio ?? edit.AspectRatio;
        edit.ExpectedDurationSeconds = input.ExpectedDurationSeconds ?? edit.ExpectedDurationSeconds;
        edit.RawFootageUrl = input.RawFootageUrl ?? edit.RawFootageUrl;
        edit.ReferenceUrl = input.ReferenceUrl ?? edit.ReferenceUrl;
        edit.Instructions = input.Instructions ?? edit.Instructions;
        edit.FinalOutputUrl = input.FinalOutputUrl ?? edit.FinalOutputUrl;
        if (input.Status is { } status) edit.Status = status;

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("This assignment was changed by someone else. Reload and try again."); }

        await realtime.ToOrganisationAsync(guard.OrganisationId, RealtimeEvents.EditingChanged, new { edit.Id, edit.Status, edit.EditorId });
        if (edit.EditorId is { } newEditor && newEditor != previousEditor)
            await notifications.NotifyAsync(new NotifyRequest(newEditor, NotificationCategory.Assignment, $"Editing assigned: {edit.DeliverableTitle}",
                edit.DeadlineUtc is { } d ? $"Due {d:dd MMM}" : null, $"/tasks/{edit.Task!.Key}", $"edit-assign:{edit.Id}:{newEditor}"), ct);
        return edit;
    }

    private async Task CheckOverloadAsync(Guid editorId, EditingUpdateInput input, EditingAssignment edit, CancellationToken ct)
    {
        var settings = await db.Organisations.AsNoTracking().Where(o => o.Id == guard.OrganisationId).Select(o => o.Settings).FirstAsync(ct);
        var start = DateOnly.FromDateTime(input.StartUtc ?? edit.StartUtc ?? DateTime.UtcNow);
        var end = DateOnly.FromDateTime(input.DeadlineUtc ?? edit.DeadlineUtc ?? DateTime.UtcNow.AddDays(3));
        if (end < start) end = start;
        var load = (await workload.ForRangeAsync(start, end, null, [editorId], ct)).FirstOrDefault();
        if (load is null) return;

        var extra = input.EstimatedHours ?? edit.EstimatedHours ?? 0;
        var projected = load.CapacityHours <= 0 ? double.MaxValue : (double)((load.CommittedHours + extra) / load.CapacityHours * 100);
        if (projected <= settings.OverloadThresholdPercent) return;

        var message = $"{load.DisplayName} would be at {Math.Min(projected, 999):0}% of capacity for this period.";
        if (settings.BlockOnEditorOverload && !guard.Has(Permission.OverrideScheduleConflicts))
            throw new DomainException(ErrorCodes.ScheduleConflict, message);
        if (!input.AcknowledgeOverload)
            throw new DomainException(ErrorCodes.ScheduleConflict, message + " Confirm to assign anyway.");
        db.PendingAuditReason = "Editor overload acknowledged";
    }
}

public enum CalendarItemKind
{
    Shoot,
    Editing,
    TaskDue,
    Leave,
    Event,
}

public sealed record CalendarItem(
    string Id,
    CalendarItemKind Kind,
    string Title,
    DateTime StartUtc,
    DateTime EndUtc,
    bool AllDay,
    string? Status,
    Guid? ClientId,
    Guid? ProjectId,
    IReadOnlyList<Guid> MemberIds,
    string DeepLink,
    bool IsOverdue);

/// <summary>
/// One feed over the real records (shoots, edits, task due dates, leave, meetings). Nothing is copied into
/// a separate calendar table, so moving a shoot or a due date moves it everywhere (§13).
/// </summary>
public sealed class CalendarService(AppDbContext db, AccessGuard guard, TimeProvider clock)
{
    public async Task<IReadOnlyList<CalendarItem>> FeedAsync(DateTime fromUtc, DateTime toUtc, IReadOnlyList<Guid>? memberIds,
        Guid? clientId, Guid? departmentId, IReadOnlyList<CalendarItemKind>? kinds, CancellationToken ct)
    {
        if (toUtc <= fromUtc || toUtc - fromUtc > TimeSpan.FromDays(100)) throw new ValidationException("Calendar range must be 1–100 days.");
        var now = clock.GetUtcNow().UtcDateTime;
        var want = (CalendarItemKind k) => kinds is null || kinds.Count == 0 || kinds.Contains(k);

        // Creative tier: only their own schedule.
        if (!guard.Has(Permission.ViewOrganisationCalendar)) memberIds = [guard.MemberId];
        if (departmentId is { } dep)
        {
            var depMembers = await db.Members.Where(m => m.DepartmentId == dep).Select(m => m.Id).ToListAsync(ct);
            memberIds = memberIds is { Count: > 0 } ? memberIds.Intersect(depMembers).ToList() : depMembers;
        }
        var filterMembers = memberIds is { Count: > 0 };
        var items = new List<CalendarItem>();

        if (want(CalendarItemKind.Shoot))
        {
            var q = guard.Shoots().Where(s => s.StartUtc < toUtc && s.EndUtc > fromUtc);
            if (filterMembers) q = q.Where(s => s.Crew.Any(c => memberIds!.Contains(c.MemberId)));
            if (clientId is { } c1) q = q.Where(s => s.ClientId == c1);
            items.AddRange((await q.Select(s => new { s.Id, s.Title, s.StartUtc, s.EndUtc, s.Status, s.ClientId, s.ProjectId, Crew = s.Crew.Select(c => c.MemberId).ToList() }).ToListAsync(ct))
                .Select(s => new CalendarItem($"shoot:{s.Id}", CalendarItemKind.Shoot, s.Title, s.StartUtc, s.EndUtc, false, s.Status.ToString(), s.ClientId, s.ProjectId, s.Crew, $"/shoots/{s.Id}", false)));
        }

        if (want(CalendarItemKind.Editing))
        {
            var q = guard.Edits().Where(e => e.DeadlineUtc != null && e.DeadlineUtc >= fromUtc && (e.StartUtc ?? e.DeadlineUtc) < toUtc);
            if (filterMembers) q = q.Where(e => e.EditorId != null && memberIds!.Contains(e.EditorId.Value));
            if (clientId is { } c2) q = q.Where(e => e.Task!.ClientId == c2);
            items.AddRange((await q.Select(e => new { e.Id, e.DeliverableTitle, e.StartUtc, e.DeadlineUtc, e.Status, e.Task!.ClientId, e.Task.ProjectId, e.EditorId, e.Task.Key }).ToListAsync(ct))
                .Select(e => new CalendarItem($"edit:{e.Id}", CalendarItemKind.Editing, e.DeliverableTitle, e.StartUtc ?? e.DeadlineUtc!.Value.AddHours(-1), e.DeadlineUtc!.Value, false,
                    e.Status.ToString(), e.ClientId, e.ProjectId, e.EditorId is { } ed ? [ed] : [], $"/tasks/{e.Key}",
                    e.DeadlineUtc < now && e.Status is not (EditingStatus.Approved or EditingStatus.FinalExport or EditingStatus.Delivered))));
        }

        if (want(CalendarItemKind.TaskDue))
        {
            var fromDate = DateOnly.FromDateTime(fromUtc);
            var toDate = DateOnly.FromDateTime(toUtc);
            var today = DateOnly.FromDateTime(now);
            var q = guard.Tasks().Where(t => t.DueDate != null && t.DueDate >= fromDate && t.DueDate <= toDate);
            if (filterMembers) q = q.Where(t => t.AssigneeId != null && memberIds!.Contains(t.AssigneeId.Value));
            if (clientId is { } c3) q = q.Where(t => t.ClientId == c3);
            items.AddRange((await q.Select(t => new { t.Id, t.Key, t.Title, t.DueDate, t.ClientId, t.ProjectId, t.AssigneeId, Done = t.Stage!.Category == StageCategory.Done, StageName = t.Stage.Name }).ToListAsync(ct))
                .Select(t => new CalendarItem($"task:{t.Id}", CalendarItemKind.TaskDue, $"{t.Key} · {t.Title}",
                    t.DueDate!.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), t.DueDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), true,
                    t.StageName, t.ClientId, t.ProjectId, t.AssigneeId is { } a ? [a] : [], $"/tasks/{t.Key}", !t.Done && t.DueDate < today)));
        }

        if (want(CalendarItemKind.Leave))
        {
            var q = db.Leave.Where(l => l.StartUtc < toUtc && l.EndUtc > fromUtc);
            if (filterMembers) q = q.Where(l => memberIds!.Contains(l.MemberId));
            items.AddRange((await q.Select(l => new { l.Id, l.MemberId, Name = l.Member!.DisplayName, l.Type, l.StartUtc, l.EndUtc }).ToListAsync(ct))
                .Select(l => new CalendarItem($"leave:{l.Id}", CalendarItemKind.Leave, $"{l.Name} · {l.Type}", l.StartUtc, l.EndUtc, true, null, null, null, [l.MemberId], $"/team/{l.MemberId}", false)));
        }

        if (want(CalendarItemKind.Event))
        {
            var q = db.CalendarEvents.Where(e => e.StartUtc < toUtc && e.EndUtc > fromUtc);
            if (!guard.Has(Permission.ViewOrganisationCalendar)) q = q.Where(e => e.ParticipantIds.Contains(guard.MemberId));
            else if (filterMembers) q = q.Where(e => e.ParticipantIds.Any(p => memberIds!.Contains(p)));
            if (clientId is { } c4) q = q.Where(e => e.ClientId == c4);
            items.AddRange((await q.ToListAsync(ct))
                .Select(e => new CalendarItem($"event:{e.Id}", CalendarItemKind.Event, e.Title, e.StartUtc, e.EndUtc, e.AllDay, e.Type.ToString(), e.ClientId, e.ProjectId, e.ParticipantIds, $"/calendar/events/{e.Id}", false)));
        }

        return items.OrderBy(i => i.StartUtc).ToList();
    }
}
