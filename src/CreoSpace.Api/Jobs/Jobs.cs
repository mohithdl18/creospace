using CreoSpace.Application.Automation;
using CreoSpace.Data;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;
using Quartz;

namespace CreoSpace.Api.Jobs;

/// <summary>Hourly: deadline reminders, overdue escalation, shoot reminders, per organisation.</summary>
[DisallowConcurrentExecution]
public sealed class DeadlineSweepJob(IServiceScopeFactory scopes, ILogger<DeadlineSweepJob> log) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        List<Guid> orgIds;
        using (var scope = scopes.CreateScope())
            orgIds = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organisations.Select(o => o.Id).ToListAsync(context.CancellationToken);

        foreach (var orgId in orgIds)
        {
            using var scope = scopes.CreateScope();
            try
            {
                scope.ServiceProvider.GetRequiredService<ActorContext>().SetSystem(orgId);
                var engine = scope.ServiceProvider.GetRequiredService<AutomationEngine>();
                await engine.RunDeadlineSweepAsync(orgId, context.CancellationToken);
                await engine.RunRuleSweepAsync(orgId, context.CancellationToken);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Deadline sweep failed for organisation {Org}", orgId);
            }
        }
    }
}

/// <summary>
/// Daily: for completed recurring tasks, create the next occurrence once. Supported rules: FREQ=DAILY|WEEKLY|MONTHLY;INTERVAL=n.
/// The successor records its origin in a label so a re-run never duplicates it.
/// </summary>
[DisallowConcurrentExecution]
public sealed class RecurringTaskJob(IServiceScopeFactory scopes, ILogger<RecurringTaskJob> log) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var ct = context.CancellationToken;
        List<Guid> orgIds;
        using (var scope = scopes.CreateScope())
            orgIds = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organisations.Select(o => o.Id).ToListAsync(ct);

        foreach (var orgId in orgIds)
        {
            using var scope = scopes.CreateScope();
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<ActorContext>().SetSystem(orgId);
            var db = sp.GetRequiredService<AppDbContext>();
            var tasks = sp.GetRequiredService<Application.Tasks.TaskService>();

            var due = await db.Tasks.Include(t => t.Project).Include(t => t.Checklist)
                .Where(t => t.Recurrence != null && t.Stage!.Category == StageCategory.Done)
                .ToListAsync(ct);
            foreach (var t in due)
            {
                var marker = $"recur-from:{t.Key}";
                if (await db.Tasks.AnyAsync(x => x.Labels.Contains(marker), ct)) continue;
                try
                {
                    var (start, dueDate) = Next(t.Recurrence!, t.StartDate, t.DueDate);
                    await tasks.CreateCoreAsync(t.Project!, new Application.Tasks.CreateTaskInput(
                        t.ProjectId, t.Title, t.Description, t.TaskTypeId, null, t.AssigneeId, t.ParentTaskId, t.EpicId, null, t.Priority,
                        start, dueDate, t.EstimatedHours, t.StoryPoints, t.Labels.Append(marker).ToList(), t.Checklist.OrderBy(c => c.Order).Select(c => c.Text).ToList()), ct);
                    var created = await db.Tasks.OrderByDescending(x => x.CreatedAtUtc).FirstAsync(x => x.Labels.Contains(marker), ct);
                    created.Recurrence = t.Recurrence;
                    t.Recurrence = null; // the chain continues from the new task
                    await db.SaveChangesAsync(ct);
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "Could not create next occurrence of {Task}", t.Key);
                }
            }
        }
    }

    public static (DateOnly? Start, DateOnly? Due) Next(string rule, DateOnly? start, DateOnly? due)
    {
        var parts = rule.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim().ToUpperInvariant(), p => p[1].Trim().ToUpperInvariant());
        var interval = parts.TryGetValue("INTERVAL", out var i) && int.TryParse(i, out var n) && n > 0 ? n : 1;
        Func<DateOnly, DateOnly> step = parts.GetValueOrDefault("FREQ") switch
        {
            "DAILY" => d => d.AddDays(interval),
            "WEEKLY" => d => d.AddDays(7 * interval),
            "MONTHLY" => d => d.AddMonths(interval),
            _ => throw new FormatException($"Unsupported recurrence '{rule}'."),
        };
        return (start is { } s ? step(s) : null, due is { } d ? step(d) : null);
    }
}

/// <summary>Nightly burndown snapshot for every active sprint.</summary>
[DisallowConcurrentExecution]
public sealed class SprintSnapshotJob(IServiceScopeFactory scopes, ILogger<SprintSnapshotJob> log) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var ct = context.CancellationToken;
        List<Guid> orgIds;
        using (var scope = scopes.CreateScope())
            orgIds = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organisations.Select(o => o.Id).ToListAsync(ct);

        foreach (var orgId in orgIds)
        {
            using var scope = scopes.CreateScope();
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<ActorContext>().SetSystem(orgId);
            var db = sp.GetRequiredService<AppDbContext>();
            var sprints = sp.GetRequiredService<Application.Projects.SprintService>();
            foreach (var sprint in await db.Sprints.Where(s => s.State == SprintState.Active).ToListAsync(ct))
            {
                try { await sprints.SnapshotAsync(sprint, ct); }
                catch (Exception ex) { log.LogError(ex, "Snapshot failed for sprint {Sprint}", sprint.Id); }
            }
        }
    }
}

/// <summary>Nightly open-task counts per stage, for the cumulative flow diagram.</summary>
[DisallowConcurrentExecution]
public sealed class StageSnapshotJob(IServiceScopeFactory scopes, ILogger<StageSnapshotJob> log) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var ct = context.CancellationToken;
        List<Guid> orgIds;
        using (var scope = scopes.CreateScope())
            orgIds = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organisations.Select(o => o.Id).ToListAsync(ct);
        foreach (var orgId in orgIds)
        {
            using var scope = scopes.CreateScope();
            try
            {
                scope.ServiceProvider.GetRequiredService<ActorContext>().SetSystem(orgId);
                await scope.ServiceProvider.GetRequiredService<Application.Reports.ReportService>().SnapshotStagesAsync(ct);
            }
            catch (Exception ex) { log.LogError(ex, "Stage snapshot failed for organisation {Org}", orgId); }
        }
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
