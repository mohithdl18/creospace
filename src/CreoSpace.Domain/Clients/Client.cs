using CreoSpace.Domain.Common;
using CreoSpace.Domain.Organisations;

namespace CreoSpace.Domain.Clients;

public enum ClientStatus
{
    Lead,
    Active,
    OnHold,
    Archived,
}

public class Client : OrgEntity
{
    /// <summary>Human-readable code, e.g. CL-007, unique per organisation.</summary>
    public required string Code { get; set; }
    public required string BusinessName { get; set; }
    public string? Industry { get; set; }
    public string? Category { get; set; }
    public string? PrimaryContactName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? BrandGuidelinesUrl { get; set; }
    public string? InternalNotes { get; set; }
    public ClientStatus Status { get; set; } = ClientStatus.Active;

    // Social media and web
    public string? Website { get; set; }
    public string? Instagram { get; set; }
    public string? Facebook { get; set; }
    public string? YouTube { get; set; }
    public string? LinkedIn { get; set; }
    public string? OtherLink { get; set; }

    /// <summary>The uploaded logo (a file in this client's assets).</summary>
    public Guid? LogoFileId { get; set; }

    public Guid? AccountManagerId { get; set; }
    public Member? AccountManager { get; set; }
}
