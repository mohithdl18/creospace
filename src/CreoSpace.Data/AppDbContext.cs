using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Reviews;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;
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

    // Clients & projects
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<ClientTeamMember> ClientTeamMembers => Set<ClientTeamMember>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<Milestone> Milestones => Set<Milestone>();
    public DbSet<Epic> Epics => Set<Epic>();
    public DbSet<Sprint> Sprints => Set<Sprint>();
    public DbSet<SprintSnapshot> SprintSnapshots => Set<SprintSnapshot>();
    public DbSet<Label> Labels => Set<Label>();

    // Workflows & tasks
    public DbSet<Workflow> Workflows => Set<Workflow>();
    public DbSet<WorkflowStage> WorkflowStages => Set<WorkflowStage>();
    public DbSet<WorkflowTransition> WorkflowTransitions => Set<WorkflowTransition>();
    public DbSet<TaskType> TaskTypes => Set<TaskType>();
    public DbSet<WorkTask> Tasks => Set<WorkTask>();
    public DbSet<TaskCollaborator> TaskCollaborators => Set<TaskCollaborator>();
    public DbSet<ChecklistItem> ChecklistItems => Set<ChecklistItem>();
    public DbSet<TaskDependency> TaskDependencies => Set<TaskDependency>();
    public DbSet<TaskComment> TaskComments => Set<TaskComment>();
    public DbSet<TaskAttachment> TaskAttachments => Set<TaskAttachment>();
    public DbSet<TaskHistory> TaskHistory => Set<TaskHistory>();
    public DbSet<TimeLog> TimeLogs => Set<TimeLog>();

    // Scheduling
    public DbSet<Shoot> Shoots => Set<Shoot>();
    public DbSet<ShootCrewAssignment> ShootCrew => Set<ShootCrewAssignment>();
    public DbSet<Equipment> Equipment => Set<Equipment>();
    public DbSet<EquipmentBooking> EquipmentBookings => Set<EquipmentBooking>();
    public DbSet<EditingAssignment> EditingAssignments => Set<EditingAssignment>();
    public DbSet<EmployeeLeave> Leave => Set<EmployeeLeave>();
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();

    // Reviews
    public DbSet<Deliverable> Deliverables => Set<Deliverable>();
    public DbSet<DeliverableVersion> DeliverableVersions => Set<DeliverableVersion>();
    public DbSet<ReviewComment> ReviewComments => Set<ReviewComment>();
    public DbSet<Approval> Approvals => Set<Approval>();

    // Operations
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<DeviceRegistration> Devices => Set<DeviceRegistration>();
    public DbSet<AutomationRule> AutomationRules => Set<AutomationRule>();
    public DbSet<AutomationExecutionLog> AutomationLogs => Set<AutomationExecutionLog>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<FileAsset> Files => Set<FileAsset>();
    public DbSet<SavedView> SavedViews => Set<SavedView>();
    public DbSet<StageSnapshot> StageSnapshots => Set<StageSnapshot>();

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

            if (entry.Entity is OrgEntity && entry.Entity is not Notification && entry.Entity is not CreoSpace.Domain.Tasks.TaskHistory)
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

    /// <summary>Atomically reserve the next task number for a project.</summary>
    public async Task<int> NextTaskNumberAsync(Guid projectId, CancellationToken ct)
    {
        var orgId = CurrentOrganisationId;
        var numbers = await Database
            .SqlQuery<int>($"""UPDATE "Projects" SET "TaskSequence" = "TaskSequence" + 1 WHERE "Id" = {projectId} AND "OrganisationId" = {orgId} RETURNING "TaskSequence" AS "Value" """)
            .ToListAsync(ct);
        return numbers.Count == 1 ? numbers[0] : throw new NotFoundException("Project", projectId);
    }
}
