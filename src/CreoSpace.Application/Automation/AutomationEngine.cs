using System.Text.Json;
using CreoSpace.Application.Notifications;
using CreoSpace.Application.Tasks;
using CreoSpace.Data;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CreoSpace.Application.Automation;

/// <summary>
/// Trigger → Conditions → Action execution (§20).
/// Guarantees: one execution per (rule, idempotency key) via a unique index; a depth limit stops
/// rule chains from looping; failures are logged and retryable from the execution history.
/// </summary>
public sealed class AutomationEngine(AppDbContext db, IServiceProvider services, TimeProvider clock, ILogger<AutomationEngine> log)
{
    private const int MaxDepth = 3;
    private static readonly AsyncLocal<int> Depth = new();

    private sealed record Params(string? StageName, string? StageCategory, string? TaskType, int? DeadlineDays);

    public Task OnShootCompletedAsync(Shoot shoot, CancellationToken ct) =>
        RunAsync(AutomationTrigger.ShootCompleted, $"shoot-completed:{shoot.Id}", _ => true, async rule =>
        {
            if (rule.Action != AutomationAction.CreateEditingTask) return "unsupported action";
            return await CreateEditingTaskAsync(shoot, Read(rule.ActionParamsJson), ct);
        }, ct);

    public Task OnTaskEnteredStageAsync(WorkTask task, WorkflowStage stage, CancellationToken ct) =>
        RunAsync(AutomationTrigger.TaskEnteredStage, $"stage:{task.Id}:{stage.Id}:{task.Version}", rule =>
        {
            var p = Read(rule.ConditionsJson);
            return (p.StageName is null || string.Equals(p.StageName, stage.Name, StringComparison.OrdinalIgnoreCase))
                   && (p.StageCategory is null || string.Equals(p.StageCategory, stage.Category.ToString(), StringComparison.OrdinalIgnoreCase));
        }, async rule =>
        {
            switch (rule.Action)
            {
                case AutomationAction.NotifyProjectManager:
                    var pm = await db.Projects.Where(p => p.Id == task.ProjectId).Select(p => p.ProjectManagerId).FirstOrDefaultAsync(ct);
                    if (pm is null) return "no project manager";
                    await Notifier.NotifyAsync(new NotifyRequest(pm.Value, NotificationCategory.Review,
                        $"{task.Key} is ready for review", task.Title, $"/tasks/{task.Key}", $"review:{task.Id}:{task.Version}"), ct);
                    return "notified project manager";
                case AutomationAction.NotifyAssignee when task.AssigneeId is { } a:
                    await Notifier.NotifyAsync(new NotifyRequest(a, NotificationCategory.Assignment,
                        $"{task.Key} moved to {stage.Name}", task.Title, $"/tasks/{task.Key}", $"stage:{task.Id}:{task.Version}:{a}"), ct);
                    return "notified assignee";
                default:
                    return "no-op";
            }
        }, ct);

    public Task OnRevisionRequestedAsync(WorkTask task, string? note, int versionNumber, CancellationToken ct) =>
        RunAsync(AutomationTrigger.RevisionRequested, $"revision:{task.Id}:{versionNumber}", _ => true, async rule =>
        {
            if (rule.Action != AutomationAction.NotifyAssignee || task.AssigneeId is not { } a) return "no-op";
            await Notifier.NotifyAsync(new NotifyRequest(a, NotificationCategory.Review,
                $"Revisions requested on {task.Key}", note, $"/tasks/{task.Key}", $"revision:{task.Id}:{versionNumber}:{a}", IsPriority: true), ct);
            return "notified assignee";
        }, ct);

    public Task OnDeliverableApprovedAsync(WorkTask task, Guid versionId, CancellationToken ct) =>
        RunAsync(AutomationTrigger.DeliverableApproved, $"approved:{versionId}", _ => true, async rule =>
        {
            if (rule.Action != AutomationAction.MoveToStage) return "no-op";
            var target = Read(rule.ActionParamsJson).StageName;
            var wfId = await db.Projects.Where(p => p.Id == task.ProjectId).Select(p => p.WorkflowId).FirstAsync(ct);
            var stage = await db.WorkflowStages.FirstOrDefaultAsync(s => s.WorkflowId == wfId && s.Name == target, ct);
            if (stage is null) return $"stage '{target}' not in this workflow";
            var fresh = await db.Tasks.Include(t => t.Stage).FirstAsync(t => t.Id == task.Id, ct);
            if (fresh.StageId == stage.Id) return "already there";
            db.TaskHistory.Add(new TaskHistory { TaskId = fresh.Id, Field = "Stage", OldValue = fresh.Stage!.Name, NewValue = stage.Name, AtUtc = Now });
            fresh.StageId = stage.Id;
            if (stage.Category == StageCategory.Done) fresh.CompletedAtUtc ??= Now;
            await db.SaveChangesAsync(ct);
            return $"moved {fresh.Key} to {stage.Name}";
        }, ct);

    /// <summary>Hourly: blocked-task escalation and scheduled summaries, per the workspace's enabled rules.</summary>
    public async Task RunRuleSweepAsync(Guid organisationId, CancellationToken ct)
    {
        using var _ = db.Actor.RunAsSystem(organisationId);
        var org = await db.Organisations.FirstAsync(o => o.Id == organisationId, ct);
        var tz = TimeZoneInfo.TryFindSystemTimeZoneById(org.TimeZoneId, out var z) ? z : TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTimeFromUtc(Now, tz);

        foreach (var rule in await db.AutomationRules.Where(r => r.IsEnabled && r.Trigger == AutomationTrigger.TaskBlockedFor).ToListAsync(ct))
        {
            var hours = JsonNumber(rule.ConditionsJson, "hours") ?? 24;
            var since = Now.AddHours(-hours);
            var blocked = await db.Tasks.Where(t => t.IsBlocked && t.BlockedAtUtc != null && t.BlockedAtUtc <= since)
                .Select(t => new { t.Id, t.Key, t.Title, t.BlockedAtUtc, t.BlockedReason, Pm = t.Project!.ProjectManagerId }).ToListAsync(ct);
            foreach (var t in blocked)
            {
                await RunAsync(AutomationTrigger.TaskBlockedFor, $"blocked:{t.Id}:{t.BlockedAtUtc:yyyyMMddHHmm}", r => r.Id == rule.Id, async _ =>
                {
                    var owners = await db.Members.Where(m => m.Tier == AccountTier.Owner && m.IsActive).Select(m => m.Id).ToListAsync(ct);
                    var to = owners.Concat(t.Pm is { } pm ? [pm] : []).Distinct();
                    await Notifier.NotifyAsync(to.Select(m => new NotifyRequest(m, NotificationCategory.Assignment, $"Escalation: {t.Key} blocked for {hours:0}h+",
                        t.BlockedReason ?? t.Title, $"/tasks/{t.Key}", $"escalate:{t.Id}:{t.BlockedAtUtc:yyyyMMddHHmm}:{m}", IsPriority: true)), ct);
                    return $"escalated {t.Key}";
                }, ct);
            }
        }

        foreach (var rule in await db.AutomationRules.Where(r => r.IsEnabled && r.Trigger == AutomationTrigger.Schedule && r.Action == AutomationAction.SendSummary).ToListAsync(ct))
        {
            var hour = (int)(JsonNumber(rule.ConditionsJson, "hour") ?? 9);
            var day = JsonString(rule.ConditionsJson, "dayOfWeek") ?? "Monday";
            if (local.Hour != hour || (day != "Every day" && !string.Equals(day, local.DayOfWeek.ToString(), StringComparison.OrdinalIgnoreCase))) continue;
            await RunAsync(AutomationTrigger.Schedule, $"summary:{local:yyyyMMddHH}", r => r.Id == rule.Id, _ => SendSummaryAsync(org.Name, ct), ct);
        }
    }

    private async Task<string?> SendSummaryAsync(string orgName, CancellationToken ct)
    {
        var weekAgo = Now.AddDays(-7);
        var today = DateOnly.FromDateTime(Now);
        var shootsDone = await db.Shoots.CountAsync(s => s.CompletedAtUtc >= weekAgo, ct);
        var shootsNext = await db.Shoots.CountAsync(s => s.StartUtc >= Now && s.StartUtc < Now.AddDays(7) && s.Status != ShootStatus.Cancelled, ct);
        var tasksDone = await db.Tasks.CountAsync(t => t.CompletedAtUtc >= weekAgo, ct);
        var overdue = await db.Tasks.CountAsync(t => t.DueDate < today && t.Stage!.Category != StageCategory.Done, ct);
        var approvals = await db.Approvals.CountAsync(a => a.Decision == Domain.Reviews.ApprovalDecision.Approved && a.DecidedAtUtc >= weekAgo, ct);
        var inReview = await db.Deliverables.CountAsync(d => d.Status == Domain.Reviews.DeliverableStatus.InReview, ct);
        var recipients = await db.Members.Where(m => m.IsActive && m.Tier != AccountTier.Creative).Select(m => m.Email).ToListAsync(ct);
        var html = $"""
            <h2>{System.Net.WebUtility.HtmlEncode(orgName)} · weekly production summary</h2>
            <ul>
              <li>Shoots completed (last 7 days): <b>{shootsDone}</b></li>
              <li>Shoots booked (next 7 days): <b>{shootsNext}</b></li>
              <li>Tasks completed: <b>{tasksDone}</b></li>
              <li>Deliverables approved: <b>{approvals}</b> · waiting for review: <b>{inReview}</b></li>
              <li>Overdue tasks: <b>{overdue}</b></li>
            </ul>
            """;
        var email = services.GetRequiredService<Common.IEmailSender>();
        foreach (var to in recipients) await email.SendAsync(to, $"{orgName}: weekly production summary", html, ct);
        return $"sent to {recipients.Count}";
    }

    private static double? JsonNumber(string json, string key)
    {
        try { return JsonDocument.Parse(json).RootElement.TryGetProperty(key, out var v) && v.TryGetDouble(out var d) ? d : null; }
        catch (JsonException) { return null; }
    }

    private static string? JsonString(string json, string key)
    {
        try { return JsonDocument.Parse(json).RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null; }
        catch (JsonException) { return null; }
    }

    public async Task OnSubtaskCompletedAsync(Guid parentId, CancellationToken ct)
    {
        var allDone = !await db.Tasks.AnyAsync(t => t.ParentTaskId == parentId && t.Stage!.Category != StageCategory.Done, ct);
        if (!allDone) return;
        await RunAsync(AutomationTrigger.AllSubtasksCompleted, $"subtasks-done:{parentId}", _ => true, async rule =>
        {
            if (rule.Action != AutomationAction.CompleteParentTask) return "no-op";
            var parent = await db.Tasks.Include(t => t.Stage).FirstOrDefaultAsync(t => t.Id == parentId, ct);
            if (parent is null || parent.Stage!.Category == StageCategory.Done) return "already done";
            var wfId = await db.Projects.Where(p => p.Id == parent.ProjectId).Select(p => p.WorkflowId).FirstAsync(ct);
            var done = await db.WorkflowStages.Where(s => s.WorkflowId == wfId && s.Category == StageCategory.Done && !s.IsApprovalStage)
                .OrderBy(s => s.Order).FirstOrDefaultAsync(ct);
            if (done is null) return "no done stage";
            db.TaskHistory.Add(new TaskHistory { TaskId = parent.Id, Field = "Stage", OldValue = parent.Stage.Name, NewValue = done.Name, AtUtc = Now });
            parent.StageId = done.Id;
            parent.CompletedAtUtc = Now;
            await db.SaveChangesAsync(ct);
            return $"moved {parent.Key} to {done.Name}";
        }, ct);
    }

    /// <summary>Scheduled sweep (Quartz): deadline reminders and overdue escalations, deduplicated per task per day.</summary>
    public async Task RunDeadlineSweepAsync(Guid organisationId, CancellationToken ct)
    {
        using var _ = db.Actor.RunAsSystem(organisationId);
        var today = DateOnly.FromDateTime(Now);
        var tomorrow = today.AddDays(1);

        var due = await db.Tasks
            .Where(t => t.AssigneeId != null && t.DueDate != null && t.DueDate <= tomorrow && t.Stage!.Category != StageCategory.Done)
            .Select(t => new { t.Id, t.Key, t.Title, t.AssigneeId, t.DueDate, Pm = t.Project!.ProjectManagerId })
            .ToListAsync(ct);

        var requests = new List<NotifyRequest>();
        foreach (var t in due)
        {
            if (t.DueDate < today)
            {
                requests.Add(new(t.AssigneeId!.Value, NotificationCategory.Deadline, $"{t.Key} is overdue", t.Title, $"/tasks/{t.Key}", $"overdue:{t.Id}:{today:yyyyMMdd}", true));
                if (t.Pm is { } pm)
                    requests.Add(new(pm, NotificationCategory.Deadline, $"{t.Key} is overdue", t.Title, $"/tasks/{t.Key}", $"overdue-pm:{t.Id}:{today:yyyyMMdd}"));
            }
            else
            {
                requests.Add(new(t.AssigneeId!.Value, NotificationCategory.Deadline, $"{t.Key} is due {(t.DueDate == today ? "today" : "tomorrow")}",
                    t.Title, $"/tasks/{t.Key}", $"due:{t.Id}:{t.DueDate:yyyyMMdd}"));
            }
        }

        // Shoot reminders: crew get a reminder for shoots starting in the next 24 hours.
        var horizon = Now.AddHours(24);
        var shoots = await db.Shoots
            .Where(s => s.StartUtc > Now && s.StartUtc <= horizon && (s.Status == ShootStatus.Confirmed || s.Status == ShootStatus.Scheduled))
            .Select(s => new { s.Id, s.Code, s.Title, s.StartUtc, s.Location, Crew = s.Crew.Select(c => c.MemberId).ToList() })
            .ToListAsync(ct);
        foreach (var s in shoots)
            foreach (var m in s.Crew)
                requests.Add(new(m, NotificationCategory.Schedule, $"Shoot tomorrow: {s.Title}", s.Location, $"/shoots/{s.Id}", $"shoot-reminder:{s.Id}:{m}"));

        await Notifier.NotifyAsync(requests, ct);
    }

    private async Task<string> CreateEditingTaskAsync(Shoot shoot, Params p, CancellationToken ct)
    {
        var sourceKey = $"shoot:{shoot.Id}";
        if (await db.EditingAssignments.AnyAsync(e => e.SourceKey == sourceKey, ct)) return "editing task already exists";
        if (shoot.ProjectId is not { } projectId) return "shoot has no project";

        var project = await db.Projects.FirstAsync(pr => pr.Id == projectId, ct);
        var stageId = p.StageName is null ? null
            : await db.WorkflowStages.Where(s => s.WorkflowId == project.WorkflowId && s.Name == p.StageName).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        var typeId = p.TaskType is null ? null
            : await db.TaskTypes.Where(t => t.Name == p.TaskType).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        var deadline = DateOnly.FromDateTime((shoot.CompletedAtUtc ?? Now).AddDays(p.DeadlineDays ?? 3));

        var taskService = services.GetRequiredService<TaskService>();
        var task = await taskService.CreateCoreAsync(project, new CreateTaskInput(
            projectId, $"Edit: {shoot.Title}", $"Post-production for shoot {shoot.Code}.", typeId, stageId,
            AssigneeId: null, ParentTaskId: shoot.TaskId, EpicId: null, SprintId: null, Priority.High,
            StartDate: DateOnly.FromDateTime(Now), DueDate: deadline, EstimatedHours: null, StoryPoints: null, Labels: ["post-production"], Checklist: null), ct);

        var count = await db.EditingAssignments.IgnoreQueryFilters().CountAsync(e => e.OrganisationId == shoot.OrganisationId, ct);
        db.EditingAssignments.Add(new EditingAssignment
        {
            Code = $"ED-{count + 1:000}",
            TaskId = task.Id,
            ShootId = shoot.Id,
            DeliverableTitle = shoot.Title,
            DeadlineUtc = deadline.ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc),
            SourceKey = sourceKey,
        });
        await db.SaveChangesAsync(ct);

        if (project.ProjectManagerId is { } pm)
            await Notifier.NotifyAsync(new NotifyRequest(pm, NotificationCategory.Schedule, $"Assign an editor: {task.Key}",
                $"Shoot '{shoot.Title}' is complete. An editing task was created.", $"/tasks/{task.Key}", $"edit-created:{task.Id}", true), ct);
        return $"created {task.Key}";
    }

    private async Task RunAsync(AutomationTrigger trigger, string key, Func<AutomationRule, bool> condition, Func<AutomationRule, Task<string?>> action, CancellationToken ct)
    {
        if (db.Actor.OrganisationId is not { } orgId) return;
        var rules = await db.AutomationRules.Where(r => r.IsEnabled && r.Trigger == trigger).ToListAsync(ct);

        foreach (var rule in rules)
        {
            if (!condition(rule)) continue;
            if (await db.AutomationLogs.AnyAsync(l => l.RuleId == rule.Id && l.IdempotencyKey == key, ct)) continue;

            var entry = new AutomationExecutionLog { RuleId = rule.Id, IdempotencyKey = key, Depth = Depth.Value, RanAtUtc = Now };
            if (Depth.Value >= MaxDepth)
            {
                entry.Status = AutomationRunStatus.Skipped;
                entry.Error = "Stopped: automation chain exceeded the maximum depth (loop protection).";
            }
            else
            {
                Depth.Value++;
                try
                {
                    using (db.Actor.RunAsSystem(orgId))
                        entry.ResultJson = JsonSerializer.Serialize(await action(rule));
                    entry.Status = AutomationRunStatus.Succeeded;
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "Automation rule {Rule} failed for {Key}", rule.Id, key);
                    entry.Status = AutomationRunStatus.Failed;
                    entry.Error = ex.Message;
                    DetachFailedChanges();
                }
                finally
                {
                    Depth.Value--;
                }
            }

            using (db.Actor.RunAsSystem(orgId))
            {
                db.AutomationLogs.Add(entry);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    db.Entry(entry).State = Microsoft.EntityFrameworkCore.EntityState.Detached; // ran concurrently elsewhere
                }
            }
        }
    }

    /// <summary>Retry a failed execution from the history screen.</summary>
    public async Task RetryAsync(Guid logId, CancellationToken ct)
    {
        var entry = await db.AutomationLogs.FirstOrDefaultAsync(l => l.Id == logId, ct)
                    ?? throw new Domain.Common.NotFoundException("Automation run", logId);
        if (entry.Status != AutomationRunStatus.Failed) throw new Domain.Common.ValidationException("Only failed runs can be retried.");
        var rule = await db.AutomationRules.FirstAsync(r => r.Id == entry.RuleId, ct);
        if (entry.Attempt >= rule.MaxRetries) throw new Domain.Common.ValidationException("Retry limit reached for this run.");

        // Remove the failed log so the idempotency check lets the trigger run again.
        entry.IdempotencyKey += $":failed:{entry.Attempt}";
        await db.SaveChangesAsync(ct);

        var key = entry.IdempotencyKey.Split(":failed:")[0];
        if (rule.Trigger == AutomationTrigger.ShootCompleted && key.StartsWith("shoot-completed:") &&
            Guid.TryParse(key["shoot-completed:".Length..], out var shootId))
        {
            var shoot = await db.Shoots.FirstAsync(s => s.Id == shootId, ct);
            await OnShootCompletedAsync(shoot, ct);
        }
        else if (rule.Trigger == AutomationTrigger.DeliverableApproved && key.StartsWith("approved:") && Guid.TryParse(key["approved:".Length..], out var versionId))
        {
            var taskId = await db.DeliverableVersions.Where(v => v.Id == versionId)
                .Join(db.Deliverables, v => v.DeliverableId, d => d.Id, (v, d) => d.TaskId).FirstAsync(ct);
            await OnDeliverableApprovedAsync(await db.Tasks.FirstAsync(t => t.Id == taskId, ct), versionId, ct);
        }
        else
        {
            throw new Domain.Common.ValidationException("This trigger type is re-run automatically on the next event or sweep.");
        }
    }

    private void DetachFailedChanges()
    {
        foreach (var e in db.ChangeTracker.Entries().Where(e => e.State is Microsoft.EntityFrameworkCore.EntityState.Added or Microsoft.EntityFrameworkCore.EntityState.Modified).ToList())
            e.State = e.State == Microsoft.EntityFrameworkCore.EntityState.Added ? Microsoft.EntityFrameworkCore.EntityState.Detached : Microsoft.EntityFrameworkCore.EntityState.Unchanged;
    }

    private NotificationService Notifier => services.GetRequiredService<NotificationService>();

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
    private static Params Read(string json) => JsonSerializer.Deserialize<Params>(string.IsNullOrWhiteSpace(json) ? "{}" : json, JsonOpts) ?? new(null, null, null, null);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
}
