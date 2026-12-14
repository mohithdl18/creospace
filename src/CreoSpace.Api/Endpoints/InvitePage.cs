using System.Net;
using CreoSpace.Application.Identity;
using CreoSpace.Domain.Common;
using Microsoft.AspNetCore.Antiforgery;

namespace CreoSpace.Api.Endpoints;

/// <summary>
/// Server-rendered page that opens from an invitation link, so a link shared by WhatsApp or email works on any phone
/// or computer, with or without the app installed. Plain HTML form, no script. After joining, the person signs in to
/// the CREO SPACE app with their email and new password.
/// </summary>
public static class InvitePage
{
    private static IResult Page(string title, string body, int status = 200) => ServerPage.Render(title, body, status);
    private static string E(string? s) => ServerPage.E(s);

    public static void MapInvitePage(this IEndpointRouteBuilder app)
    {
        app.MapGet("/accept-invite", async (string? token, AuthService auth, IAntiforgery af, HttpContext http, CancellationToken ct) =>
        {
            var preview = string.IsNullOrWhiteSpace(token) ? null : await auth.PreviewInvitationAsync(token, ct);
            return preview is null
                ? Page("Link not valid", "<h1>This invitation link isn't valid</h1><p class='muted'>It may have expired, been used already, or been replaced by a newer link. Ask the person who invited you to send a fresh one.</p>", 404)
                : Page($"Join {preview.OrganisationName}", Form(token!, preview, af.GetAndStoreTokens(http), null));
        }).RequireRateLimiting(AuthEndpoints.RateLimitPolicy).AllowAnonymous();

        app.MapPost("/accept-invite", async (HttpContext http, AuthService auth, IAntiforgery af, CancellationToken ct) =>
        {
            if (!await af.IsRequestValidAsync(http)) return Page("Expired", "<h1>This page expired</h1><p class='muted'>Open the invitation link again.</p>", 400);
            var form = await http.Request.ReadFormAsync(ct);
            var token = form["token"].ToString();
            var preview = await auth.PreviewInvitationAsync(token, ct);
            if (preview is null) return Page("Link not valid", "<h1>This invitation link isn't valid</h1><p class='muted'>Ask for a fresh link.</p>", 404);

            var password = form["password"].ToString();
            string? error = null;
            if (!preview.HasAccount && password != form["confirm"].ToString()) error = "The passwords don't match.";
            if (error is null)
            {
                try
                {
                    await auth.AcceptInvitationAsync(new AcceptInvitationRequest(token, password, form["name"].ToString()), ct);
                    return Page("You're in", $"""
                        <div class='badge'>Joined</div>
                        <h1>Welcome to {E(preview.OrganisationName)}</h1>
                        <p>Open the CREO SPACE app and sign in with</p>
                        <p class='email'>{E(preview.Email)}</p>
                        <p class='muted'>and the password you just {(preview.HasAccount ? "entered" : "set")}.</p>
                        """);
                }
                catch (DomainException ex) { error = ex.Message; }
            }
            return Page($"Join {preview.OrganisationName}", Form(token, preview, af.GetAndStoreTokens(http), error), 400);
        }).RequireRateLimiting(AuthEndpoints.RateLimitPolicy).AllowAnonymous().DisableAntiforgery(); // validated explicitly above
    }

    private static string Form(string token, InvitationPreview p, AntiforgeryTokenSet af, string? error) => $"""
        <div class='badge'>Invitation</div>
        <h1>Join {E(p.OrganisationName)} on CREO SPACE</h1>
        <p class='muted'>You'll sign in as <b>{E(p.Email)}</b>.</p>
        {(error is null ? "" : $"<p class='error' role='alert'>{E(error)}</p>")}
        <form method='post' action='/accept-invite' autocomplete='on'>
          <input type='hidden' name='{E(af.FormFieldName)}' value='{E(af.RequestToken!)}'>
          <input type='hidden' name='token' value='{E(token)}'>
          <input type='email' name='username' value='{E(p.Email)}' autocomplete='username' hidden>
          {(p.HasAccount
            ? "<p class='muted'>You already have a CREO SPACE login. Enter its password to add this workspace.</p>"
            : $"<label>Your name<input name='name' value='{E(p.DisplayName)}' required maxlength='100'></label>")}
          <label>{(p.HasAccount ? "Password" : "Choose a password")}<input type='password' name='password' required minlength='10' autocomplete='{(p.HasAccount ? "current-password" : "new-password")}'></label>
          {(p.HasAccount ? "" : "<label>Confirm password<input type='password' name='confirm' required minlength='10' autocomplete='new-password'></label><p class='hint'>At least 10 characters, with upper and lower case letters and a number.</p>")}
          <button type='submit'>Join workspace</button>
        </form>
        """;

}
