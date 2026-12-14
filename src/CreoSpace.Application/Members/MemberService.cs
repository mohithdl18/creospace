using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Members;

public sealed record MemberProfileInput(
    string? DisplayName,
    string? Designation,
    string? Specialisation,
    string? Phone,
    Guid? DepartmentId,
    IReadOnlyList<DayOfWeek>? WorkingDays,
    TimeOnly? WorkdayStart,
    TimeOnly? WorkdayEnd,
    decimal? DailyCapacityHours);

public sealed class MemberService(AppDbContext db, AccessGuard guard, MemberAccessCache accessCache)
{
    /// <summary>Creative members see colleague names/avatars (for assignment display) but not contact details; the GraphQL type hides those fields.</summary>
    public IQueryable<Member> Query() => db.Members;

    public async Task<Member> UpdateProfileAsync(Guid memberId, MemberProfileInput input, CancellationToken ct)
    {
        var isSelf = memberId == guard.MemberId;
        if (!isSelf) guard.Require(Permission.ManageMembers);
        var member = await db.Members.FirstOrDefaultAsync(m => m.Id == memberId, ct) ?? throw new NotFoundException("Member", memberId);

        // Capacity, department and hours shape scheduling, so only managers set them.
        var schedulingFields = input.DepartmentId is not null || input.WorkingDays is not null || input.WorkdayStart is not null
                               || input.WorkdayEnd is not null || input.DailyCapacityHours is not null;
        if (schedulingFields && !guard.Has(Permission.ManageMembers) && !guard.Has(Permission.ManageEditingSchedule))
            throw new ForbiddenException("Only managers can change working hours, capacity or department.");

        if (input.DisplayName is { } name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Name is required.");
            member.DisplayName = name.Trim();
        }
        member.Designation = input.Designation ?? member.Designation;
        member.Specialisation = input.Specialisation ?? member.Specialisation;
        member.Phone = input.Phone ?? member.Phone;
        if (input.DepartmentId is { } d) member.DepartmentId = d;
        if (input.WorkingDays is { } wd)
        {
            if (wd.Count == 0) throw new ValidationException("Choose at least one working day.");
            member.WorkingDays = wd.Distinct().OrderBy(d => ((int)d + 6) % 7).ToList();
        }
        if (input.WorkdayStart is { } ws) member.WorkdayStart = ws;
        if (input.WorkdayEnd is { } we) member.WorkdayEnd = we;
        if (member.WorkdayEnd <= member.WorkdayStart) throw new ValidationException("Workday end must be after start.");
        if (input.DailyCapacityHours is { } cap)
        {
            if (cap is < 0 or > 16) throw new ValidationException("Daily capacity must be between 0 and 16 hours.");
            member.DailyCapacityHours = cap;
        }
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
        if (member.Tier == AccountTier.Owner && guard.Tier != AccountTier.Owner) throw new ForbiddenException("Managers cannot deactivate owners.");
        if (!active && member.Tier == AccountTier.Owner) await EnsureAnotherOwnerAsync(memberId, ct);
        member.IsActive = active;
        await db.SaveChangesAsync(ct);
        accessCache.Evict(member.Id);
        if (!active)
            await db.RefreshTokens.Where(t => t.UserId == member.UserId && t.OrganisationId == member.OrganisationId && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow), ct);
        return member;
    }

    public async Task<EmployeeLeave> AddLeaveAsync(Guid memberId, DateTime startUtc, DateTime endUtc, LeaveType type, string? note, CancellationToken ct)
    {
        if (memberId != guard.MemberId) guard.Require(Permission.ManageLeave);
        if (endUtc <= startUtc) throw new ValidationException("Leave end must be after start.");
        if (!await db.Members.AnyAsync(m => m.Id == memberId, ct)) throw new NotFoundException("Member", memberId);
        var leave = new EmployeeLeave { MemberId = memberId, StartUtc = startUtc, EndUtc = endUtc, Type = type, Note = note };
        db.Leave.Add(leave);
        await db.SaveChangesAsync(ct);
        return leave;
    }

    private async Task EnsureAnotherOwnerAsync(Guid exceptMemberId, CancellationToken ct)
    {
        if (!await db.Members.AnyAsync(m => m.Id != exceptMemberId && m.Tier == AccountTier.Owner && m.IsActive, ct))
            throw new ValidationException("A workspace must keep at least one active owner.");
    }
}
