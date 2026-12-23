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

/// <summary>
/// A scheduled shoot, plus the footage handover recorded after it. Date and times are in the workspace's
/// time zone (shoots are planned on a local calendar).
/// </summary>
public class Shoot : OrgEntity
{
    public required string Title { get; set; }
    public Guid? ClientId { get; set; }
    public Client? Client { get; set; }

    public DateOnly Date { get; set; }
    public TimeOnly StartTime { get; set; } = new(9, 0);
    public TimeOnly? EndTime { get; set; }
    public string? Location { get; set; }

    public Guid? CinematographerId { get; set; }
    public Member? Cinematographer { get; set; }

    public string? MoodboardUrl { get; set; }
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
