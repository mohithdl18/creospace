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
/// <item>Shoot tomorrow → cinematographer, owners and managers (from the daily reminder hour, 9 am by default).</item>
/// <item>Shoot starting within 3 hours → cinematographer.</item>
/// <item>Shoot done but no footage handed over → cinematographer, daily.</item>
/// <item>Task due tomorrow / today / overdue → assignee, daily (editing reminders for Post-production cards).</item>
/// <item>Managerial reminder due today → the manager it is for (at the hour, or an hour before its time).</item>
/// </list>
/// </summary>
[DisallowConcurrentExecution]
public sealed class ReminderSweepJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ReminderSweepJob> log) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var ct = context.CancellationToken;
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

        var shoots = await db.Shoots.Where(s => s.Status == ShootStatus.Scheduled && (s.Date == today || s.Date == tomorrow))
            .Select(s => new { s.Id, s.Title, s.Date, s.StartTime, s.Location, s.CinematographerId, Client = s.Client != null ? s.Client.BusinessName : null })
            .ToListAsync(ct);
        foreach (var s in shoots)
        {
            var when = $"{s.Date:ddd d MMM}, {s.StartTime.ToString("h:mm tt").ToLowerInvariant()}" + (s.Location is { } l ? $" · {l}" : "") + (s.Client is { } c ? $" · {c}" : "");
            if (s.Date == tomorrow && daily)
            {
                foreach (var who in managers.Append(s.CinematographerId ?? Guid.Empty).Where(g => g != Guid.Empty).Distinct())
                    list.Add(new NotifyRequest(who, NotificationCategory.Schedule, $"Shoot tomorrow: {s.Title}", when, $"/production?shoot={s.Id}", $"shoot-tomorrow:{s.Id}:{s.Date:yyyyMMdd}"));
            }
            var start = s.Date.ToDateTime(s.StartTime);
            if (s.Date == today && s.CinematographerId is { } crew && start > now && start - now <= TimeSpan.FromHours(3))
                list.Add(new NotifyRequest(crew, NotificationCategory.Schedule, $"Shoot at {s.StartTime.ToString("h:mm tt").ToLowerInvariant()}: {s.Title}", when,
                    $"/production?shoot={s.Id}", $"shoot-soon:{s.Id}:{s.Date:yyyyMMdd}{s.StartTime:HHmm}", IsPriority: true));
        }

        if (daily)
        {
            var noData = await db.Shoots.Where(s => s.Status != ShootStatus.Cancelled && s.Date < today && s.DataReceivedAtUtc == null && s.CinematographerId != null)
                .Select(s => new { s.Id, s.Title, s.Date, Crew = s.CinematographerId!.Value }).ToListAsync(ct);
            foreach (var s in noData)
                list.Add(new NotifyRequest(s.Crew, NotificationCategory.Data, $"Hand over footage: {s.Title}", $"Shot on {s.Date:d MMM} · record the data in Production",
                    $"/production?shoot={s.Id}", $"data-due:{s.Id}:{today:yyyyMMdd}"));

            // Shoot cards are covered by the shoot reminders above.
            var due = await db.Tasks.Where(t => t.CompletedAtUtc == null && t.AssigneeId != null && t.DueDate != null && t.DueDate <= tomorrow
                                                && !(t.ShootId != null && t.Phase == TaskPhase.Production))
                .Select(t => new { t.Id, t.Key, t.Title, t.Phase, t.Stage, Due = t.DueDate!.Value, Who = t.AssigneeId!.Value }).ToListAsync(ct);
            foreach (var t in due)
            {
                var label = t.Due < today ? "Overdue" : t.Due == today ? "Due today" : "Due tomorrow";
                var what = t.Phase == TaskPhase.PostProduction && t.Stage is TaskStage.Assigned or TaskStage.Editing ? "Editing " + label.ToLowerInvariant() : label;
                list.Add(new NotifyRequest(t.Who, NotificationCategory.Deadline, $"{what}: {t.Title}", $"{t.Key} · {TaskStages.Label(t.Stage)} · due {t.Due:d MMM}",
                    $"/tasks?task={t.Id}", $"due:{t.Id}:{today:yyyyMMdd}", IsPriority: t.Due < today));
            }
        }

        var reminders = await db.Reminders.Where(r => !r.IsDone && r.Date == today)
            .Select(r => new { r.Id, r.Title, r.Time, r.Notes, r.MemberId }).ToListAsync(ct);
        foreach (var r in reminders)
        {
            var dueNow = r.Time is { } t ? now >= today.ToDateTime(t).AddHours(-1) : daily;
            if (dueNow)
                list.Add(new NotifyRequest(r.MemberId, NotificationCategory.Reminder, $"Reminder: {r.Title}",
                    (r.Time is { } tm ? tm.ToString("h:mm tt").ToLowerInvariant() : "Today") + (r.Notes is { } n ? $" · {n}" : ""),
                    $"/calendar?date={today:yyyy-MM-dd}", $"reminder:{r.Id}:{today:yyyyMMdd}"));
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
