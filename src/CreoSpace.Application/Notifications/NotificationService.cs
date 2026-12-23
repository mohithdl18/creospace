using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CreoSpace.Application.Notifications;

public sealed record NotifyRequest(
    Guid RecipientMemberId,
    NotificationCategory Category,
    string Title,
    string? Body,
    string? DeepLink,
    string DedupeKey,
    bool IsPriority = false);

public sealed class NotificationService(
    AppDbContext db,
    AccessGuard guard,
    IRealtimePublisher realtime,
    IPushSender push,
    ILogger<NotificationService> log)
{
    /// <summary>
    /// Creates notifications, skipping recipients who already have one with the same dedupe key,
    /// and the actor themself. Then pushes in-app + mobile.
    /// </summary>
    public async Task NotifyAsync(IEnumerable<NotifyRequest> requests, CancellationToken ct)
    {
        var self = db.Actor.MemberId;
        var list = requests.Where(r => r.RecipientMemberId != self)
            .DistinctBy(r => (r.RecipientMemberId, r.DedupeKey)).ToList();
        if (list.Count == 0) return;

        var recipients = list.Select(r => r.RecipientMemberId).Distinct().ToList();
        var keys = list.Select(r => r.DedupeKey).Distinct().ToList();
        var existing = await db.Notifications
            .Where(n => recipients.Contains(n.RecipientMemberId) && keys.Contains(n.DedupeKey))
            .Select(n => new { n.RecipientMemberId, n.DedupeKey }).ToListAsync(ct);

        var created = new List<Notification>();
        foreach (var r in list)
        {
            if (existing.Any(e => e.RecipientMemberId == r.RecipientMemberId && e.DedupeKey == r.DedupeKey)) continue;
            var n = new Notification
            {
                RecipientMemberId = r.RecipientMemberId,
                Category = r.Category,
                Title = r.Title,
                Body = r.Body,
                DeepLink = r.DeepLink,
                DedupeKey = r.DedupeKey,
                IsPriority = r.IsPriority,
            };
            db.Notifications.Add(n);
            created.Add(n);
        }
        if (created.Count == 0) return;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent writer created the same notification; drop ours.
            foreach (var n in created) db.Entry(n).State = EntityState.Detached;
            return;
        }

        foreach (var n in created)
        {
            await realtime.ToMemberAsync(n.RecipientMemberId, RealtimeEvents.Notification,
                new { n.Id, n.Title, n.Body, n.DeepLink, Category = n.Category.ToString(), n.IsPriority, n.CreatedAtUtc });
        }

        await SendPushAsync(created, ct);
    }

    public Task NotifyAsync(NotifyRequest request, CancellationToken ct) => NotifyAsync([request], ct);

    private async Task SendPushAsync(List<Notification> created, CancellationToken ct)
    {
        var ids = created.Select(n => n.RecipientMemberId).Distinct().ToList();
        var devices = await db.Devices.Where(d => ids.Contains(d.MemberId)).ToListAsync(ct);
        foreach (var n in created)
        {
            var tokens = devices.Where(d => d.MemberId == n.RecipientMemberId).Select(d => d.PushToken).ToList();
            if (tokens.Count == 0) continue;
            try { await push.SendAsync(tokens, n.Title, n.Body, n.DeepLink, ct); }
            catch (Exception ex) { log.LogWarning(ex, "Push delivery failed for notification {Id}", n.Id); }
        }
    }

    public IQueryable<Notification> Mine() => db.Notifications.Where(n => n.RecipientMemberId == guard.MemberId);

    public Task<int> UnreadCountAsync(CancellationToken ct) => Mine().CountAsync(n => n.ReadAtUtc == null, ct);

    public async Task MarkReadAsync(IReadOnlyList<Guid>? ids, CancellationToken ct)
    {
        var q = Mine().Where(n => n.ReadAtUtc == null);
        if (ids is { Count: > 0 }) q = q.Where(n => ids.Contains(n.Id));
        await q.ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAtUtc, DateTime.UtcNow), ct);
    }

    public async Task RegisterDeviceAsync(DevicePlatform platform, string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new ValidationException("Push token is required.");
        var existing = await db.Devices.IgnoreQueryFilters().FirstOrDefaultAsync(d => d.PushToken == token, ct);
        if (existing is not null && existing.OrganisationId != guard.OrganisationId)
        {
            // Same physical device now signed into another workspace: re-home the token.
            await db.Devices.IgnoreQueryFilters().Where(d => d.Id == existing.Id).ExecuteDeleteAsync(ct);
            existing = null;
        }
        if (existing is null)
        {
            db.Devices.Add(new DeviceRegistration { MemberId = guard.MemberId, Platform = platform, PushToken = token, LastSeenUtc = DateTime.UtcNow });
        }
        else
        {
            existing.MemberId = guard.MemberId;
            existing.LastSeenUtc = DateTime.UtcNow;
            existing.IsDeleted = false;
        }
        await db.SaveChangesAsync(ct);
    }
}
