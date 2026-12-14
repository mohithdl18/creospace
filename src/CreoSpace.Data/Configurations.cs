using System.Text.Json;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Reviews;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CreoSpace.Data;

internal static class Json
{
    private static readonly JsonSerializerOptions Options = new();

    public static PropertyBuilder<Dictionary<string, string>> AsJsonb(this PropertyBuilder<Dictionary<string, string>> p) =>
        p.HasColumnType("jsonb").HasConversion(
            v => JsonSerializer.Serialize(v, Options),
            v => JsonSerializer.Deserialize<Dictionary<string, string>>(v, Options) ?? new(),
            new ValueComparer<Dictionary<string, string>>(
                (a, b) => JsonSerializer.Serialize(a, Options) == JsonSerializer.Serialize(b, Options),
                v => JsonSerializer.Serialize(v, Options).GetHashCode(),
                v => new Dictionary<string, string>(v)));
}

internal sealed class AppUserConfig : IEntityTypeConfiguration<AppUser>
{
    public void Configure(EntityTypeBuilder<AppUser> b) => b.Property(x => x.DisplayName).HasMaxLength(120);
}

internal sealed class RefreshTokenConfig : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.HasIndex(x => x.TokenHash).IsUnique();
        b.HasIndex(x => new { x.UserId, x.FamilyId });
    }
}

internal sealed class OrganisationConfig : IEntityTypeConfiguration<Organisation>
{
    public void Configure(EntityTypeBuilder<Organisation> b)
    {
        b.Property(x => x.Name).HasMaxLength(160);
        b.Property(x => x.Slug).HasMaxLength(80);
        b.HasIndex(x => x.Slug).IsUnique();
        b.OwnsOne(x => x.Settings, s => s.ToJson());
        b.HasQueryFilter(x => !x.IsDeleted);
    }
}

internal sealed class MemberConfig : IEntityTypeConfiguration<Member>
{
    public void Configure(EntityTypeBuilder<Member> b)
    {
        b.Property(x => x.DisplayName).HasMaxLength(120);
        b.Property(x => x.Email).HasMaxLength(256);
        b.HasIndex(x => new { x.OrganisationId, x.UserId }).IsUnique();
        b.HasIndex(x => x.UserId);
        b.HasOne(x => x.Department).WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InvitationConfig : IEntityTypeConfiguration<Invitation>
{
    public void Configure(EntityTypeBuilder<Invitation> b) => b.HasIndex(x => x.TokenHash).IsUnique();
}

internal sealed class ClientConfig : IEntityTypeConfiguration<Client>
{
    public void Configure(EntityTypeBuilder<Client> b)
    {
        b.Property(x => x.BusinessName).HasMaxLength(200);
        b.HasIndex(x => new { x.OrganisationId, x.Code }).IsUnique();
        b.HasOne(x => x.AccountManager).WithMany().HasForeignKey(x => x.AccountManagerId).OnDelete(DeleteBehavior.SetNull);
        b.HasMany(x => x.Team).WithOne().HasForeignKey(x => x.ClientId);
        b.HasIndex(x => x.BusinessName).HasMethod("gin").HasOperators("gin_trgm_ops");
    }
}

internal sealed class ClientTeamConfig : IEntityTypeConfiguration<ClientTeamMember>
{
    public void Configure(EntityTypeBuilder<ClientTeamMember> b) =>
        b.HasIndex(x => new { x.ClientId, x.MemberId }).IsUnique().HasFilter("\"IsDeleted\" = false");
}

internal sealed class ProjectConfig : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> b)
    {
        b.Property(x => x.Key).HasMaxLength(10);
        b.Property(x => x.Name).HasMaxLength(200);
        b.HasIndex(x => new { x.OrganisationId, x.Key }).IsUnique();
        b.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.ProjectManager).WithMany().HasForeignKey(x => x.ProjectManagerId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.Workflow).WithMany().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Members).WithOne().HasForeignKey(x => x.ProjectId);
        b.HasMany(x => x.Milestones).WithOne().HasForeignKey(x => x.ProjectId);
    }
}

internal sealed class ProjectMemberConfig : IEntityTypeConfiguration<ProjectMember>
{
    public void Configure(EntityTypeBuilder<ProjectMember> b)
    {
        b.HasIndex(x => new { x.ProjectId, x.MemberId }).IsUnique().HasFilter("\"IsDeleted\" = false");
        b.HasIndex(x => x.MemberId);
        b.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId);
    }
}

internal sealed class WorkflowConfig : IEntityTypeConfiguration<Workflow>
{
    public void Configure(EntityTypeBuilder<Workflow> b)
    {
        b.HasMany(x => x.Stages).WithOne().HasForeignKey(x => x.WorkflowId);
        b.HasMany(x => x.Transitions).WithOne().HasForeignKey(x => x.WorkflowId);
    }
}

internal sealed class SprintConfig : IEntityTypeConfiguration<Sprint>
{
    public void Configure(EntityTypeBuilder<Sprint> b) => b.HasIndex(x => new { x.ProjectId, x.State });
}

internal sealed class TaskConfig : IEntityTypeConfiguration<WorkTask>
{
    public void Configure(EntityTypeBuilder<WorkTask> b)
    {
        b.ToTable("Tasks");
        b.Property(x => x.Title).HasMaxLength(300);
        b.Property(x => x.Key).HasMaxLength(24);
        b.Property(x => x.EstimatedHours).HasPrecision(8, 2);
        b.Property(x => x.LoggedHours).HasPrecision(8, 2);
        b.Property(x => x.CustomFields).AsJsonb();
        b.HasIndex(x => new { x.OrganisationId, x.Key }).IsUnique();
        b.HasIndex(x => new { x.ProjectId, x.StageId, x.Rank });
        b.HasIndex(x => new { x.AssigneeId, x.DueDate });
        b.HasIndex(x => x.ParentTaskId);
        b.HasIndex(x => x.SprintId);
        b.HasIndex(x => x.Title).HasMethod("gin").HasOperators("gin_trgm_ops");
        b.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.TaskType).WithMany().HasForeignKey(x => x.TaskTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.ParentTask).WithMany().HasForeignKey(x => x.ParentTaskId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Epic).WithMany().HasForeignKey(x => x.EpicId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.Sprint).WithMany().HasForeignKey(x => x.SprintId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.Stage).WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Assignee).WithMany().HasForeignKey(x => x.AssigneeId).OnDelete(DeleteBehavior.SetNull);
        b.HasMany(x => x.Collaborators).WithOne().HasForeignKey(x => x.TaskId);
        b.HasMany(x => x.Checklist).WithOne().HasForeignKey(x => x.TaskId);
    }
}

internal sealed class TaskCommentConfig : IEntityTypeConfiguration<TaskComment>
{
    public void Configure(EntityTypeBuilder<TaskComment> b)
    {
        b.HasIndex(x => x.TaskId);
        b.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId);
    }
}

internal sealed class TaskHistoryConfig : IEntityTypeConfiguration<TaskHistory>
{
    public void Configure(EntityTypeBuilder<TaskHistory> b) => b.HasIndex(x => new { x.TaskId, x.AtUtc });
}

internal sealed class TimeLogConfig : IEntityTypeConfiguration<TimeLog>
{
    public void Configure(EntityTypeBuilder<TimeLog> b)
    {
        b.Property(x => x.Hours).HasPrecision(6, 2);
        b.HasIndex(x => new { x.MemberId, x.Date });
    }
}

internal sealed class TaskDependencyConfig : IEntityTypeConfiguration<TaskDependency>
{
    public void Configure(EntityTypeBuilder<TaskDependency> b) =>
        b.HasIndex(x => new { x.TaskId, x.DependsOnTaskId }).IsUnique().HasFilter("\"IsDeleted\" = false");
}

internal sealed class ShootConfig : IEntityTypeConfiguration<Shoot>
{
    public void Configure(EntityTypeBuilder<Shoot> b)
    {
        b.Property(x => x.Title).HasMaxLength(200);
        b.HasIndex(x => new { x.OrganisationId, x.Code }).IsUnique();
        b.HasIndex(x => new { x.OrganisationId, x.StartUtc });
        b.Ignore(x => x.BlockStartUtc);
        b.Ignore(x => x.IsActiveForScheduling);
        b.OwnsMany(x => x.ProductionChecklist, c => c.ToJson());
        b.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.SetNull);
        b.HasMany(x => x.Crew).WithOne(x => x.Shoot).HasForeignKey(x => x.ShootId);
        b.HasMany(x => x.Equipment).WithOne().HasForeignKey(x => x.ShootId);
    }
}

internal sealed class ShootCrewConfig : IEntityTypeConfiguration<ShootCrewAssignment>
{
    public void Configure(EntityTypeBuilder<ShootCrewAssignment> b)
    {
        b.HasIndex(x => new { x.MemberId, x.ShootId });
        b.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId);
    }
}

internal sealed class EquipmentBookingConfig : IEntityTypeConfiguration<EquipmentBooking>
{
    public void Configure(EntityTypeBuilder<EquipmentBooking> b)
    {
        b.HasIndex(x => new { x.EquipmentId, x.StartUtc });
        b.HasOne(x => x.Equipment).WithMany().HasForeignKey(x => x.EquipmentId);
    }
}

internal sealed class EditingAssignmentConfig : IEntityTypeConfiguration<EditingAssignment>
{
    public void Configure(EntityTypeBuilder<EditingAssignment> b)
    {
        b.Property(x => x.EstimatedHours).HasPrecision(8, 2);
        b.HasIndex(x => new { x.OrganisationId, x.Code }).IsUnique();
        b.HasIndex(x => new { x.OrganisationId, x.SourceKey }).IsUnique().HasFilter("\"SourceKey\" IS NOT NULL");
        b.HasIndex(x => new { x.EditorId, x.DeadlineUtc });
        b.HasIndex(x => x.TaskId).IsUnique();
        b.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId);
        b.HasOne(x => x.Shoot).WithMany().HasForeignKey(x => x.ShootId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.Editor).WithMany().HasForeignKey(x => x.EditorId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class LeaveConfig : IEntityTypeConfiguration<EmployeeLeave>
{
    public void Configure(EntityTypeBuilder<EmployeeLeave> b)
    {
        b.HasIndex(x => new { x.MemberId, x.StartUtc });
        b.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId);
    }
}

internal sealed class CalendarEventConfig : IEntityTypeConfiguration<CalendarEvent>
{
    public void Configure(EntityTypeBuilder<CalendarEvent> b) => b.HasIndex(x => new { x.OrganisationId, x.StartUtc });
}

internal sealed class DeliverableConfig : IEntityTypeConfiguration<Deliverable>
{
    public void Configure(EntityTypeBuilder<Deliverable> b)
    {
        b.HasIndex(x => x.TaskId);
        b.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId);
        b.HasMany(x => x.Versions).WithOne().HasForeignKey(x => x.DeliverableId);
    }
}

internal sealed class DeliverableVersionConfig : IEntityTypeConfiguration<DeliverableVersion>
{
    public void Configure(EntityTypeBuilder<DeliverableVersion> b)
    {
        b.HasIndex(x => new { x.DeliverableId, x.Number }).IsUnique();
        b.HasOne(x => x.SubmittedBy).WithMany().HasForeignKey(x => x.SubmittedById);
    }
}

internal sealed class ReviewCommentConfig : IEntityTypeConfiguration<ReviewComment>
{
    public void Configure(EntityTypeBuilder<ReviewComment> b)
    {
        b.Property(x => x.TimestampSeconds).HasPrecision(10, 3);
        b.HasIndex(x => x.DeliverableVersionId);
        b.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId);
    }
}

internal sealed class NotificationConfig : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.HasIndex(x => new { x.RecipientMemberId, x.DedupeKey }).IsUnique();
        b.HasIndex(x => new { x.RecipientMemberId, x.ReadAtUtc, x.CreatedAtUtc });
    }
}

internal sealed class DeviceConfig : IEntityTypeConfiguration<DeviceRegistration>
{
    public void Configure(EntityTypeBuilder<DeviceRegistration> b) => b.HasIndex(x => x.PushToken).IsUnique();
}

internal sealed class AutomationLogConfig : IEntityTypeConfiguration<AutomationExecutionLog>
{
    public void Configure(EntityTypeBuilder<AutomationExecutionLog> b) =>
        b.HasIndex(x => new { x.RuleId, x.IdempotencyKey }).IsUnique();
}

internal sealed class AuditLogConfig : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> b)
    {
        b.Property(x => x.ChangesJson).HasColumnType("jsonb");
        b.HasIndex(x => new { x.OrganisationId, x.AtUtc });
        b.HasIndex(x => new { x.EntityType, x.EntityId });
    }
}

internal sealed class FileAssetConfig : IEntityTypeConfiguration<FileAsset>
{
    public void Configure(EntityTypeBuilder<FileAsset> b)
    {
        b.HasIndex(x => new { x.OrganisationId, x.ProjectId });
        b.HasIndex(x => x.TaskId);
        b.HasIndex(x => x.FileName).HasMethod("gin").HasOperators("gin_trgm_ops");
    }
}

internal sealed class SavedViewConfig : IEntityTypeConfiguration<SavedView>
{
    public void Configure(EntityTypeBuilder<SavedView> b)
    {
        b.Property(x => x.StateJson).HasColumnType("jsonb");
        b.HasIndex(x => new { x.MemberId, x.Page });
    }
}

internal sealed class StageSnapshotConfig : IEntityTypeConfiguration<StageSnapshot>
{
    public void Configure(EntityTypeBuilder<StageSnapshot> b) =>
        b.HasIndex(x => new { x.ProjectId, x.Date, x.StageId }).IsUnique();
}
