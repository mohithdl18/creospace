using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CreoSpace.Application.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CreoSpace.Tests.Integration;

/// <summary>
/// Boots the real API against a throwaway PostgreSQL database (no mocks for data access).
/// Where the server comes from: see <see cref="TestDatabase"/> (CREO_TEST_DB, local postgres/postgres, or Docker).
/// </summary>
public sealed class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _database = $"creospace_test_{Guid.NewGuid():N}";
    private string _server = null!;
    public CapturingEmailSender Email { get; } = new();

    private string ConnectionString => $"{_server};Database={_database}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", ConnectionString);
        builder.UseSetting("Jwt:SigningKey", "test-signing-key-0123456789-abcdefghijklmnop");
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Jobs:Enabled", "false");
        builder.UseSetting("RateLimits:AuthPerMinute", "1000");
        builder.UseSetting("Storage:RootPath", Path.Combine(Path.GetTempPath(), _database));
        builder.ConfigureTestServices(s => s.AddSingleton<IEmailSender>(Email));
    }

    public async Task InitializeAsync() => _server = await TestDatabase.GetServerAsync();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection($"{_server};Database=postgres");
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<Session> RegisterAsync(string org, string name, string email)
    {
        var res = await CreateClient().PostAsJsonAsync("/api/auth/register", new { organisationName = org, displayName = name, email, password = "Passw0rd!Long", timeZoneId = "Asia/Kolkata" });
        res.EnsureSuccessStatusCode();
        return new Session(this, await res.Content.ReadFromJsonAsync<JsonObject>() ?? throw new InvalidOperationException());
    }

    /// <summary>Invite via the real endpoint, read the token from the captured email, accept it.</summary>
    /// <summary>Invite and accept. Tier 3 people need a role; it defaults to Both (Production + Post-production).</summary>
    public async Task<Session> InviteAndAcceptAsync(Session inviter, string name, string email, string tier, string? role = null)
    {
        role ??= tier == "Creative" ? "Both" : null;
        var res = await inviter.Http.PostAsJsonAsync("/api/auth/invite", new { email, displayName = name, tier, departmentId = (Guid?)null, role });
        res.EnsureSuccessStatusCode();
        var body = Email.Sent.Last(m => m.To == email.ToLowerInvariant()).Body;
        var token = Uri.UnescapeDataString(Regex.Match(body, "token=([^\"]+)").Groups[1].Value);
        var accept = await CreateClient().PostAsJsonAsync("/api/auth/accept-invite", new { token, password = "Passw0rd!Long", displayName = name });
        accept.EnsureSuccessStatusCode();
        return new Session(this, await accept.Content.ReadFromJsonAsync<JsonObject>() ?? throw new InvalidOperationException());
    }
}

public sealed class Session
{
    public HttpClient Http { get; }
    public Guid MemberId { get; }
    public Guid OrganisationId { get; }
    public string AccessToken { get; }

    public Session(WebApplicationFactory<Program> factory, JsonObject auth)
    {
        AccessToken = auth["accessToken"]!.GetValue<string>();
        MemberId = auth["memberId"]!.GetValue<Guid>();
        OrganisationId = auth["organisationId"]!.GetValue<Guid>();
        Http = factory.CreateClient();
        Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
    }

    /// <summary>Runs a GraphQL operation and returns `data`; fails the test if there are errors.</summary>
    public async Task<JsonNode> Gql(string query, object? variables = null)
    {
        var (data, errors) = await GqlRaw(query, variables);
        if (errors is not null) throw new Xunit.Sdk.XunitException($"GraphQL errors: {errors.ToJsonString()}");
        return data!;
    }

    /// <summary>Runs an operation that must fail and returns the first error code.</summary>
    public async Task<string> GqlError(string query, object? variables = null)
    {
        var (_, errors) = await GqlRaw(query, variables);
        Assert.NotNull(errors);
        return errors![0]!["extensions"]?["code"]?.GetValue<string>() ?? errors[0]!["message"]!.GetValue<string>();
    }

    public async Task<(JsonNode? Data, JsonArray? Errors)> GqlRaw(string query, object? variables = null)
    {
        var res = await Http.PostAsJsonAsync("/graphql", new { query, variables });
        var json = JsonNode.Parse(await res.Content.ReadAsStringAsync()) ?? throw new InvalidOperationException("Empty GraphQL response");
        return (json["data"], json["errors"] as JsonArray);
    }
}

public sealed class CapturingEmailSender : IEmailSender
{
    public List<(string To, string Subject, string Body)> Sent { get; } = [];

    public Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct)
    {
        lock (Sent) Sent.Add((to, subject, htmlBody));
        return Task.CompletedTask;
    }
}

internal static class JsonExt
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
