using Npgsql;
using Testcontainers.PostgreSql;

namespace CreoSpace.Tests.Integration;

/// <summary>
/// Finds a PostgreSQL server for the integration tests, in this order:
///   1. CREO_TEST_DB environment variable (a server connection string without Database=). CI uses this.
///   2. A local PostgreSQL that accepts postgres / postgres.
///   3. A throwaway PostgreSQL in Docker (Docker Desktop must be running). Started once per test run, removed afterwards.
/// Each test class then creates and drops its own database on that server.
/// </summary>
public static class TestDatabase
{
    private static readonly Lazy<Task<string>> Server = new(ResolveAsync);
    private static PostgreSqlContainer? _container;

    public static Task<string> GetServerAsync() => Server.Value;

    private static async Task<string> ResolveAsync()
    {
        if (Environment.GetEnvironmentVariable("CREO_TEST_DB") is { Length: > 0 } configured) return configured;

        const string local = "Host=localhost;Username=postgres;Password=postgres;Timeout=3";
        try
        {
            await using var conn = new NpgsqlConnection(local + ";Database=postgres");
            await conn.OpenAsync();
            return local;
        }
        catch (Exception) { /* not there, or a different password: use Docker instead */ }

        try
        {
            _container = new PostgreSqlBuilder()
                .WithImage("postgres:16-alpine")
                .WithUsername("postgres").WithPassword("postgres")
                .Build();
            await _container.StartAsync();
            var b = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = null };
            return b.ConnectionString;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "The integration tests need PostgreSQL. Either start Docker Desktop (the tests then run their own temporary database), " +
                "or set CREO_TEST_DB to your server, e.g. in PowerShell:  $env:CREO_TEST_DB = \"Host=localhost;Username=postgres;Password=YOUR_PASSWORD\"", ex);
        }
    }
}
