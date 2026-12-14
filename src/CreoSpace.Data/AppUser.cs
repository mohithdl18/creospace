using CreoSpace.Domain.Common;
using Microsoft.AspNetCore.Identity;

namespace CreoSpace.Data;

/// <summary>A login. Workspace-specific details live on Member.</summary>
public class AppUser : IdentityUser<Guid>
{
    public AppUser() => Id = Guid.CreateVersion7();

    public string DisplayName { get; set; } = "";
    public Guid? LastOrganisationId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Rotating refresh token. Only the hash is stored; reuse of a rotated token revokes the family.</summary>
public class RefreshToken : Entity
{
    public Guid UserId { get; set; }
    public Guid OrganisationId { get; set; }
    public required string TokenHash { get; set; }
    public required string FamilyId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public string? ReplacedByHash { get; set; }
    public string? DeviceName { get; set; }

    public bool IsActive(DateTime nowUtc) => RevokedAtUtc is null && ExpiresAtUtc > nowUtc;
}
