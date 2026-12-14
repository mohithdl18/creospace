using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Files;

public sealed record FileScope(Guid? ClientId, Guid? ProjectId, Guid? TaskId);

/// <summary>
/// Files and asset links (§22). A file is visible to whoever can see the record it is attached to;
/// workspace-level files (no client/project/task) are visible to managers and owners only.
/// </summary>
public sealed class FileService(AppDbContext db, AccessGuard guard)
{
    public IQueryable<FileAsset> Query()
    {
        var q = db.Files.AsQueryable();
        if (guard.IsSystem || guard.Tier == AccountTier.Owner) return q;
        var tasks = guard.Tasks().Select(t => t.Id);
        var projects = guard.Projects().Select(p => p.Id);
        var clients = guard.Clients().Select(c => c.Id);
        var orgWide = guard.Has(Permission.ManageProjects);
        return q.Where(f =>
            (f.TaskId != null && tasks.Contains(f.TaskId.Value)) ||
            (f.TaskId == null && f.ProjectId != null && projects.Contains(f.ProjectId.Value)) ||
            (f.TaskId == null && f.ProjectId == null && f.ClientId != null && clients.Contains(f.ClientId.Value)) ||
            (f.TaskId == null && f.ProjectId == null && f.ClientId == null && orgWide));
    }

    public async Task<FileAsset> GetAsync(Guid id, CancellationToken ct) =>
        await Query().FirstOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("File", id);

    /// <summary>Validates where a file is going and fills in the parent ids (task → project → client).</summary>
    public async Task<FileScope> ResolveScopeAsync(FileScope scope, CancellationToken ct)
    {
        guard.Require(Permission.UploadFiles);
        if (scope.TaskId is { } tid)
        {
            var task = await guard.GetTaskAsync(tid, ct);
            return new FileScope(task.ClientId, task.ProjectId, task.Id);
        }
        if (scope.ProjectId is { } pid)
        {
            var project = await guard.GetProjectAsync(pid, ct);
            return new FileScope(project.ClientId, project.Id, null);
        }
        if (scope.ClientId is { } cid)
        {
            if (!await guard.Clients().AnyAsync(c => c.Id == cid, ct)) throw new NotFoundException("Client", cid);
            return scope;
        }
        guard.Require(Permission.ManageProjects); // workspace-wide library
        return scope;
    }

    /// <summary>Links the new upload into a version chain when it replaces an earlier file.</summary>
    public async Task ApplyVersioningAsync(FileAsset asset, Guid? previousVersionId, CancellationToken ct)
    {
        if (previousVersionId is not { } prevId) return;
        var prev = await GetAsync(prevId, ct);
        if (prev.TaskId != asset.TaskId || prev.ProjectId != asset.ProjectId || prev.ClientId != asset.ClientId)
            throw new ValidationException("A new version must be uploaded to the same place as the original.");
        var root = prev.PreviousVersionId ?? prev.Id; // every version points at the first one
        var max = await db.Files.Where(f => f.Id == root || f.PreviousVersionId == root).MaxAsync(f => f.VersionNumber, ct);
        asset.PreviousVersionId = root;
        asset.VersionNumber = max + 1;
        asset.Category ??= prev.Category;
    }

    public async Task<FileAsset> AddLinkAsync(string name, string url, string? category, FileScope scope, Guid? previousVersionId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Give the link a name.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new ValidationException("Link must be a valid http(s) URL.");
        var resolved = await ResolveScopeAsync(scope, ct);
        var asset = new FileAsset
        {
            FileName = name.Trim(), Storage = StorageKind.ExternalLink, Location = uri.ToString(), Category = category,
            ClientId = resolved.ClientId, ProjectId = resolved.ProjectId, TaskId = resolved.TaskId,
        };
        await ApplyVersioningAsync(asset, previousVersionId, ct);
        db.Files.Add(asset);
        if (asset.TaskId is { } t) db.TaskAttachments.Add(new TaskAttachment { TaskId = t, FileAssetId = asset.Id });
        await db.SaveChangesAsync(ct);
        return asset;
    }

    /// <summary>Uploader or a manager can remove a file. The record is soft-deleted; the bytes stay until a cleanup job runs.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var asset = await GetAsync(id, ct);
        if (asset.CreatedByUserId != db.Actor.UserId && !guard.Has(Permission.ManageProjects))
            throw new ForbiddenException("Only the uploader or a manager can delete this file.");
        db.Files.Remove(asset);
        await db.TaskAttachments.Where(a => a.FileAssetId == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true), ct);
        await db.SaveChangesAsync(ct);
    }
}
