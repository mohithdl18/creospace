using CreoSpace.Application.Common;
using CreoSpace.Application.Notifications;
using CreoSpace.Application.Tasks;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Production;
using CreoSpace.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Production;

public sealed record ShootInput(
    string Title,
    DateOnly Date,
    TimeOnly StartTime,
    int Days = 1,
    Guid? ClientId = null,
    string? Location = null,
    IReadOnlyList<Guid>? CinematographerIds = null,
    IReadOnlyList<string>? MoodboardUrls = null,
    string? Notes = null,
    /// <summary>New shoots only: also put a card on the Production board (in Moodboard, assigned to the cinematographer).</summary>
    bool AddToBoard = true);

/// <summary>Footage handover after a shoot. The editing fields create a Post-production card (managers only).</summary>
public sealed record ShootDataInput(
    string? DataLink,
    decimal? DataSizeGb = null,
    int? CardCount = null,
    bool BackupDone = false,
    string? Notes = null,
    bool CreateEditTask = false,
    Guid? EditorId = null,
    DateOnly? EditDueDate = null);

public sealed class ShootService(AppDbContext db, AccessGuard guard, TaskService tasks, NotificationService notifications, IRealtimePublisher realtime)
{
    public IQueryable<Shoot> Query() => guard.Shoots();

    public async Task<Shoot> CreateAsync(ShootInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageShoots);
        await ValidateAsync(input, ct);
        var shoot = new Shoot { Title = input.Title.Trim() };
        Apply(shoot, input);
        // Number taken last, so a rejected shoot never leaves a gap (P01, P02 …).
        shoot.Key = ShootKeys.Format(await db.NextShootNumberAsync(ct));
        db.Shoots.Add(shoot);
        await db.SaveChangesAsync(ct);

        if (input.AddToBoard)
        {
            await tasks.CreateCoreAsync(new NewCard(
                Title: $"Shoot: {shoot.Title}", Phase: TaskPhase.Production, Stage: TaskStage.Moodboard,
                ClientId: shoot.ClientId, AssigneeIds: shoot.CinematographerIds, DueDate: shoot.Date,
                ShootId: shoot.Id, Links: shoot.MoodboardUrls, Description: shoot.Notes), ct);
        }

        // Every new shoot reaches the cinematographer and all owners/managers (the person scheduling it is skipped).
        var recipients = await db.Members.Where(m => m.IsActive && m.Tier <= AccountTier.Manager).Select(m => m.Id).ToListAsync(ct);
        recipients.AddRange(shoot.CinematographerIds);
        foreach (var who in recipients.Distinct()) await NotifyScheduleAsync(shoot, who, "Shoot scheduled", ct);
        await PublishAsync(shoot.Id);
        return shoot;
    }

    public async Task<Shoot> UpdateAsync(Guid id, ShootInput input, long? expectedVersion, CancellationToken ct)
    {
        guard.Require(Permission.ManageShoots);
        await ValidateAsync(input, ct);
        var shoot = await guard.GetShootAsync(id, ct);
        if (expectedVersion is { } v) db.Entry(shoot).Property(s => s.Version).OriginalValue = v;

        var previousCrew = shoot.CinematographerIds.ToList();
        var timingChanged = shoot.Date != input.Date || shoot.StartTime != input.StartTime || shoot.Days != input.Days;
        shoot.Title = input.Title.Trim();
        Apply(shoot, input);

        // Keep the shoot's open Production cards in step.
        foreach (var t in await db.Tasks.Where(t => t.ShootId == id && t.Phase == TaskPhase.Production && t.CompletedAtUtc == null).ToListAsync(ct))
        {
            t.DueDate = shoot.Date;
            t.ClientId = shoot.ClientId;
            // Crew who left come off the card; new crew go on. Anyone else added by hand stays.
            var people = t.AssigneeIds.Where(p => !previousCrew.Contains(p) || shoot.CinematographerIds.Contains(p)).ToList();
            foreach (var crew in shoot.CinematographerIds.Where(c => !people.Contains(c))) people.Add(crew);
            t.AssigneeIds = people;
            if (t.Stage == TaskStage.Moodboard || t.Links.Count == 0) t.Links = shoot.MoodboardUrls.Union(t.Links).ToList();
        }
        await SaveAsync(ct);

        foreach (var who in shoot.CinematographerIds)
        {
            var isNew = !previousCrew.Contains(who);
            if (isNew || timingChanged) await NotifyScheduleAsync(shoot, who, isNew ? "Shoot scheduled" : "Shoot rescheduled", ct);
        }
        await PublishAsync(shoot.Id);
        return shoot;
    }

    /// <summary>Managers set any status; the cinematographer can mark their own shoot as shot.</summary>
    public async Task<Shoot> SetStatusAsync(Guid id, ShootStatus status, CancellationToken ct)
    {
        var shoot = await guard.GetShootAsync(id, ct);
        var mine = shoot.CinematographerIds.Contains(guard.MemberId);
        if (!guard.Has(Permission.ManageShoots) && !(mine && status == ShootStatus.Shot)) throw new ForbiddenException();

        shoot.Status = status;
        if (status == ShootStatus.Shot) await AdvanceCardsAsync(id, TaskStage.ShootDone, ct);
        await SaveAsync(ct);

        if (status == ShootStatus.Cancelled)
            foreach (var who in shoot.CinematographerIds) await NotifyScheduleAsync(shoot, who, "Shoot cancelled", ct);
        await PublishAsync(shoot.Id);
        return shoot;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageShoots);
        var shoot = await guard.GetShootAsync(id, ct);
        db.Shoots.Remove(shoot);
        await db.Tasks.Where(t => t.ShootId == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.ShootId, (Guid?)null), ct);
        await db.SaveChangesAsync(ct);
        await PublishAsync(id);
    }

    /// <summary>Records where the footage is. The shoot counts as shot and its Production cards move to Data handover.</summary>
    public async Task<Shoot> RecordDataAsync(Guid id, ShootDataInput input, CancellationToken ct)
    {
        var shoot = await guard.GetShootAsync(id, ct);
        var manager = guard.Has(Permission.ManageShoots);
        if (!manager && !(guard.Has(Permission.RecordShootData) && shoot.CinematographerIds.Contains(guard.MemberId)))
            throw new ForbiddenException("Only the shoot's cinematographer or a manager can record its data.");
        if (input.CreateEditTask && !manager) throw new ForbiddenException("Only managers can create editing tasks.");
        if (input.CreateEditTask && input.EditorId is { } editor) await TaskService.EnsureCanWorkOnAsync(db, editor, TaskPhase.PostProduction, ct);
        if (input.DataSizeGb is < 0 || input.CardCount is < 0) throw new ValidationException("Size and card count can't be negative.");

        shoot.DataLink = TaskService.CleanUrl(input.DataLink);
        shoot.DataSizeGb = input.DataSizeGb;
        shoot.CardCount = input.CardCount;
        shoot.BackupDone = input.BackupDone;
        shoot.DataNotes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        var firstTime = shoot.DataReceivedAtUtc is null;
        shoot.DataReceivedAtUtc ??= DateTime.UtcNow;
        shoot.DataReceivedById ??= guard.MemberId;
        if (shoot.Status == ShootStatus.Scheduled) shoot.Status = ShootStatus.Shot;
        await AdvanceCardsAsync(id, TaskStage.DataHandover, ct);
        await SaveAsync(ct);

        if (input.CreateEditTask)
        {
            await tasks.CreateCoreAsync(new NewCard(
                Title: $"Edit: {shoot.Title}", Phase: TaskPhase.PostProduction, Stage: TaskStage.Assigned,
                ClientId: shoot.ClientId, AssigneeIds: input.EditorId is { } e ? [e] : null, DueDate: input.EditDueDate, ShootId: shoot.Id,
                Links: shoot.DataLink is { } l ? [l] : null, Description: shoot.DataNotes), ct);
        }

        if (firstTime && !manager) await NotifyCreatorOfDataAsync(shoot, ct);
        await PublishAsync(shoot.Id);
        return shoot;
    }

    /// <summary>Moves the shoot's Production cards forward (never backwards) to the given column.</summary>
    private async Task AdvanceCardsAsync(Guid shootId, TaskStage to, CancellationToken ct)
    {
        var cards = await db.Tasks.Where(t => t.ShootId == shootId && t.Phase == TaskPhase.Production && t.Stage < to).ToListAsync(ct);
        foreach (var t in cards)
        {
            t.Stage = to;
            t.CompletedAtUtc = TaskStages.IsFinal(to) ? DateTime.UtcNow : null;
        }
    }

    private static void Apply(Shoot s, ShootInput i)
    {
        s.Date = i.Date;
        s.Days = i.Days;
        s.EndDate = i.Date.AddDays(i.Days - 1);
        s.StartTime = i.StartTime;
        s.ClientId = i.ClientId;
        s.Location = string.IsNullOrWhiteSpace(i.Location) ? null : i.Location.Trim();
        s.CinematographerIds = Crew(i.CinematographerIds);
        s.MoodboardUrls = TaskService.CleanUrls(i.MoodboardUrls);
        s.Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes.Trim();
    }

    private async Task ValidateAsync(ShootInput i, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(i.Title)) throw new ValidationException("Give the shoot a title.");
        if (i.Title.Trim().Length > 200) throw new ValidationException("Title is too long.");
        if (i.Days is < 1 or > ShootKeys.MaxDays) throw new ValidationException($"A shoot can run 1 to {ShootKeys.MaxDays} days.");
        if (i.ClientId is { } c && !await db.Clients.AnyAsync(x => x.Id == c, ct)) throw new NotFoundException("Client", c);
        foreach (var m in Crew(i.CinematographerIds)) await TaskService.EnsureCanWorkOnAsync(db, m, TaskPhase.Production, ct);
        TaskService.CleanUrls(i.MoodboardUrls); // checked before anything is saved
    }

    private static List<Guid> Crew(IReadOnlyList<Guid>? ids)
    {
        var list = (ids ?? []).Where(i => i != Guid.Empty).Distinct().ToList();
        return list.Count <= 10 ? list : throw new ValidationException("A shoot can have at most 10 cinematographers.");
    }

    /// <summary>"Tue 29 Dec, 9:00 am · 3 days"</summary>
    public static string When(DateOnly date, TimeOnly start, int days) =>
        $"{date:ddd d MMM}, {start.ToString("h:mm tt").ToLowerInvariant()}" + (days > 1 ? $" · {days} days (to {date.AddDays(days - 1):d MMM})" : "");

    private Task NotifyScheduleAsync(Shoot s, Guid memberId, string what, CancellationToken ct) =>
        notifications.NotifyAsync(new NotifyRequest(memberId, NotificationCategory.Schedule,
            $"{what}: {s.Title}",
            $"{s.Key} · " + When(s.Date, s.StartTime, s.Days) + (s.Location is { } l ? $" · {l}" : ""),
            $"/production?shoot={s.Id}", $"shoot:{s.Id}:{what}:{s.Date:yyyyMMdd}{s.StartTime:HHmm}{s.Days}:{memberId}"), ct);

    private async Task NotifyCreatorOfDataAsync(Shoot s, CancellationToken ct)
    {
        if (s.CreatedByUserId is not { } userId) return;
        var creator = await db.Members.Where(m => m.UserId == userId && m.IsActive).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);
        if (creator is { } id)
            await notifications.NotifyAsync(new NotifyRequest(id, NotificationCategory.Data, $"Footage handed over: {s.Title}",
                s.DataSizeGb is { } gb ? $"{gb:0.#} GB" + (s.CardCount is { } c ? $" · {c} cards" : "") : null,
                $"/production?shoot={s.Id}", $"data:{s.Id}"), ct);
    }

    private Task PublishAsync(Guid id) =>
        realtime.ToOrganisationAsync(guard.OrganisationId, RealtimeEvents.WorkChanged, new WorkChangedEvent("shoot", id, db.Actor.MemberId));

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("Someone else changed this shoot. Reload and try again."); }
    }
}
