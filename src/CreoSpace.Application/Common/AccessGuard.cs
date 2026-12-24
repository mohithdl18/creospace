using CreoSpace.Data;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Planning;
using CreoSpace.Domain.Production;
using CreoSpace.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Common;

/// <summary>
/// Central authorisation. Every service calls this; GraphQL resolvers never decide access themselves.
/// Workspace isolation is enforced by the DbContext query filter; this adds the tier rules:
/// Owners and Managers see all work; Creatives see only what is assigned to them.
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

    private bool SeesAll => _actor.IsSystem || Has(Permission.ViewAllWork);

    /// <summary>Tasks the caller may see: all for tiers 1–2, only their own for tier 3.</summary>
    public IQueryable<WorkTask> Tasks()
    {
        var q = db.Tasks.AsQueryable();
        if (SeesAll) return q;
        var me = MemberId;
        return q.Where(t => t.AssigneeIds.Contains(me));
    }

    /// <summary>Shoots the caller may see: all for tiers 1–2, the ones they film for tier 3.</summary>
    public IQueryable<Shoot> Shoots()
    {
        var q = db.Shoots.AsQueryable();
        if (SeesAll) return q;
        var me = MemberId;
        return q.Where(s => s.CinematographerIds.Contains(me) || db.Tasks.Any(t => t.ShootId == s.Id && t.AssigneeIds.Contains(me)));
    }

    /// <summary>Managerial reminders: tiers 1–2 see all; tier 3 never sees them.</summary>
    public IQueryable<Reminder> Reminders()
    {
        if (!Has(Permission.ManageReminders)) return db.Reminders.Where(_ => false);
        return db.Reminders.AsQueryable();
    }

    /// <summary>Clients the caller may see. Tier 3 only sees clients of their own tasks and shoots (names only).</summary>
    public IQueryable<Client> Clients()
    {
        var q = db.Clients.AsQueryable();
        if (_actor.IsSystem || Has(Permission.ViewAllClients)) return q;
        var taskClients = Tasks().Where(t => t.ClientId != null).Select(t => t.ClientId!.Value);
        var shootClients = Shoots().Where(s => s.ClientId != null).Select(s => s.ClientId!.Value);
        return q.Where(c => taskClients.Contains(c.Id) || shootClients.Contains(c.Id));
    }

    public async Task<WorkTask> GetTaskAsync(Guid id, CancellationToken ct) =>
        await Tasks().FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Task", id);

    public async Task<Shoot> GetShootAsync(Guid id, CancellationToken ct) =>
        await Shoots().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Shoot", id);
}
