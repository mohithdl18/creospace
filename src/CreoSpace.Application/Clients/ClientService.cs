using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Clients;

public sealed record ClientInput(
    string BusinessName,
    string? Industry,
    string? Category,
    string? PrimaryContactName,
    string? Phone,
    string? Email,
    string? Address,
    string? BrandGuidelinesUrl,
    string? InternalNotes,
    string? LogoUrl,
    Guid? AccountManagerId,
    ClientStatus? Status,
    IReadOnlyList<Guid>? TeamMemberIds);

public sealed class ClientService(AppDbContext db, AccessGuard guard)
{
    public IQueryable<Client> Query() => guard.Clients();

    public async Task<Client> CreateAsync(ClientInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageClients);
        Validate(input);
        await EnsureMembersExistAsync(input, ct);

        var count = await db.Clients.IgnoreQueryFilters().CountAsync(c => c.OrganisationId == guard.OrganisationId, ct);
        var client = new Client { Code = $"CL-{count + 1:000}", BusinessName = input.BusinessName.Trim() };
        Apply(client, input);
        foreach (var id in input.TeamMemberIds?.Distinct() ?? []) client.Team.Add(new ClientTeamMember { ClientId = client.Id, MemberId = id });

        db.Clients.Add(client);
        await db.SaveChangesAsync(ct);
        return client;
    }

    public async Task<Client> UpdateAsync(Guid id, ClientInput input, long? expectedVersion, CancellationToken ct)
    {
        guard.Require(Permission.ManageClients);
        Validate(input);
        await EnsureMembersExistAsync(input, ct);

        var client = await db.Clients.Include(c => c.Team).FirstOrDefaultAsync(c => c.Id == id, ct)
                     ?? throw new NotFoundException("Client", id);
        if (expectedVersion is { } v) db.Entry(client).Property(c => c.Version).OriginalValue = v;

        client.BusinessName = input.BusinessName.Trim();
        Apply(client, input);

        if (input.TeamMemberIds is { } team)
        {
            foreach (var t in client.Team.Where(t => !team.Contains(t.MemberId)).ToList()) db.Remove(t);
            foreach (var mid in team.Distinct().Where(mid => client.Team.All(t => t.MemberId != mid)))
                client.Team.Add(new ClientTeamMember { ClientId = client.Id, MemberId = mid });
        }

        await SaveAsync(ct);
        return client;
    }

    public async Task<Client> ArchiveAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageClients);
        var client = await db.Clients.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Client", id);
        client.Status = ClientStatus.Archived;
        await db.SaveChangesAsync(ct);
        return client;
    }

    private static void Apply(Client c, ClientInput i)
    {
        c.Industry = i.Industry;
        c.Category = i.Category;
        c.PrimaryContactName = i.PrimaryContactName;
        c.Phone = i.Phone;
        c.Email = i.Email;
        c.Address = i.Address;
        c.BrandGuidelinesUrl = i.BrandGuidelinesUrl;
        c.InternalNotes = i.InternalNotes;
        c.LogoUrl = i.LogoUrl;
        c.AccountManagerId = i.AccountManagerId;
        if (i.Status is { } s) c.Status = s;
    }

    private static void Validate(ClientInput i)
    {
        if (string.IsNullOrWhiteSpace(i.BusinessName)) throw new ValidationException("Business name is required.");
        if (i.BusinessName.Length > 200) throw new ValidationException("Business name is too long.");
        if (i.Email is { Length: > 0 } e && !e.Contains('@')) throw new ValidationException("Email address is not valid.");
    }

    private async Task EnsureMembersExistAsync(ClientInput i, CancellationToken ct)
    {
        var ids = (i.TeamMemberIds ?? []).Concat(i.AccountManagerId is { } a ? [a] : []).Distinct().ToList();
        if (ids.Count == 0) return;
        var found = await db.Members.CountAsync(m => ids.Contains(m.Id), ct);
        if (found != ids.Count) throw new ValidationException("One or more team members were not found in this workspace.");
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("Someone else changed this record. Reload and try again."); }
    }
}
