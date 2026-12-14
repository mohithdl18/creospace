using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Reviews;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Reports;

public sealed record ReportFilter(DateOnly From, DateOnly To, Guid? ClientId, Guid? ProjectId, Guid? MemberId, Guid? DepartmentId);

public sealed record KeyFigure(string Key, string Label, double Value, string Unit, string Definition);
public sealed record LabelValue(string Label, double Value);
public sealed record ReportTable(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows);
public sealed record FlowPoint(DateOnly Date, string Stage, StageCategory Category, int Count);

public sealed record Report(
    string Name,
    IReadOnlyList<KeyFigure> Figures,
    IReadOnlyList<LabelValue> Breakdown,
    string BreakdownTitle,
    IReadOnlyList<ReportTable> Tables,
    IReadOnlyList<string> DataNotes,
    IReadOnlyList<FlowPoint> Flow);

/// <summary>
/// Database-driven reports (§21). Every figure carries its definition, and DataNotes say where data is incomplete,
/// so partial data is never presented as a definitive measure of anyone's performance.
/// </summary>
public sealed class ReportService(AppDbContext db, AccessGuard guard, TimeProvider clock)
{
    public static readonly string[] Names = ["projects", "production", "post-production", "people"];

    public Task<Report> RunAsync(string name, ReportFilter f, CancellationToken ct)
    {
        guard.Require(Permission.ViewReports);
        if (f.To < f.From) throw new ValidationException("The end date must be on or after the start date.");
        if (f.To.DayNumber - f.From.DayNumber > 731) throw new ValidationException("Reports cover at most two years.");
        return name switch
        {
            "projects" => ProjectsAsync(f, ct),
            "production" => ProductionAsync(f, ct),
            "post-production" => PostProductionAsync(f, ct),
            "people" => PeopleAsync(f, ct),
            _ => throw new ValidationException($"Unknown report '{name}'."),
        };
    }

    private DateTime FromUtc(ReportFilter f) => f.From.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    private DateTime ToUtc(ReportFilter f) => f.To.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private IQueryable<Domain.Tasks.WorkTask> Tasks(ReportFilter f)
    {
        var q = guard.Tasks().Where(t => t.ParentTaskId == null);
        if (f.ClientId is { } c) q = q.Where(t => t.ClientId == c);
        if (f.ProjectId is { } p) q = q.Where(t => t.ProjectId == p);
        if (f.MemberId is { } m) q = q.Where(t => t.AssigneeId == m);
        if (f.DepartmentId is { } d) q = q.Where(t => t.Assignee != null && t.Assignee.DepartmentId == d);
        return q;
    }

    // ------------------------------------------------------------------ Projects
    private async Task<Report> ProjectsAsync(ReportFilter f, CancellationToken ct)
    {
        var from = FromUtc(f); var to = ToUtc(f); var today = Today;
        var projects = guard.Projects();
        if (f.ClientId is { } c) projects = projects.Where(p => p.ClientId == c);
        if (f.ProjectId is { } pid) projects = projects.Where(p => p.Id == pid);

        var projectRows = await projects.Select(p => new
        {
            p.Key, p.Name, p.Status, p.Deadline, Client = p.Client!.BusinessName,
            Total = db.Tasks.Count(t => t.ProjectId == p.Id && t.ParentTaskId == null),
            Done = db.Tasks.Count(t => t.ProjectId == p.Id && t.ParentTaskId == null && t.Stage!.Category == StageCategory.Done),
            Overdue = db.Tasks.Count(t => t.ProjectId == p.Id && t.ParentTaskId == null && t.DueDate < today && t.Stage!.Category != StageCategory.Done),
        }).OrderBy(p => p.Name).ToListAsync(ct);

        var tasks = Tasks(f);
        var completed = await tasks.Where(t => t.CompletedAtUtc >= from && t.CompletedAtUtc < to)
            .Select(t => new { t.CreatedAtUtc, t.CompletedAtUtc, t.DueDate }).ToListAsync(ct);
        var leadDays = completed.Select(t => (t.CompletedAtUtc!.Value - t.CreatedAtUtc).TotalDays).ToList();
        var withDue = completed.Where(t => t.DueDate is not null).ToList();
        var onTime = withDue.Count(t => DateOnly.FromDateTime(t.CompletedAtUtc!.Value) <= t.DueDate);

        var openTasks = tasks.Where(t => t.Stage!.Category != StageCategory.Done);
        var byType = await tasks.Where(t => t.CreatedAtUtc >= from && t.CreatedAtUtc < to)
            .GroupBy(t => t.TaskType!.Name).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var byTypeList = byType.OrderByDescending(x => x.Count).Select(x => new LabelValue(x.Key, x.Count)).ToList();

        // Bottlenecks: open tasks per stage and how long they've been there (time since their last stage change).
        var lastMoves = db.TaskHistory.Where(h => h.Field == "Stage").GroupBy(h => h.TaskId).Select(g => new { TaskId = g.Key, At = g.Max(h => h.AtUtc) });
        var stageAges = await openTasks
            .GroupJoin(lastMoves, t => t.Id, m => m.TaskId, (t, m) => new { t.Stage!.Name, t.Stage.Order, Since = m.Select(x => (DateTime?)x.At).FirstOrDefault() ?? t.CreatedAtUtc })
            .ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var bottlenecks = stageAges.GroupBy(s => s.Name)
            .Select(g => new { Stage = g.Key, Count = g.Count(), AvgDays = g.Average(x => (now - x.Since).TotalDays) })
            .OrderByDescending(x => x.Count * x.AvgDays).Take(8).ToList();

        var sprints = guard.Projects().Select(p => p.Id);
        var sprintRows = await db.Sprints.Where(s => sprints.Contains(s.ProjectId) && s.State == SprintState.Completed && s.CompletedAtUtc >= from && s.CompletedAtUtc < to)
            .Select(s => new
            {
                s.Name, Project = db.Projects.Where(p => p.Id == s.ProjectId).Select(p => p.Key).First(),
                Committed = db.SprintSnapshots.Where(x => x.SprintId == s.Id).OrderBy(x => x.Date).Select(x => x.TotalPoints).FirstOrDefault(),
                Completed = db.SprintSnapshots.Where(x => x.SprintId == s.Id).OrderByDescending(x => x.Date).Select(x => x.CompletedPoints).FirstOrDefault(),
            }).ToListAsync(ct);

        var flow = await FlowAsync(f, ct);
        var notes = new List<string>();
        if (completed.Count > 0 && withDue.Count < completed.Count) notes.Add($"{completed.Count - withDue.Count} of {completed.Count} completed tasks had no due date and are excluded from the on-time rate.");
        if (flow.Count == 0) notes.Add("The cumulative flow chart fills in from nightly snapshots; it starts from the first night after this update.");

        return new Report("Projects",
        [
            new("active", "Active projects", projectRows.Count(p => p.Status == ProjectStatus.Active), "", "Projects with status Active."),
            new("completedProjects", "Completed projects", projectRows.Count(p => p.Status == ProjectStatus.Completed), "", "Projects with status Completed."),
            new("delayed", "Delayed projects", projectRows.Count(p => p.Status == ProjectStatus.Active && p.Deadline < today), "", "Active projects whose deadline has passed."),
            new("overdueTasks", "Overdue tasks", await openTasks.CountAsync(t => t.DueDate < today, ct), "", "Open top-level tasks with a due date before today."),
            new("leadTime", "Avg completion time", leadDays.Count == 0 ? 0 : Math.Round(leadDays.Average(), 1), "days", "Average time from a task's creation to completion, for tasks completed in the period."),
            new("onTime", "On-time completion", withDue.Count == 0 ? 0 : Math.Round(100.0 * onTime / withDue.Count, 1), "%", "Share of tasks completed in the period on or before their due date (tasks with a due date only)."),
        ],
        byTypeList, "Tasks created by type",
        [
            new ReportTable("Project completion", ["Project", "Client", "Status", "Tasks", "Done", "Complete %", "Overdue", "Deadline"],
                projectRows.Select(p => (IReadOnlyList<string>)[p.Key + " · " + p.Name, p.Client ?? "Internal", p.Status.ToString(), p.Total.ToString(), p.Done.ToString(),
                    p.Total == 0 ? "0" : (100.0 * p.Done / p.Total).ToString("0"), p.Overdue.ToString(), p.Deadline?.ToString("yyyy-MM-dd") ?? ""]).ToList()),
            new ReportTable("Bottlenecks (open work by stage)", ["Stage", "Open tasks", "Avg days in stage"],
                bottlenecks.Select(b => (IReadOnlyList<string>)[b.Stage, b.Count.ToString(), b.AvgDays.ToString("0.0")]).ToList()),
            new ReportTable("Sprint performance", ["Sprint", "Project", "Committed pts", "Completed pts", "Completion %"],
                sprintRows.Select(s => (IReadOnlyList<string>)[s.Name, s.Project, s.Committed.ToString(), s.Completed.ToString(), s.Committed == 0 ? "–" : (100.0 * s.Completed / s.Committed).ToString("0")]).ToList()),
        ],
        notes, flow);
    }

    private async Task<IReadOnlyList<FlowPoint>> FlowAsync(ReportFilter f, CancellationToken ct)
    {
        var projectIds = guard.Projects().Select(p => p.Id);
        var q = db.StageSnapshots.Where(s => s.Date >= f.From && s.Date <= f.To && projectIds.Contains(s.ProjectId));
        if (f.ProjectId is { } p) q = q.Where(s => s.ProjectId == p);
        var rows = await q.GroupBy(s => new { s.Date, s.Category }).Select(g => new { g.Key.Date, g.Key.Category, Count = g.Sum(x => x.TaskCount) }).ToListAsync(ct);
        return rows.OrderBy(r => r.Date).ThenBy(r => r.Category).Select(r => new FlowPoint(r.Date, r.Category.ToString(), r.Category, r.Count)).ToList();
    }

    // ------------------------------------------------------------------ Production
    private async Task<Report> ProductionAsync(ReportFilter f, CancellationToken ct)
    {
        var from = FromUtc(f); var to = ToUtc(f);
        var shoots = guard.Shoots().Where(s => s.StartUtc >= from && s.StartUtc < to);
        if (f.ClientId is { } c) shoots = shoots.Where(s => s.ClientId == c);
        if (f.ProjectId is { } p) shoots = shoots.Where(s => s.ProjectId == p);
        if (f.MemberId is { } m) shoots = shoots.Where(s => s.Crew.Any(x => x.MemberId == m));
        var list = await shoots.Select(s => new { s.Id, s.StartUtc, s.EndUtc, s.Status, Crew = s.Crew.Select(x => x.MemberId).ToList() }).ToListAsync(ct);
        var ids = list.Select(s => s.Id).ToList();

        // A shoot counts as rescheduled if its start time was changed after it was created (from the audit log).
        var shootEdits = await db.AuditLogs.Where(a => a.EntityType == "Shoot" && a.Action == "Updated" && ids.Contains(a.EntityId))
            .Select(a => new { a.EntityId, a.ChangesJson }).ToListAsync(ct);
        var rescheduled = shootEdits.Where(a => a.ChangesJson?.Contains("\"StartUtc\"") == true).Select(a => a.EntityId).Distinct().Count();

        var monthly = list.GroupBy(s => new DateOnly(s.StartUtc.Year, s.StartUtc.Month, 1)).OrderBy(g => g.Key)
            .Select(g => new LabelValue(g.Key.ToString("MMM yyyy"), g.Count(s => s.Status == ShootStatus.Completed))).ToList();

        // Utilisation: shoot hours per crew member vs their working capacity in the period.
        var crewIds = list.SelectMany(s => s.Crew).Distinct().ToList();
        var crew = await db.Members.Where(m => crewIds.Contains(m.Id)).ToListAsync(ct);
        var rows = crew.Select(m =>
        {
            var mine = list.Where(s => s.Crew.Contains(m.Id) && s.Status is not (ShootStatus.Cancelled or ShootStatus.Postponed)).ToList();
            var hours = mine.Sum(s => (s.EndUtc - s.StartUtc).TotalHours);
            var capacity = WorkingDays(f, m.WorkingDays) * (double)m.DailyCapacityHours;
            return (IReadOnlyList<string>)[m.DisplayName, mine.Count.ToString(), hours.ToString("0.#"), capacity.ToString("0"), capacity == 0 ? "–" : (100 * hours / capacity).ToString("0")];
        }).OrderByDescending(r => double.Parse(r[2], System.Globalization.CultureInfo.InvariantCulture)).ToList();

        var totalCapacity = crew.Sum(m => WorkingDays(f, m.WorkingDays) * (double)m.DailyCapacityHours);
        var shootHours = list.Where(s => s.Status is not (ShootStatus.Cancelled or ShootStatus.Postponed)).Sum(s => (s.EndUtc - s.StartUtc).TotalHours * Math.Max(1, s.Crew.Count));

        return new Report("Production",
        [
            new("scheduled", "Shoots scheduled", list.Count, "", "Shoots starting in the period, any status."),
            new("completed", "Completed", list.Count(s => s.Status == ShootStatus.Completed), "", "Shoots marked Completed."),
            new("cancelled", "Cancelled", list.Count(s => s.Status == ShootStatus.Cancelled), "", "Shoots marked Cancelled."),
            new("postponed", "Postponed", list.Count(s => s.Status == ShootStatus.Postponed), "", "Shoots marked Postponed."),
            new("rescheduled", "Rescheduled", rescheduled, "", "Shoots whose start time was changed after booking (from the audit log)."),
            new("crewUtilisation", "Crew utilisation", totalCapacity == 0 ? 0 : Math.Round(100 * shootHours / totalCapacity, 1), "%", "Crew-hours on shoots ÷ working capacity of the crew involved, in the period. Excludes edit and admin time."),
        ],
        monthly, "Completed shoots by month",
        [new ReportTable("Cinematographer / crew utilisation", ["Person", "Shoots", "Shoot hours", "Capacity hours", "Utilisation %"], rows)],
        ["Utilisation only counts time on shoots, so it understates how busy production staff are."], []);
    }

    // ------------------------------------------------------------------ Post-production
    private async Task<Report> PostProductionAsync(ReportFilter f, CancellationToken ct)
    {
        var from = FromUtc(f); var to = ToUtc(f);
        var edits = guard.Edits().Where(e => e.CreatedAtUtc >= from && e.CreatedAtUtc < to);
        if (f.ClientId is { } c) edits = edits.Where(e => e.Task!.ClientId == c);
        if (f.ProjectId is { } p) edits = edits.Where(e => e.Task!.ProjectId == p);
        if (f.MemberId is { } m) edits = edits.Where(e => e.EditorId == m);
        var list = await edits.Select(e => new
        {
            e.Id, e.Status, e.CreatedAtUtc, e.DeadlineUtc, e.EditorId, e.EstimatedHours, e.Task!.RevisionCount, e.TaskId,
            ApprovedAt = db.Approvals.Where(a => a.Decision == ApprovalDecision.Approved && db.DeliverableVersions.Any(v => v.Id == a.DeliverableVersionId
                && db.Deliverables.Any(d => d.Id == v.DeliverableId && d.TaskId == e.TaskId))).Min(a => (DateTime?)a.DecidedAtUtc),
        }).ToListAsync(ct);

        var done = list.Where(e => e.ApprovedAt is not null).ToList();
        var turnaround = done.Select(e => (e.ApprovedAt!.Value - e.CreatedAtUtc).TotalDays).ToList();
        var withDeadline = done.Where(e => e.DeadlineUtc is not null).ToList();
        var onTime = withDeadline.Count(e => e.ApprovedAt <= e.DeadlineUtc);
        var pendingApprovals = await db.Deliverables.CountAsync(d => d.Status == DeliverableStatus.InReview && list.Select(e => e.TaskId).Contains(d.TaskId), ct);

        var editorIds = list.Where(e => e.EditorId != null).Select(e => e.EditorId!.Value).Distinct().ToList();
        var editors = await db.Members.Where(m => editorIds.Contains(m.Id)).ToListAsync(ct);
        var logged = await db.TimeLogs.Where(l => editorIds.Contains(l.MemberId) && l.Date >= f.From && l.Date <= f.To)
            .GroupBy(l => l.MemberId).Select(g => new { g.Key, Hours = g.Sum(x => x.Hours) }).ToListAsync(ct);
        var rows = editors.Select(m =>
        {
            var mine = list.Where(e => e.EditorId == m.Id).ToList();
            var hours = (double)(logged.FirstOrDefault(l => l.Key == m.Id)?.Hours ?? 0);
            var cap = WorkingDays(f, m.WorkingDays) * (double)m.DailyCapacityHours;
            var mineDone = mine.Where(e => e.ApprovedAt is not null).ToList();
            return (IReadOnlyList<string>)[m.DisplayName, mine.Count.ToString(), mineDone.Count.ToString(),
                mine.Count == 0 ? "0" : mine.Average(e => e.RevisionCount).ToString("0.0"),
                mineDone.Count == 0 ? "–" : mineDone.Average(e => (e.ApprovedAt!.Value - e.CreatedAtUtc).TotalDays).ToString("0.0"),
                hours.ToString("0.#"), cap == 0 ? "–" : (100 * hours / cap).ToString("0")];
        }).ToList();

        var notes = new List<string>();
        if (done.Count > withDeadline.Count) notes.Add($"{done.Count - withDeadline.Count} approved edits had no deadline and are excluded from the on-time rate.");
        notes.Add("Editor utilisation uses logged time. If editors don't log time, it will read low; that reflects missing data, not idle editors.");

        return new Report("Post-production",
        [
            new("assignments", "Editing assignments", list.Count, "", "Edits created in the period."),
            new("completed", "Completed (approved)", done.Count, "", "Edits whose deliverable has an approval."),
            new("pending", "Pending edits", list.Count(e => e.ApprovedAt is null), "", "Edits created in the period without an approval yet."),
            new("turnaround", "Avg turnaround", turnaround.Count == 0 ? 0 : Math.Round(turnaround.Average(), 1), "days", "From edit creation to first approval."),
            new("revisions", "Avg revisions", list.Count == 0 ? 0 : Math.Round(list.Average(e => e.RevisionCount), 2), "", "Average number of change requests per edit."),
            new("pendingApprovals", "Awaiting approval", pendingApprovals, "", "Deliverables of these edits currently in review."),
            new("onTime", "On-time delivery", withDeadline.Count == 0 ? 0 : Math.Round(100.0 * onTime / withDeadline.Count, 1), "%", "Approved on or before the edit deadline (edits with a deadline only)."),
        ],
        list.GroupBy(e => e.Status).Select(g => new LabelValue(g.Key.ToString(), g.Count())).OrderByDescending(x => x.Value).ToList(), "Edits by status",
        [new ReportTable("Editor performance", ["Editor", "Assigned", "Approved", "Avg revisions", "Avg turnaround (days)", "Hours logged", "Utilisation %"], rows)],
        notes, []);
    }

    // ------------------------------------------------------------------ People
    private async Task<Report> PeopleAsync(ReportFilter f, CancellationToken ct)
    {
        var from = FromUtc(f); var to = ToUtc(f); var today = Today;
        var members = db.Members.Where(m => m.IsActive);
        if (f.MemberId is { } mid) members = members.Where(m => m.Id == mid);
        if (f.DepartmentId is { } d) members = members.Where(m => m.DepartmentId == d);
        var people = await members.Include(m => m.Department).OrderBy(m => m.DisplayName).ToListAsync(ct);
        var ids = people.Select(p => p.Id).ToList();

        var tasks = Tasks(f with { MemberId = null, DepartmentId = null }).Where(t => t.AssigneeId != null && ids.Contains(t.AssigneeId.Value));
        var stats = await tasks.GroupBy(t => t.AssigneeId!.Value).Select(g => new
        {
            Id = g.Key,
            Open = g.Count(t => t.Stage!.Category != StageCategory.Done),
            Overdue = g.Count(t => t.Stage!.Category != StageCategory.Done && t.DueDate < today),
            CompletedInPeriod = g.Count(t => t.CompletedAtUtc >= from && t.CompletedAtUtc < to),
            NoEstimate = g.Count(t => t.Stage!.Category != StageCategory.Done && t.EstimatedHours == null),
        }).ToListAsync(ct);
        var dueDone = await tasks.Where(t => t.CompletedAtUtc >= from && t.CompletedAtUtc < to && t.DueDate != null)
            .Select(t => new { Id = t.AssigneeId!.Value, t.CompletedAtUtc, t.DueDate }).ToListAsync(ct);
        var adherence = dueDone.GroupBy(t => t.Id).ToDictionary(g => g.Key,
            g => (WithDue: g.Count(), OnTime: g.Count(t => DateOnly.FromDateTime(t.CompletedAtUtc!.Value) <= t.DueDate)));
        var logged = await db.TimeLogs.Where(l => ids.Contains(l.MemberId) && l.Date >= f.From && l.Date <= f.To)
            .GroupBy(l => l.MemberId).Select(g => new { g.Key, Hours = g.Sum(x => x.Hours) }).ToListAsync(ct);

        var rows = people.Select(p =>
        {
            var s = stats.FirstOrDefault(x => x.Id == p.Id);
            var adh = adherence.GetValueOrDefault(p.Id);
            var hours = (double)(logged.FirstOrDefault(l => l.Key == p.Id)?.Hours ?? 0);
            var cap = WorkingDays(f, p.WorkingDays) * (double)p.DailyCapacityHours;
            return (IReadOnlyList<string>)[p.DisplayName, p.Department?.Name ?? "", (s?.Open ?? 0).ToString(), (s?.Overdue ?? 0).ToString(), (s?.CompletedInPeriod ?? 0).ToString(),
                adh.WithDue == 0 ? "–" : (100.0 * adh.OnTime / adh.WithDue).ToString("0"),
                hours.ToString("0.#"), cap == 0 ? "–" : (100 * hours / cap).ToString("0")];
        }).ToList();

        var totalOpen = stats.Sum(s => s.Open);
        var noEst = stats.Sum(s => s.NoEstimate);
        return new Report("People",
        [
            new("people", "People", people.Count, "", "Active members matching the filters."),
            new("open", "Open tasks", totalOpen, "", "Open top-level tasks assigned to them."),
            new("completed", "Completed in period", stats.Sum(s => s.CompletedInPeriod), "", "Tasks they completed in the period."),
            new("adherence", "Deadline adherence", dueDone.Count == 0 ? 0 : Math.Round(100.0 * adherence.Values.Sum(a => a.OnTime) / dueDone.Count, 1), "%", "Completed on or before the due date (tasks with a due date only)."),
            new("hours", "Hours logged", Math.Round((double)logged.Sum(l => l.Hours), 1), "h", "Time logged in the period."),
        ],
        rows.Select(r => new LabelValue(r[0], double.Parse(r[2], System.Globalization.CultureInfo.InvariantCulture))).Where(x => x.Value > 0).OrderByDescending(x => x.Value).Take(12).ToList(),
        "Open tasks per person",
        [new ReportTable("People", ["Person", "Department", "Open", "Overdue", "Completed", "On time %", "Hours logged", "Utilisation %"], rows)],
        [
            "These figures describe workload and flow, not individual performance. They depend on estimates, due dates and time logs being recorded.",
            .. totalOpen > 0 && noEst > 0 ? new[] { $"{noEst} of {totalOpen} open tasks have no estimate." } : [],
        ], []);
    }

    private static int WorkingDays(ReportFilter f, IReadOnlyCollection<DayOfWeek> days)
    {
        var n = 0;
        for (var d = f.From; d <= f.To; d = d.AddDays(1)) if (days.Contains(d.DayOfWeek)) n++;
        return n;
    }

    /// <summary>Nightly snapshot of open-task counts per stage for the cumulative flow diagram.</summary>
    public async Task SnapshotStagesAsync(CancellationToken ct)
    {
        var today = Today;
        var counts = await db.Tasks.Where(t => t.ParentTaskId == null)
            .GroupBy(t => new { t.ProjectId, t.StageId, t.Stage!.Name, t.Stage.Order, t.Stage.Category })
            .Select(g => new { g.Key.ProjectId, g.Key.StageId, g.Key.Name, g.Key.Order, g.Key.Category, Count = g.Count() }).ToListAsync(ct);
        await db.StageSnapshots.Where(s => s.Date == today).ExecuteDeleteAsync(ct);
        db.StageSnapshots.AddRange(counts.Select(c => new StageSnapshot
        {
            Date = today, ProjectId = c.ProjectId, StageId = c.StageId, StageName = c.Name, StageOrder = c.Order, Category = c.Category, TaskCount = c.Count,
        }));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>CSV with a UTF-8 BOM so Excel opens Indian-language names and ₹ correctly.</summary>
    public static string ToCsv(Report r)
    {
        static string Esc(string v) => v.IndexOfAny([',', '"', '\n', '\r']) >= 0 || v.StartsWith('=') || v.StartsWith('+') || v.StartsWith('-') || v.StartsWith('@')
            ? "\"" + (v.StartsWith('=') || v.StartsWith('+') || v.StartsWith('-') || v.StartsWith('@') ? "'" : "") + v.Replace("\"", "\"\"") + "\""
            : v;
        var sb = new System.Text.StringBuilder("﻿");
        sb.AppendLine($"{Esc(r.Name)} report");
        sb.AppendLine("Metric,Value,Unit,Definition");
        foreach (var k in r.Figures) sb.AppendLine($"{Esc(k.Label)},{k.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)},{Esc(k.Unit)},{Esc(k.Definition)}");
        foreach (var t in r.Tables)
        {
            sb.AppendLine().AppendLine(Esc(t.Title)).AppendLine(string.Join(',', t.Columns.Select(Esc)));
            foreach (var row in t.Rows) sb.AppendLine(string.Join(',', row.Select(Esc)));
        }
        if (r.DataNotes.Count > 0) { sb.AppendLine().AppendLine("Notes"); foreach (var n in r.DataNotes) sb.AppendLine(Esc(n)); }
        return sb.ToString();
    }
}
