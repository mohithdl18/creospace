using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Planning;
using CreoSpace.Domain.Production;
using CreoSpace.Domain.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace CreoSpace.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options, ActorContext actor)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    private readonly ActorContext _actor = actor;

    /// <summary>Referenced by every tenant query filter. EF re-evaluates it per query.</summary>
    private Guid CurrentOrganisationId => _actor.OrganisationId ?? Guid.Empty;

    public ActorContext Actor => _actor;

    // Identity & organisation
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Organisation> Organisations => Set<Organisation>();
    public DbSet<Member> Members => Set<Member>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Invitation> Invitations => Set<Invitation>();

    // Clients
    public DbSet<Client> Clients => Set<Client>();

    // Work
    public DbSet<WorkTask> Tasks => Set<WorkTask>();
    public DbSet<Shoot> Shoots => Set<Shoot>();
    public DbSet<Reminder> Reminders => Set<Reminder>();

    // Operations
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<DeviceRegistration> Devices => Set<DeviceRegistration>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<FileAsset> Files => Set<FileAsset>();

    /// <summary>Optional reason recorded on audit rows written by the next SaveChanges (e.g. override reasons).</summary>
    public string? PendingAuditReason { get; set; }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.HasPostgresExtension("pg_trgm");
        b.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        foreach (var et in b.Model.GetEntityTypes().ToList())
        {
            var clr = et.ClrType;
            // Ids are created in code (UUIDv7). Telling EF they're never store-generated makes a new child added to a
            // tracked parent's collection an INSERT, rather than being mistaken for an existing row.
            if (typeof(Entity).IsAssignableFrom(clr) && et.BaseType is null && et.FindPrimaryKey()?.Properties is [{ Name: nameof(Entity.Id) }])
                b.Entity(clr).Property(nameof(Entity.Id)).ValueGeneratedNever();

            if (typeof(OrgEntity).IsAssignableFrom(clr))
            {
                b.Entity(clr).Property(nameof(OrgEntity.Version)).IsConcurrencyToken();
                b.Entity(clr).HasIndex(nameof(IOrganisationScoped.OrganisationId));
            }

            if (typeof(IOrganisationScoped).IsAssignableFrom(clr) && et.BaseType is null)
            {
                GetType().GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)!
                    .MakeGenericMethod(clr).Invoke(this, [b]);
            }
        }
    }

    private void ApplyTenantFilter<T>(ModelBuilder b) where T : class, IOrganisationScoped
    {
        Expression<Func<T, bool>> filter = typeof(ISoftDeletable).IsAssignableFrom(typeof(T))
            ? e => e.OrganisationId == CurrentOrganisationId && !EF.Property<bool>(e, nameof(ISoftDeletable.IsDeleted))
            : e => e.OrganisationId == CurrentOrganisationId;
        b.Entity<T>().HasQueryFilter(filter);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        SaveChangesAsync(acceptAllChangesOnSuccess).GetAwaiter().GetResult();

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var audits = new List<AuditLog>();

        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            if (entry.State is EntityState.Detached or EntityState.Unchanged) continue;

            if (entry.Entity is IOrganisationScoped scoped)
                GuardTenant(entry, scoped);

            if (entry.Entity is ISoftDeletable soft && entry.State == EntityState.Deleted)
            {
                entry.State = EntityState.Modified;
                soft.IsDeleted = true;
                soft.DeletedAtUtc = now;
            }

            if (entry.Entity is OrgEntity versioned && entry.State == EntityState.Modified)
                versioned.Version++;

            if (entry.Entity is IAuditable auditable)
            {
                if (entry.State == EntityState.Added)
                {
                    auditable.CreatedAtUtc = now;
                    auditable.CreatedByUserId = _actor.UserId;
                }
                else if (entry.State == EntityState.Modified)
                {
                    auditable.UpdatedAtUtc = now;
                    auditable.UpdatedByUserId = _actor.UserId;
                }
            }

            if (entry.Entity is OrgEntity && entry.Entity is not Notification)
                audits.Add(BuildAudit(entry, now));
            else if (entry.State == EntityState.Modified && _actor.OrganisationId is { } actorOrg &&
                     (entry.Entity is Organisation org && org.Id == actorOrg || entry.Entity is OrganisationSettings))
                audits.Add(BuildAudit(entry, now, actorOrg)); // workspace profile and policy changes
        }

        if (audits.Count > 0) AuditLogs.AddRange(audits);
        PendingAuditReason = null;
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    /// <summary>Defence in depth: nothing can be written into, or moved to, another organisation.</summary>
    private void GuardTenant(EntityEntry entry, IOrganisationScoped scoped)
    {
        if (_actor.OrganisationId is not { } orgId)
            throw new ForbiddenException("No organisation context for this write.");

        if (entry.State == EntityState.Added)
        {
            if (scoped.OrganisationId == Guid.Empty) scoped.OrganisationId = orgId;
            else if (scoped.OrganisationId != orgId) throw new ForbiddenException("Cross-organisation write blocked.");
            return;
        }

        var original = (Guid)entry.Property(nameof(IOrganisationScoped.OrganisationId)).OriginalValue!;
        if (original != orgId || scoped.OrganisationId != orgId)
            throw new ForbiddenException("Cross-organisation write blocked.");
    }

    private AuditLog BuildAudit(EntityEntry entry, DateTime now, Guid? workspaceId = null)
    {
        var changes = new Dictionary<string, object?>();
        foreach (var p in entry.Properties)
        {
            if (p.Metadata.Name is nameof(OrgEntity.Version) or nameof(IAuditable.UpdatedAtUtc) or nameof(IAuditable.UpdatedByUserId)) continue;
            if (entry.State == EntityState.Modified && !p.IsModified) continue;
            changes[p.Metadata.Name] = entry.State == EntityState.Modified
                ? new { from = p.OriginalValue, to = p.CurrentValue }
                : p.CurrentValue;
        }

        var action = entry.State switch
        {
            EntityState.Added => "Created",
            EntityState.Modified when entry.Entity is ISoftDeletable { IsDeleted: true } &&
                                      entry.Property(nameof(ISoftDeletable.IsDeleted)).IsModified => "Deleted",
            EntityState.Modified => "Updated",
            _ => entry.State.ToString(),
        };

        return new AuditLog
        {
            OrganisationId = workspaceId ?? (((IOrganisationScoped)entry.Entity).OrganisationId == Guid.Empty
                ? _actor.OrganisationId!.Value
                : ((IOrganisationScoped)entry.Entity).OrganisationId),
            UserId = _actor.UserId,
            EntityType = entry.Metadata.ClrType.Name,
            EntityId = workspaceId is { } w ? w : ((Entity)entry.Entity).Id,
            Action = action,
            ChangesJson = JsonSerializer.Serialize(changes, JsonOptions),
            Reason = PendingAuditReason,
            IpAddress = _actor.IpAddress,
            AtUtc = now,
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    /// <summary>Atomically reserve the next task number in this workspace (T-001, T-002 …).</summary>
    public async Task<int> NextReminderNumberAsync(CancellationToken ct)
    {
        var orgId = CurrentOrganisationId;
        var numbers = await Database
            .SqlQuery<int>($"""UPDATE "Organisations" SET "ReminderSequence" = "ReminderSequence" + 1 WHERE "Id" = {orgId} RETURNING "ReminderSequence" AS "Value" """)
            .ToListAsync(ct);
        return numbers.Count == 1 ? numbers[0] : throw new NotFoundException("Organisation", orgId);
    }

    public async Task<int> NextShootNumberAsync(CancellationToken ct)
    {
        var orgId = CurrentOrganisationId;
        var numbers = await Database
            .SqlQuery<int>($"""UPDATE "Organisations" SET "ShootSequence" = "ShootSequence" + 1 WHERE "Id" = {orgId} RETURNING "ShootSequence" AS "Value" """)
            .ToListAsync(ct);
        return numbers.Count == 1 ? numbers[0] : throw new NotFoundException("Organisation", orgId);
    }

    public async Task<int> NextTaskNumberAsync(CancellationToken ct)
    {
        var orgId = CurrentOrganisationId;
        var numbers = await Database
            .SqlQuery<int>($"""UPDATE "Organisations" SET "TaskSequence" = "TaskSequence" + 1 WHERE "Id" = {orgId} RETURNING "TaskSequence" AS "Value" """)
            .ToListAsync(ct);
        return numbers.Count == 1 ? numbers[0] : throw new NotFoundException("Organisation", orgId);
    }
}
