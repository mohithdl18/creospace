using CreoSpace.Application.Automation;
using CreoSpace.Application.Common;
using CreoSpace.Application.Notifications;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Scheduling;

public sealed record CrewInput(Guid MemberId, CrewRole Role);

public sealed record ShootInput(
    string Title,
    Guid? ClientId,
    Guid? ProjectId,
    Guid? TaskId,
    ShootType Type,
    DateTime StartUtc,
    DateTime EndUtc,
    DateTime? ReportingTimeUtc,
    string? Location,
    string? LocationMapUrl,
    string? Brief,
    string? TalentDetails,
    string? ShotList,
    string? StoryboardUrl,
    string? SpecialInstructions,
    string? TransportDetails,
    string? InternalComments,
    IReadOnlyList<string>? ReferenceImageUrls,
    IReadOnlyList<string>? Checklist,
    IReadOnlyList<CrewInput> Crew,
    IReadOnlyList<Guid>? EquipmentIds,
    ShootStatus? Status,
    /// <summary>Required (and only accepted from Owners) to save despite blocking conflicts.</summary>
    string? OverrideReason);

public sealed record AvailabilityCheck(IReadOnlyList<Conflict> Conflicts, bool IsBlocking);

public sealed class ShootService(
    AppDbContext db,
    AccessGuard guard,
    NotificationService notifications,
    IRealtimePublisher realtime,
    AutomationEngine automation,
    TimeProvider clock)
{
    public IQueryable<Shoot> Query() => guard.Shoots();

    /// <summary>Dry-run used by the scheduling UI before a manager confirms (§14 "availability overview").</summary>
    public async Task<AvailabilityCheck> CheckAvailabilityAsync(DateTime startUtc, DateTime endUtc, DateTime? reportingUtc,
        IReadOnlyList<Guid> memberIds, IReadOnlyList<Guid> equipmentIds, Guid? ignoreShootId, CancellationToken ct)
    {
        guard.Require(Permission.ManageShoots);
        var conflicts = await DetectAsync(reportingUtc is { } r && r < startUtc ? r : startUtc, endUtc, memberIds, equipmentIds, ignoreShootId, ct);
        var settings = await SettingsAsync(ct);
        return new AvailabilityCheck(conflicts, settings.BlockOnScheduleConflict && conflicts.Any(IsHard));
    }

    public async Task<Shoot> CreateAsync(ShootInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageShoots);
        Validate(input);
        await EnsureReferencesAsync(input, ct);

        var count = await db.Shoots.IgnoreQueryFilters().CountAsync(s => s.OrganisationId == guard.OrganisationId, ct);
        var shoot = new Shoot { Code = $"SH-{count + 1:000}", Title = input.Title.Trim() };
        Apply(shoot, input);
        await EnforceConflictsAsync(shoot, input, ct);

        foreach (var c in input.Crew.DistinctBy(c => (c.MemberId, c.Role)))
            shoot.Crew.Add(new ShootCrewAssignment { ShootId = shoot.Id, MemberId = c.MemberId, Role = c.Role });
        foreach (var e in input.EquipmentIds?.Distinct() ?? [])
            shoot.Equipment.Add(new EquipmentBooking { EquipmentId = e, ShootId = shoot.Id, StartUtc = shoot.BlockStartUtc, EndUtc = shoot.EndUtc, Purpose = shoot.Title });

        db.Shoots.Add(shoot);
        await db.SaveChangesAsync(ct);

        await realtime.ToOrganisationAsync(guard.OrganisationId, RealtimeEvents.ShootChanged, new { shoot.Id, shoot.Status });
        await NotifyCrewAsync(shoot, input.Crew.Select(c => c.MemberId), "New shoot assigned", $"new:{shoot.Id}", ct);
        return shoot;
    }

    public async Task<Shoot> UpdateAsync(Guid id, ShootInput input, long? expectedVersion, CancellationToken ct)
    {
        guard.Require(Permission.ManageShoots);
        Validate(input);
        await EnsureReferencesAsync(input, ct);

        var shoot = await db.Shoots.Include(s => s.Crew).Include(s => s.Equipment).FirstOrDefaultAsync(s => s.Id == id, ct)
                    ?? throw new NotFoundException("Shoot", id);
        if (expectedVersion is { } v) db.Entry(shoot).Property(s => s.Version).OriginalValue = v;

        var timeChanged = shoot.StartUtc != input.StartUtc || shoot.EndUtc != input.EndUtc;
        var previousCrew = shoot.Crew.Select(c => c.MemberId).ToHashSet();
        shoot.Title = input.Title.Trim();
        Apply(shoot, input);
        await EnforceConflictsAsync(shoot, input, ct);

        foreach (var c in shoot.Crew.Where(c => !input.Crew.Any(i => i.MemberId == c.MemberId && i.Role == c.Role)).ToList()) db.Remove(c);
        foreach (var c in input.Crew.Where(i => !shoot.Crew.Any(c => c.MemberId == i.MemberId && c.Role == i.Role)))
            shoot.Crew.Add(new ShootCrewAssignment { ShootId = id, MemberId = c.MemberId, Role = c.Role });

        var equipment = input.EquipmentIds?.Distinct().ToList() ?? [];
        foreach (var b in shoot.Equipment.Where(b => !equipment.Contains(b.EquipmentId)).ToList()) db.Remove(b);
        foreach (var b in shoot.Equipment) { b.StartUtc = shoot.BlockStartUtc; b.EndUtc = shoot.EndUtc; }
        foreach (var e in equipment.Where(e => shoot.Equipment.All(b => b.EquipmentId != e)))
            shoot.Equipment.Add(new EquipmentBooking { EquipmentId = e, ShootId = id, StartUtc = shoot.BlockStartUtc, EndUtc = shoot.EndUtc, Purpose = shoot.Title });

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("This shoot was changed by someone else. Reload and try again."); }

        await realtime.ToOrganisationAsync(guard.OrganisationId, RealtimeEvents.ShootChanged, new { shoot.Id, shoot.Status });
        var crewNow = input.Crew.Select(c => c.MemberId).ToHashSet();
        await NotifyCrewAsync(shoot, crewNow.Except(previousCrew), "New shoot assigned", $"new:{shoot.Id}", ct);
        if (timeChanged)
            await NotifyCrewAsync(shoot, crewNow.Intersect(previousCrew), "Shoot rescheduled", $"resched:{shoot.Id}:{shoot.StartUtc:yyyyMMddHHmm}", ct);
        return shoot;
    }

    /// <summary>
    /// Status changes. Managers can set any status; crew members may only start or complete a shoot they are on
    /// (acceptance step 9: the cinematographer marks the shoot completed).
    /// </summary>
    public async Task<Shoot> SetStatusAsync(Guid id, ShootStatus status, string? reason, CancellationToken ct)
    {
        var shoot = await guard.Shoots().Include(s => s.Crew).FirstOrDefaultAsync(s => s.Id == id, ct)
                    ?? throw new NotFoundException("Shoot", id);

        var isCrew = shoot.Crew.Any(c => c.MemberId == db.Actor.MemberId);
        if (!guard.Has(Permission.ManageShoots))
        {
            if (!isCrew || status is not (ShootStatus.InProgress or ShootStatus.Completed))
                throw new ForbiddenException("Crew can only mark their own shoots as in progress or completed.");
        }
        if (shoot.Status == ShootStatus.Cancelled && status == ShootStatus.Completed)
            throw new ValidationException("A cancelled shoot cannot be completed.");
        if (status is ShootStatus.Cancelled or ShootStatus.Postponed && string.IsNullOrWhiteSpace(reason))
            throw new ValidationException("Please give a reason for cancelling or postponing.");

        var wasCompleted = shoot.Status == ShootStatus.Completed;
        shoot.Status = status;
        if (status == ShootStatus.Completed) shoot.CompletedAtUtc ??= clock.GetUtcNow().UtcDateTime;
        db.PendingAuditReason = reason;
        await db.SaveChangesAsync(ct);

        await realtime.ToOrganisationAsync(guard.OrganisationId, RealtimeEvents.ShootChanged, new { shoot.Id, shoot.Status });
        if (status is ShootStatus.Cancelled or ShootStatus.Postponed)
            await NotifyCrewAsync(shoot, shoot.Crew.Select(c => c.MemberId), $"Shoot {status.ToString().ToLowerInvariant()}", $"status:{shoot.Id}:{status}", ct);
        if (status == ShootStatus.Completed && !wasCompleted)
            await automation.OnShootCompletedAsync(shoot, ct);
        return shoot;
    }

    private async Task EnforceConflictsAsync(Shoot shoot, ShootInput input, CancellationToken ct)
    {
        if (!shoot.IsActiveForScheduling) return;
        var conflicts = await DetectAsync(shoot.BlockStartUtc, shoot.EndUtc, input.Crew.Select(c => c.MemberId).ToList(),
            input.EquipmentIds ?? [], shoot.Id, ct);
        var hard = conflicts.Where(IsHard).ToList();
        if (hard.Count == 0) return;

        var settings = await SettingsAsync(ct);
        if (!settings.BlockOnScheduleConflict) return; // warn-only mode: the UI showed CheckAvailability first

        if (string.IsNullOrWhiteSpace(input.OverrideReason))
            throw new DomainException(ErrorCodes.ScheduleConflict, string.Join(" ", hard.Select(c => c.Message)));
        if (!guard.Has(Permission.OverrideScheduleConflicts))
            throw new ForbiddenException("Only workspace owners can override scheduling conflicts.");

        shoot.OverrideReason = input.OverrideReason;
        db.PendingAuditReason = $"Schedule conflict overridden: {input.OverrideReason}";
    }

    private static bool IsHard(Conflict c) => c.Kind is ConflictKind.DoubleBooked or ConflictKind.OnLeave or ConflictKind.EquipmentBooked or ConflictKind.InactiveMember;

    private async Task<IReadOnlyList<Conflict>> DetectAsync(DateTime startUtc, DateTime endUtc, IReadOnlyList<Guid> memberIds,
        IReadOnlyList<Guid> equipmentIds, Guid? ignoreShootId, CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        var buffer = TimeSpan.FromMinutes(settings.ShootBufferMinutes);
        var windowStart = startUtc - buffer;
        var windowEnd = endUtc + buffer;

        var people = await db.Members.Where(m => memberIds.Contains(m.Id)).Select(m => new { m.Id, m.DisplayName, m.IsActive }).ToListAsync(ct);
        var gear = await db.Equipment.Where(e => equipmentIds.Contains(e.Id)).Select(e => new { e.Id, e.Name }).ToListAsync(ct);

        var shootCommitments = await db.ShootCrew
            .Where(c => memberIds.Contains(c.MemberId) && c.Shoot!.StartUtc < windowEnd && c.Shoot.EndUtc > windowStart
                        && c.Shoot.Status != ShootStatus.Cancelled && c.Shoot.Status != ShootStatus.Postponed && c.ShootId != ignoreShootId)
            .Select(c => new Commitment(c.MemberId, c.ShootId, c.Shoot!.Title,
                c.Shoot.ReportingTimeUtc != null && c.Shoot.ReportingTimeUtc < c.Shoot.StartUtc ? c.Shoot.ReportingTimeUtc.Value : c.Shoot.StartUtc,
                c.Shoot.EndUtc, CommitmentKind.Shoot))
            .ToListAsync(ct);
        var leave = await db.Leave
            .Where(l => memberIds.Contains(l.MemberId) && l.StartUtc < endUtc && l.EndUtc > startUtc)
            .Select(l => new Commitment(l.MemberId, l.Id, l.Type.ToString(), l.StartUtc, l.EndUtc, CommitmentKind.Leave))
            .ToListAsync(ct);
        var bookings = await db.EquipmentBookings
            .Where(b => equipmentIds.Contains(b.EquipmentId) && b.StartUtc < endUtc && b.EndUtc > startUtc && (b.ShootId == null || b.ShootId != ignoreShootId))
            .Select(b => new Commitment(b.EquipmentId, b.ShootId ?? b.Id, b.Purpose ?? "booking", b.StartUtc, b.EndUtc, CommitmentKind.EquipmentBooking))
            .ToListAsync(ct);

        var conflicts = ConflictDetector.Detect(startUtc, endUtc, buffer,
            people.ToDictionary(p => p.Id, p => p.DisplayName), gear.ToDictionary(g => g.Id, g => g.Name),
            shootCommitments.Concat(leave).Concat(bookings), ignoreShootId).ToList();

        conflicts.AddRange(people.Where(p => !p.IsActive)
            .Select(p => new Conflict(ConflictKind.InactiveMember, p.Id, p.DisplayName, $"{p.DisplayName} is deactivated.")));
        return conflicts;
    }

    private async Task NotifyCrewAsync(Shoot shoot, IEnumerable<Guid> members, string title, string keyPrefix, CancellationToken ct) =>
        await notifications.NotifyAsync(members.Select(m => new NotifyRequest(m, NotificationCategory.Schedule,
            $"{title}: {shoot.Title}", $"{shoot.StartUtc:dd MMM HH:mm} UTC · {shoot.Location}", $"/shoots/{shoot.Id}", $"{keyPrefix}:{m}")), ct);

    private async Task<Domain.Organisations.OrganisationSettings> SettingsAsync(CancellationToken ct) =>
        await db.Organisations.AsNoTracking().Where(o => o.Id == guard.OrganisationId).Select(o => o.Settings).FirstAsync(ct);

    private static void Validate(ShootInput i)
    {
        if (string.IsNullOrWhiteSpace(i.Title)) throw new ValidationException("Shoot title is required.");
        if (i.StartUtc.Kind != DateTimeKind.Utc || i.EndUtc.Kind != DateTimeKind.Utc) throw new ValidationException("Times must be sent in UTC.");
        if (i.EndUtc <= i.StartUtc) throw new ValidationException("End time must be after start time.");
        if (i.EndUtc - i.StartUtc > TimeSpan.FromDays(7)) throw new ValidationException("A single shoot cannot exceed 7 days; split it into days.");
        if (i.ReportingTimeUtc is { } r && r > i.StartUtc) throw new ValidationException("Reporting time must be before the start time.");
    }

    private async Task EnsureReferencesAsync(ShootInput i, CancellationToken ct)
    {
        if (i.ProjectId is { } p && !await guard.Projects().AnyAsync(x => x.Id == p, ct)) throw new ValidationException("Project not found.");
        if (i.ClientId is { } c && !await db.Clients.AnyAsync(x => x.Id == c, ct)) throw new ValidationException("Client not found.");
        var crew = i.Crew.Select(x => x.MemberId).Distinct().ToList();
        if (await db.Members.CountAsync(m => crew.Contains(m.Id), ct) != crew.Count) throw new ValidationException("A crew member was not found.");
    }

    private static void Apply(Shoot s, ShootInput i)
    {
        s.ClientId = i.ClientId;
        s.ProjectId = i.ProjectId;
        s.TaskId = i.TaskId;
        s.Type = i.Type;
        s.StartUtc = i.StartUtc;
        s.EndUtc = i.EndUtc;
        s.ReportingTimeUtc = i.ReportingTimeUtc;
        s.Location = i.Location;
        s.LocationMapUrl = i.LocationMapUrl;
        s.Brief = i.Brief;
        s.TalentDetails = i.TalentDetails;
        s.ShotList = i.ShotList;
        s.StoryboardUrl = i.StoryboardUrl;
        s.SpecialInstructions = i.SpecialInstructions;
        s.TransportDetails = i.TransportDetails;
        s.InternalComments = i.InternalComments;
        s.ReferenceImageUrls = i.ReferenceImageUrls?.ToList() ?? [];
        if (i.Checklist is { } list) s.ProductionChecklist = list.Select(t => new ChecklistEntry { Text = t }).ToList();
        if (i.Status is { } st) s.Status = st;
    }
}
