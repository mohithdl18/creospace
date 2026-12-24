using CreoSpace.UI.GraphQL;

namespace CreoSpace.UI.Services;

/// <summary>Board columns, labels and colours shared by the Tasks, Calendar and Production screens (mirrors the server's TaskStages).</summary>
public static class Work
{
    public static readonly TaskStage[] ProductionStages = [TaskStage.Schedule, TaskStage.Moodboard, TaskStage.ShootDone, TaskStage.DataHandover];
    public static readonly TaskStage[] PostStages = [TaskStage.Assigned, TaskStage.Editing, TaskStage.Review, TaskStage.ReadyToPost, TaskStage.Posted];

    public static TaskStage[] Stages(TaskPhase phase) => phase == TaskPhase.Production ? ProductionStages : PostStages;
    public static TaskPhase PhaseOf(TaskStage s) => ProductionStages.Contains(s) ? TaskPhase.Production : TaskPhase.PostProduction;
    public static bool IsFinal(TaskStage s) => s is TaskStage.DataHandover or TaskStage.Posted;

    public static string Label(TaskStage s) => s switch
    {
        TaskStage.Schedule => "Schedule",
        TaskStage.Moodboard => "Moodboard",
        TaskStage.ShootDone => "Done",
        TaskStage.DataHandover => "Data handover",
        TaskStage.Assigned => "Assigned",
        TaskStage.Editing => "Editing",
        TaskStage.Review => "Review",
        TaskStage.ReadyToPost => "Ready to post",
        TaskStage.Posted => "Done",
        _ => s.ToString(),
    };

    public static string Label(TaskPhase p) => p == TaskPhase.Production ? "Production" : "Post-production";

    /// <summary>CSS class for the three colours: shoots P01 (dark blue), tasks T01 (light blue), reminders R01 (purple).</summary>
    public static string CssClass(CalendarCategory c) => c switch
    {
        CalendarCategory.Production => "cat-prod",
        CalendarCategory.PostProduction => "cat-post",
        _ => "cat-mgr",
    };

    // ---- Priority: P1 urgent (red) → P4 low (green)
    public static readonly Priority[] Priorities = [Priority.P1, Priority.P2, Priority.P3, Priority.P4];
    public static string Code(Priority p) => p.ToString(); // "P1"
    public static string Label(Priority p) => p switch
    {
        Priority.P1 => "P1 · Urgent",
        Priority.P2 => "P2 · High",
        Priority.P3 => "P3 · Normal",
        _ => "P4 · Low",
    };
    public static string PrioClass(Priority p) => "prio-" + p.ToString().ToLowerInvariant();

    /// <summary>"Created 24 Dec, 1:05 pm" in the viewer's local time.</summary>
    public static string Created(DateTimeOffset utc) => "Created " + utc.ToLocalTime().ToString("d MMM, h:mm tt").Replace("AM", "am").Replace("PM", "pm");

    public static string CssClass(TaskPhase p) => p == TaskPhase.Production ? "cat-prod" : "cat-post";

    public static string Label(CalendarCategory c) => c switch
    {
        CalendarCategory.Production => "Production",
        CalendarCategory.PostProduction => "Post-production",
        _ => "Reminders",
    };

    /// <summary>The number prefix for each colour: P (shoots), T (tasks), R (reminders).</summary>
    public static string Prefix(CalendarCategory c) => c switch
    {
        CalendarCategory.Production => "P",
        CalendarCategory.PostProduction => "T",
        _ => "R",
    };

    public static readonly CalendarCategory[] Categories = [CalendarCategory.Production, CalendarCategory.PostProduction, CalendarCategory.Managerial];

    /// <summary>Distinct, readable colours for cinematographers on the shoot calendar (stable per person).</summary>
    private static readonly string[] Palette = ["#7C5CFF", "#0EA5E9", "#F97316", "#10B981", "#E11D48", "#A16207", "#6366F1", "#14B8A6", "#DB2777", "#65A30D"];

    public static string PersonColour(Guid? id, IReadOnlyList<Guid> order)
    {
        if (id is not { } g) return "#9CA3AF";
        var i = order.ToList().IndexOf(g);
        return Palette[(i < 0 ? Math.Abs(g.GetHashCode()) : i) % Palette.Length];
    }

    public static string Time(TimeOnly t) => t.ToString(t.Minute == 0 ? "h tt" : "h:mm tt").ToLowerInvariant();

    public static string Due(DateOnly? due, DateOnly today) => due switch
    {
        null => "",
        { } d when d == today => "Today",
        { } d when d == today.AddDays(1) => "Tomorrow",
        { } d when d == today.AddDays(-1) => "Yesterday",
        { } d => d.ToString(d.Year == today.Year ? "d MMM" : "d MMM yyyy"),
    };

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    // ---- Roles (mirrors the server's TeamRoles)
    public static TeamRole RoleOf(AccountTier tier, WorkArea area) => tier switch
    {
        AccountTier.Owner => TeamRole.Owner,
        AccountTier.Manager => TeamRole.Manager,
        _ => area switch { WorkArea.Production => TeamRole.Production, WorkArea.PostProduction => TeamRole.PostProduction, _ => TeamRole.Both },
    };

    public static string Label(TeamRole r) => r switch
    {
        TeamRole.Production => "Production",
        TeamRole.PostProduction => "Post-production",
        TeamRole.Both => "Production + Post-production",
        TeamRole.Manager => "Manager",
        _ => "Owner",
    };

    public static string Tier(TeamRole r) => r switch { TeamRole.Owner => "Tier 1", TeamRole.Manager => "Tier 2", _ => "Tier 3" };

    /// <summary>Can this person be given work on this board? Managers and owners can take anything.</summary>
    public static bool Covers(AccountTier tier, WorkArea area, TaskPhase phase) =>
        tier != AccountTier.Creative || area is WorkArea.Both or WorkArea.Management
        || (phase == TaskPhase.Production ? area == WorkArea.Production : area == WorkArea.PostProduction);

    /// <summary>Monday of the week containing <paramref name="d"/>.</summary>
    public static DateOnly WeekStart(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
}
