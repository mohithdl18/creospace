using CreoSpace.Application.Automation;
using CreoSpace.Application.Clients;
using CreoSpace.Application.Common;
using CreoSpace.Application.Members;
using CreoSpace.Application.Notifications;
using CreoSpace.Application.Projects;
using CreoSpace.Application.Reviews;
using CreoSpace.Application.Scheduling;
using CreoSpace.Application.Tasks;
using CreoSpace.Application.Workflows;
using CreoSpace.Domain.Workflows;
using CreoSpace.Data;
using CreoSpace.Domain.Clients;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Projects;
using CreoSpace.Domain.Reviews;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Api.GraphQL;

/// <summary>Root mutations. Thin: validate shape, call the service, return the entity.</summary>
[ExtendObjectType(OperationTypeNames.Mutation)]
public sealed class Mutations
{
    // ---- Clients
    public Task<Client> CreateClient(ClientInput input, ClientService s, CancellationToken ct) => s.CreateAsync(input, ct);
    public Task<Client> UpdateClient(Guid id, ClientInput input, long? expectedVersion, ClientService s, CancellationToken ct) => s.UpdateAsync(id, input, expectedVersion, ct);
    public Task<Client> ArchiveClient(Guid id, ClientService s, CancellationToken ct) => s.ArchiveAsync(id, ct);

    // ---- Projects
    public Task<Project> CreateProject(ProjectInput input, ProjectService s, CancellationToken ct) => s.CreateAsync(input, ct);
    public Task<Project> UpdateProject(Guid id, ProjectInput input, long? expectedVersion, ProjectService s, CancellationToken ct) => s.UpdateAsync(id, input, expectedVersion, ct);

    public async Task<bool> DeleteProject(Guid id, ProjectService s, CancellationToken ct)
    {
        await s.DeleteAsync(id, ct);
        return true;
    }

    // ---- Tasks
    public Task<WorkTask> CreateTask(CreateTaskInput input, TaskService s, CancellationToken ct) => s.CreateAsync(input, ct);
    public Task<WorkTask> UpdateTask(Guid id, UpdateTaskInput input, long? expectedVersion, TaskService s, CancellationToken ct) => s.UpdateAsync(id, input, expectedVersion, ct);
    public Task<WorkTask> MoveTask(MoveTaskInput input, TaskService s, CancellationToken ct) => s.MoveAsync(input, ct);
    public Task<WorkTask> AssignTask(Guid taskId, Guid? memberId, TaskService s, CancellationToken ct) => s.AssignAsync(taskId, memberId, ct);

    public Task<TaskComment> AddTaskComment(Guid taskId, string body, Guid? parentCommentId, IReadOnlyList<Guid>? mentionedMemberIds, TaskService s, CancellationToken ct) =>
        s.AddCommentAsync(taskId, body, parentCommentId, mentionedMemberIds, ct);

    public Task<TimeLog> LogTime(Guid taskId, DateOnly date, decimal hours, string? note, TaskService s, CancellationToken ct) => s.LogTimeAsync(taskId, date, hours, note, ct);

    public Task<ChecklistItem> SetChecklistItem(Guid taskId, Guid? itemId, string? text, bool? isDone, TaskService s, CancellationToken ct) =>
        s.SetChecklistItemAsync(taskId, itemId, text, isDone, ct);

    public async Task<bool> RequestDeadlineExtension(Guid taskId, DateOnly requestedDate, string reason, TaskService s, CancellationToken ct)
    {
        await s.RequestExtensionAsync(taskId, requestedDate, reason, ct);
        return true;
    }

    public async Task<bool> DeleteTask(Guid taskId, TaskService s, CancellationToken ct)
    {
        await s.DeleteAsync(taskId, ct);
        return true;
    }

    public Task<bool> WatchTask(Guid taskId, bool watch, TaskService s, CancellationToken ct) => s.SetWatchingAsync(taskId, watch, ct);

    // ---- Backlog & sprints
    public Task<Sprint> CreateSprint(SprintInput input, SprintService s, CancellationToken ct) => s.CreateAsync(input, ct);
    public Task<Sprint> UpdateSprint(Guid id, SprintInput input, SprintService s, CancellationToken ct) => s.UpdateAsync(id, input, ct);
    public Task<Sprint> StartSprint(Guid id, SprintService s, CancellationToken ct) => s.StartAsync(id, ct);
    public Task<Sprint> CompleteSprint(Guid id, Guid? moveIncompleteToSprintId, SprintService s, CancellationToken ct) => s.CompleteAsync(id, moveIncompleteToSprintId, ct);

    public async Task<bool> DeleteSprint(Guid id, SprintService s, CancellationToken ct)
    {
        await s.DeleteAsync(id, ct);
        return true;
    }

    public Task<int> MoveTasksToSprint(IReadOnlyList<Guid> taskIds, Guid? sprintId, SprintService s, CancellationToken ct) => s.MoveTasksAsync(taskIds, sprintId, ct);
    public Task<WorkTask> ReorderBacklog(Guid taskId, Guid? beforeTaskId, Guid? afterTaskId, SprintService s, CancellationToken ct) => s.ReorderBacklogAsync(taskId, beforeTaskId, afterTaskId, ct);

    // ---- Workflows, task types, epics (Owner)
    public Task<Workflow> CreateWorkflow(string name, string? department, string template, WorkflowService s, CancellationToken ct) => s.CreateAsync(name, department, template, ct);
    public Task<Workflow> UpdateWorkflow(Guid id, string name, string? department, bool? isDefault, bool? restrictTransitions, WorkflowService s, CancellationToken ct) =>
        s.UpdateAsync(id, name, department, isDefault, restrictTransitions, ct);
    public Task<WorkflowStage> AddWorkflowStage(Guid workflowId, StageInput input, WorkflowService s, CancellationToken ct) => s.AddStageAsync(workflowId, input, ct);
    public Task<WorkflowStage> UpdateWorkflowStage(Guid stageId, StageInput input, WorkflowService s, CancellationToken ct) => s.UpdateStageAsync(stageId, input, ct);
    public Task<IReadOnlyList<WorkflowStage>> ReorderWorkflowStages(Guid workflowId, IReadOnlyList<Guid> stageIds, WorkflowService s, CancellationToken ct) => s.ReorderStagesAsync(workflowId, stageIds, ct);

    public async Task<bool> DeleteWorkflowStage(Guid stageId, Guid? moveTasksToStageId, WorkflowService s, CancellationToken ct)
    {
        await s.DeleteStageAsync(stageId, moveTasksToStageId, ct);
        return true;
    }

    public Task<TaskType> SaveTaskType(Guid? id, string name, string? icon, WorkflowService s, CancellationToken ct) => s.SaveTaskTypeAsync(id, name, icon, ct);

    public async Task<bool> DeleteTaskType(Guid id, WorkflowService s, CancellationToken ct)
    {
        await s.DeleteTaskTypeAsync(id, ct);
        return true;
    }

    public Task<Epic> SaveEpic(Guid? id, Guid projectId, string name, string? description, string? colour, WorkflowService s, CancellationToken ct) =>
        s.SaveEpicAsync(id, projectId, name, description, colour, ct);

    // ---- Shoots & editing
    public Task<Shoot> CreateShoot(ShootInput input, ShootService s, CancellationToken ct) => s.CreateAsync(input, ct);
    public Task<Shoot> UpdateShoot(Guid id, ShootInput input, long? expectedVersion, ShootService s, CancellationToken ct) => s.UpdateAsync(id, input, expectedVersion, ct);
    public Task<Shoot> SetShootStatus(Guid id, ShootStatus status, string? reason, ShootService s, CancellationToken ct) => s.SetStatusAsync(id, status, reason, ct);
    public Task<EditingAssignment> UpdateEditingAssignment(Guid id, EditingUpdateInput input, long? expectedVersion, EditingService s, CancellationToken ct) => s.UpdateAsync(id, input, expectedVersion, ct);

    public async Task<Equipment> CreateEquipment(string name, string? category, string? serialNumber, AppDbContext db, AccessGuard guard, CancellationToken ct)
    {
        guard.Require(Permission.ManageShoots);
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("Name is required.");
        var e = new Equipment { Name = name.Trim(), Category = category, SerialNumber = serialNumber };
        db.Equipment.Add(e);
        await db.SaveChangesAsync(ct);
        return e;
    }

    // ---- Reviews
    public Task<DeliverableVersion> SubmitDeliverableVersion(SubmitVersionInput input, ReviewService s, CancellationToken ct) => s.SubmitAsync(input, ct);
    public Task<Approval> DecideDeliverable(ReviewDecisionInput input, ReviewService s, CancellationToken ct) => s.DecideAsync(input, ct);

    public Task<ReviewComment> AddReviewComment(Guid versionId, string body, decimal? timestampSeconds, Guid? parentCommentId, IReadOnlyList<Guid>? mentionedMemberIds, ReviewService s, CancellationToken ct) =>
        s.CommentAsync(versionId, body, timestampSeconds, parentCommentId, mentionedMemberIds, ct);

    public Task<ReviewComment> ResolveReviewComment(Guid commentId, bool resolved, ReviewService s, CancellationToken ct) => s.ResolveCommentAsync(commentId, resolved, ct);

    // ---- Files
    public Task<FileAsset> AddFileLink(string name, string url, string? category, Guid? clientId, Guid? projectId, Guid? taskId, Guid? previousVersionId,
        Application.Files.FileService s, CancellationToken ct) =>
        s.AddLinkAsync(name, url, category, new Application.Files.FileScope(clientId, projectId, taskId), previousVersionId, ct);

    public async Task<bool> DeleteFile(Guid id, Application.Files.FileService s, CancellationToken ct)
    {
        await s.DeleteAsync(id, ct);
        return true;
    }

    public Task<NotificationService.PreferenceView> SetNotificationPreference(NotificationCategory category, bool inApp, bool push, NotificationService s, CancellationToken ct) =>
        s.SetPreferenceAsync(category, inApp, push, ct);

    // ---- People
    public Task<Member> UpdateMemberProfile(Guid memberId, MemberProfileInput input, MemberService s, CancellationToken ct) => s.UpdateProfileAsync(memberId, input, ct);
    public Task<Member> SetMemberTier(Guid memberId, AccountTier tier, MemberService s, CancellationToken ct) => s.SetTierAsync(memberId, tier, ct);
    public Task<Member> SetMemberActive(Guid memberId, bool active, MemberService s, CancellationToken ct) => s.SetActiveAsync(memberId, active, ct);
    public Task<EmployeeLeave> AddLeave(Guid memberId, DateTime startUtc, DateTime endUtc, LeaveType type, string? note, MemberService s, CancellationToken ct) =>
        s.AddLeaveAsync(memberId, startUtc, endUtc, type, note, ct);

    public async Task<bool> DeleteLeave(Guid id, ResourceService s, CancellationToken ct)
    {
        await s.DeleteLeaveAsync(id, ct);
        return true;
    }

    /// <summary>Invites a teammate; the email link opens the app's accept-invite page (App:PublicUrl).</summary>
    public Task<Application.Identity.InviteResult> InviteMember(Application.Identity.InviteRequest input, Application.Identity.AuthService auth, IConfiguration config, CancellationToken ct) =>
        auth.InviteAsync(input, config["App:PublicUrl"] ?? "creospace://", ct);

    /// <summary>Fresh shareable link for a pending invitation; the previous link stops working.</summary>
    public Task<Application.Identity.InviteResult> RenewInviteLink(Guid invitationId, bool sendEmail, Application.Identity.AuthService auth, IConfiguration config, CancellationToken ct) =>
        auth.RenewInviteLinkAsync(invitationId, sendEmail, config["App:PublicUrl"] ?? "creospace://", ct);

    public async Task<bool> RevokeInvitation(Guid id, ResourceService s, CancellationToken ct)
    {
        await s.RevokeInvitationAsync(id, ct);
        return true;
    }

    // ---- Calendar & equipment
    public Task<CalendarEvent> SaveCalendarEvent(Guid? id, CalendarEventInput input, ResourceService s, CancellationToken ct) => s.SaveEventAsync(id, input, ct);

    public async Task<bool> DeleteCalendarEvent(Guid id, ResourceService s, CancellationToken ct)
    {
        await s.DeleteEventAsync(id, ct);
        return true;
    }

    public Task<Equipment> SaveEquipment(Guid? id, string name, string? category, string? serialNumber, bool isActive, ResourceService s, CancellationToken ct) =>
        s.SaveEquipmentAsync(id, name, category, serialNumber, isActive, ct);

    // ---- Notifications
    public async Task<bool> MarkNotificationsRead(IReadOnlyList<Guid>? ids, NotificationService s, CancellationToken ct)
    {
        await s.MarkReadAsync(ids, ct);
        return true;
    }

    public async Task<bool> RegisterDevice(DevicePlatform platform, string pushToken, NotificationService s, CancellationToken ct)
    {
        await s.RegisterDeviceAsync(platform, pushToken, ct);
        return true;
    }

    // ---- Administration
    public async Task<AutomationRule> SetAutomationRuleEnabled(Guid id, bool enabled, AppDbContext db, AccessGuard guard, CancellationToken ct)
    {
        guard.Require(Permission.ManageAutomations);
        var rule = await db.AutomationRules.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Automation rule", id);
        rule.IsEnabled = enabled;
        await db.SaveChangesAsync(ct);
        return rule;
    }

    public async Task<bool> RetryAutomationRun(Guid logId, AutomationEngine engine, AccessGuard guard, CancellationToken ct)
    {
        guard.Require(Permission.ManageAutomations);
        await engine.RetryAsync(logId, ct);
        return true;
    }

    public async Task<OrganisationSettings> UpdateOrganisationSettings(OrganisationSettings input, AppDbContext db, AccessGuard guard, CancellationToken ct)
    {
        guard.Require(Permission.ManageOrganisationSettings);
        if (input.ShootBufferMinutes is < 0 or > 1440) throw new ValidationException("Buffer must be 0–1440 minutes.");
        if (input.OverloadThresholdPercent is < 50 or > 300) throw new ValidationException("Overload threshold must be 50–300%.");
        var org = await db.Organisations.FirstAsync(o => o.Id == guard.OrganisationId, ct);
        org.Settings = input;
        await db.SaveChangesAsync(ct);
        return org.Settings;
    }

    // ---- Phase 5: automation editor, saved views, workspace profile, departments
    public Task<AutomationRule> SaveAutomationRule(Guid? id, AutomationRuleInput input, AutomationAdminService s, CancellationToken ct) => s.SaveAsync(id, input, ct);

    public async Task<bool> DeleteAutomationRule(Guid id, AutomationAdminService s, CancellationToken ct) { await s.DeleteAsync(id, ct); return true; }

    public Task<SavedView> SaveView(Guid? id, SavedViewInput input, SavedViewService s, CancellationToken ct) => s.SaveAsync(id, input, ct);

    public async Task<bool> DeleteView(Guid id, SavedViewService s, CancellationToken ct) { await s.DeleteAsync(id, ct); return true; }

    public async Task<OrganisationProfile> UpdateOrganisationProfile(string name, string timeZoneId, OrganisationService s, CancellationToken ct)
    {
        var o = await s.UpdateProfileAsync(name, timeZoneId, ct);
        return new OrganisationProfile(o.Name, o.Slug, o.TimeZoneId);
    }

    public Task<Department> SaveDepartment(Guid? id, string name, OrganisationService s, CancellationToken ct) => s.SaveDepartmentAsync(id, name, ct);

    public async Task<bool> DeleteDepartment(Guid id, OrganisationService s, CancellationToken ct) { await s.DeleteDepartmentAsync(id, ct); return true; }
}
