using System.Text.Json.Nodes;

namespace CreoSpace.Tests.Integration;

/// <summary>Phase 2: backlog ordering, optional sprints with carry-over and reports, workflow/task-type configuration.</summary>
public sealed class PlanningTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Blank_project_key_is_generated_from_the_name_and_kept_unique()
    {
        var owner = await api.RegisterAsync("Key Co", "Owner", "owner@keys.test");
        var client = await owner.Gql("""mutation { createClient(input: { businessName: "Trisara Mysuru" }) { id } }""");
        var cid = client["createClient"]!["id"]!.GetValue<Guid>();
        async Task<string> Create(string name) =>
            (await owner.Gql("""mutation($c: UUID) { createProject(input: { name: "%N%", key: "", clientId: $c }) { key } }""".Replace("%N%", name), new { c = cid }))
                ["createProject"]!["key"]!.GetValue<string>();

        Assert.Equal("TM", await Create("Trisara Mysuru"));
        Assert.Equal("TM2", await Create("Trisara Mysuru"));
        Assert.Equal("LKS", await Create("Le Kéne Social"));
        Assert.Equal("RETA", await Create("Retainer"));
    }

    [Fact]
    public async Task Sprint_lifecycle_with_carry_over_burndown_and_velocity()
    {
        var owner = await api.RegisterAsync("Sprint Co", "Owner", "owner@sprint.test");
        var creative = await api.InviteAndAcceptAsync(owner, "Dev", "dev@sprint.test", "Creative");

        // Sprints are opt-in per project.
        var continuous = await owner.Gql("""mutation { createProject(input: { name: "Retainer", key: "RET" }) { id } }""");
        Assert.Equal("VALIDATION", await owner.GqlError(CreateSprint, new { i = SprintInput(continuous["createProject"]!["id"]!.GetValue<Guid>(), "S1") }));

        var p = await owner.Gql("""mutation($m: [UUID!]) { createProject(input: { name: "App build", key: "APP", usesSprints: true, memberIds: $m }) { id workflowId } }""",
            new { m = new[] { creative.MemberId } });
        var projectId = p["createProject"]!["id"]!.GetValue<Guid>();
        var ids = new List<Guid>();
        foreach (var (title, pts) in new[] { ("Login", 3), ("Board", 5), ("Reports", 8) })
        {
            var t = await owner.Gql("""mutation($i: CreateTaskInput!) { createTask(input: $i) { id } }""",
                new { i = new { projectId, title, storyPoints = pts, assigneeId = creative.MemberId } });
            ids.Add(t["createTask"]!["id"]!.GetValue<Guid>());
        }

        // Backlog reorder: put "Reports" first.
        await owner.Gql("""mutation($t: UUID!, $a: UUID) { reorderBacklog(taskId: $t, afterTaskId: $a) { id } }""", new { t = ids[2], a = ids[0] });
        var backlog = await owner.Gql("""query($p: UUID!) { tasks(where: { projectId: { eq: $p } }, order: [{ backlogRank: ASC }]) { nodes { title } } }""", new { p = projectId });
        Assert.Equal("Reports", backlog["tasks"]!["nodes"]![0]!["title"]!.GetValue<string>());

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var s1 = (await owner.Gql(CreateSprint, new { i = SprintInput(projectId, "Sprint 1", today, today.AddDays(13)) }))["createSprint"]!["id"]!.GetValue<Guid>();
        var s2 = (await owner.Gql(CreateSprint, new { i = SprintInput(projectId, "Sprint 2", today.AddDays(14), today.AddDays(27)) }))["createSprint"]!["id"]!.GetValue<Guid>();

        // An empty sprint can't start; creative members can't plan.
        Assert.Equal("VALIDATION", await owner.GqlError(StartSprint, new { id = s1 }));
        Assert.Equal("FORBIDDEN", await creative.GqlError(MoveToSprint, new { ids = ids.ToArray(), s = s1 }));
        Assert.Equal(3, (await owner.Gql(MoveToSprint, new { ids = ids.ToArray(), s = s1 }))["moveTasksToSprint"]!.GetValue<int>());
        await owner.Gql(StartSprint, new { id = s1 });
        Assert.Equal("CONFLICT", await owner.GqlError(StartSprint, new { id = s2 }));

        // Finish "Login" (3 pts) and check the live report.
        var stages = await StageIdsAsync(owner, p["createProject"]!["workflowId"]!.GetValue<Guid>());
        await owner.Gql("""mutation($i: MoveTaskInput!) { moveTask(input: $i) { id } }""", new { i = new { taskId = ids[0], toStageId = stages["Completed"] } });
        var report = (await owner.Gql("""query($s: UUID!) { sprintReport(sprintId: $s) { totalPoints completedPoints doneTasks burndown { date remainingPoints idealRemaining } } }""", new { s = s1 }))["sprintReport"]!;
        Assert.Equal(16, report["totalPoints"]!.GetValue<int>());
        Assert.Equal(3, report["completedPoints"]!.GetValue<int>());
        Assert.Equal(14, report["burndown"]!.AsArray().Count);
        Assert.Equal(13, report["burndown"]![0]!["remainingPoints"]!.GetValue<int>());

        // Complete: unfinished work moves to Sprint 2, the done task stays.
        await owner.Gql("""mutation($id: UUID!, $to: UUID) { completeSprint(id: $id, moveIncompleteToSprintId: $to) { state } }""", new { id = s1, to = s2 });
        var moved = await owner.Gql("""query($s: UUID!) { tasks(where: { sprintId: { eq: $s } }) { totalCount } }""", new { s = s2 });
        Assert.Equal(2, moved["tasks"]!["totalCount"]!.GetValue<int>());
        var velocity = (await owner.Gql("""query($p: UUID!) { velocity(projectId: $p) { name committedPoints completedPoints } }""", new { p = projectId }))["velocity"]!.AsArray();
        Assert.Single(velocity);
        Assert.Equal(16, velocity[0]!["committedPoints"]!.GetValue<int>());
        Assert.Equal(3, velocity[0]!["completedPoints"]!.GetValue<int>());
    }

    [Fact]
    public async Task Owners_configure_workflows_and_task_types_others_cannot()
    {
        var owner = await api.RegisterAsync("Config Co", "Owner", "owner@config.test");
        var manager = await api.InviteAndAcceptAsync(owner, "Mgr", "mgr@config.test", "Manager");

        var wf = await owner.Gql("""mutation { createWorkflow(name: "Social", template: "blank") { id stages { id name } } }""");
        var wfId = wf["createWorkflow"]!["id"]!.GetValue<Guid>();
        var stages = wf["createWorkflow"]!["stages"]!.AsArray().Select(s => s!["id"]!.GetValue<Guid>()).ToList();

        var added = await owner.Gql("""mutation($w: UUID!) { addWorkflowStage(workflowId: $w, input: { name: "Scheduled", category: DONE, wipLimit: 5, executionTeamCanEnter: false, isApprovalStage: false }) { id order } }""", new { w = wfId });
        Assert.Equal(3, added["addWorkflowStage"]!["order"]!.GetValue<int>());
        stages.Add(added["addWorkflowStage"]!["id"]!.GetValue<Guid>());

        // Reorder: move the new stage first.
        var reordered = await owner.Gql("""mutation($w: UUID!, $s: [UUID!]!) { reorderWorkflowStages(workflowId: $w, stageIds: $s) { id order } }""",
            new { w = wfId, s = new[] { stages[3], stages[0], stages[1], stages[2] } });
        Assert.Equal(stages[3], reordered["reorderWorkflowStages"]![0]!["id"]!.GetValue<Guid>());

        // A stage holding tasks can only be deleted with a destination.
        var project = await owner.Gql("""mutation($w: UUID!) { createProject(input: { name: "Socials", key: "SOC", workflowId: $w }) { id } }""", new { w = wfId });
        await owner.Gql("""mutation($p: UUID!, $s: UUID!) { createTask(input: { projectId: $p, title: "Post", stageId: $s }) { id } }""",
            new { p = project["createProject"]!["id"]!.GetValue<Guid>(), s = stages[0] });
        Assert.Equal("VALIDATION", await owner.GqlError("""mutation($s: UUID!) { deleteWorkflowStage(stageId: $s) }""", new { s = stages[0] }));
        await owner.Gql("""mutation($s: UUID!, $t: UUID!) { deleteWorkflowStage(stageId: $s, moveTasksToStageId: $t) }""", new { s = stages[0], t = stages[1] });

        // Task types.
        var type = await owner.Gql("""mutation { saveTaskType(name: "Podcast edit") { id name } }""");
        Assert.Equal("CONFLICT", await owner.GqlError("""mutation { saveTaskType(name: "podcast EDIT") { id } }"""));

        // Managers can't change configuration.
        Assert.Equal("FORBIDDEN", await manager.GqlError("""mutation { createWorkflow(name: "Nope", template: "blank") { id } }"""));
        Assert.Equal("FORBIDDEN", await manager.GqlError("""mutation($id: UUID!) { deleteTaskType(id: $id) }""", new { id = type["saveTaskType"]!["id"]!.GetValue<Guid>() }));
    }

    private static async Task<Dictionary<string, Guid>> StageIdsAsync(Session s, Guid workflowId)
    {
        var data = await s.Gql("query { workflows { id stages { id name } } }");
        return data["workflows"]!.AsArray().First(w => w!["id"]!.GetValue<Guid>() == workflowId)!["stages"]!.AsArray()
            .ToDictionary(x => x!["name"]!.GetValue<string>(), x => x!["id"]!.GetValue<Guid>());
    }

    private static object SprintInput(Guid projectId, string name, DateOnly? start = null, DateOnly? end = null) => new
    {
        projectId, name, goal = "Ship it",
        startDate = (start ?? DateOnly.FromDateTime(DateTime.UtcNow)).ToString("yyyy-MM-dd"),
        endDate = (end ?? DateOnly.FromDateTime(DateTime.UtcNow).AddDays(13)).ToString("yyyy-MM-dd"),
    };

    private const string CreateSprint = "mutation($i: SprintInput!) { createSprint(input: $i) { id } }";
    private const string StartSprint = "mutation($id: UUID!) { startSprint(id: $id) { state } }";
    private const string MoveToSprint = "mutation($ids: [UUID!]!, $s: UUID) { moveTasksToSprint(taskIds: $ids, sprintId: $s) }";
}
