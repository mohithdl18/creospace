using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CreoSpace.Tests.Integration;

/// <summary>Phase 6: two-step sign-in, immediate revocation, password reset and email confirmation pages, security headers.</summary>
public sealed class SecurityTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    /// <summary>RFC 6238 TOTP (SHA-1, 30 s, 6 digits), as authenticator apps compute it.</summary>
    private static string Totp(string base32Key, long? step = null)
    {
        var key = Base32(base32Key);
        var counter = step ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        var msg = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian) Array.Reverse(msg);
        var hash = HMACSHA1.HashData(key, msg);
        var o = hash[^1] & 0xf;
        var bin = ((hash[o] & 0x7f) << 24) | (hash[o + 1] << 16) | (hash[o + 2] << 8) | hash[o + 3];
        return (bin % 1_000_000).ToString("D6");
    }

    private static byte[] Base32(string s)
    {
        const string A = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        s = s.Replace(" ", "").TrimEnd('=').ToUpperInvariant();
        var bytes = new List<byte>(); int buffer = 0, bits = 0;
        foreach (var c in s) { buffer = (buffer << 5) | A.IndexOf(c); bits += 5; if (bits >= 8) { bytes.Add((byte)(buffer >> (bits - 8))); bits -= 8; } }
        return bytes.ToArray();
    }

    private static Task<HttpResponseMessage> Login(HttpClient c, string email, string password = "Passw0rd!Long") =>
        c.PostAsJsonAsync("/api/auth/login", new { email, password });

    [Fact]
    public async Task Two_step_sign_in_requires_a_code_and_recovery_codes_work_once()
    {
        var owner = await api.RegisterAsync("Mfa Co", "Owner", "owner@mfa.test");
        var setup = await (await owner.Http.PostAsync("/api/auth/mfa/setup", null)).Content.ReadFromJsonAsync<JsonObject>();
        var key = setup!["sharedKey"]!.GetValue<string>();
        Assert.StartsWith("otpauth://totp/", setup["otpAuthUri"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Http.PostAsJsonAsync("/api/auth/mfa/enable", new { code = "000000" })).StatusCode);
        var enabled = await owner.Http.PostAsJsonAsync("/api/auth/mfa/enable", new { code = Totp(key) });
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        var recovery = (await enabled.Content.ReadFromJsonAsync<JsonObject>())!["recoveryCodes"]!.AsArray().Select(c => c!.GetValue<string>()).ToList();
        Assert.Equal(10, recovery.Count);
        var status = await owner.Http.GetFromJsonAsync<JsonObject>("/api/auth/mfa");
        Assert.True(status!["enabled"]!.GetValue<bool>());

        // Password alone now gives a challenge, not a session.
        var anon = api.CreateClient();
        var first = await (await Login(anon, "owner@mfa.test")).Content.ReadFromJsonAsync<JsonObject>();
        Assert.True(first!["mfaRequired"]!.GetValue<bool>());
        Assert.Null(first["accessToken"]);
        var challenge = first["mfaToken"]!.GetValue<string>();

        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/auth/login/mfa", new { mfaToken = challenge, code = "123456" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/auth/login/mfa", new { mfaToken = challenge[..^2] + "xx", code = Totp(key) })).StatusCode);
        var ok = await anon.PostAsJsonAsync("/api/auth/login/mfa", new { mfaToken = challenge, code = Totp(key) });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.NotNull((await ok.Content.ReadFromJsonAsync<JsonObject>())!["accessToken"]);

        // A recovery code works once.
        var c2 = (await (await Login(anon, "owner@mfa.test")).Content.ReadFromJsonAsync<JsonObject>())!["mfaToken"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsJsonAsync("/api/auth/login/mfa", new { mfaToken = c2, code = recovery[0] })).StatusCode);
        var c3 = (await (await Login(anon, "owner@mfa.test")).Content.ReadFromJsonAsync<JsonObject>())!["mfaToken"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/auth/login/mfa", new { mfaToken = c3, code = recovery[0] })).StatusCode);

        // Joining another workspace with just a password doesn't open a session either.
        var other = await api.RegisterAsync("Other Mfa", "Boss", "boss@othermfa.test");
        var invite = (await other.Gql("mutation { inviteMember(input: { email: \"owner@mfa.test\", displayName: \"O\", tier: CREATIVE, role: BOTH, sendEmail: false }) { link } }"))["inviteMember"]!["link"]!.GetValue<string>();
        var token = Uri.UnescapeDataString(Regex.Match(invite, "token=(.+)$").Groups[1].Value);
        var joined = await (await anon.PostAsJsonAsync("/api/auth/accept-invite", new { token, password = "Passw0rd!Long" })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.True(joined!["mfaRequired"]!.GetValue<bool>());

        // Turning it off needs the password.
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Http.PostAsJsonAsync("/api/auth/mfa/disable", new { password = "wrong" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Http.PostAsJsonAsync("/api/auth/mfa/disable", new { password = "Passw0rd!Long" })).StatusCode);
        Assert.NotNull((await (await Login(anon, "owner@mfa.test")).Content.ReadFromJsonAsync<JsonObject>())!["accessToken"]);
    }

    [Fact]
    public async Task Deactivation_and_demotion_cut_off_existing_access_tokens_immediately()
    {
        var owner = await api.RegisterAsync("Revoke Co", "Owner", "owner@revoke.test");
        var mgr = await api.InviteAndAcceptAsync(owner, "Mgr", "mgr@revoke.test", "Manager");
        var cre = await api.InviteAndAcceptAsync(owner, "Cre", "cre@revoke.test", "Creative");

        await mgr.Gql("query { me { member { id } } }"); // warm the access cache
        await owner.Gql("mutation($id: UUID!) { setMemberTier(memberId: $id, tier: CREATIVE) { tier } }", new { id = mgr.MemberId });
        Assert.Equal(HttpStatusCode.Unauthorized, (await mgr.GqlRaw2("query { me { member { id } } }")).StatusCode);

        await cre.Gql("query { me { member { id } } }");
        await owner.Gql("mutation($id: UUID!) { setMemberActive(memberId: $id, active: false) { isActive } }", new { id = cre.MemberId });
        Assert.Equal(HttpStatusCode.Unauthorized, (await cre.GqlRaw2("query { me { member { id } } }")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await cre.Http.GetAsync("/api/auth/workspaces")).StatusCode);

        // The owner is unaffected.
        await owner.Gql("query { me { member { id } } }");
    }

    [Fact]
    public async Task Password_reset_and_email_confirmation_work_from_the_emailed_links()
    {
        var sent = api.Email.Sent.Count;
        var owner = await api.RegisterAsync("Reset Co", "Owner", "owner@reset.test");
        var confirm = api.Email.Sent.Skip(sent).Single(m => m.To == "owner@reset.test" && m.Subject.StartsWith("Confirm"));
        Assert.False((await owner.Gql("query { me { emailConfirmed } }"))["me"]!["emailConfirmed"]!.GetValue<bool>());
        var confirmPath = new Uri(WebUtility.HtmlDecode(Regex.Match(confirm.Body, "href=\"([^\"]+)\"").Groups[1].Value)).PathAndQuery;
        var browser = api.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync(confirmPath[..^4] + "AAAA")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(confirmPath)).StatusCode);
        Assert.True((await owner.Gql("query { me { emailConfirmed } }"))["me"]!["emailConfirmed"]!.GetValue<bool>());

        // Forgot password: same answer for unknown addresses; the link opens a page that changes the password.
        Assert.Equal(HttpStatusCode.Accepted, (await browser.PostAsJsonAsync("/api/auth/forgot-password", new { email = "nobody@reset.test" })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await browser.PostAsJsonAsync("/api/auth/forgot-password", new { email = "owner@reset.test" })).StatusCode);
        var mail = api.Email.Sent.Last(m => m.To == "owner@reset.test");
        var resetPath = new Uri(WebUtility.HtmlDecode(Regex.Match(mail.Body, "href=\"([^\"]+)\"").Groups[1].Value)).PathAndQuery;
        var page = await browser.GetStringAsync(resetPath);
        var form = new Dictionary<string, string> { ["password"] = "N3wPassword!x", ["confirm"] = "N3wPassword!x" };
        foreach (Match m in Regex.Matches(page, "<input type='hidden' name='([^']+)' value='([^']*)'>"))
            form[WebUtility.HtmlDecode(m.Groups[1].Value)] = WebUtility.HtmlDecode(m.Groups[2].Value);
        var done = await browser.PostAsync("/reset-password", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Login(api.CreateClient(), "owner@reset.test")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(api.CreateClient(), "owner@reset.test", "N3wPassword!x")).StatusCode);

        // The link can't be reused.
        var again = await browser.PostAsync("/reset-password", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
    }

    [Fact]
    public async Task Responses_carry_security_headers()
    {
        var res = await api.CreateClient().GetAsync("/health");
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", res.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("sandbox", res.Headers.GetValues("Content-Security-Policy").Single());
        var page = await api.CreateClient().GetAsync("/accept-invite?token=nope");
        Assert.Contains("form-action 'self'", page.Headers.GetValues("Content-Security-Policy").Single());
    }
}

internal static class SessionExtensions
{
    /// <summary>Raw GraphQL POST, returning the HTTP response (for status-code assertions).</summary>
    public static Task<HttpResponseMessage> GqlRaw2(this Session s, string query) =>
        s.Http.PostAsJsonAsync("/graphql", new { query });
}
