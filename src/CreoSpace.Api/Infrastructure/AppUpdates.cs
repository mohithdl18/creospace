using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CreoSpace.Api.Endpoints;
using Microsoft.Extensions.Options;

namespace CreoSpace.Api.Infrastructure;

public sealed class UpdateOptions
{
    /// <summary>Folder holding the current release: windows/ (Velopack feed + Setup.exe) and android/ (latest.json + APK).</summary>
    public string Path { get; set; } = "./storage/updates";
    /// <summary>owner/name of the GitHub repository the release workflow publishes to. Empty = no syncing.</summary>
    public string? GitHubRepo { get; set; }
    /// <summary>Read-only token, only needed for a private repository. Stays on the server.</summary>
    public string? GitHubToken { get; set; }
    public int CheckEveryMinutes { get; set; } = 10;
}

/// <summary>What the Android app reads to decide whether to offer an update. Written by the release workflow.</summary>
public sealed record AndroidRelease(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("versionCode")] int VersionCode,
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("notes")] string? Notes);

/// <summary>
/// Serves app updates and the public download page. Files come only from the update folder, by exact name and
/// with a fixed set of extensions, so nothing else on the server can be fetched this way.
/// </summary>
public static class AppUpdateEndpoints
{
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".json"] = "application/json",
        [".nupkg"] = "application/octet-stream",
        [".exe"] = "application/vnd.microsoft.portable-executable",
        [".apk"] = "application/vnd.android.package-archive",
        [".zip"] = "application/zip",
    };

    public static void MapAppUpdates(this IEndpointRouteBuilder app)
    {
        app.MapGet("/updates/{platform}/{file}", (string platform, string file, IOptions<UpdateOptions> o, HttpContext http) =>
        {
            if (platform is not ("windows" or "android")) return Results.NotFound();
            if (file.Length > 120 || file.IndexOfAny(['/', '\\']) >= 0 || file.Contains("..") || !Types.TryGetValue(System.IO.Path.GetExtension(file), out var type))
                return Results.NotFound();
            var path = System.IO.Path.Combine(System.IO.Path.GetFullPath(o.Value.Path), platform, file);
            if (!File.Exists(path)) return Results.NotFound();
            // Feeds must never be cached (or a client would miss a release); packages are immutable per version.
            http.Response.Headers.CacheControl = type == "application/json" ? "no-store" : "public, max-age=86400";
            var download = System.IO.Path.GetExtension(file) is ".exe" or ".apk" ? file : null;
            return Results.File(path, type, download, enableRangeProcessing: true);
        }).AllowAnonymous().RequireRateLimiting(AuthEndpointsRateLimit.Downloads);

        // Page to send to new users: one link that offers the Windows installer and the Android app.
        app.MapGet("/download", (IOptions<UpdateOptions> o) =>
        {
            var root = System.IO.Path.GetFullPath(o.Value.Path);
            var setup = Directory.Exists(System.IO.Path.Combine(root, "windows"))
                ? Directory.GetFiles(System.IO.Path.Combine(root, "windows"), "*Setup.exe").Select(System.IO.Path.GetFileName).FirstOrDefault() : null;
            AndroidRelease? android = null;
            try { android = JsonSerializer.Deserialize<AndroidRelease>(File.ReadAllText(System.IO.Path.Combine(root, "android", "latest.json"))); }
            catch (Exception e) when (e is IOException or JsonException) { }
            var version = File.Exists(System.IO.Path.Combine(root, "current.txt")) ? File.ReadAllText(System.IO.Path.Combine(root, "current.txt")).Trim() : null;
            string E(string? s) => ServerPage.E(s);
            var body = $"""
                <div class='badge'>Download</div>
                <h1>Get the CREO SPACE app</h1>
                {(version is null ? "<p class='muted'>The first release hasn't been published yet.</p>" : $"<p class='muted'>Latest version {E(version.TrimStart('v'))}. The app updates itself after this.</p>")}
                <form method='get' action='/updates/windows/{E(setup)}'><button type='submit' {(setup is null ? "disabled" : "")}>Windows: download installer</button></form>
                <p class='hint'>If Windows shows "Windows protected your PC", click <b>More info</b> → <b>Run anyway</b>.</p>
                <form method='get' action='/updates/android/{E(android?.File)}'><button type='submit' {(android is null ? "disabled" : "")}>Android: download app</button></form>
                <p class='hint'>Open the downloaded file and allow your browser to install apps when asked.</p>
                """;
            return ServerPage.Render("Download", body);
        }).AllowAnonymous().RequireRateLimiting(AuthEndpoints.RateLimitPolicy);
    }
}

/// <summary>
/// Keeps the update folder in step with the newest GitHub release. Downloads into a staging folder, checks the
/// Android package against its published SHA-256, then swaps folders, so apps never see a half-copied release.
/// </summary>
public sealed class UpdateSyncService(IHttpClientFactory http, IOptions<UpdateOptions> options, ILogger<UpdateSyncService> log) : BackgroundService
{
    public const string HttpClientName = "github";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.Value.GitHubRepo)) { log.LogInformation("App update sync off (Updates:GitHubRepo not set)."); return; }
        while (!ct.IsCancellationRequested)
        {
            try { await SyncOnceAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogWarning(ex, "App update sync failed; will retry."); }
            await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, options.Value.CheckEveryMinutes)), ct);
        }
    }

    private sealed record Asset([property: JsonPropertyName("id")] long Id, [property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("size")] long Size);
    private sealed record Release([property: JsonPropertyName("tag_name")] string Tag, [property: JsonPropertyName("assets")] List<Asset> Assets);

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Returns the tag now being served, or null when nothing changed. Only one sync runs at a time.</summary>
    public async Task<string?> SyncOnceAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await SyncCoreAsync(ct); }
        finally { _gate.Release(); }
    }

    private async Task<string?> SyncCoreAsync(CancellationToken ct)
    {
        var o = options.Value;
        var root = System.IO.Path.GetFullPath(o.Path);
        Directory.CreateDirectory(root);
        var client = http.CreateClient(HttpClientName);

        using var req = Request(HttpMethod.Get, $"https://api.github.com/repos/{o.GitHubRepo}/releases/latest", "application/vnd.github+json");
        using var res = await client.SendAsync(req, ct);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) { log.LogInformation("No published release yet in {Repo}.", o.GitHubRepo); return null; }
        res.EnsureSuccessStatusCode();
        var release = (await res.Content.ReadFromJsonAsync<Release>(ct))!;

        var currentFile = System.IO.Path.Combine(root, "current.txt");
        if (File.Exists(currentFile) && (await File.ReadAllTextAsync(currentFile, ct)).Trim() == release.Tag) return null;

        var staging = System.IO.Path.Combine(root, ".staging");
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(System.IO.Path.Combine(staging, "windows"));
        Directory.CreateDirectory(System.IO.Path.Combine(staging, "android"));

        foreach (var a in release.Assets)
        {
            var folder = Classify(a.Name);
            if (folder is null) continue;
            var target = System.IO.Path.Combine(staging, folder, a.Name == "android-latest.json" ? "latest.json" : a.Name);
            using var dl = Request(HttpMethod.Get, $"https://api.github.com/repos/{o.GitHubRepo}/releases/assets/{a.Id}", "application/octet-stream");
            using var file = await client.SendAsync(dl, HttpCompletionOption.ResponseHeadersRead, ct);
            file.EnsureSuccessStatusCode();
            await using (var fs = File.Create(target)) await file.Content.CopyToAsync(fs, ct);
            if (new FileInfo(target).Length != a.Size) throw new InvalidDataException($"{a.Name}: size mismatch after download.");
        }

        // Android: the APK must match the hash the release workflow published.
        var latest = System.IO.Path.Combine(staging, "android", "latest.json");
        if (File.Exists(latest))
        {
            var meta = JsonSerializer.Deserialize<AndroidRelease>(await File.ReadAllTextAsync(latest, ct))!;
            var apk = System.IO.Path.Combine(staging, "android", meta.File);
            if (!File.Exists(apk)) throw new InvalidDataException($"Release {release.Tag} lists {meta.File} but it isn't attached.");
            await using var s = File.OpenRead(apk);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(s, ct));
            if (!hash.Equals(meta.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"{meta.File}: SHA-256 doesn't match latest.json.");
        }

        // Swap in: windows/ and android/ are replaced only when the new copy is complete and verified.
        foreach (var platform in new[] { "windows", "android" })
        {
            var next = System.IO.Path.Combine(staging, platform);
            if (!Directory.EnumerateFiles(next).Any()) continue; // this release didn't include the platform; keep the previous one
            var live = System.IO.Path.Combine(root, platform);
            var old = live + ".old";
            if (Directory.Exists(old)) Directory.Delete(old, true);
            if (Directory.Exists(live)) Directory.Move(live, old);
            Directory.Move(next, live);
            if (Directory.Exists(old)) Directory.Delete(old, true);
        }
        Directory.Delete(staging, true);
        await File.WriteAllTextAsync(currentFile, release.Tag, ct);
        log.LogInformation("Now serving app release {Tag}.", release.Tag);
        return release.Tag;
    }

    private static string? Classify(string name) => name switch
    {
        "releases.win.json" => "windows",
        _ when name.EndsWith("-full.nupkg", StringComparison.OrdinalIgnoreCase) || name.EndsWith("-delta.nupkg", StringComparison.OrdinalIgnoreCase) => "windows",
        _ when name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase) => "windows",
        _ when name.EndsWith("-Portable.zip", StringComparison.OrdinalIgnoreCase) => "windows",
        "android-latest.json" => "android",
        _ when name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) => "android",
        _ => null,
    };

    private HttpRequestMessage Request(HttpMethod method, string url, string accept)
    {
        var r = new HttpRequestMessage(method, url);
        r.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        r.Headers.UserAgent.Add(new ProductInfoHeaderValue("CreoSpace-UpdateSync", "1.0"));
        r.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrWhiteSpace(options.Value.GitHubToken)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.GitHubToken);
        return r;
    }
}
