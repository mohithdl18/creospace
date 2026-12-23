using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Tasks;

namespace CreoSpace.Domain.Organisations;

/// <summary>Which board a person works on. Tier 3 members are Production, Post-production or both; tiers 1–2 are Management.</summary>
public enum WorkArea
{
    Production = 1,
    PostProduction = 2,
    Both = 3,
    Management = 4,
}

/// <summary>The single "Role" chosen when inviting or managing someone: it sets both their tier and their work area.</summary>
public enum TeamRole
{
    /// <summary>Tier 3: shoots, moodboards, footage (e.g. cinematographer).</summary>
    Production,
    /// <summary>Tier 3: editing and posting (e.g. editor, social media).</summary>
    PostProduction,
    /// <summary>Tier 3: works on both boards.</summary>
    Both,
    /// <summary>Tier 2.</summary>
    Manager,
    /// <summary>Tier 1.</summary>
    Owner,
}

public static class TeamRoles
{
    public static (AccountTier Tier, WorkArea Area) Resolve(TeamRole role) => role switch
    {
        TeamRole.Production => (AccountTier.Creative, WorkArea.Production),
        TeamRole.PostProduction => (AccountTier.Creative, WorkArea.PostProduction),
        TeamRole.Both => (AccountTier.Creative, WorkArea.Both),
        TeamRole.Manager => (AccountTier.Manager, WorkArea.Management),
        _ => (AccountTier.Owner, WorkArea.Management),
    };

    public static TeamRole Of(AccountTier tier, WorkArea area) => tier switch
    {
        AccountTier.Owner => TeamRole.Owner,
        AccountTier.Manager => TeamRole.Manager,
        _ => area switch
        {
            WorkArea.Production => TeamRole.Production,
            WorkArea.PostProduction => TeamRole.PostProduction,
            _ => TeamRole.Both,
        },
    };

    /// <summary>Managers and owners can take anything; tier 3 only work on their own board(s).</summary>
    public static bool Covers(AccountTier tier, WorkArea area, TaskPhase phase) =>
        tier != AccountTier.Creative || area is WorkArea.Both or WorkArea.Management
        || (phase == TaskPhase.Production ? area == WorkArea.Production : area == WorkArea.PostProduction);

    public static string Label(TeamRole role) => role switch
    {
        TeamRole.Production => "Production",
        TeamRole.PostProduction => "Post-production",
        TeamRole.Both => "Production + Post-production",
        TeamRole.Manager => "Manager",
        _ => "Owner",
    };
}
