using CreoSpace.Application.Identity;
using CreoSpace.Domain.Common;
using Microsoft.AspNetCore.Antiforgery;

namespace CreoSpace.Api.Endpoints;

/// <summary>Server-rendered password reset and email confirmation pages (links from emails open here).</summary>
public static class AccountPages
{
    private static string E(string? s) => ServerPage.E(s);

    public static void MapAccountPages(this IEndpointRouteBuilder app)
    {
        app.MapGet("/reset-password", (string? email, string? token, IAntiforgery af, HttpContext http) =>
            string.IsNullOrEmpty(email) || string.IsNullOrEmpty(token)
                ? ServerPage.Render("Link not valid", "<h1>This reset link isn't complete</h1><p class='muted'>Request a new one from the sign-in screen.</p>", 400)
                : ServerPage.Render("Reset password", ResetForm(email, token, af.GetAndStoreTokens(http), null)))
            .AllowAnonymous().RequireRateLimiting(AuthEndpoints.RateLimitPolicy);

        app.MapPost("/reset-password", async (HttpContext http, AuthService auth, IAntiforgery af, CancellationToken ct) =>
        {
            if (!await af.IsRequestValidAsync(http)) return ServerPage.Render("Expired", "<h1>This page expired</h1><p class='muted'>Open the reset link again.</p>", 400);
            var f = await http.Request.ReadFormAsync(ct);
            string email = f["email"].ToString(), token = f["token"].ToString(), password = f["password"].ToString();
            string? error = password != f["confirm"].ToString() ? "The passwords don't match." : null;
            if (error is null)
            {
                try
                {
                    await auth.ResetPasswordAsync(email, token, password, ct);
                    return ServerPage.Render("Password changed", $"<div class='badge'>Done</div><h1>Password changed</h1><p>Sign in to the CREO SPACE app as</p><p class='email'>{E(email)}</p><p class='muted'>You've been signed out on your other devices.</p>");
                }
                catch (DomainException ex) { error = ex.Message.Contains("token", StringComparison.OrdinalIgnoreCase) ? "This reset link has expired or was already used. Request a new one." : ex.Message; }
            }
            return ServerPage.Render("Reset password", ResetForm(email, token, af.GetAndStoreTokens(http), error), 400);
        }).AllowAnonymous().DisableAntiforgery().RequireRateLimiting(AuthEndpoints.RateLimitPolicy);

        app.MapGet("/confirm-email", async (Guid? uid, string? token, AuthService auth, CancellationToken ct) =>
            uid is { } id && !string.IsNullOrEmpty(token) && await auth.ConfirmEmailAsync(id, token, ct)
                ? ServerPage.Render("Email confirmed", "<div class='badge'>Confirmed</div><h1>Thanks, your email is confirmed</h1><p class='muted'>You can close this page and carry on in the app.</p>")
                : ServerPage.Render("Link not valid", "<h1>This confirmation link isn't valid</h1><p class='muted'>It may have expired. Send a new one from the banner in the app.</p>", 400))
            .AllowAnonymous().RequireRateLimiting(AuthEndpoints.RateLimitPolicy);
    }

    private static string ResetForm(string email, string token, AntiforgeryTokenSet af, string? error) => $"""
        <h1>Choose a new password</h1>
        <p class='muted'>For <b>{E(email)}</b></p>
        {(error is null ? "" : $"<p class='error' role='alert'>{E(error)}</p>")}
        <form method='post' action='/reset-password'>
          <input type='hidden' name='{E(af.FormFieldName)}' value='{E(af.RequestToken!)}'>
          <input type='hidden' name='email' value='{E(email)}'>
          <input type='hidden' name='token' value='{E(token)}'>
          <input type='email' name='username' value='{E(email)}' autocomplete='username' hidden>
          <label>New password<input type='password' name='password' required minlength='10' autocomplete='new-password'></label>
          <label>Confirm password<input type='password' name='confirm' required minlength='10' autocomplete='new-password'></label>
          <p class='hint'>At least 10 characters, with upper and lower case letters and a number.</p>
          <button type='submit'>Change password</button>
        </form>
        """;
}
