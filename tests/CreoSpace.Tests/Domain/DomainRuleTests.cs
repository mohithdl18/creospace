using CreoSpace.Application.Clients;
using CreoSpace.Application.Tasks;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Tasks;

namespace CreoSpace.Tests.Domain;

public class BoardRuleTests
{
    [Fact]
    public void Each_board_has_the_agreed_columns()
    {
        Assert.Equal(["Schedule", "Moodboard", "Done", "Data handover"], TaskStages.Production.Select(TaskStages.Label));
        Assert.Equal(["Assigned", "Editing", "Review", "Ready to post", "Done"], TaskStages.PostProduction.Select(TaskStages.Label));
    }

    [Theory]
    [InlineData(TaskStage.Moodboard, TaskPhase.Production)]
    [InlineData(TaskStage.DataHandover, TaskPhase.Production)]
    [InlineData(TaskStage.Assigned, TaskPhase.PostProduction)]
    [InlineData(TaskStage.Posted, TaskPhase.PostProduction)]
    public void Stage_belongs_to_one_board(TaskStage stage, TaskPhase phase) => Assert.Equal(phase, TaskStages.PhaseOf(stage));

    [Fact]
    public void Only_the_last_column_counts_as_finished()
    {
        Assert.True(TaskStages.IsFinal(TaskStage.DataHandover));
        Assert.True(TaskStages.IsFinal(TaskStage.Posted));
        Assert.False(TaskStages.IsFinal(TaskStage.ShootDone));
        Assert.False(TaskStages.IsFinal(TaskStage.ReadyToPost));
    }

    [Fact]
    public void Ranks_fit_between_neighbours()
    {
        Assert.Equal(Ranking.Step, Ranking.Between(null, null));
        Assert.Equal(1536, Ranking.Between(1024, 2048));
        Assert.True(Ranking.Between(null, 1024) < 1024);
        Assert.True(Ranking.Between(2048, null) > 2048);
    }
}

public class TierRuleTests
{
    [Fact]
    public void Tier_3_only_works_on_their_own_things()
    {
        var p = PermissionMatrix.For(AccountTier.Creative);
        Assert.Equal([Permission.UpdateOwnTask, Permission.RecordShootData, Permission.UploadFiles], p.OrderBy(x => x));
    }

    [Fact]
    public void Tier_2_manages_clients_tasks_shoots_and_team_but_not_workspace_or_tiers()
    {
        var p = PermissionMatrix.For(AccountTier.Manager);
        foreach (var must in new[] { Permission.ManageClients, Permission.ManageTasks, Permission.ManageShoots, Permission.ManageReminders, Permission.ManageMembers, Permission.ViewAllWork })
            Assert.Contains(must, p);
        Assert.DoesNotContain(Permission.AssignAdministrativeTier, p);
        Assert.DoesNotContain(Permission.ManageOrganisationSettings, p);
    }

    [Fact]
    public void Tier_1_has_everything() => Assert.Equal(Enum.GetValues<Permission>().Length, PermissionMatrix.For(AccountTier.Owner).Count);
}

public class InputCleaningTests
{
    [Theory]
    [InlineData("@lekene", "instagram.com", "https://instagram.com/lekene")]
    [InlineData("lekene", "instagram.com", "https://instagram.com/lekene")]
    [InlineData("https://www.instagram.com/lekene/", "instagram.com", "https://www.instagram.com/lekene/")]
    [InlineData("facebook.com/lekene", "facebook.com", "https://facebook.com/lekene")]
    public void Social_handles_become_links(string input, string site, string expected) => Assert.Equal(expected, ClientService.Social(input, site));

    [Fact]
    public void Task_numbers_have_at_least_two_digits()
    {
        Assert.Equal("T01", TaskKeys.Format(1));
        Assert.Equal("T99", TaskKeys.Format(99));
        Assert.Equal("T100", TaskKeys.Format(100));
        Assert.Equal("T1234", TaskKeys.Format(1234));
    }

    [Fact]
    public void Links_are_checked()
    {
        Assert.Equal("https://drive.google.com/x", TaskService.CleanUrl("drive.google.com/x"));
        Assert.Null(TaskService.CleanUrl("  "));
        Assert.Throws<ValidationException>(() => TaskService.CleanUrl("not a link"));
        Assert.Throws<ValidationException>(() => TaskService.CleanUrl("javascript:alert(1)"));
    }
}
