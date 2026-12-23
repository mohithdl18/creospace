using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Files;

/// <summary>Client assets (logo, brand guidelines, fonts, photos …). Visible to whoever can see the client; changed by managers.</summary>
public sealed class FileService(AppDbContext db, AccessGuard guard)
{
    public IQueryable<FileAsset> Query()
    {
        var clients = guard.Clients().Select(c => c.Id);
        return db.Files.Where(f => f.ClientId != null && clients.Contains(f.ClientId.Value));
    }

    public async Task<FileAsset> GetAsync(Guid id, CancellationToken ct) =>
        await Query().FirstOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("File", id);

    /// <summary>Checks the caller may add assets to this client.</summary>
    public async Task EnsureCanAddAsync(Guid clientId, CancellationToken ct)
    {
        guard.Require(Permission.ManageClients);
        if (!await db.Clients.AnyAsync(c => c.Id == clientId, ct)) throw new NotFoundException("Client", clientId);
    }

    public async Task<FileAsset> AddLinkAsync(Guid clientId, string name, string url, string? category, CancellationToken ct)
    {
        await EnsureCanAddAsync(clientId, ct);
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Give the link a name.");
        var link = Tasks.TaskService.CleanUrl(url) ?? throw new ValidationException("Paste the link.");
        var asset = new FileAsset
        {
            FileName = name.Trim(), Storage = StorageKind.ExternalLink, Location = link,
            Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim(), ClientId = clientId,
        };
        db.Files.Add(asset);
        await db.SaveChangesAsync(ct);
        return asset;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageClients);
        var asset = await GetAsync(id, ct);
        db.Files.Remove(asset);
        await db.Clients.Where(c => c.LogoFileId == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.LogoFileId, (Guid?)null), ct);
        await db.SaveChangesAsync(ct);
    }
}
