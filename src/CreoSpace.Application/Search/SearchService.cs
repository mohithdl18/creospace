using CreoSpace.Application.Common;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Search;

public sealed record SearchHit(string Kind, Guid Id, string Title, string? Subtitle, string DeepLink);

/// <summary>Top-bar search over tasks, clients and shoots the caller can see.</summary>
public sealed class SearchService(AccessGuard guard)
{
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string term, int limitPerKind, CancellationToken ct)
    {
        term = (term ?? "").Trim();
        if (term.Length < 2) return [];
        limitPerKind = Math.Clamp(limitPerKind, 1, 10);
        var pattern = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

        var tasks = await guard.Tasks()
            .Where(t => EF.Functions.ILike(t.Title, pattern, "\\") || EF.Functions.ILike(t.Key, pattern, "\\"))
            .OrderByDescending(t => t.CreatedAtUtc).Take(limitPerKind)
            .Select(t => new SearchHit("Task", t.Id, t.Title, t.Key + (t.Client != null ? " · " + t.Client.BusinessName : ""), "/tasks?task=" + t.Id))
            .ToListAsync(ct);
        var clients = await guard.Clients()
            .Where(c => EF.Functions.ILike(c.BusinessName, pattern, "\\") || EF.Functions.ILike(c.PrimaryContactName ?? "", pattern, "\\"))
            .OrderBy(c => c.BusinessName).Take(limitPerKind)
            .Select(c => new SearchHit("Client", c.Id, c.BusinessName, c.Industry, "/clients/" + c.Id))
            .ToListAsync(ct);
        var shoots = await guard.Shoots()
            .Where(s => EF.Functions.ILike(s.Title, pattern, "\\") || EF.Functions.ILike(s.Location ?? "", pattern, "\\"))
            .OrderByDescending(s => s.Date).Take(limitPerKind)
            .Select(s => new { s.Id, s.Title, s.Date, Client = s.Client != null ? s.Client.BusinessName : null })
            .ToListAsync(ct);

        return tasks.Concat(clients)
            .Concat(shoots.Select(s => new SearchHit("Shoot", s.Id, s.Title, s.Date.ToString("d MMM yyyy") + (s.Client is null ? "" : " · " + s.Client), "/production?shoot=" + s.Id)))
            .ToList();
    }
}
