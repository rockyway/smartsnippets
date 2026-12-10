using SmartSnippets.Core.Logging;
using SmartSnippets.Presentation.Services;
using Velopack;
using Velopack.Sources;

namespace SmartSnippets.Uno.Services;

/// <summary>
/// Velopack-backed engine. Every call builds a fresh manager and keeps only the pending release, so this class
/// holds no HTTP client or feed data between checks (Velopack itself keeps its locator and log for the process).
/// </summary>
internal sealed class VelopackUpdateEngine : IUpdateEngine
{
    internal const string Repository = "https://github.com/rockyway/smartsnippets";

    private readonly Func<UpdateManager> _create;
    private volatile VelopackAsset? _pending;

    internal VelopackUpdateEngine(Func<UpdateManager>? create = null) =>
        _create = create ?? (() => new UpdateManager(new GithubSource(Repository, null, false)));

    public bool IsInstalled
    {
        get
        {
            try { return _create().IsInstalled; }
            catch (Exception ex) { AppLog.Error("update_install_check_failed", ex); return false; }
        }
    }

    public async Task<string?> CheckAndDownloadAsync(CancellationToken cancellationToken)
    {
        var manager = _create();
        var info = await manager.CheckForUpdatesAsync();
        cancellationToken.ThrowIfCancellationRequested();
        if (info is null)
        {
            _pending = null;
            return null;
        }

        await manager.DownloadUpdatesAsync(info, null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var release = info.TargetFullRelease;
        _pending = release;
        return release.Version.ToString();
    }

    public void ScheduleApplyOnExit(bool restart)
    {
        if (_pending is null) return;
        _create().WaitExitThenApplyUpdates(_pending, silent: true, restart: restart);
        AppLog.Info("update_apply_scheduled", $"restart={restart}");
    }
}
