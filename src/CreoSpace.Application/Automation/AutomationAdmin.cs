using System.Text.Json;
using CreoSpace.Application.Common;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Automation;

public sealed record AutomationField(string Key, string Label, string Kind, string? Help, IReadOnlyList<string>? Options);
public sealed record AutomationActionInfo(AutomationAction Action, string Label, IReadOnlyList<AutomationField> Params);
public sealed record AutomationTriggerInfo(AutomationTrigger Trigger, string Label, string Description, IReadOnlyList<AutomationField> Conditions, IReadOnlyList<AutomationActionInfo> Actions);

public sealed record AutomationRuleInput(string Name, AutomationTrigger Trigger, AutomationAction Action, string ConditionsJson, string ActionParamsJson, bool IsEnabled, int MaxRetries);

/// <summary>
/// Owner configuration of Trigger → Conditions → Action rules (§20). The catalogue below is the single list of
/// supported combinations; the UI builds its forms from it and the server rejects anything else.
/// </summary>
public sealed class AutomationAdminService(AppDbContext db, AccessGuard guard)
{
    private static readonly AutomationField StageName = new("stageName", "Stage name", "text", "Exact stage name, e.g. Internal Review", null);
    private static readonly AutomationField StageCategory = new("stageCategory", "Stage category", "select", null, ["ToDo", "InProgress", "Review", "Done"]);
    private static readonly AutomationField TargetStage = new("stageName", "Move to stage", "text", "Stage name in the task's workflow, e.g. Scheduled for Delivery", null);

    public static readonly IReadOnlyList<AutomationTriggerInfo> Catalog =
    [
        new(AutomationTrigger.ShootCompleted, "Shoot is completed", "Runs once per shoot when it's marked Completed.", [],
        [
            new(AutomationAction.CreateEditingTask, "Create an editing task",
            [
                new("stageName", "Start the edit in stage", "text", "e.g. Ready for Editing", null),
                new("taskType", "Task type", "text", "e.g. Video editing", null),
                new("deadlineDays", "Deadline (days after shoot)", "number", null, null),
            ]),
        ]),
        new(AutomationTrigger.TaskEnteredStage, "Task enters a stage", "Runs when a task moves into a matching stage.", [StageName, StageCategory],
        [
            new(AutomationAction.NotifyProjectManager, "Notify the project manager", []),
            new(AutomationAction.NotifyAssignee, "Notify the assignee", []),
        ]),
        new(AutomationTrigger.RevisionRequested, "Revision is requested", "Runs when a reviewer requests changes.", [],
            [new(AutomationAction.NotifyAssignee, "Notify the assignee", [])]),
        new(AutomationTrigger.DeliverableApproved, "Deliverable is approved", "Runs after an approval.", [],
            [new(AutomationAction.MoveToStage, "Move the task to a stage", [TargetStage])]),
        new(AutomationTrigger.AllSubtasksCompleted, "All subtasks are completed", "Runs when the last subtask of a parent is done.", [],
            [new(AutomationAction.CompleteParentTask, "Complete the parent task", [])]),
        new(AutomationTrigger.TaskBlockedFor, "Task stays blocked", "Checked hourly.", [new("hours", "Blocked for at least (hours)", "number", null, null)],
            [new(AutomationAction.Escalate, "Escalate to the project manager and owners", [])]),
        new(AutomationTrigger.Schedule, "On a schedule", "Checked hourly in the workspace's time zone.",
            [new("dayOfWeek", "Day", "select", null, ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday", "Every day"]),
             new("hour", "Hour (0–23)", "number", null, null)],
            [new(AutomationAction.SendSummary, "Email a production summary to managers and owners", [])]),
    ];

    public async Task<AutomationRule> SaveAsync(Guid? id, AutomationRuleInput input, CancellationToken ct)
    {
        guard.Require(Permission.ManageAutomations);
        if (string.IsNullOrWhiteSpace(input.Name)) throw new ValidationException("Give the rule a name.");
        var trigger = Catalog.FirstOrDefault(t => t.Trigger == input.Trigger) ?? throw new ValidationException("That trigger isn't supported.");
        if (trigger.Actions.All(a => a.Action != input.Action)) throw new ValidationException($"'{input.Action}' can't be used with '{trigger.Label}'.");
        if (input.MaxRetries is < 0 or > 10) throw new ValidationException("Retries must be between 0 and 10.");
        var conditions = ParseObject(input.ConditionsJson, "conditions");
        var parameters = ParseObject(input.ActionParamsJson, "action settings");
        if (input.Trigger == AutomationTrigger.Schedule && (!conditions.TryGetProperty("hour", out var h) || h.ValueKind != JsonValueKind.Number || h.GetInt32() is < 0 or > 23))
            throw new ValidationException("Scheduled rules need an hour between 0 and 23.");
        if (input.Action == AutomationAction.MoveToStage && (!parameters.TryGetProperty("stageName", out var sn) || string.IsNullOrWhiteSpace(sn.GetString())))
            throw new ValidationException("Choose the stage to move to.");

        AutomationRule rule;
        if (id is { } existing) rule = await db.AutomationRules.FirstOrDefaultAsync(r => r.Id == existing, ct) ?? throw new NotFoundException("Automation rule", existing);
        else db.AutomationRules.Add(rule = new AutomationRule { Name = input.Name.Trim() });
        rule.Name = input.Name.Trim();
        rule.Trigger = input.Trigger;
        rule.Action = input.Action;
        rule.ConditionsJson = input.ConditionsJson;
        rule.ActionParamsJson = input.ActionParamsJson;
        rule.IsEnabled = input.IsEnabled;
        rule.MaxRetries = input.MaxRetries;
        await db.SaveChangesAsync(ct);
        return rule;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageAutomations);
        var rule = await db.AutomationRules.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Automation rule", id);
        db.AutomationRules.Remove(rule);
        await db.SaveChangesAsync(ct);
    }

    private static JsonElement ParseObject(string json, string what)
    {
        try
        {
            var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : throw new ValidationException($"The {what} must be a JSON object.");
        }
        catch (JsonException) { throw new ValidationException($"The {what} aren't valid JSON."); }
    }
}

public sealed record SavedViewInput(string Page, string Name, string StateJson, bool IsShared);

public sealed class SavedViewService(AppDbContext db, AccessGuard guard)
{
    public IQueryable<SavedView> Query(string page) =>
        db.SavedViews.Where(v => v.Page == page && (v.MemberId == guard.MemberId || v.IsShared)).OrderBy(v => v.Name);

    public async Task<SavedView> SaveAsync(Guid? id, SavedViewInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 80) throw new ValidationException("Name the view (up to 80 characters).");
        if (input.StateJson.Length > 8000) throw new ValidationException("That view has too many settings to save.");
        if (input.IsShared && !guard.Has(Permission.ManageProjects)) throw new ForbiddenException("Only managers can share views with the workspace.");
        SavedView view;
        if (id is { } existing)
        {
            view = await db.SavedViews.FirstOrDefaultAsync(v => v.Id == existing, ct) ?? throw new NotFoundException("View", existing);
            if (view.MemberId != guard.MemberId) throw new ForbiddenException("You can only change your own views.");
        }
        else db.SavedViews.Add(view = new SavedView { MemberId = guard.MemberId, Page = input.Page, Name = input.Name.Trim() });
        view.Name = input.Name.Trim();
        view.StateJson = input.StateJson;
        view.IsShared = input.IsShared;
        await db.SaveChangesAsync(ct);
        return view;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var view = await db.SavedViews.FirstOrDefaultAsync(v => v.Id == id, ct) ?? throw new NotFoundException("View", id);
        if (view.MemberId != guard.MemberId && !guard.Has(Permission.ManageOrganisationSettings)) throw new ForbiddenException();
        db.SavedViews.Remove(view);
        await db.SaveChangesAsync(ct);
    }
}

public sealed class OrganisationService(AppDbContext db, AccessGuard guard)
{
    public async Task<Organisation> UpdateProfileAsync(string name, string timeZoneId, CancellationToken ct)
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

    public async Task<Department> SaveDepartmentAsync(Guid? id, string name, CancellationToken ct)
    {
        guard.Require(Permission.ManageOrganisationSettings);
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Department name is required.");
        var trimmed = name.Trim();
        if (await db.Departments.AnyAsync(d => d.Name.ToLower() == trimmed.ToLower() && d.Id != id, ct)) throw new ConflictException($"'{trimmed}' already exists.");
        Department dep;
        if (id is { } existing) dep = await db.Departments.FirstOrDefaultAsync(d => d.Id == existing, ct) ?? throw new NotFoundException("Department", existing);
        else db.Departments.Add(dep = new Department { Name = trimmed });
        dep.Name = trimmed;
        await db.SaveChangesAsync(ct);
        return dep;
    }

    public async Task DeleteDepartmentAsync(Guid id, CancellationToken ct)
    {
        guard.Require(Permission.ManageOrganisationSettings);
        var dep = await db.Departments.FirstOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Department", id);
        if (await db.Members.AnyAsync(m => m.DepartmentId == id, ct)) throw new ValidationException("Move people out of this department before deleting it.");
        db.Departments.Remove(dep);
        await db.SaveChangesAsync(ct);
    }
}
