using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CreoSpace.Tests.Integration;

/// <summary>The December 2026 redesign: two boards, shoots with footage handover, reminders, the calendar and tier rules.</summary>
public sealed class WorkTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private const string CreateTask = "mutation($i: CreateTaskInput!) { createTask(input: $i) { id key phase stage assigneeIds priority links createdAtUtc } }";
    private const string MoveTask = "mutation($i: MoveTaskInput!) { moveTask(input: $i) { id stage completedAtUtc } }";
    private const string Board = "query($p: TaskPhase!) { tasks(first: 100, where: { phase: { eq: $p } }, order: [{ rank: ASC }]) { nodes { id key title stage assigneeIds shootId links } } }";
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

        // New tasks are post-production, can have several people and links, and P1–P4 priority.
        var mine = (await manager.Gql(CreateTask, new { i = new
        {
            title = "Reel edit", assigneeIds = new[] { editor.MemberId, manager.MemberId, editor.MemberId }, priority = "P1",
            links = new[] { "drive.google.com/raw", " ", "https://instagram.com/p/ref" },
        } }))["createTask"]!;
        Assert.Equal("T01", mine["key"]!.GetValue<string>());
        Assert.Equal("POST_PRODUCTION", mine["phase"]!.GetValue<string>());
        Assert.Equal("ASSIGNED", mine["stage"]!.GetValue<string>());
        Assert.Equal("P1", mine["priority"]!.GetValue<string>());
        Assert.Equal([editor.MemberId, manager.MemberId], mine["assigneeIds"]!.AsArray().Select(x => x!.GetValue<Guid>()));
        Assert.Equal(["https://drive.google.com/raw", "https://instagram.com/p/ref"], mine["links"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.True(mine["createdAtUtc"]!.GetValue<DateTimeOffset>() > DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert.Equal("VALIDATION", await manager.GqlError(CreateTask, new { i = new { title = "Recce", stage = "MOODBOARD" } }));
        Assert.Equal("VALIDATION", await manager.GqlError(CreateTask, new { i = new { title = "Bad link", links = new[] { "not a link" } } }));

        // Production cards come from shoots.
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(2)).ToString("yyyy-MM-dd");
        await owner.Gql(CreateShoot, new { i = new { title = "Moodboard", date, startTime = "09:00:00", cinematographerIds = new[] { dop.MemberId }, addToBoard = true } });
        var other = Assert.Single((await owner.Gql(Board, new { p = "PRODUCTION" }))["tasks"]!["nodes"]!.AsArray())!;
        Assert.Equal("T02", other["key"]!.GetValue<string>());
        Assert.Equal([dop.MemberId], other["assigneeIds"]!.AsArray().Select(x => x!.GetValue<Guid>()));

        // Tier 3 can't add or delete tasks, and sees only their own.
        Assert.Equal("FORBIDDEN", await editor.GqlError(CreateTask, new { i = new { title = "Sneaky" } }));
        Assert.Equal("FORBIDDEN", await editor.GqlError("mutation($id: UUID!) { deleteTask(id: $id) }", new { id = mine["id"]!.GetValue<Guid>() }));
        var editorBoard = (await editor.Gql(Board, new { p = "PRODUCTION" }))["tasks"]!["nodes"]!.AsArray();
        Assert.Empty(editorBoard);
        Assert.Equal("NOT_FOUND", await editor.GqlError(MoveTask, new { i = new { taskId = other["id"]!.GetValue<Guid>(), stage = "SHOOT_DONE" } }));

        // …but can move their own card along their board, and add a link (not change the title).
        var moved = (await editor.Gql(MoveTask, new { i = new { taskId = mine["id"]!.GetValue<Guid>(), stage = "EDITING" } }))["moveTask"]!;
        Assert.Equal("EDITING", moved["stage"]!.GetValue<string>());
        Assert.Equal("VALIDATION", await editor.GqlError(MoveTask, new { i = new { taskId = mine["id"]!.GetValue<Guid>(), stage = "MOODBOARD" } }));
        var updated = (await editor.Gql("mutation($id: UUID!, $i: UpdateTaskInput!) { updateTask(id: $id, input: $i) { title priority links assigneeIds } }",
            new { id = mine["id"]!.GetValue<Guid>(), i = new { title = "Renamed", priority = "P4", links = new[] { "drive.google.com/raw", "drive.google.com/edit-v1" } } }))["updateTask"]!;
        Assert.Equal("Reel edit", updated["title"]!.GetValue<string>());
        Assert.Equal("P1", updated["priority"]!.GetValue<string>());
        Assert.Equal(2, updated["assigneeIds"]!.AsArray().Count);
        Assert.Equal("https://drive.google.com/edit-v1", updated["links"]![1]!.GetValue<string>());

        // The manager (also on the card) sees it; adding a person tells only the new person.
        var added = (await manager.Gql("mutation($id: UUID!, $i: UpdateTaskInput!) { updateTask(id: $id, input: $i) { assigneeIds } }",
            new { id = mine["id"]!.GetValue<Guid>(), i = new { title = "Reel edit", priority = "P2", assigneeIds = new[] { editor.MemberId, manager.MemberId, owner.MemberId } } }))["updateTask"]!;
        Assert.Equal(3, added["assigneeIds"]!.AsArray().Count);
        var ownerNotes = (await owner.Gql("query { notifications(first: 10) { nodes { title } } }"))["notifications"]!["nodes"]!.AsArray();
        Assert.Contains(ownerNotes, n => n!["title"]!.GetValue<string>() == "New task: Reel edit");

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
            title = "Villa walkthrough", date, startTime = "07:30:00", clientId = client["id"]!.GetValue<Guid>(), cinematographerIds = new[] { dop.MemberId },
            moodboardUrls = new[] { "pinterest.com/board", "canva.com/mood" }, location = "Mysuru",
        } }), "createShoot");

        // The cinematographer sees the shoot and its card, and was notified.
        var dopBoard = (await dop.Gql(Board, new { p = "PRODUCTION" }))["tasks"]!["nodes"]!.AsArray();
        var card = Assert.Single(dopBoard)!;
        Assert.Equal("MOODBOARD", card["stage"]!.GetValue<string>());
        Assert.Equal(shootId, card["shootId"]!.GetValue<Guid>());
        Assert.Equal("Shoot: Villa walkthrough", card["title"]!.GetValue<string>());
        Assert.Equal(["https://pinterest.com/board", "https://canva.com/mood"], card["links"]!.AsArray().Select(x => x!.GetValue<string>()));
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
        Assert.Equal("https://drive.google.com/footage", edit["links"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Calendar_colours_shoots_post_production_and_managerial_reminders()
    {
        var (owner, manager, editor, dop) = await TeamAsync("cal");
        var day = DateOnly.FromDateTime(DateTime.Today.AddDays(3));
        var d = day.ToString("yyyy-MM-dd");
        await manager.Gql(CreateShoot, new { i = new { title = "Product shoot", date = d, startTime = "10:00:00", cinematographerIds = new[] { dop.MemberId }, addToBoard = false } });
        await manager.Gql(CreateTask, new { i = new { title = "Edit teaser", dueDate = d, assigneeIds = new[] { editor.MemberId } } });
        var reminder = (await manager.Gql("mutation($i: ReminderInput!) { createReminder(input: $i) { id key } }", new { i = new { title = "Send invoice", date = d, time = "11:00:00" } }))["createReminder"]!;
        Assert.Equal("R01", reminder["key"]!.GetValue<string>());

        const string Cal = "query($f: LocalDate!, $t: LocalDate!) { calendar(from: $f, to: $t) { kind title category } }";
        var all = (await owner.Gql(Cal, new { f = d, t = d }))["calendar"]!.AsArray();
        Assert.Equal("PRODUCTION", all.Single(i => i!["title"]!.GetValue<string>() == "P01 Product shoot")!["category"]!.GetValue<string>());
        Assert.Equal("POST_PRODUCTION", all.Single(i => i!["title"]!.GetValue<string>() == "T01 Edit teaser")!["category"]!.GetValue<string>());
        Assert.Equal("MANAGERIAL", all.Single(i => i!["title"]!.GetValue<string>() == "R01 Send invoice")!["category"]!.GetValue<string>());

        // Tier 3 sees only their own items and never managerial reminders; they can't create reminders.
        var mineOnly = (await editor.Gql(Cal, new { f = d, t = d }))["calendar"]!.AsArray();
        Assert.Equal(["T01 Edit teaser"], mineOnly.Select(i => i!["title"]!.GetValue<string>()));
        Assert.Equal("FORBIDDEN", await editor.GqlError("mutation($i: ReminderInput!) { createReminder(input: $i) { id } }", new { i = new { title = "x", date = d } }));
        Assert.Equal("VALIDATION", await manager.GqlError("mutation($i: ReminderInput!) { createReminder(input: $i) { id } }", new { i = new { title = "For an editor", date = d, memberId = editor.MemberId } }));
    }

    [Fact]
    public async Task Tier_3_sees_client_names_only_and_cannot_manage_clients()
    {
        var (owner, manager, editor, _) = await TeamAsync("clients");
        var c1 = Id(await manager.Gql("mutation { createClient(input: { businessName: \"Le Kéne\", phone: \"+91 90000 00000\", primaryContactName: \"Asha\" }) { id } }"), "createClient");
        await manager.Gql("mutation { createClient(input: { businessName: \"Haddocks\" }) { id } }");
        await manager.Gql(CreateTask, new { i = new { title = "Menu reel", clientId = c1, assigneeIds = new[] { editor.MemberId } } });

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
        await manager.Gql(CreateTask, new { i = new { title = "Due now", stage = "EDITING", dueDate = today, assigneeIds = new[] { editor.MemberId } } });
        await manager.Gql(CreateTask, new { i = new { title = "Someone else's", stage = "EDITING", dueDate = today, assigneeIds = new[] { manager.MemberId } } });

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
        Assert.Equal("VALIDATION", await manager.GqlError(CreateTask, new { i = new { title = "Cut", assigneeIds = new[] { dop.MemberId } } }));
        Assert.Equal("VALIDATION", await manager.GqlError(CreateTask, new { i = new { title = "Cut", assigneeIds = new[] { editor.MemberId, dop.MemberId } } }));
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1)).ToString("yyyy-MM-dd");
        Assert.Equal("VALIDATION", await manager.GqlError(CreateShoot, new { i = new { title = "S", date, startTime = "09:00:00", cinematographerIds = new[] { editor.MemberId } } }));
        // Managers can take either board.
        await manager.Gql(CreateShoot, new { i = new { title = "Recce", date, startTime = "09:00:00", cinematographerIds = new[] { manager.MemberId } } });

        // Managers move tier 3 people between boards; only owners promote.
        const string SetRole = "mutation($id: UUID!, $r: TeamRole!) { setMemberRole(memberId: $id, role: $r) { tier workArea } }";
        var both = (await manager.Gql(SetRole, new { id = editor.MemberId, r = "BOTH" }))["setMemberRole"]!;
        Assert.Equal("BOTH", both["workArea"]!.GetValue<string>());
        await manager.Gql(CreateShoot, new { i = new { title = "Recce 2", date, startTime = "11:00:00", cinematographerIds = new[] { editor.MemberId } } });
        Assert.Equal("FORBIDDEN", await manager.GqlError(SetRole, new { id = editor.MemberId, r = "MANAGER" }));
        var promoted = (await owner.Gql(SetRole, new { id = editor.MemberId, r = "MANAGER" }))["setMemberRole"]!;
        Assert.Equal("MANAGER", promoted["tier"]!.GetValue<string>());
        Assert.Equal("MANAGEMENT", promoted["workArea"]!.GetValue<string>());
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }

    private async Task SweepAtAsync(int y, int m, int d, int hour, int minute)
    {
        var job = new CreoSpace.Api.Jobs.ReminderSweepJob(api.Services.GetRequiredService<IServiceScopeFactory>(),
            new FixedClock(new DateTimeOffset(y, m, d, hour, minute, 0, TimeSpan.FromHours(5.5))), // workspace time zone: Asia/Kolkata
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CreoSpace.Api.Jobs.ReminderSweepJob>.Instance);
        await job.SweepAsync(CancellationToken.None);
    }

    private static async Task<List<string>> TitlesAsync(Session who) =>
        (await who.Gql("query { notifications(first: 100) { nodes { title } } }"))["notifications"]!["nodes"]!.AsArray()
        .Select(n => n!["title"]!.GetValue<string>()).ToList();

    [Fact]
    public async Task Shoots_have_P_numbers_several_cinematographers_several_days_and_their_reminders_and_tasks_have_a_post_day()
    {
        var (owner, manager, editor, dop) = await TeamAsync("remind");
        var dop2 = await api.InviteAndAcceptAsync(owner, "Kiran Crew", "dop2@remind.test", "Creative", "Production");

        // Up to 7 days; each cinematographer's role is checked; numbered P01, P02 …
        Assert.Equal("VALIDATION", await manager.GqlError(CreateShoot, new { i = new { title = "Too long", date = "2030-03-12", startTime = "08:00:00", days = 8 } }));
        Assert.Equal("VALIDATION", await manager.GqlError(CreateShoot, new { i = new { title = "Wrong crew", date = "2030-03-12", startTime = "08:00:00", cinematographerIds = new[] { dop.MemberId, editor.MemberId } } }));
        const string Create = "mutation($i: ShootInput!) { createShoot(input: $i) { id key days endDate cinematographerIds moodboardUrls } }";
        var shoot = (await manager.Gql(Create, new { i = new { title = "Resort campaign", date = "2030-03-12", startTime = "08:00:00", days = 3, cinematographerIds = new[] { dop.MemberId, dop2.MemberId } } }))["createShoot"]!;
        Assert.Equal("P01", shoot["key"]!.GetValue<string>());
        Assert.Equal("2030-03-14", shoot["endDate"]!.GetValue<string>());
        Assert.Equal(2, shoot["cinematographerIds"]!.AsArray().Count);
        Assert.Empty(shoot["moodboardUrls"]!.AsArray());
        var second = (await manager.Gql(Create, new { i = new { title = "Menu shoot", date = "2030-03-20", startTime = "10:00:00", moodboardUrls = new[] { "pinterest.com/menu" } } }))["createShoot"]!;
        Assert.Equal("P02", second["key"]!.GetValue<string>());

        // Both cinematographers see it; it shows on each of its 3 days.
        Assert.Contains((await TitlesAsync(dop2)), t => t == "Shoot scheduled: Resort campaign");
        var cal = (await dop2.Gql("query { calendar(from: \"2030-03-11\", to: \"2030-03-15\") { title date } }"))["calendar"]!.AsArray();
        Assert.Equal(["P01 Resort campaign · day 1/3", "P01 Resort campaign · day 2/3", "P01 Resort campaign · day 3/3"], cal.Select(c => c!["title"]!.GetValue<string>()));

        // A post-production task with a post date.
        var task = (await manager.Gql("mutation($i: CreateTaskInput!) { createTask(input: $i) { id postDate } }",
            new { i = new { title = "Launch reel", assigneeIds = new[] { editor.MemberId }, postDate = "2030-03-10" } }))["createTask"]!;
        Assert.Equal("2030-03-10", task["postDate"]!.GetValue<string>());

        // 10 Mar, 10 am: post day for the task; shoot in 2 days with no moodboard → the person who scheduled it.
        await SweepAtAsync(2030, 3, 10, 10, 0);
        Assert.Contains("Post today: Launch reel", await TitlesAsync(editor));
        Assert.Contains("Post today: Launch reel", await TitlesAsync(manager));
        Assert.Contains("Moodboard not attached: Resort campaign", await TitlesAsync(manager));
        // Every reminder also reaches the owners and managers, and their copy says who it's for.
        Assert.Contains("Moodboard not attached: Resort campaign", await TitlesAsync(owner));
        Assert.Contains("Post today: Launch reel", await TitlesAsync(owner));
        var ownerCopy = (await owner.Gql("query { notifications(first: 100) { nodes { title body } } }"))["notifications"]!["nodes"]!.AsArray()
            .First(n => n!["title"]!.GetValue<string>() == "Post today: Launch reel")!;
        Assert.EndsWith("for Eddie Editor, Mira Manager", ownerCopy["body"]!.GetValue<string>());
        Assert.DoesNotContain("Post today: Launch reel", await TitlesAsync(dop)); // not theirs, not a manager
        await SweepAtAsync(2030, 3, 10, 10, 30); // no repeats
        Assert.Single(await TitlesAsync(editor), t => t == "Post today: Launch reel");

        // 11 Mar: the day before → both cinematographers and the managers.
        await SweepAtAsync(2030, 3, 11, 10, 0);
        foreach (var who in new[] { dop, dop2, manager, owner })
            Assert.Contains("Shoot tomorrow: Resort campaign", await TitlesAsync(who));

        // 13 Mar (day 2), 7:15 am: within the hour before the 8 am call time.
        await SweepAtAsync(2030, 3, 13, 6, 30);
        Assert.DoesNotContain(await TitlesAsync(dop), t => t.StartsWith("Shoot at 8:00 am"));
        await SweepAtAsync(2030, 3, 13, 7, 15);
        Assert.Contains("Shoot at 8:00 am: Resort campaign (day 2/3)", await TitlesAsync(dop));
        Assert.Contains("Shoot at 8:00 am: Resort campaign (day 2/3)", await TitlesAsync(dop2));
        Assert.Contains("Shoot at 8:00 am: Resort campaign (day 2/3)", await TitlesAsync(manager));
        Assert.DoesNotContain("Shoot at 8:00 am: Resort campaign (day 2/3)", await TitlesAsync(editor));
    }
}
