using ErrorCodes = CreoSpace.Domain.Common.ErrorCodes;
using System.Security.Claims;
using CreoSpace.Application.Identity;
using CreoSpace.Domain.Common;
using Microsoft.IdentityModel.JsonWebTokens;

namespace CreoSpace.Api.Endpoints;

public sealed record RefreshRequest(string RefreshToken);
public sealed record SwitchRequest(Guid OrganisationId);
public sealed record ForgotPasswordRequest(string Email);
public sealed record MfaLoginRequest(string MfaToken, string Code);
public sealed record MfaCodeRequest(string Code);
public sealed record PasswordRequest(string Password);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword, string? RefreshToken);
public sealed record ResetPasswordRequest(string Email, string Token, string NewPassword);

/// <summary>Authentication uses plain REST (token exchange is not a good fit for GraphQL). Everything else is GraphQL.</summary>
public static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app, IConfiguration config)
    {
        var publicUrl = config["App:PublicUrl"] ?? "creospace://";
        var auth = app.MapGroup("/api/auth").RequireRateLimiting(RateLimitPolicy);

        auth.MapPost("/register", (RegisterOrganisationRequest r, AuthService s, CancellationToken ct) => s.RegisterOrganisationAsync(r, ct, publicUrl));
        auth.MapPost("/login", async (LoginRequest r, AuthService s, CancellationToken ct) => Outcome(await s.LoginAsync(r, ct)));
        auth.MapPost("/login/mfa", (MfaLoginRequest r, AuthService s, CancellationToken ct) => s.CompleteMfaLoginAsync(r.MfaToken, r.Code, ct));
        auth.MapPost("/refresh", (RefreshRequest r, AuthService s, CancellationToken ct) => s.RefreshAsync(r.RefreshToken, ct));
        auth.MapPost("/logout", async (RefreshRequest r, AuthService s, CancellationToken ct) => { await s.LogoutAsync(r.RefreshToken, ct); return Results.NoContent(); });
        auth.MapPost("/accept-invite", async (AcceptInvitationRequest r, AuthService s, CancellationToken ct) => Outcome(await s.AcceptInvitationAsync(r, ct)));
        auth.MapPost("/forgot-password", async (ForgotPasswordRequest r, AuthService s, CancellationToken ct) =>
        {
            await s.RequestPasswordResetAsync(r.Email, publicUrl, ct);
            return Results.Accepted(); // same response whether or not the email exists
        });
        auth.MapPost("/reset-password", async (ResetPasswordRequest r, AuthService s, CancellationToken ct) =>
        {
            await s.ResetPasswordAsync(r.Email, r.Token, r.NewPassword, ct);
            return Results.NoContent();
        });

        var signedIn = auth.MapGroup("").RequireAuthorization();
        signedIn.MapPost("/switch", (SwitchRequest r, ClaimsPrincipal user, AuthService s, CancellationToken ct) => s.SwitchOrganisationAsync(UserId(user), r.OrganisationId, ct));
        signedIn.MapGet("/workspaces", (ClaimsPrincipal user, AuthService s, CancellationToken ct) => s.WorkspacesAsync(UserId(user), ct));
        signedIn.MapPost("/password", async (ChangePasswordRequest r, AuthService s, CancellationToken ct) =>
        {
            await s.ChangePasswordAsync(r.CurrentPassword, r.NewPassword, r.RefreshToken, ct);
            return Results.NoContent();
        });
        signedIn.MapPost("/confirm-email/resend", async (AuthService s, CancellationToken ct) => { await s.ResendConfirmationAsync(publicUrl, ct); return Results.Accepted(); });

        // Two-step sign-in management for the signed-in person.
        signedIn.MapGet("/mfa", (AuthService s) => s.MfaStatusAsync());
        signedIn.MapPost("/mfa/setup", (AuthService s) => s.BeginMfaSetupAsync());
        signedIn.MapPost("/mfa/enable", async (MfaCodeRequest r, AuthService s) => Results.Ok(new { recoveryCodes = await s.EnableMfaAsync(r.Code) }));
        signedIn.MapPost("/mfa/disable", async (PasswordRequest r, AuthService s) => { await s.DisableMfaAsync(r.Password); return Results.NoContent(); });
        signedIn.MapPost("/mfa/recovery-codes", async (PasswordRequest r, AuthService s) => Results.Ok(new { recoveryCodes = await s.NewRecoveryCodesAsync(r.Password) }));

        signedIn.MapPost("/invite", async (InviteRequest r, AuthService s, CancellationToken ct) =>
        {
            var result = await s.InviteAsync(r, publicUrl, ct);
            return Results.Ok(result);
        });
    }

    private static IResult Outcome(SignInOutcome o) =>
        o.Session is { } session ? Results.Ok(session) : Results.Ok(new MfaChallenge(true, o.MfaToken!));

    private static Guid UserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : throw new ForbiddenException();
}

/// <summary>Maps domain exceptions from REST endpoints to RFC 7807 problem responses.</summary>
public sealed class DomainExceptionHandler : Microsoft.AspNetCore.Diagnostics.IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        if (exception is not DomainException d) return false;
        var status = d.Code switch
        {
            ErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
            ErrorCodes.NotFound => StatusCodes.Status404NotFound,
            ErrorCodes.Conflict or ErrorCodes.ScheduleConflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };
        http.Response.StatusCode = status;
        await http.Response.WriteAsJsonAsync(new { title = d.Message, code = d.Code, status }, ct);
        return true;
    }
}
