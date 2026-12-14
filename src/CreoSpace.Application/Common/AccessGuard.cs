using CreoSpace.Data;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Common;

/// <summary>
/// Central authorisation. Every service calls this; GraphQL resolvers never decide access themselves.
/// Tenant isolation is already enforced by the DbContext query filter; this adds tier and resource rules.
/// </summary>
public sealed class AccessGuard(AppDbContext db)
{
    private readonly ActorContext _actor = db.Actor;

    public Guid OrganisationId => _actor.OrganisationId ?? throw new ForbiddenException("Not signed in to a workspace.");
    public Guid MemberId => _actor.MemberId ?? throw new ForbiddenException("Not signed in.");
    public AccountTier Tier => _actor.Tier ?? throw new ForbiddenException("Not signed in.");
    public bool IsSystem => _actor.IsSystem;

    public bool Has(Permission p) => _actor.IsSystem || (_actor.Tier is { } t && PermissionMatrix.Has(t, p));

    public void Require(Permission p)
    {
        if (!_actor.IsSystem && !_actor.IsAuthenticated) throw new ForbiddenException("Not signed in.");
        if (!Has(p)) throw new ForbiddenException();
    }

    public IReadOnlySet<Permission> Permissions =>
        _actor.Tier is { } t ? PermissionMatrix.For(t) : new HashSet<Permission>();

    /// <summary>Projects the caller may see.</summary>
    public IQueryable<Project> Projects()
    {
        var q = db.Projects.AsQueryable();
        if (_actor.IsSystem || Tier == AccountTier.Owner) return q;
        var me = MemberId;
        if (Tier == AccountTier.Manager)
            return q.Where(p => p.Visibility == ProjectVisibility.Organisation
                                || p.ProjectManagerId == me
                                || p.Members.Any(m => m.MemberId == me && !m.IsDeleted));

        return q.Where(p => p.ProjectManagerId == me
                            || p.Members.Any(m => m.MemberId == me && !m.IsDeleted)
                            || db.Tasks.Any(t => t.ProjectId == p.Id && t.AssigneeId == me));
    }

    /// <summary>Tasks the caller may see.</summary>
    public IQueryable<WorkTask> Tasks()
    {
        var q = db.Tasks.AsQueryable();
        if (_actor.IsSystem || Tier == AccountTier.Owner) return q;
        var me = MemberId;
        var projectIds = Projects().Select(p => p.Id);
        if (Tier == AccountTier.Manager)
            return q.Where(t => projectIds.Contains(t.ProjectId));

        // Creative: own tasks, tasks they collaborate on, and tasks in projects they are a member of.
        return q.Where(t => t.AssigneeId == me
                            || t.Collaborators.Any(c => c.MemberId == me && !c.IsDeleted)
                            || db.ProjectMembers.Any(pm => pm.ProjectId == t.ProjectId && pm.MemberId == me));
    }

    /// <summary>Clients the caller may see. Creative members only see clients of their projects / client teams.</summary>
    public IQueryable<Client> Clients()
    {
        var q = db.Clients.AsQueryable();
        if (_actor.IsSystem || Has(Permission.ViewAllClients)) return q;
        var me = MemberId;
        var clientIds = Projects().Where(p => p.ClientId != null).Select(p => p.ClientId!.Value);
        return q.Where(c => clientIds.Contains(c.Id) || c.Team.Any(t => t.MemberId == me && !t.IsDeleted));
    }

    /// <summary>Shoots the caller may see.</summary>
    public IQueryable<Shoot> Shoots()
    {
        var q = db.Shoots.AsQueryable();
        if (_actor.IsSystem || Has(Permission.ViewOrganisationCalendar)) return q;
        var me = MemberId;
        return q.Where(s => s.Crew.Any(c => c.MemberId == me && !c.IsDeleted));
    }

    public IQueryable<EditingAssignment> Edits()
    {
        var q = db.EditingAssignments.AsQueryable();
        if (_actor.IsSystem || Has(Permission.ViewOrganisationCalendar)) return q;
        var me = MemberId;
        return q.Where(e => e.EditorId == me);
    }

    public async Task<Project> GetProjectAsync(Guid id, CancellationToken ct) =>
        await Projects().FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Project", id);

    public async Task<WorkTask> GetTaskAsync(Guid id, CancellationToken ct) =>
        await Tasks().FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Task", id);
}
