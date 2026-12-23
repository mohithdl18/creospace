using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CreoSpace.Tests.Integration;

/// <summary>Phase 6: invitations produce a link the owner can share any way; the link opens a server-rendered join page.</summary>
public sealed class InviteLinkTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private const string Invite = "mutation($i: InviteRequestInput!) { inviteMember(input: $i) { invitationId email link expiresAtUtc emailed } }";
    private const string Renew = "mutation($id: UUID!, $e: Boolean!) { renewInviteLink(invitationId: $id, sendEmail: $e) { link emailed } }";

    private static string PathOf(string link) => new Uri(link).PathAndQuery;

    private async Task<HttpResponseMessage> JoinAsync(HttpClient browser, string link, Dictionary<string, string> fields)
    {
        var page = await browser.GetStringAsync(PathOf(link));
        var form = new Dictionary<string, string>(fields);
        foreach (Match m in Regex.Matches(page, "<input type='hidden' name='([^']+)' value='([^']*)'>"))
            form[WebUtility.HtmlDecode(m.Groups[1].Value)] = WebUtility.HtmlDecode(m.Groups[2].Value);
        return await browser.PostAsync("/accept-invite", new FormUrlEncodedContent(form));
    }

    [Fact]
    public async Task Owner_gets_a_shareable_link_that_works_without_email_and_can_be_replaced()
    {
        var owner = await api.RegisterAsync("Link Co", "Owner", "owner@link.test");
        var sentBefore = api.Email.Sent.Count;

        var r = (await owner.Gql(Invite, new { i = new { email = "Priya@Link.test", displayName = "Priya", tier = "CREATIVE", role = "BOTH", sendEmail = false } }))["inviteMember"]!;
        Assert.False(r["emailed"]!.GetValue<bool>());
        Assert.Equal("priya@link.test", r["email"]!.GetValue<string>());
        Assert.Equal(sentBefore, api.Email.Sent.Count); // nothing emailed
        var link = r["link"]!.GetValue<string>();
        Assert.Contains("/accept-invite?token=", link);

        // A new link replaces the old one.
        var renewed = (await owner.Gql(Renew, new { id = r["invitationId"]!.GetValue<Guid>(), e = false }))["renewInviteLink"]!["link"]!.GetValue<string>();
        Assert.NotEqual(link, renewed);
        var browser = api.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(PathOf(link))).StatusCode);

        // The page names the workspace and the sign-in email, and has no script.
        var page = await browser.GetStringAsync(PathOf(renewed));
        Assert.Contains("Join Link Co on CREO SPACE", page);
        Assert.Contains("priya@link.test", page);
        Assert.DoesNotContain("<script", page);

        // Mismatched passwords are caught; then joining works and the person can sign in.
        var bad = await JoinAsync(browser, renewed, new() { ["name"] = "Priya S", ["password"] = "Passw0rd!Long", ["confirm"] = "Different1A" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("don&#39;t match", await bad.Content.ReadAsStringAsync());
        var ok = await JoinAsync(browser, renewed, new() { ["name"] = "Priya S", ["password"] = "Passw0rd!Long", ["confirm"] = "Passw0rd!Long" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("Welcome to Link Co", await ok.Content.ReadAsStringAsync());
        var login = await api.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = "priya@link.test", password = "Passw0rd!Long" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        // The link is single-use.
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(PathOf(renewed))).StatusCode);

        // A form post without the page's anti-forgery token is refused.
        var forged = await api.CreateClient().PostAsync("/accept-invite", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = "x", ["password"] = "Passw0rd!Long" }));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }

    [Fact]
    public async Task Existing_logins_must_prove_their_password_and_managers_only_invite_tier_3()
    {
        var other = await api.RegisterAsync("Elsewhere", "Sam", "sam@elsewhere.test");
        var owner = await api.RegisterAsync("Second Co", "Owner", "owner@second.test");
        var manager = await api.InviteAndAcceptAsync(owner, "Mgr", "mgr@second.test", "Manager");

        // Managers (tier 2) invite tier 3; only owners invite managers or owners.
        Assert.Equal("FORBIDDEN", await manager.GqlError(Invite, new { i = new { email = "x@second.test", displayName = "X", tier = "MANAGER", sendEmail = false } }));
        var byManager = (await manager.Gql(Invite, new { i = new { email = "y@second.test", displayName = "Y", tier = "CREATIVE", role = "BOTH", sendEmail = false } }))["inviteMember"]!;
        Assert.Contains("token=", byManager["link"]!.GetValue<string>());
        var managerInvite = (await owner.Gql(Invite, new { i = new { email = "m2@second.test", displayName = "M2", tier = "MANAGER", sendEmail = false } }))["inviteMember"]!;
        Assert.Equal("FORBIDDEN", await manager.GqlError(Renew, new { id = managerInvite["invitationId"]!.GetValue<Guid>(), e = false }));
        Assert.Equal("VALIDATION", await owner.GqlError(Invite, new { i = new { email = "not-an-email", displayName = "X", tier = "CREATIVE", role = "BOTH", sendEmail = false } }));

        var r = (await owner.Gql(Invite, new { i = new { email = "sam@elsewhere.test", displayName = "Sam", tier = "CREATIVE", role = "BOTH", sendEmail = true } }))["inviteMember"]!;
        Assert.True(r["emailed"]!.GetValue<bool>());

        var link = r["link"]!.GetValue<string>();
        var browser = api.CreateClient();
        Assert.Contains("already have a CREO SPACE login", await browser.GetStringAsync(PathOf(link)));
        var wrong = await JoinAsync(browser, link, new() { ["password"] = "Wrong-passw0rd" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var right = await JoinAsync(browser, link, new() { ["password"] = "Passw0rd!Long" });
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);

        var workspaces = await other.Http.GetFromJsonAsync<JsonArray>("/api/auth/workspaces");
        Assert.Equal(2, workspaces!.Count);
    }

    [Fact]
    public async Task Client_list_works_with_and_without_a_search_term()
    {
        var owner = await api.RegisterAsync("Search Co", "Owner", "owner@clientsearch.test");
        foreach (var n in new[] { "Falcon Bearings", "Le Kéne", "100%_Pure" })
            await owner.Gql("mutation($n: String!) { createClient(input: { businessName: $n }) { id } }", new { n });
        const string Q = "query($s: String) { clients(first: 100, search: $s) { totalCount nodes { businessName } } }";
        Assert.Equal(3, (await owner.Gql(Q, new { s = (string?)null }))["clients"]!["totalCount"]!.GetValue<int>()); // the reported crash
        Assert.Equal("Falcon Bearings", (await owner.Gql(Q, new { s = "falcon" }))["clients"]!["nodes"]![0]!["businessName"]!.GetValue<string>());
        Assert.Equal(1, (await owner.Gql(Q, new { s = "%_" }))["clients"]!["totalCount"]!.GetValue<int>()); // wildcards are literal
        Assert.Equal(0, (await owner.Gql(Q, new { s = "zzz" }))["clients"]!["totalCount"]!.GetValue<int>());
    }
}
