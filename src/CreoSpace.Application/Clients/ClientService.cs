using CreoSpace.Application.Common;
using CreoSpace.Application.Tasks;
using CreoSpace.Data;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Clients;

public sealed record ClientInput(
    string BusinessName,
    string? PrimaryContactName = null,
    string? Phone = null,
    string? Email = null,
    string? Industry = null,
    string? Address = null,
    string? Website = null,
    string? Instagram = null,
    string? Facebook = null,
    string? YouTube = null,
    string? LinkedIn = null,
    string? OtherLink = null,
    string? BrandGuidelinesUrl = null,
    string? InternalNotes = null,
    Guid? AccountManagerId = null,
    ClientStatus? Status = null);

public sealed class ClientService(AppDbContext db, AccessGuard guard)
{
    public IQueryable<Client> Query() => guard.Clients();

    public async Task<Client> CreateAsync(ClientInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageClients);
        Validate(input);
        await EnsureManagerAsync(input.AccountManagerId, ct);

        var count = await db.Clients.IgnoreQueryFilters().CountAsync(c => c.OrganisationId == guard.OrganisationId, ct);
        var client = new Client { Code = $"CL-{count + 1:000}", BusinessName = input.BusinessName.Trim() };
        Apply(client, input);
        db.Clients.Add(client);
        await db.SaveChangesAsync(ct);
        return client;
    }

    public async Task<Client> UpdateAsync(Guid id, ClientInput input, long? expectedVersion, CancellationToken ct)
    {
        guard.Require(Permission.ManageClients);
        Validate(input);
        await EnsureManagerAsync(input.AccountManagerId, ct);
        var client = await db.Clients.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Client", id);
        if (expectedVersion is { } v) db.Entry(client).Property(c => c.Version).OriginalValue = v;
        client.BusinessName = input.BusinessName.Trim();
        Apply(client, input);
        await SaveAsync(ct);
        return client;
    }

    /// <summary>Sets (or clears) the logo. The file must already be one of this client's assets.</summary>
    public async Task<Client> SetLogoAsync(Guid id, Guid? fileId, CancellationToken ct)
    {
        guard.Require(Permission.ManageClients);
        var client = await db.Clients.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Client", id);
        if (fileId is { } f && !await db.Files.AnyAsync(x => x.Id == f && x.ClientId == id, ct))
            throw new ValidationException("Upload the logo to this client's assets first.");
        client.LogoFileId = fileId;
        await SaveAsync(ct);
        return client;
    }

    public async Task<Client> ArchiveAsync(Guid id, bool archived, CancellationToken ct)
    {
        guard.Require(Permission.ManageClients);
        var client = await db.Clients.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Client", id);
        client.Status = archived ? ClientStatus.Archived : ClientStatus.Active;
        await db.SaveChangesAsync(ct);
        return client;
    }

    /// <summary>Removes a client. Its tasks and shoots stay, without a client.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageClients);
        var client = await db.Clients.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Client", id);
        db.Clients.Remove(client);
        await db.Tasks.Where(t => t.ClientId == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.ClientId, (Guid?)null), ct);
        await db.Shoots.Where(t => t.ClientId == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.ClientId, (Guid?)null), ct);
        await db.SaveChangesAsync(ct);
    }

    private static void Apply(Client c, ClientInput i)
    {
        c.PrimaryContactName = Clean(i.PrimaryContactName);
        c.Phone = Clean(i.Phone);
        c.Email = Clean(i.Email);
        c.Industry = Clean(i.Industry);
        c.Address = Clean(i.Address);
        c.Website = TaskService.CleanUrl(i.Website);
        c.Instagram = Social(i.Instagram, "instagram.com");
        c.Facebook = Social(i.Facebook, "facebook.com");
        c.YouTube = Social(i.YouTube, "youtube.com");
        c.LinkedIn = TaskService.CleanUrl(i.LinkedIn);
        c.OtherLink = TaskService.CleanUrl(i.OtherLink);
        c.BrandGuidelinesUrl = TaskService.CleanUrl(i.BrandGuidelinesUrl);
        c.InternalNotes = Clean(i.InternalNotes);
        c.AccountManagerId = i.AccountManagerId;
        if (i.Status is { } s) c.Status = s;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Accepts a full link or just the handle ("@lekene" → https://instagram.com/lekene).</summary>
    public static string? Social(string? value, string site)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        if (!v.Contains('.') && !v.Contains('/')) return $"https://{site}/{v.TrimStart('@')}";
        return TaskService.CleanUrl(v);
    }

    private static void Validate(ClientInput i)
    {
        if (string.IsNullOrWhiteSpace(i.BusinessName)) throw new ValidationException("Client name is required.");
        if (i.BusinessName.Length > 200) throw new ValidationException("Client name is too long.");
        if (i.Email is { Length: > 0 } e && !e.Contains('@')) throw new ValidationException("Email address is not valid.");
    }

    private async Task EnsureManagerAsync(Guid? id, CancellationToken ct)
    {
        if (id is { } m && !await db.Members.AnyAsync(x => x.Id == m, ct)) throw new ValidationException("Account manager not found in this workspace.");
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("Someone else changed this client. Reload and try again."); }
    }
}
