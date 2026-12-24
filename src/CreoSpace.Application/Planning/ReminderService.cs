using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Planning;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Planning;

public sealed record ReminderInput(string Title, DateOnly Date, TimeOnly? Time = null, string? Notes = null, Guid? MemberId = null, Guid? ClientId = null);

/// <summary>Managerial tasks: calendar-only reminders for Owners and Managers.</summary>
public sealed class ReminderService(AppDbContext db, AccessGuard guard, IRealtimePublisher realtime)
{
    public IQueryable<Reminder> Query() => guard.Reminders();

    public async Task<Reminder> CreateAsync(ReminderInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageReminders);
        var r = new Reminder { Title = "" };
        await ApplyAsync(r, input, ct);
        // Number taken last, so a rejected reminder never leaves a gap (R01, R02 …).
        r.Key = ReminderKeys.Format(await db.NextReminderNumberAsync(ct));
        db.Reminders.Add(r);
        await db.SaveChangesAsync(ct);
        await PublishAsync(r.Id);
        return r;
    }

    public async Task<Reminder> UpdateAsync(Guid id, ReminderInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageReminders);
        var r = await Query().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Reminder", id);
        await ApplyAsync(r, input, ct);
        await db.SaveChangesAsync(ct);
        await PublishAsync(r.Id);
        return r;
    }

    public async Task<Reminder> SetDoneAsync(Guid id, bool done, CancellationToken ct)
    {
        guard.Require(Permission.ManageReminders);
        var r = await Query().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Reminder", id);
        r.IsDone = done;
        await db.SaveChangesAsync(ct);
        await PublishAsync(r.Id);
        return r;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageReminders);
        var r = await Query().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Reminder", id);
        db.Reminders.Remove(r);
        await db.SaveChangesAsync(ct);
        await PublishAsync(id);
    }

    private async Task ApplyAsync(Reminder r, ReminderInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Title)) throw new ValidationException("What's the reminder?");
        if (i.Title.Trim().Length > 300) throw new ValidationException("Reminder is too long.");
        var member = i.MemberId ?? guard.MemberId;
        if (!await db.Members.AnyAsync(m => m.Id == member && m.IsActive && m.Tier <= AccountTier.Manager, ct))
            throw new ValidationException("Reminders are for owners and managers.");
        if (i.ClientId is { } c && !await db.Clients.AnyAsync(x => x.Id == c, ct)) throw new NotFoundException("Client", c);
        r.Title = i.Title.Trim();
        r.Date = i.Date;
        r.Time = i.Time;
        r.Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes.Trim();
        r.MemberId = member;
        r.ClientId = i.ClientId;
    }

    private Task PublishAsync(Guid id) =>
        realtime.ToOrganisationAsync(guard.OrganisationId, RealtimeEvents.WorkChanged, new WorkChangedEvent("reminder", id, db.Actor.MemberId));
}
