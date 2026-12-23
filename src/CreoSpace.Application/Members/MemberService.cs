using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Organisations;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Members;

public sealed record MemberProfileInput(
    string? DisplayName = null,
    string? Designation = null,
    string? Specialisation = null,
    string? Phone = null,
    Guid? DepartmentId = null);

public sealed class MemberService(AppDbContext db, AccessGuard guard, MemberAccessCache accessCache)
{
    /// <summary>Creative members see colleague names/avatars (for assignment display) but not contact details; the GraphQL type hides those fields.</summary>
    public IQueryable<Member> Query() => db.Members;

    public async Task<Member> UpdateProfileAsync(Guid memberId, MemberProfileInput input, CancellationToken ct)
    {
        var isSelf = memberId == guard.MemberId;
        if (!isSelf) guard.Require(Permission.ManageMembers);
        var member = await db.Members.FirstOrDefaultAsync(m => m.Id == memberId, ct) ?? throw new NotFoundException("Member", memberId);

        if (input.DepartmentId is not null && !guard.Has(Permission.ManageMembers))
            throw new ForbiddenException("Only managers can change someone's department.");

        if (input.DisplayName is { } name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Name is required.");
            member.DisplayName = name.Trim();
        }
        member.Designation = input.Designation ?? member.Designation;
        member.Specialisation = input.Specialisation ?? member.Specialisation;
        member.Phone = input.Phone ?? member.Phone;
        if (input.DepartmentId is { } d) member.DepartmentId = d;
        await db.SaveChangesAsync(ct);
        return member;
    }

    /// <summary>Tier changes: Owners only; the last active Owner can never be demoted or deactivated (§5).</summary>
    public async Task<Member> SetTierAsync(Guid memberId, AccountTier tier, CancellationToken ct)
    {
        guard.Require(Permission.AssignAdministrativeTier);
        var member = await db.Members.FirstOrDefaultAsync(m => m.Id == memberId, ct) ?? throw new NotFoundException("Member", memberId);
        if (member.Tier == AccountTier.Owner && tier != AccountTier.Owner) await EnsureAnotherOwnerAsync(memberId, ct);
        member.Tier = tier;
        await db.SaveChangesAsync(ct);
        accessCache.Evict(member.Id); // their current access token stops working now
        // Existing access tokens carry the old tier for up to 15 minutes; revoke refresh tokens so the change applies at next refresh.
        await db.RefreshTokens.Where(t => t.UserId == member.UserId && t.OrganisationId == member.OrganisationId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow), ct);
        return member;
    }

    public async Task<Member> SetActiveAsync(Guid memberId, bool active, CancellationToken ct)
    {
        guard.Require(Permission.ManageMembers);
        var member = await db.Members.FirstOrDefaultAsync(m => m.Id == memberId, ct) ?? throw new NotFoundException("Member", memberId);
        if (memberId == guard.MemberId && !active) throw new ValidationException("You cannot deactivate yourself.");
        // Managers manage Creatives; only Owners can (de)activate Managers and Owners.
        if (member.Tier != AccountTier.Creative) guard.Require(Permission.AssignAdministrativeTier);
        if (!active && member.Tier == AccountTier.Owner) await EnsureAnotherOwnerAsync(memberId, ct);
        member.IsActive = active;
        await db.SaveChangesAsync(ct);
        accessCache.Evict(member.Id);
        if (!active)
            await db.RefreshTokens.Where(t => t.UserId == member.UserId && t.OrganisationId == member.OrganisationId && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow), ct);
        return member;
    }

    private async Task EnsureAnotherOwnerAsync(Guid exceptMemberId, CancellationToken ct)
    {
        if (!await db.Members.AnyAsync(m => m.Id != exceptMemberId && m.Tier == AccountTier.Owner && m.IsActive, ct))
            throw new ValidationException("A workspace must keep at least one active owner.");
    }
}
