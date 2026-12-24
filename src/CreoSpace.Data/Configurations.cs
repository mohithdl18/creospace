using System.Text.Json;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Planning;
using CreoSpace.Domain.Production;
using CreoSpace.Domain.Tasks;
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
        foreach (var link in new[] { nameof(Client.Website), nameof(Client.Instagram), nameof(Client.Facebook), nameof(Client.YouTube), nameof(Client.LinkedIn), nameof(Client.OtherLink) })
            b.Property(link).HasMaxLength(500);
        b.HasIndex(x => x.BusinessName).HasMethod("gin").HasOperators("gin_trgm_ops");
    }
}

internal sealed class TaskConfig : IEntityTypeConfiguration<WorkTask>
{
    public void Configure(EntityTypeBuilder<WorkTask> b)
    {
        b.ToTable("Tasks");
        b.Property(x => x.Title).HasMaxLength(300);
        b.Property(x => x.Key).HasMaxLength(24);
        b.Property(x => x.AssigneeIds).HasColumnType("uuid[]");
        b.Property(x => x.Links).HasColumnType("text[]");
        b.HasIndex(x => new { x.OrganisationId, x.Key }).IsUnique();
        b.HasIndex(x => new { x.OrganisationId, x.Phase, x.Stage, x.Rank });
        b.HasIndex(x => x.AssigneeIds).HasMethod("gin");
        b.HasIndex(x => x.ShootId);
        b.HasIndex(x => x.Title).HasMethod("gin").HasOperators("gin_trgm_ops");
        b.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.Shoot).WithMany().HasForeignKey(x => x.ShootId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class ShootConfig : IEntityTypeConfiguration<Shoot>
{
    public void Configure(EntityTypeBuilder<Shoot> b)
    {
        b.Property(x => x.Title).HasMaxLength(200);
        b.Property(x => x.Location).HasMaxLength(300);
        b.Property(x => x.Key).HasMaxLength(24);
        b.Property(x => x.CinematographerIds).HasColumnType("uuid[]");
        b.Property(x => x.MoodboardUrls).HasColumnType("text[]");
        b.HasIndex(x => new { x.OrganisationId, x.Key }).IsUnique();
        b.Property(x => x.DataLink).HasMaxLength(1000);
        b.Property(x => x.DataSizeGb).HasPrecision(10, 2);
        b.Ignore(x => x.HasData);
        b.HasIndex(x => new { x.OrganisationId, x.Date });
        b.HasIndex(x => x.CinematographerIds).HasMethod("gin");
        b.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.DataReceivedBy).WithMany().HasForeignKey(x => x.DataReceivedById).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class ReminderConfig : IEntityTypeConfiguration<Reminder>
{
    public void Configure(EntityTypeBuilder<Reminder> b)
    {
        b.Property(x => x.Title).HasMaxLength(300);
        b.Property(x => x.Key).HasMaxLength(24);
        b.HasIndex(x => new { x.OrganisationId, x.Key }).IsUnique();
        b.HasIndex(x => new { x.OrganisationId, x.Date });
        b.HasIndex(x => new { x.MemberId, x.Date });
        b.HasOne(x => x.Member).WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Client).WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.SetNull);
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
        b.HasIndex(x => new { x.OrganisationId, x.ClientId });
        b.HasIndex(x => x.FileName).HasMethod("gin").HasOperators("gin_trgm_ops");
    }
}
