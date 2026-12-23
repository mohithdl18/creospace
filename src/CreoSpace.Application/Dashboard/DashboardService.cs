using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Production;
using CreoSpace.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Dashboard;

public sealed record StageCount(TaskPhase Phase, TaskStage Stage, string Label, int Count);
public sealed record ShootSummary(Guid Id, string Title, DateOnly Date, TimeOnly StartTime, string? Location, string? ClientName, string? CinematographerName, bool HasData, ShootStatus Status);
public sealed record TaskSummary(Guid Id, string Key, string Title, TaskPhase Phase, string StageLabel, DateOnly? DueDate, string? ClientName, string? AssigneeName);
public sealed record ReminderSummary(Guid Id, string Title, TimeOnly? Time, bool IsDone);

public sealed record DashboardData(
    DateOnly Today,
    int ShootsToday,
    int ShootsThisWeek,
    int TasksDueToday,
    int OverdueTasks,
    int InEditing,
    int InReview,
    int AwaitingData,
    int ActiveClients,
    IReadOnlyList<StageCount> Stages,
    IReadOnlyList<ShootSummary> UpcomingShoots,
    IReadOnlyList<TaskSummary> DueSoon,
    IReadOnlyList<ReminderSummary> RemindersToday);

/// <summary>The Overview screen. Tier 3 sees the same shape, counted over their own work only.</summary>
public sealed class DashboardService(AppDbContext db, AccessGuard guard, TimeProvider clock)
{
    public async Task<DashboardData> GetAsync(CancellationToken ct)
    {
        var tz = await db.Organisations.Where(o => o.Id == guard.OrganisationId).Select(o => o.TimeZoneId).FirstAsync(ct);
        var today = Today(tz, clock);
        var weekEnd = today.AddDays(6);
        var tasks = guard.Tasks();
        var shoots = guard.Shoots().Where(s => s.Status != ShootStatus.Cancelled);

        var stageRows = await tasks.Where(t => t.CompletedAtUtc == null || t.CompletedAtUtc > DateTime.UtcNow.AddDays(-14))
            .GroupBy(t => new { t.Phase, t.Stage }).Select(g => new { g.Key.Phase, g.Key.Stage, Count = g.Count() }).ToListAsync(ct);
        var stages = TaskStages.Production.Concat(TaskStages.PostProduction)
            .Select(s => new StageCount(TaskStages.PhaseOf(s), s, TaskStages.Label(s), stageRows.Where(r => r.Stage == s).Sum(r => r.Count)))
            .ToList();

        var upcoming = await shoots.Where(s => s.Date >= today && s.Status == ShootStatus.Scheduled)
            .OrderBy(s => s.Date).ThenBy(s => s.StartTime).Take(6)
            .Select(s => new ShootSummary(s.Id, s.Title, s.Date, s.StartTime, s.Location, s.Client != null ? s.Client.BusinessName : null,
                s.Cinematographer != null ? s.Cinematographer.DisplayName : null, s.DataReceivedAtUtc != null, s.Status))
            .ToListAsync(ct);

        var mine = guard.Has(Permission.ViewAllWork) ? tasks : tasks.Where(t => t.AssigneeId == guard.MemberId);
        var dueRows = await mine.Where(t => t.CompletedAtUtc == null && t.DueDate != null && t.DueDate <= weekEnd)
            .OrderBy(t => t.DueDate).ThenBy(t => t.Key).Take(8)
            .Select(t => new { t.Id, t.Key, t.Title, t.Phase, t.Stage, t.DueDate, Client = t.Client != null ? t.Client.BusinessName : null, Assignee = t.Assignee != null ? t.Assignee.DisplayName : null })
            .ToListAsync(ct);

        var reminders = await guard.Reminders().Where(r => r.Date == today && r.MemberId == guard.MemberId)
            .OrderBy(r => r.Time).Select(r => new ReminderSummary(r.Id, r.Title, r.Time, r.IsDone)).ToListAsync(ct);

        return new DashboardData(
            today,
            await shoots.CountAsync(s => s.Date == today, ct),
            await shoots.CountAsync(s => s.Date >= today && s.Date <= weekEnd, ct),
            await tasks.CountAsync(t => t.CompletedAtUtc == null && t.DueDate == today, ct),
            await tasks.CountAsync(t => t.CompletedAtUtc == null && t.DueDate < today, ct),
            await tasks.CountAsync(t => t.Stage == TaskStage.Editing, ct),
            await tasks.CountAsync(t => t.Stage == TaskStage.Review, ct),
            await shoots.CountAsync(s => s.Date <= today && s.DataReceivedAtUtc == null && (s.Status == ShootStatus.Shot || s.Date < today), ct),
            guard.Has(Permission.ViewAllClients) ? await db.Clients.CountAsync(c => c.Status == Domain.Clients.ClientStatus.Active, ct) : 0,
            stages,
            upcoming,
            dueRows.Select(t => new TaskSummary(t.Id, t.Key, t.Title, t.Phase, TaskStages.Label(t.Stage), t.DueDate, t.Client, t.Assignee)).ToList(),
            reminders);
    }

    public static DateOnly Today(string timeZoneId, TimeProvider clock)
    {
        var tz = TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var found) ? found : TimeZoneInfo.Utc;
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), tz).DateTime);
    }
}
