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

    /// <summary>CSS class for the three calendar colours: Production, Post-production, Managerial.</summary>
    public static string CssClass(CalendarCategory c) => c switch
    {
        CalendarCategory.Production => "cat-prod",
        CalendarCategory.PostProduction => "cat-post",
        _ => "cat-mgr",
    };

    public static string CssClass(TaskPhase p) => p == TaskPhase.Production ? "cat-prod" : "cat-post";

    public static string Label(CalendarCategory c) => c switch
    {
        CalendarCategory.Production => "Production",
        CalendarCategory.PostProduction => "Post-production",
        _ => "Managerial",
    };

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

    /// <summary>Monday of the week containing <paramref name="d"/>.</summary>
    public static DateOnly WeekStart(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
}
