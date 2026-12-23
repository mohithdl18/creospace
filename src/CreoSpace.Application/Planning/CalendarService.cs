using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Production;
using CreoSpace.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Planning;

/// <summary>The three calendar colours.</summary>
public enum CalendarCategory
{
    Production,
    PostProduction,
    Managerial,
}

public enum CalendarItemKind
{
    Shoot,
    Task,
    Reminder,
}

/// <summary>One entry on the calendar. Shoots and Production cards are Production; Post-production cards are Post-production; reminders are Managerial.</summary>
public sealed record CalendarItem(
    CalendarItemKind Kind,
    Guid Id,
    string Title,
    DateOnly Date,
    TimeOnly? Time,
    TimeOnly? EndTime,
    CalendarCategory Category,
    string? ClientName,
    Guid? PersonId,
    string? PersonName,
    string? Status,
    bool IsDone,
    string? Location,
    string DeepLink);

public sealed class CalendarService(AccessGuard guard)
{
    public async Task<IReadOnlyList<CalendarItem>> FeedAsync(DateOnly from, DateOnly to, bool mineOnly, CancellationToken ct)
    {
        if (to < from) throw new ValidationException("The end date is before the start date.");
        if (to.DayNumber - from.DayNumber > 120) throw new ValidationException("Ask for at most 120 days at a time.");
        var me = guard.MemberId;

        var shoots = guard.Shoots().Where(s => s.Date >= from && s.Date <= to && s.Status != ShootStatus.Cancelled);
        if (mineOnly) shoots = shoots.Where(s => s.CinematographerId == me);
        var shootItems = await shoots.Select(s => new CalendarItem(CalendarItemKind.Shoot, s.Id, s.Title, s.Date, s.StartTime, s.EndTime,
            CalendarCategory.Production, s.Client != null ? s.Client.BusinessName : null, s.CinematographerId,
            s.Cinematographer != null ? s.Cinematographer.DisplayName : null, s.Status.ToString(), s.Status == ShootStatus.Shot,
            s.Location, "/production?shoot=" + s.Id)).ToListAsync(ct);

        // Shoot cards are already shown as the shoot itself.
        var tasks = guard.Tasks().Where(t => t.DueDate != null && t.DueDate >= from && t.DueDate <= to && t.ShootId == null);
        if (mineOnly) tasks = tasks.Where(t => t.AssigneeId == me);
        var taskRows = await tasks.Select(t => new
        {
            t.Id, t.Key, t.Title, Date = t.DueDate!.Value, t.Phase, t.Stage, t.CompletedAtUtc,
            Client = t.Client != null ? t.Client.BusinessName : null, t.AssigneeId,
            Assignee = t.Assignee != null ? t.Assignee.DisplayName : null,
        }).ToListAsync(ct);
        var taskItems = taskRows.Select(t => new CalendarItem(CalendarItemKind.Task, t.Id, t.Title, t.Date, null, null,
            t.Phase == TaskPhase.Production ? CalendarCategory.Production : CalendarCategory.PostProduction,
            t.Client, t.AssigneeId, t.Assignee, TaskStages.Label(t.Stage), t.CompletedAtUtc != null, null, "/tasks?task=" + t.Id));

        var reminders = guard.Reminders().Where(r => r.Date >= from && r.Date <= to);
        if (mineOnly) reminders = reminders.Where(r => r.MemberId == me);
        var reminderItems = await reminders.Select(r => new CalendarItem(CalendarItemKind.Reminder, r.Id, r.Title, r.Date, r.Time, null,
            CalendarCategory.Managerial, r.Client != null ? r.Client.BusinessName : null, r.MemberId,
            r.Member != null ? r.Member.DisplayName : null, r.Notes, r.IsDone, null, "/calendar?date=" + r.Date.ToString("yyyy-MM-dd"))).ToListAsync(ct);

        return shootItems.Concat(taskItems).Concat(reminderItems)
            .OrderBy(i => i.Date).ThenBy(i => i.Time ?? TimeOnly.MaxValue).ThenBy(i => i.Category).ThenBy(i => i.Title)
            .ToList();
    }
}
