using CreoSpace.Application.Common;
using CreoSpace.Application.Notifications;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Scheduling;

public sealed record CalendarEventInput(
    string Title,
    CalendarEventType Type,
    DateTime StartUtc,
    DateTime EndUtc,
    bool AllDay,
    string? Location,
    string? Instructions,
    Guid? ClientId,
    Guid? ProjectId,
    int? ReminderMinutesBefore,
    IReadOnlyList<Guid> ParticipantIds);

public sealed record InvitationView(Guid Id, string Email, string DisplayName, AccountTier Tier, DateTime ExpiresAtUtc, DateTime CreatedAtUtc);

/// <summary>Meetings, equipment, leave and invitation housekeeping (§13, §14, §17).</summary>
public sealed class ResourceService(AppDbContext db, AccessGuard guard, NotificationService notifications, IRealtimePublisher realtime)
{
    // ---- Calendar events (meetings, reviews, deliveries)

    /// <summary>Managers schedule anyone; creative members can only create events that include just themselves.</summary>
    public async Task<CalendarEvent> SaveEventAsync(Guid? id, CalendarEventInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Title)) throw new ValidationException("Title is required.");
        if (input.StartUtc.Kind != DateTimeKind.Utc || input.EndUtc.Kind != DateTimeKind.Utc) throw new ValidationException("Times must be in UTC.");
        if (input.EndUtc <= input.StartUtc) throw new ValidationException("End must be after start.");
        var participants = input.ParticipantIds.Distinct().ToList();
        if (!guard.Has(Permission.ViewOrganisationCalendar) && participants.Any(p => p != guard.MemberId))
            throw new ForbiddenException("You can only add yourself to events you create.");
        if (participants.Count > 0 && await db.Members.CountAsync(m => participants.Contains(m.Id), ct) != participants.Count)
            throw new ValidationException("A participant was not found.");

        CalendarEvent e;
        if (id is { } existing)
        {
            e = await db.CalendarEvents.FirstOrDefaultAsync(x => x.Id == existing, ct) ?? throw new NotFoundException("Event", existing);
            if (!guard.Has(Permission.ViewOrganisationCalendar) && e.CreatedByUserId != db.Actor.UserId)
                throw new ForbiddenException("You can only change events you created.");
            e.Title = input.Title.Trim();
        }
        else
        {
            db.CalendarEvents.Add(e = new CalendarEvent { Title = input.Title.Trim() });
        }
        var newPeople = participants.Except(e.ParticipantIds).ToList();
        e.Type = input.Type;
        e.StartUtc = input.StartUtc;
        e.EndUtc = input.EndUtc;
        e.AllDay = input.AllDay;
        e.Location = input.Location;
        e.Instructions = input.Instructions;
        e.ClientId = input.ClientId;
        e.ProjectId = input.ProjectId;
        e.ReminderMinutesBefore = input.ReminderMinutesBefore;
        e.ParticipantIds = participants;
        await db.SaveChangesAsync(ct);

        await realtime.ToOrganisationAsync(guard.OrganisationId, RealtimeEvents.ShootChanged, new { e.Id });
        await notifications.NotifyAsync(newPeople.Select(p => new NotifyRequest(p, NotificationCategory.Schedule,
            $"Invited: {e.Title}", $"{e.StartUtc:dd MMM HH:mm} UTC{(e.Location is null ? "" : $" · {e.Location}")}", "/calendar", $"event:{e.Id}:{p}")), ct);
        return e;
    }

    public async Task DeleteEventAsync(Guid id, CancellationToken ct)
    {
        var e = await db.CalendarEvents.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Event", id);
        if (!guard.Has(Permission.ViewOrganisationCalendar) && e.CreatedByUserId != db.Actor.UserId) throw new ForbiddenException();
        db.CalendarEvents.Remove(e);
        await db.SaveChangesAsync(ct);
        await realtime.ToOrganisationAsync(guard.OrganisationId, RealtimeEvents.ShootChanged, new { e.Id });
    }

    // ---- Equipment

    public async Task<Equipment> SaveEquipmentAsync(Guid? id, string name, string? category, string? serial, bool isActive, CancellationToken ct)
    {
        guard.Require(Permission.ManageShoots);
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Name is required.");
        Equipment e;
        if (id is { } existing) e = await db.Equipment.FirstOrDefaultAsync(x => x.Id == existing, ct) ?? throw new NotFoundException("Equipment", existing);
        else db.Equipment.Add(e = new Equipment { Name = name.Trim() });
        e.Name = name.Trim();
        e.Category = category;
        e.SerialNumber = serial;
        e.IsActive = isActive;
        await db.SaveChangesAsync(ct);
        return e;
    }

    // ---- Leave

    public async Task DeleteLeaveAsync(Guid id, CancellationToken ct)
    {
        var leave = await db.Leave.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Leave", id);
        if (leave.MemberId != guard.MemberId) guard.Require(Permission.ManageLeave);
        db.Leave.Remove(leave);
        await db.SaveChangesAsync(ct);
    }

    // ---- Invitations

    public async Task<IReadOnlyList<InvitationView>> PendingInvitationsAsync(CancellationToken ct)
    {
        guard.Require(Permission.ManageMembers);
        return await db.Invitations.Where(i => i.AcceptedAtUtc == null && i.ExpiresAtUtc > DateTime.UtcNow)
            .OrderByDescending(i => i.CreatedAtUtc)
            .Select(i => new InvitationView(i.Id, i.Email, i.DisplayName, i.Tier, i.ExpiresAtUtc, i.CreatedAtUtc))
            .ToListAsync(ct);
    }

    public async Task RevokeInvitationAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageMembers);
        var invite = await db.Invitations.FirstOrDefaultAsync(i => i.Id == id && i.AcceptedAtUtc == null, ct) ?? throw new NotFoundException("Invitation", id);
        db.Invitations.Remove(invite);
        await db.SaveChangesAsync(ct);
    }
}
