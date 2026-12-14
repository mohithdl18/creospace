namespace CreoSpace.UI.Services;

/// <summary>An app version newer than the running one. <see cref="Handle"/> is the platform updater's own data.</summary>
public sealed record AppUpdate(string Version, string? Notes, long SizeBytes, object Handle);

/// <summary>Shown to the person when an update can't continue (e.g. Android needs install permission first).</summary>
public sealed class AppUpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// One-click in-app updates. The Windows app uses Velopack; Android downloads the new APK and opens the system
/// installer. Platforms without an updater (the web preview, iOS/Mac until store builds exist) use <see cref="NoAppUpdater"/>.
/// </summary>
public interface IAppUpdater
{
    /// <summary>False where this copy of the app can't update itself (preview host, or a Windows build run outside its installer).</summary>
    bool IsSupported { get; }
    string CurrentVersion { get; }
    Task<AppUpdate?> CheckAsync(CancellationToken ct = default);
    /// <summary>Downloads (reporting 0–100) and installs. On Windows the app restarts into the new version.</summary>
    Task InstallAsync(AppUpdate update, IProgress<int> progress, CancellationToken ct = default);
}

public sealed class NoAppUpdater : IAppUpdater
{
    public bool IsSupported => false;
    public string CurrentVersion => typeof(NoAppUpdater).Assembly.GetName().Version?.ToString(3) ?? "dev";
    public Task<AppUpdate?> CheckAsync(CancellationToken ct = default) => Task.FromResult<AppUpdate?>(null);
    public Task InstallAsync(AppUpdate update, IProgress<int> progress, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>Shared state so the banner and the Account page show the same update and progress.</summary>
public sealed class AppUpdateState(IAppUpdater updater)
{
    public AppUpdate? Available { get; private set; }
    public int? Progress { get; private set; }
    public string? Error { get; private set; }
    public DateTime? LastChecked { get; private set; }
    public bool IsSupported => updater.IsSupported;
    public string CurrentVersion => updater.CurrentVersion;
    public event Action? Changed;

    public async Task CheckAsync()
    {
        if (!updater.IsSupported || Progress is not null) return;
        try
        {
            Available = await updater.CheckAsync();
            Error = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AppUpdateException)
        {
            Error = ex is AppUpdateException ? ex.Message : null; // offline: stay quiet and try again later
        }
        LastChecked = DateTime.Now;
        Changed?.Invoke();
    }

    public async Task InstallAsync()
    {
        if (Available is null || Progress is not null) return;
        Error = null; Progress = 0; Changed?.Invoke();
        try
        {
            await updater.InstallAsync(Available, new Progress<int>(p => { Progress = p; Changed?.Invoke(); }));
        }
        catch (AppUpdateException ex) { Error = ex.Message; }
        catch (Exception ex) { Error = "The update couldn't be installed: " + ex.Message; }
        Progress = null;
        Changed?.Invoke();
    }
}
