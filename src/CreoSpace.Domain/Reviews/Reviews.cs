using CreoSpace.Domain.Common;
using CreoSpace.Domain.Organisations;
using CreoSpace.Domain.Tasks;

namespace CreoSpace.Domain.Reviews;

public enum DeliverableStatus
{
    Draft,
    InReview,
    ChangesRequested,
    Approved,
    Delivered,
}

/// <summary>A reviewable output of a task, e.g. "Diwali reel 9:16". Versions are append-only.</summary>
public class Deliverable : OrgEntity
{
    public Guid TaskId { get; set; }
    public WorkTask? Task { get; set; }
    public required string Title { get; set; }
    public DeliverableStatus Status { get; set; } = DeliverableStatus.Draft;
    public DateTime? ReviewDueUtc { get; set; }
    public int CurrentVersionNumber { get; set; }
    public Guid? ApprovedVersionId { get; set; }
    public List<DeliverableVersion> Versions { get; set; } = [];
}

public class DeliverableVersion : OrgEntity
{
    public Guid DeliverableId { get; set; }
    public int Number { get; set; }
    public Guid SubmittedById { get; set; }
    public Member? SubmittedBy { get; set; }
    public DateTime SubmittedAtUtc { get; set; }
    public string? Notes { get; set; }
    /// <summary>External link (Drive, Frame.io, Vimeo…) for large media.</summary>
    public string? AssetUrl { get; set; }
    public Guid? FileAssetId { get; set; }
}

public class ReviewComment : OrgEntity
{
    public Guid DeliverableVersionId { get; set; }
    public Guid AuthorId { get; set; }
    public Member? Author { get; set; }
    public Guid? ParentCommentId { get; set; }
    public required string Body { get; set; }
    /// <summary>Video timestamp in seconds, for time-coded feedback.</summary>
    public decimal? TimestampSeconds { get; set; }
    public bool IsResolved { get; set; }
    public List<Guid> MentionedMemberIds { get; set; } = [];
}

public enum ApprovalDecision
{
    Approved,
    ChangesRequested,
    Rejected,
}

public enum ApprovalSource
{
    Internal,
    /// <summary>Client sign-off recorded by an account manager; clients have no login (§16).</summary>
    ClientRecordedByAccountManager,
}

public class Approval : OrgEntity
{
    public Guid DeliverableVersionId { get; set; }
    public Guid ReviewerId { get; set; }
    public ApprovalDecision Decision { get; set; }
    public ApprovalSource Source { get; set; }
    public string? Note { get; set; }
    public DateTime DecidedAtUtc { get; set; }
}
