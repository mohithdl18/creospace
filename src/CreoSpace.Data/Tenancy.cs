using CreoSpace.Domain.Identity;

namespace CreoSpace.Data;

/// <summary>
/// Who is acting, and in which organisation. Scoped per request (set from JWT claims) or per job iteration
/// (set explicitly by background jobs). When OrganisationId is null every tenant query returns nothing.
/// </summary>
public sealed class ActorContext
{
    public Guid? UserId { get; private set; }
    public Guid? OrganisationId { get; private set; }
    public Guid? MemberId { get; private set; }
    public AccountTier? Tier { get; private set; }
    public string? IpAddress { get; set; }

    /// <summary>True when running as the system (automations, scheduled jobs) rather than a user.</summary>
    public bool IsSystem { get; private set; }

    public bool IsAuthenticated => UserId is not null && OrganisationId is not null && MemberId is not null;

    public void SetUser(Guid userId, Guid organisationId, Guid memberId, AccountTier tier)
    {
        UserId = userId;
        OrganisationId = organisationId;
        MemberId = memberId;
        Tier = tier;
        IsSystem = false;
    }

    public void SetSystem(Guid organisationId)
    {
        UserId = null;
        MemberId = null;
        Tier = AccountTier.Owner;
        OrganisationId = organisationId;
        IsSystem = true;
    }

    /// <summary>Temporarily switch to a system actor for an organisation (used by automations), restoring afterwards.</summary>
    public IDisposable RunAsSystem(Guid organisationId)
    {
        var snapshot = (UserId, OrganisationId, MemberId, Tier, IsSystem);
        SetSystem(organisationId);
        return new Restore(() => (UserId, OrganisationId, MemberId, Tier, IsSystem) = snapshot);
    }

    public void Clear()
    {
        UserId = null;
        OrganisationId = null;
        MemberId = null;
        Tier = null;
        IsSystem = false;
    }

    private sealed class Restore(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
