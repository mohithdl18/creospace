using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Android.Content;
using CreoSpace.UI.Services;

namespace CreoSpace.App;

/// <summary>
/// Android updates without the Play Store: reads /updates/android/latest.json from our server, downloads the APK,
/// checks its SHA-256, then opens Android's installer. Android always asks the person to confirm the install, and
/// the first time it also asks them to allow CREO SPACE to install apps. Every APK is signed with the same key, so
/// Android installs it over the old one and keeps the person signed in.
/// </summary>
public sealed class AndroidAppUpdater(string serverUrl) : IAppUpdater
{
    private const string Authority = "com.creocreators.creospace.fileprovider";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(20) };

    private sealed record Latest(
        [property: JsonPropertyName("version")] string Version,
        [property: JsonPropertyName("versionCode")] int VersionCode,
        [property: JsonPropertyName("file")] string File,
        [property: JsonPropertyName("sha256")] string Sha256,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("notes")] string? Notes);

    public bool IsSupported => true;
    public string CurrentVersion => AppInfo.Current.VersionString;
    private static int CurrentCode => int.TryParse(AppInfo.Current.BuildString, out var c) ? c : 0;

    public async Task<AppUpdate?> CheckAsync(CancellationToken ct = default)
    {
        var latest = await Http.GetFromJsonAsync<Latest>($"{serverUrl.TrimEnd('/')}/updates/android/latest.json", ct);
        if (latest is null || latest.VersionCode <= CurrentCode) return null;
        return new AppUpdate(latest.Version, latest.Notes, latest.Size, latest);
    }

    public async Task InstallAsync(AppUpdate update, IProgress<int> progress, CancellationToken ct = default)
    {
        var latest = (Latest)update.Handle;
        var context = Platform.AppContext;

        // Android 8+: the person must allow this app to install updates (once). Send them to that setting first.
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && !context.PackageManager!.CanRequestPackageInstalls())
        {
            var allow = new Intent(Android.Provider.Settings.ActionManageUnknownAppSources, Android.Net.Uri.Parse("package:" + context.PackageName));
            allow.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(allow);
            throw new AppUpdateException("Turn on \"Allow from this source\" for CREO SPACE, come back, and tap Update now again.");
        }

        var folder = Path.Combine(FileSystem.CacheDirectory, "updates");
        if (Directory.Exists(folder)) Directory.Delete(folder, true); // old downloads
        Directory.CreateDirectory(folder);
        var apk = Path.Combine(folder, Path.GetFileName(latest.File));

        using (var response = await Http.GetAsync($"{serverUrl.TrimEnd('/')}/updates/android/{Uri.EscapeDataString(latest.File)}", HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? latest.Size;
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            await using var target = File.Create(apk);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long done = 0; int read, last = -1;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                sha.AppendData(buffer, 0, read);
                done += read;
                var pct = total > 0 ? (int)Math.Min(99, done * 100 / total) : 0;
                if (pct != last) { progress.Report(pct); last = pct; }
            }
            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(latest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                target.Close();
                File.Delete(apk);
                throw new AppUpdateException("The download was damaged (checksum mismatch). Please try again.");
            }
        }
        progress.Report(100);

        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, Authority, new Java.IO.File(apk));
        var install = new Intent(Intent.ActionView);
        install.SetDataAndType(uri, "application/vnd.android.package-archive");
        install.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        context.StartActivity(install);
    }
}
