using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Organisations;

namespace CreoSpace.Domain.Planning;

public static class ReminderKeys
{
    /// <summary>R01 … R99, then R100, R101 …</summary>
    public static string Format(int number) => "R" + number.ToString("00");
}

/// <summary>A managerial task: a dated reminder that lives on the calendar only (not on the boards).</summary>
public class Reminder : OrgEntity
{
    /// <summary>Workspace-wide number shown before the title, e.g. R04.</summary>
    public string Key { get; set; } = "";
    public required string Title { get; set; }
    public string? Notes { get; set; }
    public DateOnly Date { get; set; }
    public TimeOnly? Time { get; set; }

    /// <summary>Who it is for (a manager or owner). Defaults to whoever created it.</summary>
    public Guid MemberId { get; set; }
    public Member? Member { get; set; }

    public Guid? ClientId { get; set; }
    public Client? Client { get; set; }

    public bool IsDone { get; set; }
}
