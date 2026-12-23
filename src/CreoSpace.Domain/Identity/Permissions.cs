namespace CreoSpace.Domain.Identity;

/// <summary>The three account tiers. Lower number = more authority.</summary>
public enum AccountTier
{
    /// <summary>Tier 1: everything, including workspace settings and who is a manager.</summary>
    Owner = 1,
    /// <summary>Tier 2: clients, day-to-day tasks, shoots, reminders and the team.</summary>
    Manager = 2,
    /// <summary>Tier 3: sees and works on the tasks and shoots assigned to them.</summary>
    Creative = 3,
}

/// <summary>What each tier may do. Checked on the server for every request; the UI only hides buttons.</summary>
public enum Permission
{
    // Workspace (tier 1)
    ManageOrganisationSettings,
    AssignAdministrativeTier,   // make someone an Owner or Manager

    // Team (tiers 1–2). Managers invite and manage Creatives; only Owners create Managers/Owners.
    ManageMembers,

    // Clients (tiers 1–2)
    ViewAllClients,
    ManageClients,

    // Work (tiers 1–2)
    ViewAllWork,                // every task, shoot and the whole calendar
    ManageTasks,                // create, edit, assign, delete any task
    ManageShoots,               // schedule, change, cancel shoots
    ManageReminders,            // managerial reminders on the calendar

    // Everyone
    UpdateOwnTask,              // move my cards, add links/notes to them
    RecordShootData,            // log footage handover for a shoot I filmed
    UploadFiles,
}

public static class PermissionMatrix
{
    private static readonly HashSet<Permission> Creative =
    [
        Permission.UpdateOwnTask,
        Permission.RecordShootData,
        Permission.UploadFiles,
    ];

    private static readonly HashSet<Permission> Manager =
    [
        .. Creative,
        Permission.ManageMembers,
        Permission.ViewAllClients,
        Permission.ManageClients,
        Permission.ViewAllWork,
        Permission.ManageTasks,
        Permission.ManageShoots,
        Permission.ManageReminders,
    ];

    private static readonly HashSet<Permission> Owner = [.. Enum.GetValues<Permission>()];

    public static IReadOnlySet<Permission> For(AccountTier tier) => tier switch
    {
        AccountTier.Owner => Owner,
        AccountTier.Manager => Manager,
        AccountTier.Creative => Creative,
        _ => new HashSet<Permission>(),
    };

    public static bool Has(AccountTier tier, Permission permission) => For(tier).Contains(permission);
}
