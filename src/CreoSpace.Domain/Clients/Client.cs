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
    public string? LogoUrl { get; set; }
    public string? Industry { get; set; }
    public string? Category { get; set; }
    public string? PrimaryContactName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? BrandGuidelinesUrl { get; set; }
    public string? InternalNotes { get; set; }
    public ClientStatus Status { get; set; } = ClientStatus.Active;

    public Guid? AccountManagerId { get; set; }
    public Member? AccountManager { get; set; }

    public List<ClientTeamMember> Team { get; set; } = [];
}

/// <summary>Assigned creative team for a client; also used for client-level access by Tier 3.</summary>
public class ClientTeamMember : OrgEntity
{
    public Guid ClientId { get; set; }
    public Guid MemberId { get; set; }
    public Member? Member { get; set; }
}
