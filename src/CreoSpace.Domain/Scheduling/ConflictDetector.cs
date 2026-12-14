namespace CreoSpace.Domain.Scheduling;

public enum ConflictKind
{
    DoubleBooked,
    InsufficientBuffer,
    OnLeave,
    EquipmentBooked,
    OutsideWorkingHours,
    InactiveMember,
}

public sealed record Conflict(ConflictKind Kind, Guid ResourceId, string ResourceName, string Message, Guid? OtherItemId = null);

/// <summary>An existing commitment for one resource (crew member or equipment item).</summary>
public sealed record Commitment(Guid ResourceId, Guid ItemId, string Label, DateTime StartUtc, DateTime EndUtc, CommitmentKind Kind);

public enum CommitmentKind
{
    Shoot,
    Leave,
    EquipmentBooking,
}

/// <summary>
/// Pure conflict detection for a proposed booking window (§14 "scheduling intelligence").
/// The application layer loads commitments from the database and calls this.
/// </summary>
public static class ConflictDetector
{
    public static IReadOnlyList<Conflict> Detect(
        DateTime startUtc,
        DateTime endUtc,
        TimeSpan buffer,
        IReadOnlyDictionary<Guid, string> people,
        IReadOnlyDictionary<Guid, string> equipment,
        IEnumerable<Commitment> commitments,
        Guid? ignoreItemId = null)
    {
        if (endUtc <= startUtc)
            throw new Common.ValidationException("End time must be after start time.");

        var conflicts = new List<Conflict>();
        foreach (var c in commitments)
        {
            if (c.ItemId == ignoreItemId) continue;

            var isPerson = people.ContainsKey(c.ResourceId);
            var isEquipment = equipment.ContainsKey(c.ResourceId);
            if (!isPerson && !isEquipment) continue;

            var name = isPerson ? people[c.ResourceId] : equipment[c.ResourceId];
            var overlaps = c.StartUtc < endUtc && startUtc < c.EndUtc;

            switch (c.Kind)
            {
                case CommitmentKind.Leave when overlaps:
                    conflicts.Add(new(ConflictKind.OnLeave, c.ResourceId, name, $"{name} is on leave ({c.Label}).", c.ItemId));
                    break;
                case CommitmentKind.EquipmentBooking when overlaps:
                    conflicts.Add(new(ConflictKind.EquipmentBooked, c.ResourceId, name, $"{name} is already booked for '{c.Label}'.", c.ItemId));
                    break;
                case CommitmentKind.Shoot when overlaps:
                    conflicts.Add(new(ConflictKind.DoubleBooked, c.ResourceId, name, $"{name} is already on '{c.Label}' at that time.", c.ItemId));
                    break;
                case CommitmentKind.Shoot when buffer > TimeSpan.Zero && Gap(c, startUtc, endUtc) < buffer:
                    conflicts.Add(new(ConflictKind.InsufficientBuffer, c.ResourceId, name,
                        $"{name} has only {Gap(c, startUtc, endUtc).TotalMinutes:0} min between this and '{c.Label}' (buffer {buffer.TotalMinutes:0} min).", c.ItemId));
                    break;
            }
        }
        return conflicts;
    }

    private static TimeSpan Gap(Commitment c, DateTime startUtc, DateTime endUtc) =>
        c.EndUtc <= startUtc ? startUtc - c.EndUtc : c.StartUtc - endUtc;
}
