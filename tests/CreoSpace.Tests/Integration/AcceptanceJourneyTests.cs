using System.Text.Json.Nodes;

namespace CreoSpace.Tests.Integration;

/// <summary>
/// The 18-step operational journey from the product spec (§36), run end-to-end through the real
/// HTTP + GraphQL API against PostgreSQL, plus the mandated negative tests.
/// </summary>
public sealed class AcceptanceJourneyTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private const string Projects = "query { projects { nodes { id key workflowId } } }";

    [Fact]
    public async Task Full_agency_journey_from_brief_to_approved_deliverable()
    {
        // 1. Administrator creates an agency workspace.
        var owner = await api.RegisterAsync("Creo Creators", "Founder", "founder@journey.test");

        // 2. Invite a manager, a cinematographer and an editor.
        var manager = await api.InviteAndAcceptAsync(owner, "Ops Head", "ops@journey.test", "Manager");
        var dop = await api.InviteAndAcceptAsync(owner, "Ravi DOP", "ravi@journey.test", "Creative");
        var editor = await api.InviteAndAcceptAsync(owner, "Ann Editor", "ann@journey.test", "Creative");

        // 3. Manager creates a client and a project.
        var client = await manager.Gql("""
            mutation($i: ClientInput!) { createClient(input: $i) { id code businessName } }
            """, new { i = new { businessName = "Trisara Mysuru", industry = "Hospitality" } });
        var clientId = client["createClient"]!["id"]!.GetValue<Guid>();
        Assert.Equal("CL-001", client["createClient"]!["code"]!.GetValue<string>());

        var project = await manager.Gql("""
            mutation($i: ProjectInput!) { createProject(input: $i) { id key workflowId } }
            """, new { i = new { name = "Trisara launch film", key = "TRI", clientId, memberIds = new[] { dop.MemberId, editor.MemberId } } });
        var projectId = project["createProject"]!["id"]!.GetValue<Guid>();

        // 4. Manager creates a production task for the cinematographer.
        var created = await manager.Gql("""
            mutation($i: CreateTaskInput!) { createTask(input: $i) { id key stageId version } }
            """, new { i = new { projectId, title = "Villa walkthrough shoot", assigneeId = dop.MemberId, dueDate = "2027-01-20", estimatedHours = 8 } });
        var shootTaskId = created["createTask"]!["id"]!.GetValue<Guid>();
        Assert.Equal("TRI-001", created["createTask"]!["key"]!.GetValue<string>());

        // 5 + 6. Manager checks availability, then schedules the shoot with the cinematographer.
        var start = new DateTime(2027, 1, 15, 6, 0, 0, DateTimeKind.Utc);
        var availability = await manager.Gql("""
            query($s: DateTime!, $e: DateTime!, $m: [UUID!]!) { checkShootAvailability(startUtc: $s, endUtc: $e, memberIds: $m) { isBlocking conflicts { kind } } }
            """, new { s = start, e = start.AddHours(5), m = new[] { dop.MemberId } });
        Assert.False(availability["checkShootAvailability"]!["isBlocking"]!.GetValue<bool>());

        var shoot = await manager.Gql(CreateShoot, new { i = ShootInput("Villa walkthrough", projectId, clientId, shootTaskId, start, dop.MemberId) });
        var shootId = shoot["createShoot"]!["id"]!.GetValue<Guid>();

        // Scheduling intelligence: a second overlapping shoot for the same person is blocked...
        var clash = await manager.GqlError(CreateShoot, new { i = ShootInput("Clashing shoot", projectId, clientId, null, start.AddHours(2), dop.MemberId) });
        Assert.Equal("SCHEDULE_CONFLICT", clash);
        // ...a manager cannot override it...
        Assert.Equal("FORBIDDEN", await manager.GqlError(CreateShoot, new { i = ShootInput("Clashing shoot", projectId, clientId, null, start.AddHours(2), dop.MemberId, "Client insists") }));
        // ...but the owner can, with a recorded reason.
        await owner.Gql(CreateShoot, new { i = ShootInput("Clashing shoot", projectId, clientId, null, start.AddHours(2), dop.MemberId, "Client insists") });

        // 7. The shoot appears on the master calendar and the cinematographer's personal calendar.
        var calendarQuery = """
            query($f: DateTime!, $t: DateTime!) { calendar(fromUtc: $f, toUtc: $t) { id kind title } }
            """;
        var master = await manager.Gql(calendarQuery, new { f = start.AddDays(-1), t = start.AddDays(10) });
        Assert.Contains(master["calendar"]!.AsArray(), i => i!["id"]!.GetValue<string>() == $"shoot:{shootId}");
        var personal = await dop.Gql(calendarQuery, new { f = start.AddDays(-1), t = start.AddDays(10) });
        Assert.Contains(personal["calendar"]!.AsArray(), i => i!["id"]!.GetValue<string>() == $"shoot:{shootId}");
        var editorCalendar = await editor.Gql(calendarQuery, new { f = start.AddDays(-1), t = start.AddDays(10) });
        Assert.DoesNotContain(editorCalendar["calendar"]!.AsArray(), i => i!["id"]!.GetValue<string>() == $"shoot:{shootId}");

        // 8. Cinematographer views and updates the assigned task (moves it to Production In Progress).
        var stages = await StagesAsync(manager, projectId);
        var mine = await dop.Gql("query { myTasks { nodes { id key title } } }");
        Assert.Contains(mine["myTasks"]!["nodes"]!.AsArray(), t => t!["id"]!.GetValue<Guid>() == shootTaskId);
        await dop.Gql(MoveTask, new { i = new { taskId = shootTaskId, toStageId = stages["Production In Progress"] } });

        // Tier 3 restrictions.
        Assert.Equal("FORBIDDEN", await dop.GqlError("""
            mutation($i: CreateTaskInput!) { createTask(input: $i) { id } }
            """, new { i = new { projectId, title = "I should not be able to create this" } }));
        Assert.Equal("FORBIDDEN", await dop.GqlError("""
            mutation($id: UUID!) { updateTask(id: $id, input: { dueDate: "2027-03-01" }) { id } }
            """, new { id = shootTaskId }));
        Assert.Contains(await dop.GqlError(MoveTask, new { i = new { taskId = shootTaskId, toStageId = stages["Approved"] } }), new[] { "FORBIDDEN", "INVALID_TRANSITION" });

        // 9 + 10. Cinematographer completes the shoot; the automation creates exactly one editing task.
        await dop.Gql(SetShootStatus, new { id = shootId, s = "COMPLETED" });
        await manager.Gql(SetShootStatus, new { id = shootId, s = "COMPLETED" }); // re-run must not duplicate
        var edits = await manager.Gql("query { editingAssignments { totalCount nodes { id taskId status } } }");
        Assert.Equal(1, edits["editingAssignments"]!["totalCount"]!.GetValue<int>());
        var editId = edits["editingAssignments"]!["nodes"]![0]!["id"]!.GetValue<Guid>();
        var editTaskId = edits["editingAssignments"]!["nodes"]![0]!["taskId"]!.GetValue<Guid>();

        // 11. Manager assigns the editor.
        var assigned = await manager.Gql("""
            mutation($id: UUID!, $e: UUID!) { updateEditingAssignment(id: $id, input: { editorId: $e, estimatedHours: 6, acknowledgeOverload: true }) { status editorId } }
            """, new { id = editId, e = editor.MemberId });
        Assert.Equal("ASSIGNED", assigned["updateEditingAssignment"]!["status"]!.GetValue<string>());

        // 12. Editor progresses the work on the board.
        await editor.Gql(MoveTask, new { i = new { taskId = editTaskId, toStageId = stages["Editing In Progress"] } });

        // 13. Editor submits v1.
        var v1 = await editor.Gql(Submit, new { i = new { taskId = editTaskId, assetUrl = "https://drive.example.com/v1", notes = "First cut" } });
        var v1Id = v1["submitDeliverableVersion"]!["id"]!.GetValue<Guid>();
        var deliverableId = v1["submitDeliverableVersion"]!["deliverableId"]!.GetValue<Guid>();

        // The editor cannot review or approve their own work.
        Assert.Equal("FORBIDDEN", await editor.GqlError(Decide, new { i = new { versionId = v1Id, decision = "APPROVED" } }));

        // 14. Manager requests revisions (with a time-coded comment).
        await manager.Gql("""
            mutation($v: UUID!) { addReviewComment(versionId: $v, body: "Logo too small here", timestampSeconds: 12.5) { id } }
            """, new { v = v1Id });
        await manager.Gql(Decide, new { i = new { versionId = v1Id, decision = "CHANGES_REQUESTED", note = "Tighten the opening" } });

        // 15. Editor submits v2 without overwriting v1.
        var v2 = await editor.Gql(Submit, new { i = new { taskId = editTaskId, deliverableId, assetUrl = "https://drive.example.com/v2" } });
        Assert.Equal(2, v2["submitDeliverableVersion"]!["number"]!.GetValue<int>());

        // 16. Manager approves the final deliverable.
        await manager.Gql(Decide, new { i = new { versionId = v2["submitDeliverableVersion"]!["id"]!.GetValue<Guid>(), decision = "APPROVED" } });
        var final = await manager.Gql("""
            query($k: String!) { task(key: $k) { approvalStatus revisionCount stage { name } } }
            """, new { k = "TRI-002" });
        Assert.Equal("APPROVED", final["task"]!["approvalStatus"]!.GetValue<string>());
        Assert.Equal(1, final["task"]!["revisionCount"]!.GetValue<int>());
        Assert.Equal("Approved", final["task"]!["stage"]!["name"]!.GetValue<string>());
        var versions = await manager.Gql("query { deliverables { nodes { versions { number } } } }");
        Assert.Equal(2, versions["deliverables"]!["nodes"]![0]!["versions"]!.AsArray().Count);

        // 17. Dashboards are computed from live data.
        var dash = await owner.Gql("query { dashboard { role metrics { key value } } }");
        var metrics = dash["dashboard"]!["metrics"]!.AsArray().ToDictionary(m => m!["key"]!.GetValue<string>(), m => m!["value"]!.GetValue<double>());
        Assert.Equal(1, metrics["activeClients"]);
        Assert.Equal(1, metrics["activeProjects"]);
        Assert.Equal(1, metrics["delivered30"]);

        // 18. People were notified along the way.
        var editorNotes = await editor.Gql("query { notifications { nodes { title category } } }");
        var titles = editorNotes["notifications"]!["nodes"]!.AsArray().Select(n => n!["title"]!.GetValue<string>()).ToList();
        Assert.Contains(titles, t => t.StartsWith("Editing assigned"));
        Assert.Contains(titles, t => t.StartsWith("Revisions requested"));
        Assert.Contains(titles, t => t.StartsWith("Approved"));
        var dopNotes = await dop.Gql("query { unreadNotificationCount }");
        Assert.True(dopNotes["unreadNotificationCount"]!.GetValue<int>() > 0);
    }

    [Fact]
    public async Task One_organisation_cannot_see_or_change_another_organisations_data()
    {
        var a = await api.RegisterAsync("Agency A", "Alice", "alice@iso.test");
        var b = await api.RegisterAsync("Agency B", "Bob", "bob@iso.test");

        var p = await a.Gql("""mutation { createProject(input: { name: "Secret", key: "SEC" }) { id } }""");
        var projectId = p["createProject"]!["id"]!.GetValue<Guid>();
        var t = await a.Gql("""mutation($p: UUID!) { createTask(input: { projectId: $p, title: "Secret task" }) { id } }""", new { p = projectId });
        var taskId = t["createTask"]!["id"]!.GetValue<Guid>();

        // Reads come back empty / null.
        var projects = await b.Gql(Projects);
        Assert.Empty(projects["projects"]!["nodes"]!.AsArray());
        var task = await b.Gql("""query { task(key: "SEC-001") { id } }""");
        Assert.Null(task["task"]);
        var search = await b.Gql("""query { search(term: "Secret") { id } }""");
        Assert.Empty(search["search"]!.AsArray());

        // Writes by id are refused.
        Assert.Equal("NOT_FOUND", await b.GqlError("""mutation($id: UUID!) { updateTask(id: $id, input: { title: "pwned" }) { id } }""", new { id = taskId }));
        Assert.Equal("NOT_FOUND", await b.GqlError("""mutation($p: UUID!) { createTask(input: { projectId: $p, title: "inject" }) { id } }""", new { p = projectId }));

        // The same project key is free in the other workspace (keys are per organisation).
        await b.Gql("""mutation { createProject(input: { name: "Mine", key: "SEC" }) { id } }""");
    }

    [Fact]
    public async Task Stale_board_moves_are_rejected_not_silently_overwritten()
    {
        var owner = await api.RegisterAsync("Concurrency Co", "Owner", "owner@cc.test");
        var p = await owner.Gql("""mutation { createProject(input: { name: "Board", key: "BRD" }) { id } }""");
        var projectId = p["createProject"]!["id"]!.GetValue<Guid>();
        var t = await owner.Gql("""mutation($p: UUID!) { createTask(input: { projectId: $p, title: "Card" }) { id version } }""", new { p = projectId });
        var taskId = t["createTask"]!["id"]!.GetValue<Guid>();
        var version = t["createTask"]!["version"]!.GetValue<long>();
        var stages = await StagesAsync(owner, projectId);

        await owner.Gql(MoveTask, new { i = new { taskId, toStageId = stages["Planning"], expectedVersion = version } });
        Assert.Equal("CONFLICT", await owner.GqlError(MoveTask, new { i = new { taskId, toStageId = stages["Production In Progress"], expectedVersion = version } }));
    }

    [Fact]
    public async Task Unauthenticated_requests_are_refused()
    {
        var res = await api.CreateClient().PostAsync("/graphql", new StringContent("""{"query":"{ projects { nodes { id } } }"}""", System.Text.Encoding.UTF8, "application/json"));
        var body = JsonNode.Parse(await res.Content.ReadAsStringAsync());
        Assert.NotNull(body?["errors"]);
        Assert.Null(body?["data"]?["projects"]);
    }

    private static async Task<Dictionary<string, Guid>> StagesAsync(Session s, Guid projectId)
    {
        var data = await s.Gql("query { workflows { id stages { id name } } }");
        var projects = await s.Gql(Projects);
        var wfId = projects["projects"]!["nodes"]!.AsArray().First(p => p!["id"]!.GetValue<Guid>() == projectId)!["workflowId"]!.GetValue<Guid>();
        return data["workflows"]!.AsArray().First(w => w!["id"]!.GetValue<Guid>() == wfId)!["stages"]!.AsArray()
            .ToDictionary(x => x!["name"]!.GetValue<string>(), x => x!["id"]!.GetValue<Guid>());
    }

    private static object ShootInput(string title, Guid projectId, Guid clientId, Guid? taskId, DateTime start, Guid crew, string? overrideReason = null) => new
    {
        title, projectId, clientId, taskId, type = "VIDEO_SHOOT", startUtc = start, endUtc = start.AddHours(5),
        reportingTimeUtc = start.AddMinutes(-45), location = "Mysuru", crew = new[] { new { memberId = crew, role = "CINEMATOGRAPHER" } },
        status = "CONFIRMED", overrideReason,
    };

    private const string CreateShoot = "mutation($i: ShootInput!) { createShoot(input: $i) { id code } }";
    private const string MoveTask = "mutation($i: MoveTaskInput!) { moveTask(input: $i) { id stageId version } }";
    private const string SetShootStatus = "mutation($id: UUID!, $s: ShootStatus!) { setShootStatus(id: $id, status: $s) { id status } }";
    private const string Submit = "mutation($i: SubmitVersionInput!) { submitDeliverableVersion(input: $i) { id number deliverableId } }";
    private const string Decide = "mutation($i: ReviewDecisionInput!) { decideDeliverable(input: $i) { id decision } }";
}
