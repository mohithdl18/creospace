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

public sealed class CalendarService(AppDbContext db, AccessGuard guard)
{
    public async Task<IReadOnlyList<CalendarItem>> FeedAsync(DateOnly from, DateOnly to, bool mineOnly, CancellationToken ct)
    {
        if (to < from) throw new ValidationException("The end date is before the start date.");
        if (to.DayNumber - from.DayNumber > 120) throw new ValidationException("Ask for at most 120 days at a time.");
        var me = guard.MemberId;

        var names = await db.Members.IgnoreQueryFilters().Where(m => m.OrganisationId == guard.OrganisationId)
            .Select(m => new { m.Id, m.DisplayName }).ToDictionaryAsync(m => m.Id, m => m.DisplayName, ct);
        string? NamesOf(List<Guid> ids) => ids.Count == 0 ? null : string.Join(", ", ids.Select(i => names.GetValueOrDefault(i, "Someone")));
        Guid? PersonFor(List<Guid> ids) => ids.Contains(me) ? me : ids.Count > 0 ? ids[0] : null;

        // A multi-day shoot appears on each of its days.
        var shoots = guard.Shoots().Where(s => s.Date <= to && s.EndDate >= from && s.Status != ShootStatus.Cancelled);
        if (mineOnly) shoots = shoots.Where(s => s.CinematographerIds.Contains(me));
        var shootRows = await shoots.Select(s => new
        {
            s.Id, s.Key, s.Title, s.Date, s.Days, s.StartTime, s.Status, s.Location, s.CinematographerIds,
            Client = s.Client != null ? s.Client.BusinessName : null,
        }).ToListAsync(ct);
        var shootItems = shootRows.SelectMany(s => Enumerable.Range(0, s.Days).Select(i => (s, day: s.Date.AddDays(i), i)))
            .Where(x => x.day >= from && x.day <= to)
            .Select(x => new CalendarItem(CalendarItemKind.Shoot, x.s.Id,
                $"{x.s.Key} {x.s.Title}" + (x.s.Days > 1 ? $" · day {x.i + 1}/{x.s.Days}" : ""), x.day, x.s.StartTime, null,
                CalendarCategory.Production, x.s.Client, PersonFor(x.s.CinematographerIds), NamesOf(x.s.CinematographerIds),
                x.s.Status.ToString(), x.s.Status == ShootStatus.Shot, x.s.Location, "/production?shoot=" + x.s.Id))
            .ToList();

        // Shoot cards are already shown as the shoot itself.
        var tasks = guard.Tasks().Where(t => t.DueDate != null && t.DueDate >= from && t.DueDate <= to && t.ShootId == null);
        if (mineOnly) tasks = tasks.Where(t => t.AssigneeIds.Contains(me));
        var taskRows = await tasks.Select(t => new
        {
            t.Id, t.Key, t.Title, Date = t.DueDate!.Value, t.Phase, t.Stage, t.CompletedAtUtc,
            Client = t.Client != null ? t.Client.BusinessName : null, t.AssigneeIds,
        }).ToListAsync(ct);
        var taskItems = taskRows.Select(t => new CalendarItem(CalendarItemKind.Task, t.Id, t.Key + " " + t.Title, t.Date, null, null,
            t.Phase == TaskPhase.Production ? CalendarCategory.Production : CalendarCategory.PostProduction,
            t.Client, PersonFor(t.AssigneeIds), NamesOf(t.AssigneeIds), TaskStages.Label(t.Stage), t.CompletedAtUtc != null, null, "/tasks?task=" + t.Id));

        var reminders = guard.Reminders().Where(r => r.Date >= from && r.Date <= to);
        if (mineOnly) reminders = reminders.Where(r => r.MemberId == me);
        var reminderItems = await reminders.Select(r => new CalendarItem(CalendarItemKind.Reminder, r.Id, r.Key + " " + r.Title, r.Date, r.Time, null,
            CalendarCategory.Managerial, r.Client != null ? r.Client.BusinessName : null, r.MemberId,
            r.Member != null ? r.Member.DisplayName : null, r.Notes, r.IsDone, null, "/calendar?date=" + r.Date.ToString("yyyy-MM-dd"))).ToListAsync(ct);

        return shootItems.Concat(taskItems).Concat(reminderItems)
            .OrderBy(i => i.Date).ThenBy(i => i.Time ?? TimeOnly.MaxValue).ThenBy(i => i.Category).ThenBy(i => i.Title)
            .ToList();
    }
}
