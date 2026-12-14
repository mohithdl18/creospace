using CreoSpace.Data;
using CreoSpace.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CreoSpace.Application.Common;

/// <summary>
/// Checks, on every authenticated request, that the member in the access token is still active and still holds the
/// tier the token claims. Results are cached for 30 seconds and evicted immediately when an owner changes the member,
/// so deactivation and demotion take effect at once instead of when the 15-minute access token expires.
/// </summary>
public sealed class MemberAccessCache(IMemoryCache cache)
{
    public sealed record Access(bool IsActive, AccountTier Tier);
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    private static string Key(Guid memberId) => "member-access:" + memberId;

    public async Task<Access?> GetAsync(AppDbContext db, Guid memberId, Guid organisationId, CancellationToken ct)
    {
        if (cache.TryGetValue(Key(memberId), out Access? hit)) return hit;
        var access = await db.Members.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.Id == memberId && m.OrganisationId == organisationId && !m.IsDeleted)
            .Select(m => new Access(m.IsActive, m.Tier)).FirstOrDefaultAsync(ct);
        cache.Set(Key(memberId), access, Ttl);
        return access;
    }

    public void Evict(Guid memberId) => cache.Remove(Key(memberId));
}
