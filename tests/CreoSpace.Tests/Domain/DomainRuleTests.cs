using CreoSpace.Api.Jobs;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Scheduling;
using CreoSpace.Domain.Tasks;
using CreoSpace.Domain.Workflows;

namespace CreoSpace.Tests.Domain;

public class PermissionMatrixTests
{
    [Theory]
    [InlineData(Permission.CreateTasks)]
    [InlineData(Permission.AssignTasks)]
    [InlineData(Permission.ChangeDeadlines)]
    [InlineData(Permission.DeleteTasks)]
    [InlineData(Permission.ManageWorkflows)]
    [InlineData(Permission.ApproveDeliverables)]
    [InlineData(Permission.CreateProjects)]
    public void Creative_tier_cannot(Permission p) => Assert.False(PermissionMatrix.Has(AccountTier.Creative, p));

    [Theory]
    [InlineData(Permission.TransferOwnership)]
    [InlineData(Permission.AssignAdministrativeTier)]
    [InlineData(Permission.ManageSecuritySettings)]
    [InlineData(Permission.DeleteProjects)]
    [InlineData(Permission.OverrideScheduleConflicts)]
    public void Manager_tier_cannot(Permission p) => Assert.False(PermissionMatrix.Has(AccountTier.Manager, p));

    [Fact]
    public void Owner_has_every_permission() =>
        Assert.All(Enum.GetValues<Permission>(), p => Assert.True(PermissionMatrix.Has(AccountTier.Owner, p)));

    [Fact]
    public void Tiers_are_strictly_nested()
    {
        Assert.Subset(PermissionMatrix.For(AccountTier.Manager).ToHashSet(), PermissionMatrix.For(AccountTier.Creative).ToHashSet());
        Assert.Subset(PermissionMatrix.For(AccountTier.Owner).ToHashSet(), PermissionMatrix.For(AccountTier.Manager).ToHashSet());
    }
}

public class TransitionRuleTests
{
    private static (Workflow wf, WorkflowStage todo, WorkflowStage doing, WorkflowStage review, WorkflowStage approved) Flow()
    {
        var wf = WorkflowTemplates.Build("t", null, WorkflowTemplates.Design, true);
        return (wf, wf.Stages.Single(s => s.Name == "To Do"), wf.Stages.Single(s => s.Name == "Designing"),
            wf.Stages.Single(s => s.Name == "Internal Review"), wf.Stages.Single(s => s.Name == "Approved"));
    }

    private static TransitionRules.Context Ctx(Workflow wf, WorkflowStage from, WorkflowStage to, AccountTier tier, bool assignee = true, int inTarget = 0, bool overrideWip = false) =>
        new(wf, from, to, tier, PermissionMatrix.Has(tier, Permission.MoveAnyTask), PermissionMatrix.Has(tier, Permission.ApproveDeliverables), assignee, inTarget, overrideWip);

    [Fact]
    public void Creative_can_move_own_task_forward_into_review()
    {
        var (wf, todo, doing, review, _) = Flow();
        TransitionRules.Validate(Ctx(wf, todo, doing, AccountTier.Creative));
        TransitionRules.Validate(Ctx(wf, doing, review, AccountTier.Creative));
    }

    [Fact]
    public void Creative_cannot_move_someone_elses_task()
    {
        var (wf, todo, doing, _, _) = Flow();
        Assert.Throws<ForbiddenException>(() => TransitionRules.Validate(Ctx(wf, todo, doing, AccountTier.Creative, assignee: false)));
    }

    [Fact]
    public void Creative_cannot_approve_their_own_work()
    {
        var (wf, _, _, review, approved) = Flow();
        var ex = Assert.ThrowsAny<DomainException>(() => TransitionRules.Validate(Ctx(wf, review, approved, AccountTier.Creative)));
        Assert.Contains(ex.Code, new[] { ErrorCodes.InvalidTransition, ErrorCodes.Forbidden });
    }

    [Fact]
    public void Manager_can_approve()
    {
        var (wf, _, _, review, approved) = Flow();
        TransitionRules.Validate(Ctx(wf, review, approved, AccountTier.Manager, assignee: false));
    }

    [Fact]
    public void Wip_limit_blocks_unless_overridden()
    {
        var (wf, todo, doing, _, _) = Flow();
        doing.WipLimit = 2;
        var ex = Assert.Throws<DomainException>(() => TransitionRules.Validate(Ctx(wf, todo, doing, AccountTier.Manager, inTarget: 2)));
        Assert.Equal(ErrorCodes.WipLimit, ex.Code);
        TransitionRules.Validate(Ctx(wf, todo, doing, AccountTier.Manager, inTarget: 2, overrideWip: true));
    }

    [Fact]
    public void Restricted_workflow_only_allows_defined_transitions()
    {
        var (wf, todo, doing, review, _) = Flow();
        wf.RestrictTransitions = true;
        wf.Transitions.Add(new WorkflowTransition { WorkflowId = wf.Id, FromStageId = todo.Id, ToStageId = doing.Id });
        TransitionRules.Validate(Ctx(wf, todo, doing, AccountTier.Manager));
        var ex = Assert.Throws<DomainException>(() => TransitionRules.Validate(Ctx(wf, todo, review, AccountTier.Manager)));
        Assert.Equal(ErrorCodes.InvalidTransition, ex.Code);
    }
}

public class ConflictDetectorTests
{
    private static readonly Guid Ravi = Guid.NewGuid();
    private static readonly Guid Camera = Guid.NewGuid();
    private static readonly DateTime Ten = new(2027, 1, 10, 10, 0, 0, DateTimeKind.Utc);

    private static IReadOnlyList<Conflict> Detect(params Commitment[] existing) =>
        ConflictDetector.Detect(Ten, Ten.AddHours(4), TimeSpan.FromHours(1),
            new Dictionary<Guid, string> { [Ravi] = "Ravi" }, new Dictionary<Guid, string> { [Camera] = "FX3" }, existing);

    [Fact]
    public void Overlapping_shoot_is_double_booking() =>
        Assert.Equal(ConflictKind.DoubleBooked, Detect(new Commitment(Ravi, Guid.NewGuid(), "Other", Ten.AddHours(2), Ten.AddHours(6), CommitmentKind.Shoot)).Single().Kind);

    [Fact]
    public void Back_to_back_shoot_within_buffer_is_flagged() =>
        Assert.Equal(ConflictKind.InsufficientBuffer, Detect(new Commitment(Ravi, Guid.NewGuid(), "Earlier", Ten.AddHours(-3), Ten.AddMinutes(-30), CommitmentKind.Shoot)).Single().Kind);

    [Fact]
    public void Shoot_outside_buffer_is_fine() =>
        Assert.Empty(Detect(new Commitment(Ravi, Guid.NewGuid(), "Earlier", Ten.AddHours(-5), Ten.AddHours(-2), CommitmentKind.Shoot)));

    [Fact]
    public void Leave_and_equipment_conflicts_are_detected()
    {
        var c = Detect(
            new Commitment(Ravi, Guid.NewGuid(), "Leave", Ten.AddDays(-1), Ten.AddDays(1), CommitmentKind.Leave),
            new Commitment(Camera, Guid.NewGuid(), "Other shoot", Ten, Ten.AddHours(1), CommitmentKind.EquipmentBooking));
        Assert.Contains(c, x => x.Kind == ConflictKind.OnLeave);
        Assert.Contains(c, x => x.Kind == ConflictKind.EquipmentBooked);
    }

    [Fact]
    public void The_shoot_being_edited_is_ignored()
    {
        var self = Guid.NewGuid();
        Assert.Empty(ConflictDetector.Detect(Ten, Ten.AddHours(4), TimeSpan.Zero, new Dictionary<Guid, string> { [Ravi] = "Ravi" }, new Dictionary<Guid, string>(),
            [new Commitment(Ravi, self, "Self", Ten, Ten.AddHours(4), CommitmentKind.Shoot)], ignoreItemId: self));
    }
}

public class SmallRuleTests
{
    [Fact]
    public void Ranking_places_between_neighbours()
    {
        Assert.Equal(1.5, Ranking.Between(1, 2));
        Assert.True(Ranking.Between(null, 10) < 10);
        Assert.True(Ranking.Between(10, null) > 10);
    }

    [Fact]
    public void Task_keys_are_zero_padded() => Assert.Equal("CR-007", WorkTask.FormatKey("CR", 7));

    [Fact]
    public void Recurrence_moves_dates_forward()
    {
        var (s, d) = RecurringTaskJob.Next("FREQ=WEEKLY;INTERVAL=2", new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 3));
        Assert.Equal(new DateOnly(2027, 1, 15), s);
        Assert.Equal(new DateOnly(2027, 1, 17), d);
        Assert.Throws<FormatException>(() => RecurringTaskJob.Next("FREQ=HOURLY", null, null));
    }
}

public class ProjectKeyTests
{
    [Theory]
    [InlineData("Trisara", "TRIS")]
    [InlineData("Le Kéne Social", "LKS")]
    [InlineData("Muthahalli Veg", "MV")]
    [InlineData("Shree Muthahalli Veg & Grand Hotel", "SMVG")]
    [InlineData("A", "AX")]
    [InlineData("2026 Diwali", "PRJ")]
    [InlineData("", "PRJ")]
    public void Key_stem_from_name(string name, string expected) =>
        Assert.Equal(expected, CreoSpace.Application.Projects.ProjectService.KeyStem(name));
}
