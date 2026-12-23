using CreoSpace.Application.Clients;
using CreoSpace.Application.Common;
using CreoSpace.Application.Dashboard;
using CreoSpace.Application.Identity;
using CreoSpace.Application.Notifications;
using CreoSpace.Application.Planning;
using CreoSpace.Application.Production;
using CreoSpace.Application.Search;
using CreoSpace.Application.Tasks;
using CreoSpace.Application.Team;
using CreoSpace.Data;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Planning;
using CreoSpace.Domain.Production;
using CreoSpace.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Api.GraphQL;

public sealed record OrganisationProfile(string Name, string Slug, string TimeZoneId);

public sealed record MeResult(Member Member, string OrganisationName, string TimeZoneId, IReadOnlyList<string> Permissions, IReadOnlyList<WorkspaceSummary> Workspaces, bool EmailConfirmed = true, bool TwoFactorEnabled = false);

/// <summary>Root query fields. Each resolver delegates to a service that has already applied workspace and tier scoping.</summary>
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

    /// <summary>Shoots, tasks (by due date) and reminders between two dates, with their colour category.</summary>
    public Task<IReadOnlyList<CalendarItem>> GetCalendar(DateOnly from, DateOnly to, CalendarService s, CancellationToken ct, bool mineOnly = false) =>
        s.FeedAsync(from, to, mineOnly, ct);

    // ---- Clients
    [UsePaging(IncludeTotalCount = true, MaxPageSize = 500)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<Client> GetClients(ClientService s, string? search = null)
    {
        var q = s.Query();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            q = q.Where(c => EF.Functions.ILike(c.BusinessName, pattern, "\\") || EF.Functions.ILike(c.PrimaryContactName ?? "", pattern, "\\")
                             || EF.Functions.ILike(c.Industry ?? "", pattern, "\\"));
        }
        return q.OrderBy(c => c.BusinessName);
    }

    [UseFirstOrDefault, UseProjection]
    public IQueryable<Client> GetClient(Guid id, ClientService s) => s.Query().Where(c => c.Id == id);

    /// <summary>A client's assets (logo, brand files, links), newest first.</summary>
    [UseProjection]
    public IQueryable<FileAsset> GetClientFiles(Guid clientId, Application.Files.FileService files) =>
        files.Query().Where(f => f.ClientId == clientId).OrderByDescending(f => f.CreatedAtUtc);

    /// <summary>A short-lived link that opens or downloads a file in a browser.</summary>
    public async Task<string> GetFileDownloadUrl(Guid id, Application.Files.FileService files, Infrastructure.FileLinkSigner signer, AccessGuard guard, CancellationToken ct)
    {
        var f = await files.GetAsync(id, ct);
        return f.Storage == StorageKind.ExternalLink ? f.Location : $"/api/files/{f.Id}/download?t={Uri.EscapeDataString(signer.Sign(f.Id, guard.OrganisationId))}";
    }

    // ---- Tasks
    /// <summary>
    /// Board cards. Finished cards (last column) older than <paramref name="doneWithinDays"/> are left out so boards stay short.
    /// </summary>
    [UsePaging(IncludeTotalCount = true, MaxPageSize = 1000, DefaultPageSize = 300)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<WorkTask> GetTasks(TaskService s, int doneWithinDays = 30)
    {
        var cutoff = DateTime.UtcNow.AddDays(-Math.Clamp(doneWithinDays, 0, 3650));
        return s.Query().Where(t => t.CompletedAtUtc == null || t.CompletedAtUtc >= cutoff);
    }

    [UseFirstOrDefault, UseProjection]
    public IQueryable<WorkTask> GetTask(Guid id, TaskService s) => s.Query().Where(t => t.Id == id);

    // ---- Production
    [UsePaging(IncludeTotalCount = true, MaxPageSize = 500, DefaultPageSize = 100)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<Shoot> GetShoots(ShootService s) => s.Query();

    [UseFirstOrDefault, UseProjection]
    public IQueryable<Shoot> GetShoot(Guid id, ShootService s) => s.Query().Where(x => x.Id == id);

    // ---- Reminders (managerial)
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<Reminder> GetReminders(DateOnly from, DateOnly to, ReminderService s) =>
        s.Query().Where(r => r.Date >= from && r.Date <= to).OrderBy(r => r.Date).ThenBy(r => r.Time);

    // ---- Team
    [UsePaging(IncludeTotalCount = true, MaxPageSize = 300, DefaultPageSize = 200)]
    [UseProjection, UseFiltering, UseSorting]
    public IQueryable<Member> GetMembers(Application.Members.MemberService s) => s.Query().OrderBy(m => m.DisplayName);

    [UseProjection]
    public IQueryable<Department> GetDepartments(AppDbContext db) => db.Departments.OrderBy(d => d.Name);

    public Task<IReadOnlyList<InvitationView>> GetPendingInvitations(TeamService s, CancellationToken ct) => s.PendingInvitationsAsync(ct);

    // ---- Notifications
    [UsePaging(IncludeTotalCount = true)]
    [UseFiltering]
    public IQueryable<Notification> GetNotifications(NotificationService s) => s.Mine().OrderByDescending(n => n.CreatedAtUtc);

    public Task<int> GetUnreadNotificationCount(NotificationService s, CancellationToken ct) => s.UnreadCountAsync(ct);

    // ---- Workspace
    public async Task<OrganisationProfile> GetOrganisationProfile(AppDbContext db, AccessGuard guard, CancellationToken ct) =>
        await db.Organisations.AsNoTracking().Where(o => o.Id == guard.OrganisationId).Select(o => new OrganisationProfile(o.Name, o.Slug, o.TimeZoneId)).FirstAsync(ct);

    public IReadOnlyList<string> GetTimeZones() =>
    [
        "Asia/Kolkata", "Asia/Dubai", "Asia/Singapore", "Asia/Colombo", "Asia/Kathmandu", "Asia/Dhaka", "Asia/Riyadh", "Asia/Qatar",
        "Europe/London", "Europe/Berlin", "America/New_York", "America/Los_Angeles", "Australia/Sydney", "UTC",
    ];
}
