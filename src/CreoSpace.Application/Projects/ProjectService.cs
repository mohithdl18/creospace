using System.Text.RegularExpressions;
using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Projects;

public sealed record ProjectInput(
    string Name,
    string Key,
    string? Description,
    Guid? ClientId,
    Guid? ProjectManagerId,
    Guid? WorkflowId,
    DateOnly? StartDate,
    DateOnly? Deadline,
    Priority? Priority,
    ProjectStatus? Status,
    ProjectVisibility? Visibility,
    bool? UsesSprints,
    IReadOnlyList<Guid>? MemberIds);

public sealed record ProjectProgress(Guid ProjectId, int TotalTasks, int DoneTasks, int OverdueTasks, int BlockedTasks, double PercentComplete, string Health);

public sealed partial class ProjectService(AppDbContext db, AccessGuard guard, TimeProvider clock)
{
    public IQueryable<Project> Query() => guard.Projects();

    public async Task<Project> CreateAsync(ProjectInput input, CancellationToken ct)
    {
        guard.Require(Permission.CreateProjects);
        // A blank key means "pick one for me" (quick-create from a client, a task or a shoot).
        var key = string.IsNullOrWhiteSpace(input.Key) ? await SuggestKeyAsync(input.Name, ct) : NormaliseKey(input.Key);
        if (await KeyTakenAsync(key, ct))
            throw new ConflictException($"Project key '{key}' is already in use.");

        var workflowId = input.WorkflowId
                         ?? await db.Workflows.Where(w => w.IsDefault).Select(w => (Guid?)w.Id).FirstOrDefaultAsync(ct)
                         ?? throw new ValidationException("No workflow is configured for this workspace.");
        if (!await db.Workflows.AnyAsync(w => w.Id == workflowId, ct)) throw new ValidationException("Workflow not found.");
        if (input.ClientId is { } cid && !await db.Clients.AnyAsync(c => c.Id == cid, ct)) throw new ValidationException("Client not found.");

        var project = new Project
        {
            Key = key,
            Name = Required(input.Name),
            WorkflowId = workflowId,
            ProjectManagerId = input.ProjectManagerId ?? guard.MemberId,
        };
        Apply(project, input);

        var members = (input.MemberIds ?? []).Append(project.ProjectManagerId!.Value).Distinct().ToList();
        await EnsureMembersAsync(members, ct);
        foreach (var m in members)
            project.Members.Add(new ProjectMember { ProjectId = project.Id, MemberId = m, Role = m == project.ProjectManagerId ? ProjectRole.Lead : ProjectRole.Member });

        db.Projects.Add(project);
        await db.SaveChangesAsync(ct);
        return project;
    }

    public async Task<Project> UpdateAsync(Guid id, ProjectInput input, long? expectedVersion, CancellationToken ct)
    {
        guard.Require(Permission.ManageProjects);
        var project = await guard.Projects().Include(p => p.Members).FirstOrDefaultAsync(p => p.Id == id, ct)
                      ?? throw new NotFoundException("Project", id);
        if (expectedVersion is { } v) db.Entry(project).Property(p => p.Version).OriginalValue = v;

        project.Name = Required(input.Name);
        if (input.ProjectManagerId is { } pm) project.ProjectManagerId = pm;
        if (input.WorkflowId is { } wf && wf != project.WorkflowId)
        {
            if (await db.Tasks.AnyAsync(t => t.ProjectId == id, ct))
                throw new ValidationException("Change the workflow before tasks are created, or migrate tasks first.");
            project.WorkflowId = wf;
        }
        Apply(project, input);

        if (input.MemberIds is { } ids)
        {
            await EnsureMembersAsync(ids, ct);
            foreach (var m in project.Members.Where(m => !ids.Contains(m.MemberId) && m.MemberId != project.ProjectManagerId).ToList()) db.Remove(m);
            foreach (var mid in ids.Distinct().Where(mid => project.Members.All(m => m.MemberId != mid)))
                project.Members.Add(new ProjectMember { ProjectId = id, MemberId = mid });
        }

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("Someone else changed this project. Reload and try again."); }
        return project;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.DeleteProjects);
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Project", id);
        db.Projects.Remove(project); // soft delete via SaveChanges
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ProjectProgress>> ProgressAsync(IReadOnlyList<Guid> projectIds, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var rows = await guard.Tasks()
            .Where(t => projectIds.Contains(t.ProjectId) && t.ParentTaskId == null)
            .GroupBy(t => t.ProjectId)
            .Select(g => new
            {
                ProjectId = g.Key,
                Total = g.Count(),
                Done = g.Count(t => t.Stage!.Category == StageCategory.Done),
                Overdue = g.Count(t => t.DueDate < today && t.Stage!.Category != StageCategory.Done),
                Blocked = g.Count(t => t.IsBlocked),
            })
            .ToListAsync(ct);

        return projectIds.Select(id =>
        {
            var r = rows.FirstOrDefault(x => x.ProjectId == id);
            if (r is null) return new ProjectProgress(id, 0, 0, 0, 0, 0, "OnTrack");
            var pct = r.Total == 0 ? 0 : Math.Round(100.0 * r.Done / r.Total, 1);
            var health = r.Overdue > 0 && r.Overdue * 5 >= r.Total ? "Critical" : r.Overdue > 0 || r.Blocked > 0 ? "AtRisk" : "OnTrack";
            return new ProjectProgress(id, r.Total, r.Done, r.Overdue, r.Blocked, pct, health);
        }).ToList();
    }

    private static void Apply(Project p, ProjectInput i)
    {
        p.Description = i.Description;
        p.ClientId = i.ClientId;
        p.StartDate = i.StartDate;
        p.Deadline = i.Deadline;
        if (i.StartDate is { } s && i.Deadline is { } d && d < s) throw new ValidationException("Deadline cannot be before the start date.");
        if (i.Priority is { } pr) p.Priority = pr;
        if (i.Status is { } st) p.Status = st;
        if (i.Visibility is { } vis) p.Visibility = vis;
        if (i.UsesSprints is { } us) p.UsesSprints = us;
    }

    private async Task EnsureMembersAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        if (await db.Members.CountAsync(m => distinct.Contains(m.Id) && m.IsActive, ct) != distinct.Count)
            throw new ValidationException("One or more project members were not found or are inactive.");
    }

    private Task<bool> KeyTakenAsync(string key, CancellationToken ct) =>
        db.Projects.IgnoreQueryFilters().AnyAsync(p => p.OrganisationId == guard.OrganisationId && p.Key == key, ct);

    /// <summary>A free key from the name: initials for several words ("Le Kéne Social" → LKS), else the first letters ("Trisara" → TRIS),
    /// then a number if that is taken (TRIS2, TRIS3…).</summary>
    public async Task<string> SuggestKeyAsync(string? name, CancellationToken ct)
    {
        var stem = KeyStem(name);
        if (!await KeyTakenAsync(stem, ct)) return stem;
        for (var n = 2; n < 1000; n++)
        {
            var suffix = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var candidate = stem[..Math.Min(stem.Length, 10 - suffix.Length)] + suffix;
            if (!await KeyTakenAsync(candidate, ct)) return candidate;
        }
        throw new ConflictException("Couldn't find a free project key. Type one in.");
    }

    public static string KeyStem(string? name)
    {
        // Keep A–Z / 0–9 only (accents dropped: é → E).
        static string Clean(string w) => new(w.Normalize(System.Text.NormalizationForm.FormD)
            .Where(ch => ch < 128 && char.IsLetterOrDigit(ch)).Select(char.ToUpperInvariant).ToArray());
        var words = (name ?? "").Split([' ', '-', '_', '&', '.', ',', '/', '·', '–'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Clean).Where(w => w.Length > 0).ToList();
        var stem = words.Count >= 2 ? string.Concat(words.Take(4).Select(w => w[0])) : words.FirstOrDefault() ?? "";
        if (stem.Length < 2 && words.Count > 0) stem = string.Concat(words).PadRight(2, 'X');
        stem = new string(stem.SkipWhile(char.IsDigit).ToArray());
        if (stem.Length > 4) stem = stem[..4];
        return KeyPattern().IsMatch(stem) ? stem : "PRJ";
    }

    private static string Required(string value) =>
        string.IsNullOrWhiteSpace(value) ? throw new ValidationException("Name is required.") : value.Trim();

    public static string NormaliseKey(string key)
    {
        var k = (key ?? "").Trim().ToUpperInvariant();
        if (!KeyPattern().IsMatch(k)) throw new ValidationException("Project key must be 2–10 letters or digits, starting with a letter (e.g. CR, PROD).");
        return k;
    }

    [GeneratedRegex("^[A-Z][A-Z0-9]{1,9}$")]
    private static partial Regex KeyPattern();
}
