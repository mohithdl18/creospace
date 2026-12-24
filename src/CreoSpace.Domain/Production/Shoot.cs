using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Organisations;

namespace CreoSpace.Domain.Production;

public enum ShootStatus
{
    Scheduled,
    Shot,
    Cancelled,
}

public static class ShootKeys
{
    public const int MaxDays = 7;
    /// <summary>P01 … P99, then P100, P101 …</summary>
    public static string Format(int number) => "P" + number.ToString("00");
}

/// <summary>
/// A scheduled shoot, plus the footage handover recorded after it. Date and times are in the workspace's
/// time zone (shoots are planned on a local calendar).
/// </summary>
public class Shoot : OrgEntity
{
    /// <summary>Workspace-wide number shown before the title, e.g. P07.</summary>
    public string Key { get; set; } = "";
    public required string Title { get; set; }
    public Guid? ClientId { get; set; }
    public Client? Client { get; set; }

    /// <summary>First shoot day.</summary>
    public DateOnly Date { get; set; }
    /// <summary>How many consecutive days (1–7).</summary>
    public int Days { get; set; } = 1;
    /// <summary>Last shoot day (Date + Days − 1), stored so it can be queried.</summary>
    public DateOnly EndDate { get; set; }
    /// <summary>Call time on each shoot day.</summary>
    public TimeOnly StartTime { get; set; } = new(9, 0);
    public string? Location { get; set; }

    /// <summary>Everyone filming this shoot.</summary>
    public List<Guid> CinematographerIds { get; set; } = [];

    public List<string> MoodboardUrls { get; set; } = [];
    public string? Notes { get; set; }
    public ShootStatus Status { get; set; } = ShootStatus.Scheduled;

    // After the shoot: where the footage is and what arrived.
    public DateTime? DataReceivedAtUtc { get; set; }
    public Guid? DataReceivedById { get; set; }
    public Member? DataReceivedBy { get; set; }
    public string? DataLink { get; set; }
    public decimal? DataSizeGb { get; set; }
    public int? CardCount { get; set; }
    public bool BackupDone { get; set; }
    public string? DataNotes { get; set; }

    public bool HasData => DataReceivedAtUtc is not null;
}
