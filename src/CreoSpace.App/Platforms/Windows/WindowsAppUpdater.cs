using CreoSpace.UI.Services;
using Velopack;

namespace CreoSpace.App.WinUI;

/// <summary>
/// Windows updates through Velopack: the feed lives on our server at /updates/windows (synced from GitHub Releases).
/// Downloading happens in the background with progress; applying closes the app, swaps the files and restarts it.
/// </summary>
public sealed class WindowsAppUpdater(string feedUrl) : IAppUpdater
{
    private readonly UpdateManager _mgr = new(feedUrl);

    public bool IsSupported => _mgr.IsInstalled;

    public string CurrentVersion =>
        _mgr.CurrentVersion?.ToString() ?? typeof(WindowsAppUpdater).Assembly.GetName().Version?.ToString(3) ?? "dev";

    public async Task<AppUpdate?> CheckAsync(CancellationToken ct = default)
    {
        if (!_mgr.IsInstalled) return null;
        var info = await _mgr.CheckForUpdatesAsync();
        if (info is null) return null;
        var target = info.TargetFullRelease;
        return new AppUpdate(target.Version.ToString(), Summarise(target.NotesMarkdown), target.Size, info);
    }

    public async Task InstallAsync(AppUpdate update, IProgress<int> progress, CancellationToken ct = default)
    {
        var info = (UpdateInfo)update.Handle;
        await _mgr.DownloadUpdatesAsync(info, p => progress.Report(Math.Min(p, 99)), cancelToken: ct);
        progress.Report(100);
        _mgr.ApplyUpdatesAndRestart(info.TargetFullRelease); // exits this process
    }

    private static string? Summarise(string? markdown) =>
        string.IsNullOrWhiteSpace(markdown) ? null : markdown.Split('\n').Select(l => l.Trim().TrimStart('#', '-', '*', ' ')).FirstOrDefault(l => l.Length > 0);
}
