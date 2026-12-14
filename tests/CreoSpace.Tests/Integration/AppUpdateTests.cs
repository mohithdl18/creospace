using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CreoSpace.Api.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace CreoSpace.Tests.Integration;

/// <summary>App updates: the server mirrors the latest GitHub release (verifying the APK hash) and serves it to the apps.</summary>
public sealed class AppUpdateTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    /// <summary>Pretends to be api.github.com for one repository with a configurable latest release.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public string Tag = "v1.0.7";
        public byte[] Apk = Encoding.ASCII.GetBytes("fake-apk-v7");
        public string? ApkHashOverride;
        public string? SeenAuth;
        public int ReleaseCalls;
        private Dictionary<long, (string Name, byte[] Data)> Assets()
        {
            var meta = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = Tag.TrimStart('v'), versionCode = 7, file = $"CreoSpace-{Tag.TrimStart('v')}.apk",
                sha256 = ApkHashOverride ?? Convert.ToHexString(SHA256.HashData(Apk)), size = Apk.Length, notes = "Faster board",
            });
            return new()
            {
                [1] = ("releases.win.json", Encoding.UTF8.GetBytes("{\"Assets\":[]}")),
                [2] = ($"CreoSpace-{Tag.TrimStart('v')}-full.nupkg", new byte[] { 1, 2, 3 }),
                [3] = ("CreoSpace-win-Setup.exe", new byte[] { 0x4D, 0x5A, 9 }),
                [4] = ("android-latest.json", meta),
                [5] = ($"CreoSpace-{Tag.TrimStart('v')}.apk", Apk),
                [6] = ("notes.txt", new byte[] { 0 }), // ignored: not an app file
            };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            SeenAuth = request.Headers.Authorization?.ToString();
            var path = request.RequestUri!.AbsolutePath;
            var assets = Assets();
            if (path == "/repos/acme/creospace/releases/latest")
            {
                ReleaseCalls++;
                var json = JsonSerializer.Serialize(new { tag_name = Tag, assets = assets.Select(a => new { id = a.Key, name = a.Value.Name, size = a.Value.Data.Length }) });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
            }
            if (path.StartsWith("/repos/acme/creospace/releases/assets/") && long.TryParse(path.Split('/').Last(), out var id) && assets.TryGetValue(id, out var a))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(a.Data) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public async Task Server_mirrors_the_latest_release_and_serves_it_to_apps()
    {
        var folder = Path.Combine(Path.GetTempPath(), "creo-updates-" + Guid.NewGuid().ToString("N"));
        var github = new FakeGitHub();
        await using var host = api.WithWebHostBuilder(b =>
        {
            b.UseSetting("Updates:Path", folder);
            b.UseSetting("Updates:GitHubRepo", "acme/creospace");
            b.UseSetting("Updates:GitHubToken", "read-only-token");
            b.UseSetting("Updates:CheckEveryMinutes", "600");
            b.ConfigureServices(s => s.AddHttpClient(UpdateSyncService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => github));
        });
        var http = host.CreateClient();
        var sync = host.Services.GetRequiredService<UpdateSyncService>();

        await sync.SyncOnceAsync(default); // the background run may already have done it; either way it's now current
        Assert.Equal("Bearer read-only-token", github.SeenAuth);
        Assert.Null(await sync.SyncOnceAsync(default)); // nothing new

        var feed = await http.GetAsync("/updates/android/latest.json");
        Assert.Equal(HttpStatusCode.OK, feed.StatusCode);
        Assert.Equal("no-store", feed.Headers.CacheControl!.ToString());
        Assert.Contains("\"versionCode\":7", await feed.Content.ReadAsStringAsync());
        var apk = await http.GetAsync("/updates/android/CreoSpace-1.0.7.apk");
        Assert.Equal("application/vnd.android.package-archive", apk.Content.Headers.ContentType!.MediaType);
        Assert.Equal(github.Apk, await apk.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/updates/windows/releases.win.json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/updates/windows/CreoSpace-1.0.7-full.nupkg")).StatusCode);
        Assert.False(File.Exists(Path.Combine(folder, "windows", "notes.txt")));

        // Only known file types inside the update folder; no way out of it.
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/updates/windows/..%2F..%2Fappsettings.json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/updates/secrets/x.json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/updates/android/current.txt")).StatusCode);

        // The download page links the installer and the APK.
        var page = await http.GetStringAsync("/download");
        Assert.Contains("/updates/windows/CreoSpace-win-Setup.exe", page);
        Assert.Contains("/updates/android/CreoSpace-1.0.7.apk", page);
        Assert.Contains("Latest version 1.0.7", page);

        // A new release whose APK doesn't match its published hash is refused; the old release stays live.
        github.Tag = "v1.0.8"; github.Apk = Encoding.ASCII.GetBytes("fake-apk-v8"); github.ApkHashOverride = new string('0', 64);
        await Assert.ThrowsAsync<InvalidDataException>(() => sync.SyncOnceAsync(default));
        Assert.Contains("\"versionCode\":7", await http.GetStringAsync("/updates/android/latest.json"));

        // Once fixed, it goes live.
        github.ApkHashOverride = null;
        Assert.Equal("v1.0.8", await sync.SyncOnceAsync(default));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/updates/android/CreoSpace-1.0.8.apk")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/updates/android/CreoSpace-1.0.7.apk")).StatusCode);
        Directory.Delete(folder, true);
    }
}
