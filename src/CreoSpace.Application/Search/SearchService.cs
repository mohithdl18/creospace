using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Search;

public sealed record SearchHit(string Kind, Guid Id, string Title, string? Subtitle, string DeepLink);

/// <summary>
/// Global search over PostgreSQL (ILIKE backed by pg_trgm GIN indexes). Every branch starts from the
/// permission-scoped queries in AccessGuard, so results never include records the caller cannot open (§23).
/// </summary>
public sealed class SearchService(AppDbContext db, AccessGuard guard)
{
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string term, int limitPerKind, CancellationToken ct)
    {
        term = (term ?? "").Trim();
        if (term.Length < 2) return [];
        if (term.Length > 100) throw new ValidationException("Search term is too long.");
        limitPerKind = Math.Clamp(limitPerKind, 1, 20);
        var like = $"%{EscapeLike(term)}%";
        var hits = new List<SearchHit>();

        // Exact task key (e.g. CR-001) first.
        var upper = term.ToUpperInvariant();
        hits.AddRange(await guard.Tasks().Where(t => t.Key == upper)
            .Select(t => new SearchHit("task", t.Id, $"{t.Key} · {t.Title}", t.Project!.Name, "/tasks/" + t.Key)).ToListAsync(ct));

        hits.AddRange(await guard.Tasks().Where(t => EF.Functions.ILike(t.Title, like, "\\") || EF.Functions.ILike(t.Key, like, "\\"))
            .OrderByDescending(t => t.UpdatedAtUtc ?? t.CreatedAtUtc).Take(limitPerKind)
            .Select(t => new SearchHit("task", t.Id, $"{t.Key} · {t.Title}", t.Project!.Name, "/tasks/" + t.Key)).ToListAsync(ct));

        hits.AddRange(await guard.Projects().Where(p => EF.Functions.ILike(p.Name, like, "\\") || EF.Functions.ILike(p.Key, like, "\\"))
            .Take(limitPerKind).Select(p => new SearchHit("project", p.Id, p.Name, p.Key, "/projects/" + p.Key)).ToListAsync(ct));

        hits.AddRange(await guard.Clients().Where(c => EF.Functions.ILike(c.BusinessName, like, "\\") || EF.Functions.ILike(c.Code, like, "\\"))
            .Take(limitPerKind).Select(c => new SearchHit("client", c.Id, c.BusinessName, c.Industry, "/clients/" + c.Id)).ToListAsync(ct));

        hits.AddRange(await guard.Shoots().Where(s => EF.Functions.ILike(s.Title, like, "\\") || EF.Functions.ILike(s.Code, like, "\\") || (s.Location != null && EF.Functions.ILike(s.Location, like, "\\")))
            .OrderByDescending(s => s.StartUtc).Take(limitPerKind)
            .Select(s => new SearchHit("shoot", s.Id, s.Title, s.Code, "/shoots/" + s.Id)).ToListAsync(ct));

        hits.AddRange(await guard.Edits().Where(e => EF.Functions.ILike(e.DeliverableTitle, like, "\\") || EF.Functions.ILike(e.Code, like, "\\"))
            .Take(limitPerKind).Select(e => new SearchHit("editing", e.Id, e.DeliverableTitle, e.Code, "/tasks/" + e.Task!.Key)).ToListAsync(ct));

        hits.AddRange(await db.Members.Where(m => m.IsActive && EF.Functions.ILike(m.DisplayName, like, "\\"))
            .Take(limitPerKind).Select(m => new SearchHit("member", m.Id, m.DisplayName, m.Designation, "/team/" + m.Id)).ToListAsync(ct));

        var visibleTasks = guard.Tasks().Select(t => t.Id);
        hits.AddRange(await db.TaskComments.Where(c => visibleTasks.Contains(c.TaskId) && EF.Functions.ILike(c.Body, like, "\\"))
            .OrderByDescending(c => c.CreatedAtUtc).Take(limitPerKind)
            .Join(db.Tasks, c => c.TaskId, t => t.Id, (c, t) => new SearchHit("comment", c.Id, c.Body.Length > 80 ? c.Body.Substring(0, 80) + "…" : c.Body, t.Key, "/tasks/" + t.Key))
            .ToListAsync(ct));

        var visibleProjects = guard.Projects().Select(p => p.Id);
        hits.AddRange(await db.Files.Where(f => (f.ProjectId == null || visibleProjects.Contains(f.ProjectId.Value)) && EF.Functions.ILike(f.FileName, like, "\\"))
            .Take(limitPerKind).Select(f => new SearchHit("file", f.Id, f.FileName, f.Category, "/files/" + f.Id)).ToListAsync(ct));

        return hits.DistinctBy(h => (h.Kind, h.Id)).ToList();
    }

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
