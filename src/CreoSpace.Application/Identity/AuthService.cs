using System.Text.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CreoSpace.Application.Common;
using CreoSpace.Application.Organisations;
using CreoSpace.Data;
using CreoSpace.Domain.Common;
using CreoSpace.Domain.Identity;
using CreoSpace.Domain.Organisations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CreoSpace.Application.Identity;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "creospace";
    public string Audience { get; set; } = "creospace-apps";
    /// <summary>At least 32 bytes. Supply via environment variable Jwt__SigningKey; never commit it.</summary>
    public string SigningKey { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;
}

public static class CreoClaims
{
    public const string Organisation = "org";
    public const string Member = "mid";
    public const string Tier = "tier";
}

public sealed record AuthResult(string AccessToken, DateTime AccessTokenExpiresUtc, string RefreshToken, Guid OrganisationId, Guid MemberId, AccountTier Tier, string DisplayName);
public sealed record RegisterOrganisationRequest(string OrganisationName, string DisplayName, string Email, string Password, string? TimeZoneId);
public sealed record LoginRequest(string Email, string Password, Guid? OrganisationId, string? DeviceName);
/// <summary>
/// Invite a teammate. <paramref name="Role"/> decides both tier and board: Production, Post-production or Both (tier 3),
/// Manager (tier 2) or Owner (tier 1). Tier 3 invitations must say which board(s) they work on.
/// </summary>
public sealed record InviteRequest(string Email, string DisplayName, AccountTier Tier = AccountTier.Creative, Guid? DepartmentId = null, bool SendEmail = true, TeamRole? Role = null);

/// <summary>The accept link is returned once, to the inviter, so it can be shared another way (WhatsApp, chat). Only its hash is stored.</summary>
public sealed record InviteResult(Guid InvitationId, string Email, string Link, DateTime ExpiresAtUtc, bool Emailed);
public sealed record InvitationPreview(string OrganisationName, string DisplayName, string Email, bool HasAccount);
public sealed record AcceptInvitationRequest(string Token, string Password, string? DisplayName);
/// <summary>Either a session, or (when two-step sign-in is on) a short-lived challenge to complete with a code.</summary>
public sealed record SignInOutcome(AuthResult? Session, string? MfaToken);
public sealed record MfaChallenge(bool MfaRequired, string MfaToken);
public sealed record MfaStatus(bool Enabled, int RecoveryCodesLeft);
public sealed record MfaSetup(string SharedKey, string OtpAuthUri);
public sealed record WorkspaceSummary(Guid OrganisationId, string Name, AccountTier Tier);

public sealed class AuthService(
    AppDbContext db,
    UserManager<AppUser> users,
    OrganisationSeeder seeder,
    IOptions<JwtOptions> jwtOptions,
    IEmailSender email,
    AccessGuard guard,
    TimeProvider clock)
{
    private readonly JwtOptions _jwt = jwtOptions.Value;

    public async Task<AuthResult> RegisterOrganisationAsync(RegisterOrganisationRequest r, CancellationToken ct, string? publicUrlBase = null)
    {
        if (string.IsNullOrWhiteSpace(r.OrganisationName)) throw new ValidationException("Organisation name is required.");
        if (string.IsNullOrWhiteSpace(r.DisplayName)) throw new ValidationException("Your name is required.");

        var user = await users.FindByEmailAsync(r.Email);
        if (user is null)
        {
            user = new AppUser { UserName = r.Email, Email = r.Email, DisplayName = r.DisplayName.Trim(), CreatedAtUtc = Now };
            var created = await users.CreateAsync(user, r.Password);
            if (!created.Succeeded) throw new ValidationException(string.Join(" ", created.Errors.Select(e => e.Description)));
            if (!string.IsNullOrEmpty(publicUrlBase)) await SendConfirmationAsync(user, publicUrlBase, ct);
        }
        else if (!await users.CheckPasswordAsync(user, r.Password))
        {
            // Existing login creating a second workspace must prove ownership of the account.
            throw new ValidationException("An account with this email already exists. Sign in with its password to create another workspace.");
        }

        var slug = await UniqueSlugAsync(r.OrganisationName, ct);
        Member owner = null!;
        // Retrying execution strategy: the whole unit (org + owner + seed data) is retried together.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var org = new Organisation
            {
                Name = r.OrganisationName.Trim(),
                Slug = slug,
                TimeZoneId = string.IsNullOrWhiteSpace(r.TimeZoneId) ? "Asia/Kolkata" : r.TimeZoneId,
            };
            db.Organisations.Add(org);
            db.Actor.SetSystem(org.Id);

            owner = new Member
            {
                OrganisationId = org.Id,
                UserId = user.Id,
                DisplayName = r.DisplayName.Trim(),
                Email = r.Email,
                Tier = AccountTier.Owner,
                WorkArea = WorkArea.Management,
                EmployeeCode = "EMP-001",
            };
            db.Members.Add(owner);
            await db.SaveChangesAsync(ct);
            await seeder.SeedAsync(org.Id, ct);
            await tx.CommitAsync(ct);
        });

        user = await users.FindByIdAsync(user.Id.ToString()) ?? user;
        return await IssueAsync(user, owner, null, ct);
    }

    public async Task<SignInOutcome> LoginAsync(LoginRequest r, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(r.Email);
        if (user is null) throw new ValidationException("Invalid email or password.");
        if (await users.IsLockedOutAsync(user)) throw new ValidationException("Account temporarily locked after repeated failed sign-ins. Try again later.");

        if (!await users.CheckPasswordAsync(user, r.Password))
        {
            await users.AccessFailedAsync(user);
            throw new ValidationException("Invalid email or password.");
        }
        await users.ResetAccessFailedCountAsync(user);

        var member = await ResolveMembershipAsync(user, r.OrganisationId ?? user.LastOrganisationId, ct);
        if (user.TwoFactorEnabled) return new SignInOutcome(null, SignChallenge(user, member.OrganisationId, r.DeviceName));
        return new SignInOutcome(await IssueAsync(user, member, r.DeviceName, ct), null);
    }

    // ---------------------------------------------------------------- Two-step sign-in (TOTP authenticator app)
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);
    private byte[] ChallengeKey => SHA256.HashData(Encoding.UTF8.GetBytes("mfa-challenge:" + _jwt.SigningKey));

    private sealed record Challenge(Guid U, Guid O, string? D, long X, string S);

    /// <summary>Signed, 5-minute proof that the password step passed. Tied to the user's security stamp, so a password change voids it.</summary>
    private string SignChallenge(AppUser user, Guid orgId, string? device)
    {
        var body = Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(new Challenge(user.Id, orgId, device,
            clock.GetUtcNow().Add(ChallengeLifetime).ToUnixTimeSeconds(), user.SecurityStamp ?? "")));
        return body + "." + Base64UrlEncoder.Encode(HMACSHA256.HashData(ChallengeKey, Encoding.ASCII.GetBytes(body)));
    }

    public async Task<AuthResult> CompleteMfaLoginAsync(string mfaToken, string code, CancellationToken ct)
    {
        const string Expired = "That sign-in attempt expired. Enter your password again.";
        var parts = mfaToken?.Split('.');
        if (parts is not { Length: 2 }) throw new ValidationException(Expired);
        byte[] sig;
        try { sig = Base64UrlEncoder.DecodeBytes(parts[1]); } catch (FormatException) { throw new ValidationException(Expired); }
        if (!CryptographicOperations.FixedTimeEquals(sig, HMACSHA256.HashData(ChallengeKey, Encoding.ASCII.GetBytes(parts[0])))) throw new ValidationException(Expired);
        var c = JsonSerializer.Deserialize<Challenge>(Base64UrlEncoder.DecodeBytes(parts[0]))!;
        if (clock.GetUtcNow().ToUnixTimeSeconds() > c.X) throw new ValidationException(Expired);

        var user = await users.FindByIdAsync(c.U.ToString()) ?? throw new ValidationException(Expired);
        if (user.SecurityStamp != c.S || !user.TwoFactorEnabled) throw new ValidationException(Expired);
        if (await users.IsLockedOutAsync(user)) throw new ValidationException("Account temporarily locked after repeated failed sign-ins. Try again later.");
        if (!await VerifySecondFactorAsync(user, code))
        {
            await users.AccessFailedAsync(user);
            throw new ValidationException("That code isn't right. Check the time on your phone and try the newest code.");
        }
        await users.ResetAccessFailedCountAsync(user);
        var member = await ResolveMembershipAsync(user, c.O, ct);
        return await IssueAsync(user, member, c.D, ct);
    }

    /// <summary>Accepts a 6-digit authenticator code or a one-time recovery code.</summary>
    private async Task<bool> VerifySecondFactorAsync(AppUser user, string code)
    {
        var clean = (code ?? "").Replace(" ", "").Replace("-", "").Trim();
        if (clean.Length == 6 && clean.All(char.IsAsciiDigit))
            return await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, clean);
        if (clean.Length != 10) return false;
        var recovery = (clean[..5] + "-" + clean[5..]).ToUpperInvariant(); // codes are issued as XXXXX-XXXXX
        return (await users.RedeemTwoFactorRecoveryCodeAsync(user, recovery)).Succeeded
            || (await users.RedeemTwoFactorRecoveryCodeAsync(user, recovery.ToLowerInvariant())).Succeeded;
    }

    private async Task<AppUser> CurrentUserAsync() =>
        await users.FindByIdAsync(db.Actor.UserId?.ToString() ?? "") ?? throw new ForbiddenException();

    public async Task<MfaStatus> MfaStatusAsync()
    {
        var user = await CurrentUserAsync();
        return new MfaStatus(user.TwoFactorEnabled, user.TwoFactorEnabled ? await users.CountRecoveryCodesAsync(user) : 0);
    }

    /// <summary>Creates (or, while not yet enabled, replaces) the authenticator key to scan.</summary>
    public async Task<MfaSetup> BeginMfaSetupAsync()
    {
        var user = await CurrentUserAsync();
        if (user.TwoFactorEnabled) throw new ConflictException("Two-step sign-in is already on. Turn it off first to move to a new phone.");
        await users.ResetAuthenticatorKeyAsync(user);
        var key = (await users.GetAuthenticatorKeyAsync(user))!;
        var label = Uri.EscapeDataString($"CREO SPACE:{user.Email}");
        return new MfaSetup(key, $"otpauth://totp/{label}?secret={key}&issuer=CREO%20SPACE&digits=6");
    }

    public async Task<IReadOnlyList<string>> EnableMfaAsync(string code)
    {
        var user = await CurrentUserAsync();
        if (await users.GetAuthenticatorKeyAsync(user) is null) throw new ValidationException("Start setup first.");
        var clean = (code ?? "").Replace(" ", "");
        if (!await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, clean))
            throw new ValidationException("That code isn't right. Enter the 6-digit code your authenticator app shows now.");
        await users.SetTwoFactorEnabledAsync(user, true);
        return (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))!.ToList();
    }

    public async Task DisableMfaAsync(string password)
    {
        var user = await CurrentUserAsync();
        if (!await users.CheckPasswordAsync(user, password)) throw new ValidationException("Password is incorrect.");
        await users.SetTwoFactorEnabledAsync(user, false);
        await users.ResetAuthenticatorKeyAsync(user);
    }

    public async Task<IReadOnlyList<string>> NewRecoveryCodesAsync(string password)
    {
        var user = await CurrentUserAsync();
        if (!user.TwoFactorEnabled) throw new ValidationException("Two-step sign-in is off.");
        if (!await users.CheckPasswordAsync(user, password)) throw new ValidationException("Password is incorrect.");
        return (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))!.ToList();
    }

    public async Task<IReadOnlyList<WorkspaceSummary>> WorkspacesAsync(Guid userId, CancellationToken ct) =>
        await db.Members.IgnoreQueryFilters()
            .Where(m => m.UserId == userId && m.IsActive && !m.IsDeleted)
            .Join(db.Organisations, m => m.OrganisationId, o => o.Id, (m, o) => new WorkspaceSummary(o.Id, o.Name, m.Tier))
            .ToListAsync(ct);

    public async Task<AuthResult> SwitchOrganisationAsync(Guid userId, Guid organisationId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new ForbiddenException();
        var member = await ResolveMembershipAsync(user, organisationId, ct, strict: true);
        return await IssueAsync(user, member, null, ct);
    }

    public async Task<AuthResult> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct)
                    ?? throw new ForbiddenException("Session expired. Please sign in again.");

        if (token.RevokedAtUtc is not null)
        {
            // Reuse of a rotated token: assume theft and revoke the whole family.
            await db.RefreshTokens.Where(t => t.FamilyId == token.FamilyId && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, Now), ct);
            throw new ForbiddenException("Session expired. Please sign in again.");
        }
        if (!token.IsActive(Now)) throw new ForbiddenException("Session expired. Please sign in again.");

        var user = await users.FindByIdAsync(token.UserId.ToString()) ?? throw new ForbiddenException();
        var member = await ResolveMembershipAsync(user, token.OrganisationId, ct, strict: true);
        var result = await IssueAsync(user, member, token.DeviceName, ct, token.FamilyId);
        token.RevokedAtUtc = Now;
        token.ReplacedByHash = Hash(result.RefreshToken);
        await db.SaveChangesAsync(ct);
        return result;
    }

    public async Task LogoutAsync(string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        await db.RefreshTokens.Where(t => t.TokenHash == hash && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, Now), ct);
    }

    /// <summary>Owner / Manager invites a teammate. Managers cannot grant Owner (§5).</summary>
    public async Task<InviteResult> InviteAsync(InviteRequest r, string acceptUrlBase, CancellationToken ct)
    {
        guard.Require(Permission.ManageMembers);
        var (tier, area) = r.Role is { } role ? TeamRoles.Resolve(role)
            : r.Tier == AccountTier.Creative ? throw new ValidationException("Choose their role: Production, Post-production or both.")
            : (r.Tier, WorkArea.Management);
        // Managers invite Creatives (tier 3); only Owners invite Managers and Owners.
        if (tier != AccountTier.Creative) guard.Require(Permission.AssignAdministrativeTier);
        if (string.IsNullOrWhiteSpace(r.DisplayName)) throw new ValidationException("Name is required.");
        var emailNorm = r.Email.Trim().ToLowerInvariant();
        if (!System.Net.Mail.MailAddress.TryCreate(emailNorm, out _)) throw new ValidationException("Enter a valid email address. It becomes their sign-in.");
        if (await db.Members.AnyAsync(m => m.Email.ToLower() == emailNorm, ct))
            throw new ConflictException("This person is already a member of the workspace.");

        // Re-inviting the same address replaces any earlier pending invitation (its link stops working).
        foreach (var old in await db.Invitations.Where(i => i.Email == emailNorm && i.AcceptedAtUtc == null).ToListAsync(ct))
            db.Invitations.Remove(old);

        var raw = NewToken();
        var invite = new Invitation
        {
            Email = emailNorm,
            DisplayName = r.DisplayName.Trim(),
            Tier = tier,
            WorkArea = area,
            DepartmentId = r.DepartmentId,
            TokenHash = Hash(raw),
            ExpiresAtUtc = Now.AddDays(7),
            InvitedByMemberId = guard.MemberId,
        };
        db.Invitations.Add(invite);
        await db.SaveChangesAsync(ct);

        var link = AcceptLink(acceptUrlBase, raw);
        if (r.SendEmail) await SendInviteEmailAsync(emailNorm, invite.DisplayName, link, ct);
        return new InviteResult(invite.Id, emailNorm, link, invite.ExpiresAtUtc, r.SendEmail);
    }

    /// <summary>
    /// Issues a fresh link for a pending invitation (for sharing outside email). The previous link stops working,
    /// because only one token hash is kept per invitation. Optionally re-sends the email with the new link.
    /// </summary>
    public async Task<InviteResult> RenewInviteLinkAsync(Guid invitationId, bool sendEmail, string acceptUrlBase, CancellationToken ct)
    {
        guard.Require(Permission.ManageMembers);
        var invite = await db.Invitations.FirstOrDefaultAsync(i => i.Id == invitationId && i.AcceptedAtUtc == null, ct)
                     ?? throw new NotFoundException("Invitation", invitationId);
        if (invite.Tier != AccountTier.Creative) guard.Require(Permission.AssignAdministrativeTier);
        var raw = NewToken();
        invite.TokenHash = Hash(raw);
        invite.ExpiresAtUtc = Now.AddDays(7);
        await db.SaveChangesAsync(ct);
        var link = AcceptLink(acceptUrlBase, raw);
        if (sendEmail) await SendInviteEmailAsync(invite.Email, invite.DisplayName, link, ct);
        return new InviteResult(invite.Id, invite.Email, link, invite.ExpiresAtUtc, sendEmail);
    }

    private static string AcceptLink(string baseUrl, string raw) => $"{baseUrl.TrimEnd('/')}/accept-invite?token={Uri.EscapeDataString(raw)}";

    private Task SendInviteEmailAsync(string to, string name, string link, CancellationToken ct) =>
        email.SendAsync(to, "You're invited to CREO SPACE",
            $"<p>Hi {System.Net.WebUtility.HtmlEncode(name)},</p><p>You have been invited to join a CREO SPACE workspace.</p><p><a href=\"{link}\">Accept invitation</a> (valid for 7 days).</p>", ct);

    /// <summary>What an invite link is for, shown before the person sets a password. Null when the link is invalid or used.</summary>
    public async Task<InvitationPreview?> PreviewInvitationAsync(string token, CancellationToken ct)
    {
        var hash = Hash(token);
        var invite = await db.Invitations.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(i => i.TokenHash == hash && !i.IsDeleted && i.AcceptedAtUtc == null && i.ExpiresAtUtc > Now, ct);
        if (invite is null) return null;
        var org = await db.Organisations.IgnoreQueryFilters().AsNoTracking().Where(o => o.Id == invite.OrganisationId).Select(o => o.Name).FirstAsync(ct);
        return new InvitationPreview(org, invite.DisplayName, invite.Email, await users.FindByEmailAsync(invite.Email) is not null);
    }

    public async Task<SignInOutcome> AcceptInvitationAsync(AcceptInvitationRequest r, CancellationToken ct)
    {
        var hash = Hash(r.Token);
        var invite = await db.Invitations.IgnoreQueryFilters()
                         .FirstOrDefaultAsync(i => i.TokenHash == hash && !i.IsDeleted, ct)
                     ?? throw new ValidationException("This invitation link is invalid.");
        if (invite.AcceptedAtUtc is not null || invite.ExpiresAtUtc < Now)
            throw new ValidationException("This invitation has expired or was already used.");

        db.Actor.SetSystem(invite.OrganisationId);
        var user = await users.FindByEmailAsync(invite.Email);
        if (user is null)
        {
            user = new AppUser
            {
                UserName = invite.Email, Email = invite.Email, EmailConfirmed = true,
                DisplayName = r.DisplayName?.Trim() is { Length: > 0 } n ? n : invite.DisplayName, CreatedAtUtc = Now,
            };
            var created = await users.CreateAsync(user, r.Password);
            if (!created.Succeeded) throw new ValidationException(string.Join(" ", created.Errors.Select(e => e.Description)));
        }
        else if (!await users.CheckPasswordAsync(user, r.Password))
        {
            throw new ValidationException("You already have a CREO SPACE login. Enter its password to join this workspace.");
        }

        var count = await db.Members.CountAsync(ct);
        var member = new Member
        {
            UserId = user.Id,
            DisplayName = user.DisplayName,
            Email = invite.Email,
            Tier = invite.Tier,
            WorkArea = invite.Tier == AccountTier.Creative ? invite.WorkArea : WorkArea.Management,
            DepartmentId = invite.DepartmentId,
            EmployeeCode = $"EMP-{count + 1:000}",
        };
        db.Members.Add(member);
        invite.AcceptedAtUtc = Now;
        await db.SaveChangesAsync(ct);
        // A password alone never opens a session for someone who has two-step sign-in on.
        if (user.TwoFactorEnabled) return new SignInOutcome(null, SignChallenge(user, member.OrganisationId, null));
        return new SignInOutcome(await IssueAsync(user, member, null, ct), null);
    }

    public async Task RequestPasswordResetAsync(string emailAddress, string resetUrlBase, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(emailAddress);
        if (user is null) return; // do not reveal whether an account exists
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var link = $"{resetUrlBase.TrimEnd('/')}/reset-password?email={Uri.EscapeDataString(emailAddress)}&token={Uri.EscapeDataString(token)}";
        await email.SendAsync(emailAddress, "Reset your CREO SPACE password", $"<p><a href=\"{link}\">Reset password</a></p>", ct);
    }

    /// <summary>Changes the password and signs out every other session (this device keeps its refresh token).</summary>
    public async Task ChangePasswordAsync(string current, string next, string? keepRefreshToken, CancellationToken ct)
    {
        var user = await CurrentUserAsync();
        var result = await users.ChangePasswordAsync(user, current, next);
        if (!result.Succeeded)
            throw new ValidationException(result.Errors.Any(e => e.Code == "PasswordMismatch") ? "Current password is incorrect." : string.Join(" ", result.Errors.Select(e => e.Description)));
        var keep = keepRefreshToken is null ? null : Hash(keepRefreshToken);
        await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAtUtc == null && t.TokenHash != keep)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, Now), ct);
    }

    // ---------------------------------------------------------------- Email confirmation (self-registered owners)
    private async Task SendConfirmationAsync(AppUser user, string publicUrlBase, CancellationToken ct)
    {
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        var link = $"{publicUrlBase.TrimEnd('/')}/confirm-email?uid={user.Id}&token={Uri.EscapeDataString(token)}";
        await email.SendAsync(user.Email!, "Confirm your email for CREO SPACE",
            $"<p>Hi {System.Net.WebUtility.HtmlEncode(user.DisplayName)},</p><p>Confirm this is your email address so you can recover your account if you forget your password.</p><p><a href=\"{link}\">Confirm email</a></p>", ct);
    }

    public async Task ResendConfirmationAsync(string publicUrlBase, CancellationToken ct)
    {
        var user = await CurrentUserAsync();
        if (user.EmailConfirmed) return;
        await SendConfirmationAsync(user, publicUrlBase, ct);
    }

    public async Task<bool> ConfirmEmailAsync(Guid userId, string token, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null) return false;
        if (user.EmailConfirmed) return true;
        return (await users.ConfirmEmailAsync(user, token)).Succeeded;
    }

    public async Task ResetPasswordAsync(string emailAddress, string token, string newPassword, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(emailAddress) ?? throw new ValidationException("Invalid reset link.");
        var result = await users.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded) throw new ValidationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        // Sign out everywhere after a reset.
        await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, Now), ct);
    }

    private async Task<Member> ResolveMembershipAsync(AppUser user, Guid? preferredOrg, CancellationToken ct, bool strict = false)
    {
        var memberships = db.Members.IgnoreQueryFilters()
            .Where(m => m.UserId == user.Id && m.IsActive && !m.IsDeleted);
        Member? member = null;
        if (preferredOrg is { } org) member = await memberships.FirstOrDefaultAsync(m => m.OrganisationId == org, ct);
        if (member is null && strict) throw new ForbiddenException("You are not an active member of that workspace.");
        member ??= await memberships.OrderBy(m => m.CreatedAtUtc).FirstOrDefaultAsync(ct);
        return member ?? throw new ForbiddenException("Your account is not active in any workspace.");
    }

    private async Task<AuthResult> IssueAsync(AppUser user, Member member, string? device, CancellationToken ct, string? familyId = null)
    {
        if (Encoding.UTF8.GetByteCount(_jwt.SigningKey) < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes.");

        var expires = Now.AddMinutes(_jwt.AccessTokenMinutes);
        var handler = new JsonWebTokenHandler();
        var access = handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            Expires = expires,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Name, member.DisplayName),
                new Claim(JwtRegisteredClaimNames.Email, user.Email ?? ""),
                new Claim(CreoClaims.Organisation, member.OrganisationId.ToString()),
                new Claim(CreoClaims.Member, member.Id.ToString()),
                new Claim(CreoClaims.Tier, ((int)member.Tier).ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            ]),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.SigningKey)), SecurityAlgorithms.HmacSha256),
        });

        var refresh = NewToken();
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            OrganisationId = member.OrganisationId,
            TokenHash = Hash(refresh),
            FamilyId = familyId ?? Guid.NewGuid().ToString("N"),
            CreatedAtUtc = Now,
            ExpiresAtUtc = Now.AddDays(_jwt.RefreshTokenDays),
            DeviceName = device,
        });

        if (user.LastOrganisationId != member.OrganisationId)
        {
            user.LastOrganisationId = member.OrganisationId;
            await users.UpdateAsync(user);
        }
        await db.SaveChangesAsync(ct);
        return new AuthResult(access, expires, refresh, member.OrganisationId, member.Id, member.Tier, member.DisplayName);
    }

    private async Task<string> UniqueSlugAsync(string name, CancellationToken ct)
    {
        var baseSlug = new string(name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (baseSlug.Length == 0) baseSlug = "workspace";
        if (baseSlug.Length > 60) baseSlug = baseSlug[..60];
        var slug = baseSlug;
        for (var i = 2; await db.Organisations.IgnoreQueryFilters().AnyAsync(o => o.Slug == slug, ct); i++) slug = $"{baseSlug}-{i}";
        return slug;
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static string NewToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(48));
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
