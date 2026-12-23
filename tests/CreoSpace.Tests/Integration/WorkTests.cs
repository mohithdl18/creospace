using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CreoSpace.Tests.Integration;

/// <summary>The December 2026 redesign: two boards, shoots with footage handover, reminders, the calendar and tier rules.</summary>
public sealed class WorkTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private const string CreateTask = "mutation($i: CreateTaskInput!) { createTask(input: $i) { id key phase stage assigneeId } }";
    private const string MoveTask = "mutation($i: MoveTaskInput!) { moveTask(input: $i) { id stage completedAtUtc } }";
    private const string Board = "query($p: TaskPhase!) { tasks(first: 100, where: { phase: { eq: $p } }, order: [{ rank: ASC }]) { nodes { id key title stage assigneeId shootId link } } }";
    private const string CreateShoot = "mutation($i: ShootInput!) { createShoot(input: $i) { id } }";
    private const string RecordData = "mutation($id: UUID!, $i: ShootDataInput!) { recordShootData(id: $id, input: $i) { id status hasData dataLink } }";

    private static Guid Id(JsonNode n, string field) => n[field]!["id"]!.GetValue<Guid>();

    private async Task<(Session Owner, Session Manager, Session Editor, Session Dop)> TeamAsync(string tag)
    {
        var owner = await api.RegisterAsync($"Work {tag}", "Owner", $"owner@{tag}.test");
        var manager = await api.InviteAndAcceptAsync(owner, "Mira Manager", $"mgr@{tag}.test", "Manager");
        var editor = await api.InviteAndAcceptAsync(owner, "Eddie Editor", $"ed@{tag}.test", "Creative", "PostProduction");
        var dop = await api.InviteAndAcceptAsync(owner, "Dev DOP", $"dop@{tag}.test", "Creative", "Production");
        return (owner, manager, editor, dop);
    }

    [Fact]
    public async Task Managers_add_and_delete_tasks_tier_3_works_only_on_their_own()
    {
        var (owner, manager, editor, dop) = await TeamAsync("board");

        var mine = (await manager.Gql(CreateTask, new { i = new { title = "Reel edit", phase = "POST_PRODUCTION", assigneeId = editor.MemberId } }))["createTask"]!;
        Assert.Equal("T-001", mine["key"]!.GetValue<string>());
        Assert.Equal("ASSIGNED", mine["stage"]!.GetValue<string>());
        var other = (await owner.Gql(CreateTask, new { i = new { title = "Moodboard", phase = "PRODUCTION", stage = "MOODBOARD", assigneeId = dop.MemberId } }))["createTask"]!;
        Assert.Equal("T-002", other["key"]!.GetValue<string>());

        // Tier 3 can't add or delete tasks, and sees only their own.
        Assert.Equal("FORBIDDEN", await editor.GqlError(CreateTask, new { i = new { title = "Sneaky", phase = "PRODUCTION" } }));
        Assert.Equal("FORBIDDEN", await editor.GqlError("mutation($id: UUID!) { deleteTask(id: $id) }", new { id = mine["id"]!.GetValue<Guid>() }));
        var editorBoard = (await editor.Gql(Board, new { p = "PRODUCTION" }))["tasks"]!["nodes"]!.AsArray();
        Assert.Empty(editorBoard);
        Assert.Equal("NOT_FOUND", await editor.GqlError(MoveTask, new { i = new { taskId = other["id"]!.GetValue<Guid>(), stage = "SHOOT_DONE" } }));

        // …but can move their own card along their board, and add a link (not change the title).
        var moved = (await editor.Gql(MoveTask, new { i = new { taskId = mine["id"]!.GetValue<Guid>(), stage = "EDITING" } }))["moveTask"]!;
        Assert.Equal("EDITING", moved["stage"]!.GetValue<string>());
        Assert.Equal("VALIDATION", await editor.GqlError(MoveTask, new { i = new { taskId = mine["id"]!.GetValue<Guid>(), stage = "MOODBOARD" } }));
        var updated = (await editor.Gql("mutation($id: UUID!, $i: UpdateTaskInput!) { updateTask(id: $id, input: $i) { title link } }",
            new { id = mine["id"]!.GetValue<Guid>(), i = new { title = "Renamed", priority = "HIGH", link = "drive.google.com/edit-v1" } }))["updateTask"]!;
        Assert.Equal("Reel edit", updated["title"]!.GetValue<string>());
        Assert.Equal("https://drive.google.com/edit-v1", updated["link"]!.GetValue<string>());

        // Moving into Review tells the manager who created it; Done marks it finished.
        await editor.Gql(MoveTask, new { i = new { taskId = mine["id"]!.GetValue<Guid>(), stage = "REVIEW" } });
        var note = (await manager.Gql("query { notifications(first: 10) { nodes { title category } } }"))["notifications"]!["nodes"]!.AsArray();
        Assert.Contains(note, n => n!["title"]!.GetValue<string>() == "Ready for review: Reel edit");
        var done = (await manager.Gql(MoveTask, new { i = new { taskId = mine["id"]!.GetValue<Guid>(), stage = "POSTED" } }))["moveTask"]!;
        Assert.NotNull(done["completedAtUtc"]);

        // The editor was told about the assignment.
        var editorNotes = (await editor.Gql("query { notifications(first: 10) { nodes { title category } } }"))["notifications"]!["nodes"]!.AsArray();
        Assert.Contains(editorNotes, n => n!["category"]!.GetValue<string>() == "ASSIGNMENT");

        Assert.True((await manager.Gql("mutation($id: UUID!) { deleteTask(id: $id) }", new { id = other["id"]!.GetValue<Guid>() }))["deleteTask"]!.GetValue<bool>());
        Assert.Empty((await owner.Gql(Board, new { p = "PRODUCTION" }))["tasks"]!["nodes"]!.AsArray());
    }

    [Fact]
    public async Task A_shoot_puts_a_card_on_the_board_and_its_footage_handover_moves_it_and_starts_the_edit()
    {
        var (_, manager, editor, dop) = await TeamAsync("shoot");
        var client = (await manager.Gql("mutation { createClient(input: { businessName: \"Trisara\", instagram: \"@trisara\" }) { id instagram } }"))["createClient"]!;
        Assert.Equal("https://instagram.com/trisara", client["instagram"]!.GetValue<string>());
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(2)).ToString("yyyy-MM-dd");

        var shootId = Id(await manager.Gql(CreateShoot, new { i = new
        {
            title = "Villa walkthrough", date, startTime = "07:30:00", clientId = client["id"]!.GetValue<Guid>(), cinematographerId = dop.MemberId,
            moodboardUrl = "pinterest.com/board", location = "Mysuru",
        } }), "createShoot");

        // The cinematographer sees the shoot and its card, and was notified.
        var dopBoard = (await dop.Gql(Board, new { p = "PRODUCTION" }))["tasks"]!["nodes"]!.AsArray();
        var card = Assert.Single(dopBoard)!;
        Assert.Equal("MOODBOARD", card["stage"]!.GetValue<string>());
        Assert.Equal(shootId, card["shootId"]!.GetValue<Guid>());
        Assert.Equal("Shoot: Villa walkthrough", card["title"]!.GetValue<string>());
        var dopNotes = (await dop.Gql("query { notifications(first: 10) { nodes { title category } } }"))["notifications"]!["nodes"]!.AsArray();
        Assert.Contains(dopNotes, n => n!["category"]!.GetValue<string>() == "SCHEDULE" && n["title"]!.GetValue<string>().StartsWith("Shoot scheduled"));
        Assert.Single((await dop.Gql("query { shoots(first: 10) { nodes { id } } }"))["shoots"]!["nodes"]!.AsArray());
        Assert.Empty((await editor.Gql("query { shoots(first: 10) { nodes { id } } }"))["shoots"]!["nodes"]!.AsArray());

        // Tier 3 can't create the editing task, but can hand over their footage.
        Assert.Equal("FORBIDDEN", await dop.GqlError(RecordData, new { id = shootId, i = new { dataLink = "drive.google.com/f", createEditTask = true } }));
        var data = (await dop.Gql(RecordData, new { id = shootId, i = new { dataLink = "drive.google.com/footage", dataSizeGb = 182.5, cardCount = 3, backupDone = true } }))["recordShootData"]!;
        Assert.True(data["hasData"]!.GetValue<bool>());
        Assert.Equal("SHOT", data["status"]!.GetValue<string>());
        Assert.Equal("DATA_HANDOVER", (await dop.Gql(Board, new { p = "PRODUCTION" }))["tasks"]!["nodes"]![0]!["stage"]!.GetValue<string>());
        var mgrNotes = (await manager.Gql("query { notifications(first: 10) { nodes { title category } } }"))["notifications"]!["nodes"]!.AsArray();
        Assert.Contains(mgrNotes, n => n!["category"]!.GetValue<string>() == "DATA");

        // The manager starts the edit from the handover.
        await manager.Gql(RecordData, new { id = shootId, i = new { dataLink = "drive.google.com/footage", backupDone = true, createEditTask = true, editorId = editor.MemberId, editDueDate = date } });
        var edit = Assert.Single((await editor.Gql(Board, new { p = "POST_PRODUCTION" }))["tasks"]!["nodes"]!.AsArray())!;
        Assert.Equal("ASSIGNED", edit["stage"]!.GetValue<string>());
        Assert.Equal("Edit: Villa walkthrough", edit["title"]!.GetValue<string>());
        Assert.Equal("https://drive.google.com/footage", edit["link"]!.GetValue<string>());
    }

    [Fact]
    public async Task Calendar_colours_shoots_post_production_and_managerial_reminders()
    {
        var (owner, manager, editor, dop) = await TeamAsync("cal");
        var day = DateOnly.FromDateTime(DateTime.Today.AddDays(3));
        var d = day.ToString("yyyy-MM-dd");
        await manager.Gql(CreateShoot, new { i = new { title = "Product shoot", date = d, startTime = "10:00:00", cinematographerId = dop.MemberId, addToBoard = false } });
        await manager.Gql(CreateTask, new { i = new { title = "Edit teaser", phase = "POST_PRODUCTION", dueDate = d, assigneeId = editor.MemberId } });
        await manager.Gql(CreateTask, new { i = new { title = "Recce", phase = "PRODUCTION", stage = "SCHEDULE", dueDate = d } });
        await manager.Gql("mutation($i: ReminderInput!) { createReminder(input: $i) { id } }", new { i = new { title = "Send invoice", date = d, time = "11:00:00" } });

        const string Cal = "query($f: LocalDate!, $t: LocalDate!) { calendar(from: $f, to: $t) { kind title category } }";
        var all = (await owner.Gql(Cal, new { f = d, t = d }))["calendar"]!.AsArray();
        Assert.Equal("PRODUCTION", all.Single(i => i!["title"]!.GetValue<string>() == "Product shoot")!["category"]!.GetValue<string>());
        Assert.Equal("PRODUCTION", all.Single(i => i!["title"]!.GetValue<string>() == "Recce")!["category"]!.GetValue<string>());
        Assert.Equal("POST_PRODUCTION", all.Single(i => i!["title"]!.GetValue<string>() == "Edit teaser")!["category"]!.GetValue<string>());
        Assert.Equal("MANAGERIAL", all.Single(i => i!["title"]!.GetValue<string>() == "Send invoice")!["category"]!.GetValue<string>());

        // Tier 3 sees only their own items and never managerial reminders; they can't create reminders.
        var mineOnly = (await editor.Gql(Cal, new { f = d, t = d }))["calendar"]!.AsArray();
        Assert.Equal(["Edit teaser"], mineOnly.Select(i => i!["title"]!.GetValue<string>()));
        Assert.Equal("FORBIDDEN", await editor.GqlError("mutation($i: ReminderInput!) { createReminder(input: $i) { id } }", new { i = new { title = "x", date = d } }));
        Assert.Equal("VALIDATION", await manager.GqlError("mutation($i: ReminderInput!) { createReminder(input: $i) { id } }", new { i = new { title = "For an editor", date = d, memberId = editor.MemberId } }));
    }

    [Fact]
    public async Task Tier_3_sees_client_names_only_and_cannot_manage_clients()
    {
        var (owner, manager, editor, _) = await TeamAsync("clients");
        var c1 = Id(await manager.Gql("mutation { createClient(input: { businessName: \"Le Kéne\", phone: \"+91 90000 00000\", primaryContactName: \"Asha\" }) { id } }"), "createClient");
        await manager.Gql("mutation { createClient(input: { businessName: \"Haddocks\" }) { id } }");
        await manager.Gql(CreateTask, new { i = new { title = "Menu reel", phase = "POST_PRODUCTION", clientId = c1, assigneeId = editor.MemberId } });

        const string Clients = "query { clients(first: 10) { nodes { businessName phone } } }";
        var seen = (await editor.Gql(Clients))["clients"]!["nodes"]!.AsArray();
        var only = Assert.Single(seen)!;
        Assert.Equal("Le Kéne", only["businessName"]!.GetValue<string>());
        Assert.Null(only["phone"]); // contact details are for tiers 1–2
        Assert.Equal("FORBIDDEN", await editor.GqlError("mutation { createClient(input: { businessName: \"X\" }) { id } }"));
        Assert.Equal(2, (await owner.Gql(Clients))["clients"]!["nodes"]!.AsArray().Count);

        // Deleting a client keeps its tasks.
        await manager.Gql("mutation($id: UUID!) { deleteClient(id: $id) }", new { id = c1 });
        var tasks = (await manager.Gql("query { tasks(first: 10) { nodes { title clientId } } }"))["tasks"]!["nodes"]!.AsArray();
        Assert.Null(Assert.Single(tasks)!["clientId"]);
    }

    [Fact]
    public async Task Overview_counts_follow_the_tier()
    {
        var (_, manager, editor, dop) = await TeamAsync("dash");
        var today = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");
        await manager.Gql(CreateTask, new { i = new { title = "Due now", phase = "POST_PRODUCTION", stage = "EDITING", dueDate = today, assigneeId = editor.MemberId } });
        await manager.Gql(CreateTask, new { i = new { title = "Someone else's", phase = "POST_PRODUCTION", stage = "EDITING", dueDate = today, assigneeId = manager.MemberId } });

        const string Dash = "query { dashboard { tasksDueToday inEditing dueSoon { title } stages { label count } } }";
        var m = (await manager.Gql(Dash))["dashboard"]!;
        Assert.Equal(2, m["tasksDueToday"]!.GetValue<int>());
        Assert.Equal(2, m["inEditing"]!.GetValue<int>());
        var e = (await editor.Gql(Dash))["dashboard"]!;
        Assert.Equal(1, e["tasksDueToday"]!.GetValue<int>());
        Assert.Equal(["Due now"], e["dueSoon"]!.AsArray().Select(x => x!["title"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Managers_manage_tier_3_but_only_owners_manage_managers()
    {
        var (owner, manager, editor, _) = await TeamAsync("tiers");
        var otherManager = await api.InviteAndAcceptAsync(owner, "Other Mgr", "om@tiers.test", "Manager");
        const string SetActive = "mutation($id: UUID!, $a: Boolean!) { setMemberActive(memberId: $id, active: $a) { isActive } }";
        Assert.False((await manager.Gql(SetActive, new { id = editor.MemberId, a = false }))["setMemberActive"]!["isActive"]!.GetValue<bool>());
        Assert.Equal("FORBIDDEN", await manager.GqlError(SetActive, new { id = otherManager.MemberId, a = false }));
        Assert.Equal("FORBIDDEN", await manager.GqlError("mutation($id: UUID!) { setMemberTier(memberId: $id, tier: MANAGER) { id } }", new { id = editor.MemberId }));
        Assert.False((await owner.Gql(SetActive, new { id = otherManager.MemberId, a = false }))["setMemberActive"]!["isActive"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Reminders_job_reads_workspaces_saved_before_the_redesign()
    {
        await api.RegisterAsync("Old Settings Co", "Owner", "owner@oldsettings.test");
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CreoSpace.Data.AppDbContext>();
        // The shape workspace settings had before December 2026: no reminder hour.
        const string oldSettings = """{"ShootBufferMinutes": 60, "BlockOnScheduleConflict": true, "DefaultDailyCapacityHours": 8}""";
        await db.Database.ExecuteSqlRawAsync("""UPDATE "Organisations" SET "Settings" = {0}::jsonb WHERE "Name" = 'Old Settings Co'""", oldSettings);

        var workspaces = await CreoSpace.Api.Jobs.ReminderSweepJob.LoadWorkspacesAsync(db, CancellationToken.None);
        Assert.Contains(workspaces, w => w.Hour == 9);
    }

    [Fact]
    public async Task Every_new_member_gets_a_role_and_only_gets_work_that_fits_it()
    {
        var (owner, manager, editor, dop) = await TeamAsync("roles");
        const string Invite = "mutation($i: InviteRequestInput!) { inviteMember(input: $i) { link } }";

        // Tier 3 invitations must say which board(s); managers can't create managers.
        Assert.Equal("VALIDATION", await manager.GqlError(Invite, new { i = new { email = "a@roles.test", displayName = "A", tier = "CREATIVE", sendEmail = false } }));
        Assert.Equal("FORBIDDEN", await manager.GqlError(Invite, new { i = new { email = "b@roles.test", displayName = "B", role = "MANAGER", sendEmail = false } }));
        await manager.Gql(Invite, new { i = new { email = "c@roles.test", displayName = "C", role = "PRODUCTION", sendEmail = false } });
        var pending = (await manager.Gql("query { pendingInvitations { email tier workArea } }"))["pendingInvitations"]!.AsArray();
        var c = pending.Single(p => p!["email"]!.GetValue<string>() == "c@roles.test")!;
        Assert.Equal("CREATIVE", c["tier"]!.GetValue<string>());
        Assert.Equal("PRODUCTION", c["workArea"]!.GetValue<string>());

        // The editor (post-production) can't be given production work or film a shoot; the DOP can't edit.
        Assert.Equal("VALIDATION", await manager.GqlError(CreateTask, new { i = new { title = "Recce", phase = "PRODUCTION", assigneeId = editor.MemberId } }));
        Assert.Equal("VALIDATION", await manager.GqlError(CreateTask, new { i = new { title = "Cut", phase = "POST_PRODUCTION", assigneeId = dop.MemberId } }));
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1)).ToString("yyyy-MM-dd");
        Assert.Equal("VALIDATION", await manager.GqlError(CreateShoot, new { i = new { title = "S", date, startTime = "09:00:00", cinematographerId = editor.MemberId } }));
        // Managers can take either board.
        await manager.Gql(CreateTask, new { i = new { title = "Recce", phase = "PRODUCTION", assigneeId = manager.MemberId } });

        // Managers move tier 3 people between boards; only owners promote.
        const string SetRole = "mutation($id: UUID!, $r: TeamRole!) { setMemberRole(memberId: $id, role: $r) { tier workArea } }";
        var both = (await manager.Gql(SetRole, new { id = editor.MemberId, r = "BOTH" }))["setMemberRole"]!;
        Assert.Equal("BOTH", both["workArea"]!.GetValue<string>());
        await manager.Gql(CreateTask, new { i = new { title = "Recce 2", phase = "PRODUCTION", assigneeId = editor.MemberId } });
        Assert.Equal("FORBIDDEN", await manager.GqlError(SetRole, new { id = editor.MemberId, r = "MANAGER" }));
        var promoted = (await owner.Gql(SetRole, new { id = editor.MemberId, r = "MANAGER" }))["setMemberRole"]!;
        Assert.Equal("MANAGER", promoted["tier"]!.GetValue<string>());
        Assert.Equal("MANAGEMENT", promoted["workArea"]!.GetValue<string>());
    }
}
