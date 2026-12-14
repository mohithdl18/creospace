using CreoSpace.Application.Automation;
using CreoSpace.Application.Common;
using CreoSpace.Application.Reports;
using CreoSpace.Application.Dashboard;
using CreoSpace.Application.Identity;
using CreoSpace.Application.Notifications;
using CreoSpace.Application.Projects;
using CreoSpace.Application.Scheduling;
using CreoSpace.Application.Search;
using CreoSpace.Application.Tasks;
using CreoSpace.Data;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Reviews;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Api.GraphQL;

public sealed record AuditActor(Guid UserId, string DisplayName);

public sealed record OrganisationProfile(string Name, string Slug, string TimeZoneId);

public sealed record MeResult(Member Member, string OrganisationName, string TimeZoneId, IReadOnlyList<string> Permissions, IReadOnlyList<WorkspaceSummary> Workspaces, bool EmailConfirmed = true, bool TwoFactorEnabled = false);

/// <summary>
/// Root query fields. Each resolver delegates to an application service that has already applied
/// tenant and permission scoping; resolvers contain no business rules (§30).
/// </summary>
[ExtendObjectType(OperationTypeNames.Query)]
public sealed class Queries
{
    public async Task<MeResult> GetMe(AppDbContext db, AccessGuard guard, AuthService auth, ActorContext actor, CancellationToken ct)
    {
        var member = await db.Members.Include(m => m.Department).FirstAsync(m => m.Id == guard.MemberId, ct);
        var org = await db.Organisations.FirstAsync(o => o.Id == guard.OrganisationId, ct);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == actor.UserId).Select(u => new { u.EmailConfirmed, u.TwoFactorEnabled }).FirstAsync(ct);
        return new MeResult(member, org.Name, org.TimeZoneId, guard.Permissions.Select(p => p.ToString()).ToList(), await auth.WorkspacesAsync(actor.UserId!.Value, ct),
            user.EmailConfirmed, user.TwoFactorEnabled);
    }

    public Task<DashboardData> GetDashboard(DashboardService s, CancellationToken ct) => s.GetAsync(ct);

    public Task<IReadOnlyList<SearchHit>> Search(string term, SearchService s, CancellationToken ct, int limitPerKind = 5) => s.SearchAsync(term, limitPerKind, ct);

    // ---- Clients
    [UsePaging(IncludeTotalCount = true)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<Client> GetClients(AccessGuard guard, string? search = null)
    {
        var q = guard.Clients();
        if (!string.IsNullOrWhiteSpace(search))
        {
            // Case-insensitive match on name, contact or email; LIKE wildcards in the input are taken literally.
            var pattern = "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            q = q.Where(c => EF.Functions.ILike(c.BusinessName, pattern, "\\") || EF.Functions.ILike(c.PrimaryContactName ?? "", pattern, "\\") || EF.Functions.ILike(c.Email ?? "", pattern, "\\"));
        }
        return q.OrderBy(c => c.BusinessName);
    }

    [UseFirstOrDefault, UseProjection]
    public IQueryable<Client> GetClient(Guid id, AccessGuard guard) => guard.Clients().Where(c => c.Id == id);

    // ---- Projects
    [UsePaging(IncludeTotalCount = true)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<Project> GetProjects(AccessGuard guard) => guard.Projects().OrderBy(p => p.Name);

    [UseFirstOrDefault, UseProjection]
    public IQueryable<Project> GetProject(string key, AccessGuard guard) => guard.Projects().Where(p => p.Key == key.ToUpper());

    public Task<IReadOnlyList<ProjectProgress>> GetProjectProgress(IReadOnlyList<Guid> projectIds, ProjectService s, CancellationToken ct) => s.ProgressAsync(projectIds, ct);

    [UseProjection, UseFiltering]
    public IQueryable<Epic> GetEpics(Guid projectId, AppDbContext db, AccessGuard guard) =>
        db.Epics.Where(e => e.ProjectId == projectId && guard.Projects().Any(p => p.Id == projectId));

    [UseProjection, UseSorting]
    public IQueryable<Sprint> GetSprints(Guid projectId, AppDbContext db, AccessGuard guard) =>
        db.Sprints.Where(s => s.ProjectId == projectId && guard.Projects().Any(p => p.Id == projectId)).OrderByDescending(s => s.StartDate);

    public Task<SprintReport> GetSprintReport(Guid sprintId, SprintService s, CancellationToken ct) => s.ReportAsync(sprintId, ct);

    public Task<IReadOnlyList<VelocityPoint>> GetVelocity(Guid projectId, SprintService s, CancellationToken ct) => s.VelocityAsync(projectId, ct);

    [UseProjection, UseSorting]
    public IQueryable<TimeLog> GetTimeLogs(Guid taskId, AppDbContext db, AccessGuard guard) =>
        db.TimeLogs.Where(l => l.TaskId == taskId && guard.Tasks().Any(t => t.Id == taskId)).OrderByDescending(l => l.Date);

    [UseProjection]
    public IQueryable<FileAsset> GetTaskFiles(Guid taskId, Application.Files.FileService files) =>
        files.Query().Where(f => f.TaskId == taskId).OrderByDescending(f => f.CreatedAtUtc);

    /// <summary>File library. Filter by clientId / projectId / taskId / category / fileName via `where`.</summary>
    [UsePaging(IncludeTotalCount = true, MaxPageSize = 200)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<FileAsset> GetFiles(Application.Files.FileService files) => files.Query();

    /// <summary>A 10-minute signed URL for opening or streaming the file in a browser or player.</summary>
    public async Task<string> GetFileDownloadUrl(Guid id, Application.Files.FileService files, Infrastructure.FileLinkSigner signer, AccessGuard guard, CancellationToken ct)
    {
        var f = await files.GetAsync(id, ct);
        return f.Storage == StorageKind.ExternalLink ? f.Location : $"/api/files/{f.Id}/download?t={Uri.EscapeDataString(signer.Sign(f.Id, guard.OrganisationId))}";
    }

    public Task<IReadOnlyList<NotificationService.PreferenceView>> GetNotificationPreferences(NotificationService s, CancellationToken ct) => s.PreferencesAsync(ct);

    /// <summary>Members of this workspace with a live connection.</summary>
    public async Task<IReadOnlyList<Guid>> GetOnlineMembers(AppDbContext db, Infrastructure.PresenceTracker presence, CancellationToken ct)
    {
        var online = presence.Online.ToList();
        return await db.Members.Where(m => online.Contains(m.Id)).Select(m => m.Id).ToListAsync(ct);
    }

    // ---- Workflows
    [UseProjection]
    public IQueryable<Workflow> GetWorkflows(AppDbContext db) => db.Workflows.OrderByDescending(w => w.IsDefault).ThenBy(w => w.Name);

    [UseProjection]
    public IQueryable<TaskType> GetTaskTypes(AppDbContext db) => db.TaskTypes.OrderBy(t => t.Name);

    // ---- Tasks (all views — board, list, table, calendar, backlog — read this one source, §9)
    [UsePaging(IncludeTotalCount = true, MaxPageSize = 500, DefaultPageSize = 100)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<WorkTask> GetTasks(TaskService s) => s.Query(); // callers pass `order`; a default OrderBy here would override it

    [UsePaging(IncludeTotalCount = true)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<WorkTask> GetMyTasks(TaskService s, AccessGuard guard)
    {
        var me = guard.MemberId;
        return s.Query().Where(t => t.AssigneeId == me || t.Collaborators.Any(c => c.MemberId == me));
    }

    [UseFirstOrDefault, UseProjection]
    public IQueryable<WorkTask> GetTask(string key, TaskService s) => s.Query().Where(t => t.Key == key.ToUpper());

    [UseProjection, UseSorting]
    public IQueryable<TaskComment> GetTaskComments(Guid taskId, AppDbContext db, AccessGuard guard) =>
        db.TaskComments.Where(c => c.TaskId == taskId && guard.Tasks().Any(t => t.Id == taskId)).OrderBy(c => c.CreatedAtUtc);

    [UseProjection]
    public IQueryable<TaskHistory> GetTaskHistory(Guid taskId, TaskService s) => s.History(taskId).OrderByDescending(h => h.AtUtc);

    // ---- Scheduling
    [UsePaging(IncludeTotalCount = true)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<Shoot> GetShoots(ShootService s) => s.Query().OrderBy(x => x.StartUtc);

    [UseFirstOrDefault, UseProjection]
    public IQueryable<Shoot> GetShoot(Guid id, ShootService s) => s.Query().Where(x => x.Id == id);

    public Task<AvailabilityCheck> CheckShootAvailability(DateTime startUtc, DateTime endUtc, DateTime? reportingTimeUtc,
        IReadOnlyList<Guid> memberIds, IReadOnlyList<Guid>? equipmentIds, Guid? ignoreShootId, ShootService s, CancellationToken ct) =>
        s.CheckAvailabilityAsync(startUtc, endUtc, reportingTimeUtc, memberIds, equipmentIds ?? [], ignoreShootId, ct);

    [UsePaging(IncludeTotalCount = true)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<EditingAssignment> GetEditingAssignments(EditingService s) => s.Query().OrderBy(e => e.DeadlineUtc);

    public Task<IReadOnlyList<MemberWorkload>> GetWorkload(DateOnly from, DateOnly to, Guid? departmentId, IReadOnlyList<Guid>? memberIds, WorkloadService s, CancellationToken ct) =>
        s.ForRangeAsync(from, to, departmentId, memberIds, ct);

    public Task<IReadOnlyList<CalendarItem>> GetCalendar(DateTime fromUtc, DateTime toUtc, IReadOnlyList<Guid>? memberIds, Guid? clientId, Guid? departmentId,
        IReadOnlyList<CalendarItemKind>? kinds, CalendarService s, CancellationToken ct) =>
        s.FeedAsync(fromUtc, toUtc, memberIds, clientId, departmentId, kinds, ct);

    [UseProjection, UseFiltering]
    public IQueryable<Equipment> GetEquipment(AppDbContext db) => db.Equipment.Where(e => e.IsActive).OrderBy(e => e.Name);

    // ---- Reviews
    [UsePaging(IncludeTotalCount = true)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<Deliverable> GetDeliverables(Application.Reviews.ReviewService s) => s.Query().OrderByDescending(d => d.UpdatedAtUtc ?? d.CreatedAtUtc);

    [UseProjection, UseSorting]
    public IQueryable<ReviewComment> GetReviewComments(Guid versionId, AppDbContext db, Application.Reviews.ReviewService s) =>
        db.ReviewComments.Where(c => c.DeliverableVersionId == versionId && s.Query().Any(d => d.Versions.Any(v => v.Id == versionId))).OrderBy(c => c.TimestampSeconds).ThenBy(c => c.CreatedAtUtc);

    // ---- People
    [UsePaging(IncludeTotalCount = true, MaxPageSize = 200)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<Member> GetMembers(Application.Members.MemberService s) => s.Query().OrderBy(m => m.DisplayName);

    [UseProjection]
    public IQueryable<Department> GetDepartments(AppDbContext db) => db.Departments.OrderBy(d => d.Name);

    [UseProjection, UseFiltering]
    public IQueryable<EmployeeLeave> GetLeave(DateTime fromUtc, DateTime toUtc, AppDbContext db, AccessGuard guard)
    {
        var q = db.Leave.Where(l => l.StartUtc < toUtc && l.EndUtc > fromUtc);
        return guard.Has(Permission.ViewWorkload) ? q : q.Where(l => l.MemberId == guard.MemberId);
    }

    public Task<IReadOnlyList<InvitationView>> GetPendingInvitations(ResourceService s, CancellationToken ct) => s.PendingInvitationsAsync(ct);

    [UseProjection, UseFiltering]
    public IQueryable<Equipment> GetAllEquipment(AppDbContext db, AccessGuard guard)
    {
        guard.Require(Permission.ManageShoots);
        return db.Equipment.OrderBy(e => e.Name);
    }

    [UseFirstOrDefault, UseProjection]
    public IQueryable<CalendarEvent> GetCalendarEvent(Guid id, AppDbContext db, AccessGuard guard) =>
        guard.Has(Permission.ViewOrganisationCalendar)
            ? db.CalendarEvents.Where(e => e.Id == id)
            : db.CalendarEvents.Where(e => e.Id == id && e.ParticipantIds.Contains(guard.MemberId));

    // ---- Notifications
    [UsePaging(IncludeTotalCount = true)]
    [UseFiltering]
    public IQueryable<Notification> GetNotifications(NotificationService s) => s.Mine().OrderByDescending(n => n.CreatedAtUtc);

    public Task<int> GetUnreadNotificationCount(NotificationService s, CancellationToken ct) => s.UnreadCountAsync(ct);

    // ---- Administration (Owner)
    [UseProjection]
    public IQueryable<AutomationRule> GetAutomationRules(AppDbContext db, AccessGuard guard)
    {
        guard.Require(Permission.ManageAutomations);
        return db.AutomationRules.OrderBy(r => r.Name);
    }

    [UsePaging(IncludeTotalCount = true)]
    [UseFiltering]
    public IQueryable<AutomationExecutionLog> GetAutomationLogs(AppDbContext db, AccessGuard guard)
    {
        guard.Require(Permission.ManageAutomations);
        return db.AutomationLogs.OrderByDescending(l => l.RanAtUtc);
    }

    [UsePaging(IncludeTotalCount = true)]
    [UseFiltering]
    public IQueryable<AuditLog> GetAuditLogs(AppDbContext db, AccessGuard guard)
    {
        guard.Require(Permission.ViewAuditLog);
        return db.AuditLogs.OrderByDescending(a => a.AtUtc);
    }

    public async Task<OrganisationSettings> GetOrganisationSettings(AppDbContext db, AccessGuard guard, CancellationToken ct) =>
        await db.Organisations.AsNoTracking().Where(o => o.Id == guard.OrganisationId).Select(o => o.Settings).FirstAsync(ct);

    // ---- Reports (Phase 5)
    public Task<Report> GetReport(string name, ReportFilter filter, ReportService s, CancellationToken ct) => s.RunAsync(name, filter, ct);

    public string GetReportExportUrl(string name, ReportFilter filter, Endpoints.ReportLinkSigner signer, AccessGuard guard)
    {
        guard.Require(Permission.ExportReports);
        if (!ReportService.Names.Contains(name)) throw new ValidationException($"Unknown report '{name}'.");
        return $"/api/reports/{name}/export?t={Uri.EscapeDataString(signer.Sign(name, guard.MemberId, guard.OrganisationId, filter))}";
    }

    public IReadOnlyList<AutomationTriggerInfo> GetAutomationCatalog(AccessGuard guard)
    {
        guard.Require(Permission.ManageAutomations);
        return AutomationAdminService.Catalog;
    }

    public IQueryable<SavedView> GetSavedViews(string page, SavedViewService s) => s.Query(page);

    public async Task<OrganisationProfile> GetOrganisationProfile(AppDbContext db, AccessGuard guard, CancellationToken ct) =>
        await db.Organisations.AsNoTracking().Where(o => o.Id == guard.OrganisationId).Select(o => new OrganisationProfile(o.Name, o.Slug, o.TimeZoneId)).FirstAsync(ct);

    public IReadOnlyList<string> GetTimeZones() =>
    [
        "Asia/Kolkata", "Asia/Dubai", "Asia/Singapore", "Asia/Colombo", "Asia/Kathmandu", "Asia/Dhaka", "Asia/Riyadh", "Asia/Qatar",
        "Europe/London", "Europe/Berlin", "America/New_York", "America/Los_Angeles", "Australia/Sydney", "UTC",
    ];

    /// <summary>Names for user ids in the audit log (owner-only, like the log itself).</summary>
    public async Task<IReadOnlyList<AuditActor>> GetAuditActors(AppDbContext db, AccessGuard guard, CancellationToken ct)
    {
        guard.Require(Permission.ViewAuditLog);
        return await db.Members.IgnoreQueryFilters().Where(m => m.OrganisationId == guard.OrganisationId)
            .Select(m => new AuditActor(m.UserId, m.DisplayName)).ToListAsync(ct);
    }
}
