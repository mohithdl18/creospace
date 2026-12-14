using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CreoSpace.UI.Services;

/// <summary>Where tokens live. MAUI uses platform secure storage (Keychain / Keystore / DPAPI).</summary>
public interface ITokenStore
{
    Task<StoredTokens?> LoadAsync();
    Task SaveAsync(StoredTokens tokens);
    Task ClearAsync();
}

public sealed record StoredTokens(string AccessToken, DateTime AccessTokenExpiresUtc, string RefreshToken);

public sealed record AuthResponse(string AccessToken, DateTime AccessTokenExpiresUtc, string RefreshToken, Guid OrganisationId, Guid MemberId, string Tier, string DisplayName);

public sealed class ApiOptions
{
    public string BaseUrl { get; set; } = "http://localhost:5199";
}

/// <summary>
/// Holds the signed-in session and talks to the REST auth endpoints. Access tokens are refreshed
/// transparently a minute before expiry; a failed refresh signs the user out.
/// </summary>
public sealed class AuthSession(HttpClient http, ITokenStore store)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private StoredTokens? _tokens;
    private bool _loaded;

    public event Action? Changed;

    public bool IsSignedIn => _tokens is not null;

    /// <summary>Set after a correct password when two-step sign-in is on; cleared once the code is accepted.</summary>
    public string? PendingMfaToken { get; private set; }

    public Task<string?> VerifyMfaAsync(string code) =>
        PostAuthAsync("/api/auth/login/mfa", new { mfaToken = PendingMfaToken, code = code.Trim() });

    public void CancelMfa() { PendingMfaToken = null; Changed?.Invoke(); }

    /// <summary>Always "sent" from the user's point of view, so it can't be used to discover accounts.</summary>
    public async Task<string?> ForgotPasswordAsync(string email)
    {
        try
        {
            var res = await http.PostAsJsonAsync("/api/auth/forgot-password", new { email }, Json);
            return res.StatusCode == HttpStatusCode.TooManyRequests ? "Too many attempts. Please wait a minute and try again." : null;
        }
        catch (HttpRequestException) { return "Can't reach the CREO SPACE server. Check your connection."; }
    }

    // ---- Account & security (signed in)
    public sealed record MfaStatusDto(bool Enabled, int RecoveryCodesLeft);
    public sealed record MfaSetupDto(string SharedKey, string OtpAuthUri);
    private sealed record CodesDto(List<string> RecoveryCodes);

    public Task<(MfaStatusDto? Value, string? Error)> MfaStatusAsync() => SendAsync<MfaStatusDto>(HttpMethod.Get, "/api/auth/mfa", null);
    public Task<(MfaSetupDto? Value, string? Error)> BeginMfaSetupAsync() => SendAsync<MfaSetupDto>(HttpMethod.Post, "/api/auth/mfa/setup", null);
    public async Task<(List<string>? Codes, string? Error)> EnableMfaAsync(string code) { var (v, e) = await SendAsync<CodesDto>(HttpMethod.Post, "/api/auth/mfa/enable", new { code }); return (v?.RecoveryCodes, e); }
    public async Task<(List<string>? Codes, string? Error)> NewRecoveryCodesAsync(string password) { var (v, e) = await SendAsync<CodesDto>(HttpMethod.Post, "/api/auth/mfa/recovery-codes", new { password }); return (v?.RecoveryCodes, e); }
    public async Task<string?> DisableMfaAsync(string password) => (await SendAsync<object>(HttpMethod.Post, "/api/auth/mfa/disable", new { password })).Error;
    public async Task<string?> ResendConfirmationAsync() => (await SendAsync<object>(HttpMethod.Post, "/api/auth/confirm-email/resend", new { })).Error;
    public async Task<string?> ChangePasswordAsync(string current, string next) =>
        (await SendAsync<object>(HttpMethod.Post, "/api/auth/password", new { currentPassword = current, newPassword = next, refreshToken = _tokens?.RefreshToken })).Error;

    private async Task<(T? Value, string? Error)> SendAsync<T>(HttpMethod method, string path, object? body) where T : class
    {
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null) request.Content = JsonContent.Create(body, options: Json);
            if (await GetAccessTokenAsync() is { } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var res = await http.SendAsync(request);
            if (res.StatusCode == HttpStatusCode.Unauthorized) { await OnUnauthorizedAsync(); return (null, "Your session ended. Sign in again."); }
            if (!res.IsSuccessStatusCode) return (null, await ProblemAsync(res));
            if (res.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Accepted || typeof(T) == typeof(object)) return (null, null);
            return (await res.Content.ReadFromJsonAsync<T>(Json), null);
        }
        catch (HttpRequestException) { return (null, "Can't reach the CREO SPACE server. Check your connection."); }
    }

    private static async Task<string> ProblemAsync(HttpResponseMessage res)
    {
        if (res.StatusCode == HttpStatusCode.TooManyRequests) return "Too many attempts. Please wait a minute and try again.";
        try
        {
            var problem = await res.Content.ReadFromJsonAsync<JsonElement>(Json);
            return problem.TryGetProperty("title", out var t) && t.GetString() is { } s ? s : "Something went wrong.";
        }
        catch (JsonException) { return "Something went wrong."; }
    }

    /// <summary>
    /// The server rejected our access token (member deactivated, tier changed, token revoked). Try one refresh; if that
    /// fails too, sign out locally so the person sees the sign-in screen.
    /// </summary>
    public async Task OnUnauthorizedAsync()
    {
        await _refreshLock.WaitAsync();
        try
        {
            if (_tokens is null) return;
            var res = await http.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = _tokens.RefreshToken });
            if (res.IsSuccessStatusCode) { await AcceptAsync((await res.Content.ReadFromJsonAsync<AuthResponse>(Json))!); return; }
            _tokens = null;
            await store.ClearAsync();
            Changed?.Invoke();
        }
        catch (HttpRequestException) { /* offline: keep the session; the next call will try again */ }
        finally { _refreshLock.Release(); }
    }

    public async Task InitialiseAsync()
    {
        if (_loaded) return;
        _tokens = await store.LoadAsync();
        _loaded = true;
    }

    public Task<string?> LoginAsync(string email, string password) =>
        PostAuthAsync("/api/auth/login", new { email, password, deviceName = DeviceInfoName() });

    public Task<string?> RegisterAsync(string organisationName, string displayName, string email, string password) =>
        PostAuthAsync("/api/auth/register", new { organisationName, displayName, email, password, timeZoneId = TimeZoneInfo.Local.Id });

    public Task<string?> AcceptInvitationAsync(string token, string password, string? displayName) =>
        PostAuthAsync("/api/auth/accept-invite", new { token, password, displayName });

    public Task<string?> SwitchWorkspaceAsync(Guid organisationId) =>
        PostAuthAsync("/api/auth/switch", new { organisationId }, authenticated: true);

    public async Task LogoutAsync()
    {
        if (_tokens is { } t)
        {
            try { await http.PostAsJsonAsync("/api/auth/logout", new { refreshToken = t.RefreshToken }); }
            catch (HttpRequestException) { /* offline: local sign-out still happens */ }
        }
        _tokens = null;
        await store.ClearAsync();
        Changed?.Invoke();
    }

    /// <summary>Returns a valid access token, refreshing if needed; null when signed out.</summary>
    public async Task<string?> GetAccessTokenAsync()
    {
        await InitialiseAsync();
        if (_tokens is null) return null;
        if (_tokens.AccessTokenExpiresUtc > DateTime.UtcNow.AddMinutes(1)) return _tokens.AccessToken;

        await _refreshLock.WaitAsync();
        try
        {
            if (_tokens is null) return null;
            if (_tokens.AccessTokenExpiresUtc > DateTime.UtcNow.AddMinutes(1)) return _tokens.AccessToken;
            var res = await http.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = _tokens.RefreshToken });
            if (res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
            {
                _tokens = null;
                await store.ClearAsync();
                Changed?.Invoke();
                return null;
            }
            res.EnsureSuccessStatusCode();
            await AcceptAsync((await res.Content.ReadFromJsonAsync<AuthResponse>(Json))!);
            return _tokens!.AccessToken;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<string?> PostAuthAsync(string path, object body, bool authenticated = false)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: Json) };
            if (authenticated && await GetAccessTokenAsync() is { } token)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var res = await http.SendAsync(request);
            if (!res.IsSuccessStatusCode) return await ProblemAsync(res);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>(Json);
            if (json.TryGetProperty("mfaRequired", out var mfa) && mfa.GetBoolean())
            {
                PendingMfaToken = json.GetProperty("mfaToken").GetString();
                Changed?.Invoke();
                return null;
            }
            PendingMfaToken = null;
            await AcceptAsync(json.Deserialize<AuthResponse>(Json)!);
            return null;
        }
        catch (HttpRequestException)
        {
            return "Can't reach the CREO SPACE server. Check your connection.";
        }
    }

    private async Task AcceptAsync(AuthResponse r)
    {
        _tokens = new StoredTokens(r.AccessToken, r.AccessTokenExpiresUtc, r.RefreshToken);
        await store.SaveAsync(_tokens);
        Changed?.Invoke();
    }

    private static string DeviceInfoName() => $"{Environment.OSVersion.Platform} {Environment.MachineName}";
}

/// <summary>Adds the bearer token to GraphQL and file requests.</summary>
public sealed class AuthHeaderHandler(AuthSession session) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var token = await session.GetAccessTokenAsync();
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await base.SendAsync(request, ct);
        if (token is not null && response.StatusCode == HttpStatusCode.Unauthorized) await session.OnUnauthorizedAsync();
        return response;
    }
}

/// <summary>In-memory store for the development preview host.</summary>
public sealed class MemoryTokenStore : ITokenStore
{
    private StoredTokens? _tokens;
    public Task<StoredTokens?> LoadAsync() => Task.FromResult(_tokens);
    public Task SaveAsync(StoredTokens tokens) { _tokens = tokens; return Task.CompletedTask; }
    public Task ClearAsync() { _tokens = null; return Task.CompletedTask; }
}
