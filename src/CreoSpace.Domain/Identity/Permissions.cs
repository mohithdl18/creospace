namespace CreoSpace.Domain.Identity;

/// <summary>The three account tiers. Lower number = more authority.</summary>
public enum AccountTier
{
    Owner = 1,
    Manager = 2,
    Creative = 3,
}

/// <summary>Coarse capabilities. Resource-level rules (e.g. "only my own task") are applied on top in services.</summary>
public enum Permission
{
    // Organisation
    ManageOrganisationSettings,
    ManageSecuritySettings,
    TransferOwnership,
    ViewAuditLog,
    ManageMembers,          // invite / deactivate
    AssignAdministrativeTier,

    // Clients
    ViewAllClients,
    ManageClients,

    // Projects
    CreateProjects,
    ManageProjects,
    ViewAllProjects,
    DeleteProjects,

    // Tasks
    CreateTasks,
    AssignTasks,
    EditAnyTask,
    DeleteTasks,
    ChangeDeadlines,
    MoveAnyTask,
    MoveOwnTask,
    UpdateOwnTask,
    BulkEditTasks,

    // Workflows & configuration
    ManageWorkflows,
    ManageTaskTypes,
    ManageAutomations,

    // Sprints
    ManageSprints,

    // Scheduling
    ManageShoots,
    ManageEditingSchedule,
    ViewOrganisationCalendar,
    OverrideScheduleConflicts,
    ManageLeave,

    // Reviews
    SubmitWork,
    ReviewWork,
    ApproveDeliverables,

    // Reporting & people
    ViewReports,
    ViewOrganisationReports,
    ViewWorkload,
    ExportReports,
    SendAnnouncements,

    // Files
    UploadFiles,
}

/// <summary>
/// The permission matrix from the product spec (§5). This is the single source of truth;
/// the UI asks the API for the caller's permissions rather than duplicating this table.
/// </summary>
public static class PermissionMatrix
{
    private static readonly HashSet<Permission> Creative =
    [
        Permission.MoveOwnTask,
        Permission.UpdateOwnTask,
        Permission.SubmitWork,
        Permission.UploadFiles,
    ];

    private static readonly HashSet<Permission> Manager =
    [
        .. Creative,
        Permission.ViewAllClients,
        Permission.ManageClients,
        Permission.CreateProjects,
        Permission.ManageProjects,
        Permission.ViewAllProjects,
        Permission.CreateTasks,
        Permission.AssignTasks,
        Permission.EditAnyTask,
        Permission.ChangeDeadlines,
        Permission.MoveAnyTask,
        Permission.BulkEditTasks,
        Permission.ManageSprints,
        Permission.ManageShoots,
        Permission.ManageEditingSchedule,
        Permission.ViewOrganisationCalendar,
        Permission.ManageLeave,
        Permission.ReviewWork,
        Permission.ApproveDeliverables,
        Permission.ViewReports,
        Permission.ViewWorkload,
        Permission.ExportReports,
        Permission.SendAnnouncements,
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
