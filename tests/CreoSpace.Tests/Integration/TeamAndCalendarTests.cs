namespace CreoSpace.Tests.Integration;

/// <summary>Phase 3 / Team: in-app invitations, meetings on the unified calendar, leave and equipment rules.</summary>
public sealed class TeamAndCalendarTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Invitations_can_be_sent_listed_reissued_and_revoked_in_app()
    {
        var owner = await api.RegisterAsync("Team Co", "Owner", "owner@team.test");
        var manager = await api.InviteAndAcceptAsync(owner, "Mgr", "mgr@team.test", "Manager");
        var creative = await api.InviteAndAcceptAsync(owner, "Ed", "ed@team.test", "Creative");

        const string Invite = """mutation($i: InviteRequestInput!) { inviteMember(input: $i) { link } }""";
        // Spec §5: only Owners invite people.
        Assert.Equal("FORBIDDEN", await manager.GqlError(Invite, new { i = new { email = "new@team.test", displayName = "New Person", tier = "CREATIVE" } }));
        await owner.Gql(Invite, new { i = new { email = "new@team.test", displayName = "New Person", tier = "CREATIVE" } });
        await owner.Gql(Invite, new { i = new { email = "new@team.test", displayName = "New Person", tier = "CREATIVE" } }); // re-send replaces
        Assert.Equal("FORBIDDEN", await creative.GqlError(Invite, new { i = new { email = "x@team.test", displayName = "X", tier = "CREATIVE" } }));
        Assert.Equal("CONFLICT", await owner.GqlError(Invite, new { i = new { email = "ed@team.test", displayName = "Ed", tier = "CREATIVE" } }));

        var pending = (await owner.Gql("query { pendingInvitations { id email } }"))["pendingInvitations"]!.AsArray();
        Assert.Single(pending);
        Assert.Contains("http://localhost", api.Email.Sent.Last(m => m.To == "new@team.test").Body.Replace("https://app.example.com", "http://localhost"));

        await owner.Gql("mutation($id: UUID!) { revokeInvitation(id: $id) }", new { id = pending[0]!["id"]!.GetValue<Guid>() });
        Assert.Empty((await owner.Gql("query { pendingInvitations { id } }"))["pendingInvitations"]!.AsArray());
    }

    [Fact]
    public async Task Meetings_and_leave_show_on_the_right_calendars_with_tier_rules()
    {
        var owner = await api.RegisterAsync("Cal Co", "Owner", "owner@cal.test");
        var a = await api.InviteAndAcceptAsync(owner, "Anu", "anu@cal.test", "Creative");
        var b = await api.InviteAndAcceptAsync(owner, "Bala", "bala@cal.test", "Creative");
        var start = DateTime.UtcNow.Date.AddDays(2).AddHours(5);

        const string Save = """mutation($i: CalendarEventInput!) { saveCalendarEvent(input: $i) { id } }""";
        object Event(string title, params Guid[] people) => new
        {
            i = new { title, type = "CLIENT_MEETING", startUtc = start, endUtc = start.AddHours(1), allDay = false, participantIds = people },
        };

        // A creative member can't put a colleague in a meeting, but can block their own time.
        Assert.Equal("FORBIDDEN", await a.GqlError(Save, Event("Sync", a.MemberId, b.MemberId)));
        await a.Gql(Save, Event("Focus time", a.MemberId));
        await owner.Gql(Save, Event("Client kickoff", a.MemberId));

        const string Feed = """query($f: DateTime!, $t: DateTime!) { calendar(fromUtc: $f, toUtc: $t) { title kind } }""";
        var vars = new { f = start.AddDays(-1), t = start.AddDays(3) };
        var aTitles = (await a.Gql(Feed, vars))["calendar"]!.AsArray().Select(x => x!["title"]!.GetValue<string>()).ToList();
        var bTitles = (await b.Gql(Feed, vars))["calendar"]!.AsArray().Select(x => x!["title"]!.GetValue<string>()).ToList();
        Assert.Contains("Client kickoff", aTitles);
        Assert.Contains("Focus time", aTitles);
        Assert.DoesNotContain("Client kickoff", bTitles);

        // Leave appears on the owner's org calendar and blocks shoot booking for that person.
        await owner.Gql("""mutation($m: UUID!, $s: DateTime!, $e: DateTime!) { addLeave(memberId: $m, startUtc: $s, endUtc: $e, type: LEAVE) { id } }""",
            new { m = b.MemberId, s = start.AddHours(-5), e = start.AddHours(19) });
        var org = (await owner.Gql(Feed, vars))["calendar"]!.AsArray();
        Assert.Contains(org, x => x!["kind"]!.GetValue<string>() == "LEAVE");
        var check = await owner.Gql("""query($s: DateTime!, $e: DateTime!, $m: [UUID!]!) { checkShootAvailability(startUtc: $s, endUtc: $e, memberIds: $m) { isBlocking conflicts { kind } } }""",
            new { s = start, e = start.AddHours(3), m = new[] { b.MemberId } });
        Assert.True(check["checkShootAvailability"]!["isBlocking"]!.GetValue<bool>());

        // Equipment is managed by managers/owners only.
        await owner.Gql("""mutation { saveEquipment(name: "Sony FX3 #1", category: "Camera", isActive: true) { id } }""");
        Assert.Equal("FORBIDDEN", await a.GqlError("""mutation { saveEquipment(name: "Mine now", isActive: true) { id } }"""));
    }
}
