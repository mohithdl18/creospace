using CreoSpace.Application.Dashboard;
using CreoSpace.Application.Notifications;
using CreoSpace.Data;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Production;
using CreoSpace.Domain.Tasks;
using Microsoft.EntityFrameworkCore;
using Quartz;

namespace CreoSpace.Api.Jobs;

/// <summary>
/// Every 30 minutes, per workspace (in its time zone). Everything lands on the Notifications screen (and as a phone push
/// when push is set up). Each reminder is sent once per day at most (dedupe keys).
/// <list type="bullet">
/// Every reminder goes to the people it is about AND to all owners and managers (their copy says who it is for).
/// <item>Shoot tomorrow → its cinematographers (from the daily reminder hour, 9 am by default).</item>
/// <item>Shoot starting within the hour → its cinematographers (on every day of a multi-day shoot).</item>
/// <item>Shoot in 2 days with no moodboard link → the person who scheduled it, daily.</item>
/// <item>Shoot done but no footage handed over → its cinematographers, daily.</item>
/// <item>Post date today → everyone on the task and whoever created it.</item>
/// <item>Task due tomorrow / today / overdue → assignee, daily (editing reminders for Post-production cards).</item>
/// <item>Managerial reminder due today → the manager it is for (at the hour, or an hour before its time).</item>
/// </list>
/// </summary>
[DisallowConcurrentExecution]
public sealed class ReminderSweepJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ReminderSweepJob> log) : IJob
{
    public Task Execute(IJobExecutionContext context) => SweepAsync(context.CancellationToken);

    /// <summary>One pass over every workspace (also called directly by the tests with a fixed clock).</summary>
    public async Task SweepAsync(CancellationToken ct)
    {
        List<(Guid Id, string Tz, int Hour)> orgs;
        using (var scope = scopes.CreateScope())
            orgs = await LoadWorkspacesAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), ct);

        foreach (var org in orgs)
        {
            using var scope = scopes.CreateScope();
            try
            {
                scope.ServiceProvider.GetRequiredService<ActorContext>().SetSystem(org.Id);
                await RunAsync(scope.ServiceProvider, org.Tz, org.Hour, ct);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Reminder sweep failed for workspace {Org}", org.Id);
            }
        }
    }

    /// <summary>
    /// Every workspace with its time zone and reminder hour. Workspaces created before December 2026 may have no
    /// reminder hour saved; they get the 9 am default.
    /// </summary>
    public static async Task<List<(Guid Id, string Tz, int Hour)>> LoadWorkspacesAsync(AppDbContext db, CancellationToken ct) =>
        (await db.Organisations.IgnoreQueryFilters().Where(o => !o.IsDeleted)
            .Select(o => new { o.Id, o.TimeZoneId, Hour = (int?)o.Settings.DailyReminderHour }).ToListAsync(ct))
        .Select(o => (o.Id, o.TimeZoneId, Math.Clamp(o.Hour ?? 9, 0, 23))).ToList();

    /// <summary>Active member id for each user id (to reach the person who created a shoot or task).</summary>
    private static async Task<Dictionary<Guid, Guid>> MembersByUserAsync(AppDbContext db, IEnumerable<Guid?> userIds, CancellationToken ct)
    {
        var ids = userIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0) return [];
        return await db.Members.Where(m => m.IsActive && ids.Contains(m.UserId))
            .ToDictionaryAsync(m => m.UserId, m => m.Id, ct);
    }

    private async Task RunAsync(IServiceProvider sp, string tzId, int dailyHour, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var notify = sp.GetRequiredService<NotificationService>();
        var tz = TimeZoneInfo.TryFindSystemTimeZoneById(tzId, out var found) ? found : TimeZoneInfo.Utc;
        var now = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), tz).DateTime;
        var today = DateOnly.FromDateTime(now);
        var tomorrow = today.AddDays(1);
        var daily = now.Hour >= dailyHour;
        var list = new List<NotifyRequest>();
        var managers = await db.Members.Where(m => m.IsActive && m.Tier <= AccountTier.Manager).Select(m => m.Id).ToListAsync(ct);
        var names = await db.Members.Select(m => new { m.Id, m.DisplayName }).ToDictionaryAsync(m => m.Id, m => m.DisplayName, ct);

        // The people a reminder is about, plus every owner/manager. A manager's copy says who it is for.
        void Remind(IEnumerable<Guid> people, NotificationCategory category, string title, string? body, string link, string key, bool priority = false)
        {
            var about = people.Distinct().ToList();
            var forWhom = about.Count == 0 ? "nobody assigned yet" : string.Join(", ", about.Select(p => names.GetValueOrDefault(p, "someone")));
            foreach (var who in about)
                list.Add(new NotifyRequest(who, category, title, body, link, key, IsPriority: priority));
            foreach (var who in managers.Where(m => !about.Contains(m)))
                list.Add(new NotifyRequest(who, category, title, (body is null ? "" : body + " · ") + "for " + forWhom, link, key, IsPriority: priority));
        }

        var inTwoDays = today.AddDays(2);
        var shoots = await db.Shoots.Where(s => s.Status == ShootStatus.Scheduled && s.Date <= inTwoDays && s.EndDate >= today)
            .Select(s => new
            {
                s.Id, s.Key, s.Title, s.Date, s.Days, s.EndDate, s.StartTime, s.Location, s.CinematographerIds, s.CreatedByUserId,
                NoMoodboard = s.MoodboardUrls.Count == 0, Client = s.Client != null ? s.Client.BusinessName : null,
            })
            .ToListAsync(ct);
        var creators = await MembersByUserAsync(db, shoots.Select(s => s.CreatedByUserId), ct);
        foreach (var s in shoots)
        {
            var when = $"{s.Key} · " + Application.Production.ShootService.When(s.Date, s.StartTime, s.Days)
                       + (s.Location is { } l ? $" · {l}" : "") + (s.Client is { } c ? $" · {c}" : "");
            var time = s.StartTime.ToString("h:mm tt").ToLowerInvariant();

            // The day before.
            if (s.Date == tomorrow && daily)
                Remind(s.CinematographerIds, NotificationCategory.Schedule, $"Shoot tomorrow: {s.Title}", when, $"/production?shoot={s.Id}", $"shoot-tomorrow:{s.Id}:{s.Date:yyyyMMdd}");

            // An hour before the call time, on each shoot day.
            if (s.Date <= today && s.EndDate >= today)
            {
                var start = today.ToDateTime(s.StartTime);
                var day = today.DayNumber - s.Date.DayNumber + 1;
                if (start > now && start - now <= TimeSpan.FromHours(1))
                    Remind(s.CinematographerIds, NotificationCategory.Schedule,
                        $"Shoot at {time}: {s.Title}" + (s.Days > 1 ? $" (day {day}/{s.Days})" : ""), when,
                        $"/production?shoot={s.Id}", $"shoot-soon:{s.Id}:{today:yyyyMMdd}{s.StartTime:HHmm}", priority: true);
            }

            // Two days out and still no moodboard.
            if (s.Date == inTwoDays && s.NoMoodboard && daily)
            {
                List<Guid> to = s.CreatedByUserId is { } u && creators.TryGetValue(u, out var m) ? [m] : [];
                Remind(to, NotificationCategory.Schedule, $"Moodboard not attached: {s.Title}",
                    $"Shoot in 2 days · {when}. Add the moodboard link in Production.", $"/production?shoot={s.Id}",
                    $"moodboard-missing:{s.Id}:{s.Date:yyyyMMdd}", priority: true);
            }
        }

        if (daily)
        {
            var noData = await db.Shoots.Where(s => s.Status != ShootStatus.Cancelled && s.EndDate < today && s.DataReceivedAtUtc == null && s.CinematographerIds.Count > 0)
                .Select(s => new { s.Id, s.Key, s.Title, s.EndDate, s.CinematographerIds }).ToListAsync(ct);
            foreach (var s in noData)
                Remind(s.CinematographerIds, NotificationCategory.Data, $"Hand over footage: {s.Title}", $"{s.Key} · shot on {s.EndDate:d MMM} · record the data in Production",
                    $"/production?shoot={s.Id}", $"data-due:{s.Id}:{today:yyyyMMdd}");

            // Post date: everyone on the card, plus whoever created it.
            var posting = await db.Tasks.Where(t => t.PostDate == today && t.CompletedAtUtc == null)
                .Select(t => new { t.Id, t.Key, t.Title, t.Stage, t.AssigneeIds, t.CreatedByUserId }).ToListAsync(ct);
            var taskCreators = await MembersByUserAsync(db, posting.Select(t => t.CreatedByUserId), ct);
            foreach (var t in posting)
            {
                var to = t.AssigneeIds.ToList();
                if (t.CreatedByUserId is { } u && taskCreators.TryGetValue(u, out var m)) to.Add(m);
                Remind(to, NotificationCategory.Deadline, $"Post today: {t.Title}", $"{t.Key} · {TaskStages.Label(t.Stage)} · goes live today",
                    $"/tasks?task={t.Id}", $"post-day:{t.Id}:{today:yyyyMMdd}", priority: true);
            }

            // Shoot cards are covered by the shoot reminders above.
            var due = await db.Tasks.Where(t => t.CompletedAtUtc == null && t.DueDate != null && t.DueDate <= tomorrow
                                                && !(t.ShootId != null && t.Phase == TaskPhase.Production))
                .Select(t => new { t.Id, t.Key, t.Title, t.Phase, t.Stage, Due = t.DueDate!.Value, t.AssigneeIds }).ToListAsync(ct);
            foreach (var t in due)
            {
                var label = t.Due < today ? "Overdue" : t.Due == today ? "Due today" : "Due tomorrow";
                var what = t.Phase == TaskPhase.PostProduction && t.Stage is TaskStage.Assigned or TaskStage.Editing ? "Editing " + label.ToLowerInvariant() : label;
                Remind(t.AssigneeIds, NotificationCategory.Deadline, $"{what}: {t.Title}", $"{t.Key} · {TaskStages.Label(t.Stage)} · due {t.Due:d MMM}",
                    $"/tasks?task={t.Id}", $"due:{t.Id}:{today:yyyyMMdd}", priority: t.Due < today);
            }
        }

        var reminders = await db.Reminders.Where(r => !r.IsDone && r.Date == today)
            .Select(r => new { r.Id, r.Key, r.Title, r.Time, r.Notes, r.MemberId }).ToListAsync(ct);
        foreach (var r in reminders)
        {
            var dueNow = r.Time is { } t ? now >= today.ToDateTime(t).AddHours(-1) : daily;
            if (dueNow)
                Remind([r.MemberId], NotificationCategory.Reminder, $"Reminder: {r.Title}",
                    $"{r.Key} · " + (r.Time is { } tm ? tm.ToString("h:mm tt").ToLowerInvariant() : "Today") + (r.Notes is { } n ? $" · {n}" : ""),
                    $"/calendar?date={today:yyyy-MM-dd}", $"reminder:{r.Id}:{today:yyyyMMdd}");
        }

        if (list.Count > 0) await notify.NotifyAsync(list, ct);
    }
}

/// <summary>
/// Nightly: deleting a file in the app is a soft delete (it can be restored from the database for a while). After the
/// retention period (Storage:DeletedRetentionDays, default 30) this removes the stored bytes for good.
/// </summary>
[DisallowConcurrentExecution]
public sealed class PurgeDeletedFilesJob(IServiceScopeFactory scopes, IConfiguration config, ILogger<PurgeDeletedFilesJob> log) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var ct = context.CancellationToken;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<Infrastructure.IFileStorage>();
        var cutoff = DateTime.UtcNow.AddDays(-config.GetValue("Storage:DeletedRetentionDays", 30));
        var due = await db.Files.IgnoreQueryFilters()
            .Where(f => f.IsDeleted && f.DeletedAtUtc < cutoff && f.Storage == Domain.Operations.StorageKind.Local && f.Location != "")
            .Select(f => new { f.Id, f.Location }).Take(1000).ToListAsync(ct);
        var purged = 0;
        foreach (var f in due)
        {
            try
            {
                await storage.DeleteAsync(f.Location, ct);
                await db.Files.IgnoreQueryFilters().Where(x => x.Id == f.Id).ExecuteUpdateAsync(x => x.SetProperty(a => a.Location, ""), ct);
                purged++;
            }
            catch (Exception ex) { log.LogError(ex, "Could not purge file {File}", f.Id); }
        }
        if (purged > 0) log.LogInformation("Purged {Count} deleted files older than {Cutoff:yyyy-MM-dd}", purged, cutoff);
    }
}
