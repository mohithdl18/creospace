using CreoSpace.Application.Automation;
using CreoSpace.Application.Common;
using CreoSpace.Application.Notifications;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Operations;
using CreoSpace.Domain.Reviews;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace CreoSpace.Application.Reviews;

public sealed record SubmitVersionInput(Guid TaskId, Guid? DeliverableId, string? DeliverableTitle, string? AssetUrl, Guid? FileAssetId, string? Notes);
public sealed record ReviewDecisionInput(Guid VersionId, ApprovalDecision Decision, string? Note, ApprovalSource Source = ApprovalSource.Internal);

public sealed class ReviewService(
    AppDbContext db,
    AccessGuard guard,
    NotificationService notifications,
    IRealtimePublisher realtime,
    AutomationEngine automation,
    TimeProvider clock)
{
    public IQueryable<Deliverable> Query() => db.Deliverables.Where(d => guard.Tasks().Any(t => t.Id == d.TaskId));

    /// <summary>Appends a new version; earlier versions are never overwritten (§16).</summary>
    public async Task<DeliverableVersion> SubmitAsync(SubmitVersionInput input, CancellationToken ct)
    {
        guard.Require(Permission.SubmitWork);
        var task = await guard.GetTaskAsync(input.TaskId, ct);
        var isAssignee = task.AssigneeId == db.Actor.MemberId;
        if (!isAssignee && !guard.Has(Permission.EditAnyTask)) throw new ForbiddenException("Only the assignee can submit work for this task.");
        if (string.IsNullOrWhiteSpace(input.AssetUrl) && input.FileAssetId is null) throw new ValidationException("Attach a file or provide a link to the work.");
        if (input.AssetUrl is { } url && !Uri.TryCreate(url, UriKind.Absolute, out var u) | (u is not null && u.Scheme is not ("https" or "http")))
            throw new ValidationException("Asset link must be a valid http(s) URL.");

        Deliverable deliverable;
        if (input.DeliverableId is { } did)
        {
            deliverable = await db.Deliverables.FirstOrDefaultAsync(d => d.Id == did && d.TaskId == task.Id, ct) ?? throw new NotFoundException("Deliverable", did);
            if (deliverable.Status == DeliverableStatus.Approved) throw new ValidationException("This deliverable is already approved. Create a new deliverable for further changes.");
        }
        else
        {
            deliverable = new Deliverable { TaskId = task.Id, Title = string.IsNullOrWhiteSpace(input.DeliverableTitle) ? task.Title : input.DeliverableTitle.Trim() };
            db.Deliverables.Add(deliverable);
        }

        deliverable.CurrentVersionNumber++;
        deliverable.Status = DeliverableStatus.InReview;
        var version = new DeliverableVersion
        {
            DeliverableId = deliverable.Id,
            Number = deliverable.CurrentVersionNumber,
            SubmittedById = guard.MemberId,
            SubmittedAtUtc = Now,
            Notes = input.Notes,
            AssetUrl = input.AssetUrl,
            FileAssetId = input.FileAssetId,
        };
        db.DeliverableVersions.Add(version);

        task.ApprovalStatus = ApprovalStatus.PendingReview;
        await MoveToFirstStageAsync(task, StageCategory.Review, ct);
        await SyncEditingStatusAsync(task.Id, deliverable.CurrentVersionNumber == 1 ? EditingStatus.FirstCut : EditingStatus.InternalReview, ct);

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw new ConflictException("Another version was submitted at the same time. Reload and try again."); }

        await realtime.ToProjectAsync(task.ProjectId, RealtimeEvents.DeliverableChanged, new { DeliverableId = deliverable.Id, TaskId = task.Id, version.Number });
        var pm = await db.Projects.Where(p => p.Id == task.ProjectId).Select(p => p.ProjectManagerId).FirstOrDefaultAsync(ct);
        if (pm is { } managerId)
            await notifications.NotifyAsync(new NotifyRequest(managerId, NotificationCategory.Review, $"Review needed: {task.Key} v{version.Number}",
                deliverable.Title, $"/reviews/{deliverable.Id}", $"submit:{version.Id}"), ct);
        return version;
    }

    public async Task<Approval> DecideAsync(ReviewDecisionInput input, CancellationToken ct)
    {
        guard.Require(Permission.ReviewWork);
        var version = await db.DeliverableVersions.FirstOrDefaultAsync(v => v.Id == input.VersionId, ct) ?? throw new NotFoundException("Version", input.VersionId);
        var deliverable = await db.Deliverables.FirstAsync(d => d.Id == version.DeliverableId, ct);
        var task = await guard.GetTaskAsync(deliverable.TaskId, ct);

        if (version.Number != deliverable.CurrentVersionNumber) throw new ValidationException("Only the latest version can be reviewed.");
        if (input.Decision == ApprovalDecision.Approved)
        {
            guard.Require(Permission.ApproveDeliverables);
            if (version.SubmittedById == db.Actor.MemberId) throw new ForbiddenException("You cannot approve your own work.");
        }
        if (input.Decision != ApprovalDecision.Approved && string.IsNullOrWhiteSpace(input.Note))
            throw new ValidationException("Describe the changes needed.");
        if (input.Source == ApprovalSource.ClientRecordedByAccountManager)
        {
            var accountManager = await db.Clients.Where(c => c.Id == task.ClientId).Select(c => c.AccountManagerId).FirstOrDefaultAsync(ct);
            if (accountManager != db.Actor.MemberId && guard.Tier != AccountTier.Owner)
                throw new ForbiddenException("Only the client's account manager can record client approval.");
        }

        var approval = new Approval
        {
            DeliverableVersionId = version.Id,
            ReviewerId = guard.MemberId,
            Decision = input.Decision,
            Source = input.Source,
            Note = input.Note,
            DecidedAtUtc = Now,
        };
        db.Approvals.Add(approval);

        if (input.Decision == ApprovalDecision.Approved)
        {
            deliverable.Status = DeliverableStatus.Approved;
            deliverable.ApprovedVersionId = version.Id;
            task.ApprovalStatus = ApprovalStatus.Approved;
            await MoveToApprovalStageAsync(task, ct);
            await SyncEditingStatusAsync(task.Id, EditingStatus.Approved, ct);
        }
        else
        {
            deliverable.Status = DeliverableStatus.ChangesRequested;
            task.ApprovalStatus = ApprovalStatus.RevisionRequested;
            task.RevisionCount++;
            await MoveToRevisionStageAsync(task, ct);
            await SyncEditingStatusAsync(task.Id, EditingStatus.Revisions, ct);
        }

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("This deliverable changed while you were reviewing. Reload and try again."); }

        await realtime.ToProjectAsync(task.ProjectId, RealtimeEvents.DeliverableChanged, new { DeliverableId = deliverable.Id, TaskId = task.Id, deliverable.Status });
        if (input.Decision == ApprovalDecision.Approved)
        {
            await notifications.NotifyAsync(new NotifyRequest(version.SubmittedById, NotificationCategory.Review, $"Approved: {task.Key}",
                deliverable.Title, $"/tasks/{task.Key}", $"approved:{version.Id}"), ct);
            await automation.OnDeliverableApprovedAsync(task, version.Id, ct);
        }
        else
            await automation.OnRevisionRequestedAsync(task, input.Note, version.Number, ct);
        return approval;
    }

    public async Task<ReviewComment> CommentAsync(Guid versionId, string body, decimal? timestampSeconds, Guid? parentId, IReadOnlyList<Guid>? mentions, CancellationToken ct)
    {
        var version = await db.DeliverableVersions.FirstOrDefaultAsync(v => v.Id == versionId, ct) ?? throw new NotFoundException("Version", versionId);
        var deliverable = await db.Deliverables.FirstAsync(d => d.Id == version.DeliverableId, ct);
        var task = await guard.GetTaskAsync(deliverable.TaskId, ct);
        if (string.IsNullOrWhiteSpace(body)) throw new ValidationException("Comment cannot be empty.");
        if (timestampSeconds is < 0) throw new ValidationException("Timestamp cannot be negative.");

        var comment = new ReviewComment
        {
            DeliverableVersionId = versionId, AuthorId = guard.MemberId, Body = body.Trim(), TimestampSeconds = timestampSeconds,
            ParentCommentId = parentId, MentionedMemberIds = mentions?.Distinct().ToList() ?? [],
        };
        db.ReviewComments.Add(comment);
        await db.SaveChangesAsync(ct);

        var recipients = comment.MentionedMemberIds.Append(version.SubmittedById).Distinct();
        await notifications.NotifyAsync(recipients.Select(r => new NotifyRequest(r,
            comment.MentionedMemberIds.Contains(r) ? NotificationCategory.Mention : NotificationCategory.Review,
            $"Feedback on {task.Key} v{version.Number}", body.Length > 140 ? body[..137] + "…" : body, $"/reviews/{deliverable.Id}", $"rc:{comment.Id}:{r}")), ct);
        return comment;
    }

    /// <summary>Reviewers, the comment author or the person who submitted the version can mark feedback as resolved.</summary>
    public async Task<ReviewComment> ResolveCommentAsync(Guid commentId, bool resolved, CancellationToken ct)
    {
        var comment = await db.ReviewComments.FirstOrDefaultAsync(c => c.Id == commentId, ct) ?? throw new NotFoundException("Comment", commentId);
        var version = await db.DeliverableVersions.FirstAsync(v => v.Id == comment.DeliverableVersionId, ct);
        var deliverable = await db.Deliverables.FirstAsync(d => d.Id == version.DeliverableId, ct);
        await guard.GetTaskAsync(deliverable.TaskId, ct);
        var me = db.Actor.MemberId;
        if (!guard.Has(Permission.ReviewWork) && comment.AuthorId != me && version.SubmittedById != me) throw new ForbiddenException();
        comment.IsResolved = resolved;
        await db.SaveChangesAsync(ct);
        return comment;
    }

    private async Task MoveToFirstStageAsync(WorkTask task, StageCategory category, CancellationToken ct)
    {
        var stageId = await StageAsync(task, s => s.Category == category && !s.IsApprovalStage, ct);
        if (stageId is { } id) SetStage(task, id);
    }

    private async Task MoveToApprovalStageAsync(WorkTask task, CancellationToken ct)
    {
        var stageId = await StageAsync(task, s => s.IsApprovalStage, ct) ?? await StageAsync(task, s => s.Category == StageCategory.Done, ct);
        if (stageId is { } id) SetStage(task, id);
    }

    private async Task MoveToRevisionStageAsync(WorkTask task, CancellationToken ct)
    {
        var stageId = await StageAsync(task, s => s.Name.Contains("Revision"), ct) ?? await StageAsync(task, s => s.Category == StageCategory.InProgress, ct);
        if (stageId is { } id) SetStage(task, id);
    }

    private async Task<Guid?> StageAsync(WorkTask task, System.Linq.Expressions.Expression<Func<WorkflowStage, bool>> predicate, CancellationToken ct)
    {
        var workflowId = await db.Projects.Where(p => p.Id == task.ProjectId).Select(p => p.WorkflowId).FirstAsync(ct);
        return await db.WorkflowStages.Where(s => s.WorkflowId == workflowId).Where(predicate).OrderBy(s => s.Order).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
    }

    private void SetStage(WorkTask task, Guid stageId)
    {
        if (task.StageId == stageId) return;
        db.TaskHistory.Add(new TaskHistory { TaskId = task.Id, ActorMemberId = db.Actor.MemberId, Field = "Stage", OldValue = task.StageId.ToString(), NewValue = stageId.ToString(), AtUtc = Now });
        task.StageId = stageId;
    }

    private async Task SyncEditingStatusAsync(Guid taskId, EditingStatus status, CancellationToken ct)
    {
        var edit = await db.EditingAssignments.FirstOrDefaultAsync(e => e.TaskId == taskId, ct);
        if (edit is not null) edit.Status = status;
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;
}
