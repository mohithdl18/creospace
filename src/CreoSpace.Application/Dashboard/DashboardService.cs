using CreoSpace.Application.Common;
using CreoSpace.Application.Scheduling;
using CreoSpace.Data;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Reviews;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Dashboard;

public sealed record Metric(string Key, string Label, double Value, string? DrillDown);
public sealed record DashboardTask(Guid Id, string Key, string Title, string? ProjectName, string? ClientName, DateOnly? DueDate, string Stage, Priority Priority, bool IsBlocked, bool IsOverdue);
public sealed record DashboardShoot(Guid Id, string Code, string Title, DateTime StartUtc, DateTime EndUtc, string? Location, string? ClientName, ShootStatus Status, IReadOnlyList<string> Crew);
public sealed record MonthlyPoint(string Month, int ShootsCompleted, int TasksCompleted, int DeliverablesApproved);
public sealed record ActivityItem(DateTime AtUtc, string Actor, string Text, string? DeepLink);

public sealed record DashboardData(
    string Role,
    IReadOnlyList<Metric> Metrics,
    IReadOnlyList<DashboardTask> FocusTasks,
    IReadOnlyList<DashboardShoot> Shoots,
    IReadOnlyList<MemberWorkload> Workload,
    IReadOnlyList<MonthlyPoint> Monthly,
    IReadOnlyList<ActivityItem> Activity,
    IReadOnlyList<Projects.ProjectProgress> ProjectHealth);

/// <summary>Every number here comes from a database query; nothing is hard-coded (§7, §35).</summary>
public sealed class DashboardService(AppDbContext db, AccessGuard guard, WorkloadService workload, Projects.ProjectService projects, TimeProvider clock)
{
    public async Task<DashboardData> GetAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var dayStart = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var dayEnd = dayStart.AddDays(1);
        var weekEnd = today.AddDays(7);
        var me = guard.MemberId;
        var tier = guard.Tier;

        var tasks = guard.Tasks();
        var open = tasks.Where(t => t.Stage!.Category != StageCategory.Done);
        var metrics = new List<Metric>();

        if (tier == AccountTier.Creative)
        {
            // One round trip for all of a creative's task figures.
            var since = now.AddDays(-30);
            var c = await tasks.Where(t => t.AssigneeId == me).GroupBy(_ => 1).Select(g => new
            {
                Open = g.Count(t => t.Stage!.Category != StageCategory.Done),
                DueToday = g.Count(t => t.Stage!.Category != StageCategory.Done && t.DueDate == today),
                Overdue = g.Count(t => t.Stage!.Category != StageCategory.Done && t.DueDate < today),
                Revisions = g.Count(t => t.Stage!.Category != StageCategory.Done && t.ApprovalStatus == ApprovalStatus.RevisionRequested),
                InReview = g.Count(t => t.Stage!.Category != StageCategory.Done && t.ApprovalStatus == ApprovalStatus.PendingReview),
                Completed = g.Count(t => t.CompletedAtUtc >= since),
            }).FirstOrDefaultAsync(ct);
            metrics.Add(new("myOpen", "My open tasks", c?.Open ?? 0, "/my-tasks"));
            metrics.Add(new("dueToday", "Due today", c?.DueToday ?? 0, "/my-tasks?due=today"));
            metrics.Add(new("overdue", "Overdue", c?.Overdue ?? 0, "/my-tasks?due=overdue"));
            metrics.Add(new("revisions", "Pending revisions", c?.Revisions ?? 0, "/my-tasks"));
            metrics.Add(new("inReview", "Awaiting review", c?.InReview ?? 0, "/my-tasks"));
            metrics.Add(new("completed30", "Completed (30 days)", c?.Completed ?? 0, "/my-tasks?due=done"));
        }
        else
        {
            if (tier == AccountTier.Owner)
                metrics.Add(new("activeClients", "Active clients", await guard.Clients().CountAsync(c => c.Status == ClientStatus.Active, ct), "/clients"));
            metrics.Add(new("activeProjects", "Active projects", await guard.Projects().CountAsync(p => p.Status == ProjectStatus.Active, ct), "/projects"));
            // One round trip for all task figures.
            var tc = await tasks.GroupBy(_ => 1).Select(g => new
            {
                Pending = g.Count(t => t.Stage!.Category == StageCategory.ToDo || t.Stage.Category == StageCategory.Backlog),
                InProgress = g.Count(t => t.Stage!.Category == StageCategory.InProgress),
                Overdue = g.Count(t => t.Stage!.Category != StageCategory.Done && t.DueDate < today),
                Unassigned = g.Count(t => t.Stage!.Category != StageCategory.Done && t.AssigneeId == null),
                Total = g.Count(t => t.ParentTaskId == null),
                Done = g.Count(t => t.ParentTaskId == null && t.Stage!.Category == StageCategory.Done),
            }).FirstOrDefaultAsync(ct);
            metrics.Add(new("pending", "Pending tasks", tc?.Pending ?? 0, "/backlog"));
            metrics.Add(new("inProgress", "In progress", tc?.InProgress ?? 0, "/board"));
            metrics.Add(new("overdue", "Overdue", tc?.Overdue ?? 0, "/board"));
            metrics.Add(new("unassigned", "Needs allocation", tc?.Unassigned ?? 0, "/board"));
            metrics.Add(new("shootsToday", "Today's shoots", await guard.Shoots().CountAsync(s => s.StartUtc < dayEnd && s.EndUtc > dayStart && s.Status != ShootStatus.Cancelled, ct), "/shoots"));
            metrics.Add(new("editingQueue", "Editing queue", await guard.Edits().CountAsync(e => e.Status != EditingStatus.Delivered && e.Status != EditingStatus.Approved && e.Status != EditingStatus.FinalExport, ct), "/board"));
            metrics.Add(new("pendingApprovals", "Pending approvals", await db.Deliverables.CountAsync(d => d.Status == DeliverableStatus.InReview && tasks.Any(t => t.Id == d.TaskId), ct), null));
            metrics.Add(new("delivered30", "Deliverables approved (30d)", await db.Approvals.CountAsync(a => a.Decision == ApprovalDecision.Approved && a.DecidedAtUtc >= now.AddDays(-30), ct), null));
            var (total, done) = (tc?.Total ?? 0, tc?.Done ?? 0);
            metrics.Add(new("completionRate", "Completion rate %", total == 0 ? 0 : Math.Round(100.0 * done / total, 1), null));
        }

        var focusQuery = tier == AccountTier.Creative ? open.Where(t => t.AssigneeId == me) : open.Where(t => t.DueDate != null && t.DueDate <= weekEnd);
        var focus = await focusQuery
            .OrderBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenByDescending(t => t.Priority)
            .Take(8)
            .Select(t => new DashboardTask(t.Id, t.Key, t.Title, t.Project!.Name, t.Client!.BusinessName, t.DueDate, t.Stage!.Name, t.Priority, t.IsBlocked, t.DueDate < today))
            .ToListAsync(ct);

        var shoots = await guard.Shoots()
            .Where(s => s.EndUtc >= dayStart && s.StartUtc < dayStart.AddDays(7) && s.Status != ShootStatus.Cancelled)
            .OrderBy(s => s.StartUtc).Take(6)
            .Select(s => new DashboardShoot(s.Id, s.Code, s.Title, s.StartUtc, s.EndUtc, s.Location, s.Client!.BusinessName, s.Status,
                s.Crew.Select(c => c.Member!.DisplayName).ToList()))
            .ToListAsync(ct);

        var load = await workload.ForRangeAsync(today, today.AddDays(6), null, tier == AccountTier.Creative ? [me] : null, ct);

        var monthly = new List<MonthlyPoint>();
        if (tier != AccountTier.Creative)
        {
            var since = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-5);
            var shootMonths = await db.Shoots.Where(s => s.CompletedAtUtc >= since).GroupBy(s => new { s.CompletedAtUtc!.Value.Year, s.CompletedAtUtc.Value.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() }).ToListAsync(ct);
            var taskMonths = await tasks.Where(t => t.CompletedAtUtc >= since).GroupBy(t => new { t.CompletedAtUtc!.Value.Year, t.CompletedAtUtc.Value.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() }).ToListAsync(ct);
            var approvalMonths = await db.Approvals.Where(a => a.Decision == ApprovalDecision.Approved && a.DecidedAtUtc >= since)
                .GroupBy(a => new { a.DecidedAtUtc.Year, a.DecidedAtUtc.Month }).Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() }).ToListAsync(ct);
            for (var m = since; m <= now; m = m.AddMonths(1))
                monthly.Add(new MonthlyPoint(m.ToString("MMM"),
                    shootMonths.FirstOrDefault(x => x.Year == m.Year && x.Month == m.Month)?.Count ?? 0,
                    taskMonths.FirstOrDefault(x => x.Year == m.Year && x.Month == m.Month)?.Count ?? 0,
                    approvalMonths.FirstOrDefault(x => x.Year == m.Year && x.Month == m.Month)?.Count ?? 0));
        }

        var visibleTaskIds = tasks.Select(t => t.Id);
        var activity = await db.TaskHistory
            .Where(h => visibleTaskIds.Contains(h.TaskId))
            .OrderByDescending(h => h.AtUtc).Take(10)
            .Join(db.Tasks, h => h.TaskId, t => t.Id, (h, t) => new { h, t.Key, t.Title })
            .GroupJoin(db.Members, x => x.h.ActorMemberId, m => m.Id, (x, ms) => new { x, ms })
            .SelectMany(x => x.ms.DefaultIfEmpty(), (x, m) => new ActivityItem(x.x.h.AtUtc, m != null ? m.DisplayName : "Automation",
                x.x.h.Field == "Created" ? $"created {x.x.Key} · {x.x.Title}" : $"changed {x.x.h.Field.ToLower()} on {x.x.Key}", "/board?task=" + x.x.Key))
            .ToListAsync(ct);

        var activeProjectIds = await guard.Projects().Where(p => p.Status == ProjectStatus.Active).OrderBy(p => p.Deadline).Take(6).Select(p => p.Id).ToListAsync(ct);
        var health = await projects.ProgressAsync(activeProjectIds, ct);

        return new DashboardData(tier.ToString(), metrics, focus, shoots, load.Take(8).ToList(), monthly, activity, health);
    }
}
