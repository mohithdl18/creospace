using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Organisations;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Team;

public sealed record InvitationView(Guid Id, string Email, string DisplayName, AccountTier Tier, WorkArea WorkArea, DateTime ExpiresAtUtc, DateTime CreatedAtUtc);

/// <summary>Pending invitations and the workspace profile.</summary>
public sealed class TeamService(AppDbContext db, AccessGuard guard)
{
    public async Task<IReadOnlyList<InvitationView>> PendingInvitationsAsync(CancellationToken ct)
    {
        guard.Require(Permission.ManageMembers);
        return await db.Invitations.Where(i => i.AcceptedAtUtc == null && i.ExpiresAtUtc > DateTime.UtcNow)
            .OrderByDescending(i => i.CreatedAtUtc)
            .Select(i => new InvitationView(i.Id, i.Email, i.DisplayName, i.Tier, i.WorkArea, i.ExpiresAtUtc, i.CreatedAtUtc))
            .ToListAsync(ct);
    }

    public async Task RevokeInvitationAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageMembers);
        var invite = await db.Invitations.FirstOrDefaultAsync(i => i.Id == id && i.AcceptedAtUtc == null, ct) ?? throw new NotFoundException("Invitation", id);
        if (invite.Tier != AccountTier.Creative) guard.Require(Permission.AssignAdministrativeTier);
        db.Invitations.Remove(invite);
        await db.SaveChangesAsync(ct);
    }

    public async Task<Organisation> UpdateWorkspaceAsync(string name, string timeZoneId, CancellationToken ct)
    {
        guard.Require(Permission.ManageOrganisationSettings);
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Workspace name is required.");
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out _)) throw new ValidationException($"Unknown time zone '{timeZoneId}'.");
        var org = await db.Organisations.FirstAsync(o => o.Id == guard.OrganisationId, ct);
        org.Name = name.Trim();
        org.TimeZoneId = timeZoneId;
        await db.SaveChangesAsync(ct);
        return org;
    }
}
