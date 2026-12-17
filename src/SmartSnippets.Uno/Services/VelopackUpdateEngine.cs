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

    /// <summary>
    /// At startup, applies an update that an earlier run downloaded but never applied, then restarts with
    /// <paramref name="args"/> so a background start stays in the tray. Local only: no network request.
    /// </summary>
    internal static void ApplyPendingUpdate(string[] args)
    {
        try
        {
            var manager = new UpdateManager(new GithubSource(Repository, null, false));
            if (!manager.IsInstalled || manager.UpdatePendingRestart is not { } pending) return;
            // This runs before the host starts logging; point the log at the profile so the event is kept.
            AppLog.Initialize(new SmartSnippets.Core.AppPaths().LogDirectory);
            AppLog.Info("update_apply_on_start", pending.Version.ToString());
            manager.ApplyUpdatesAndRestart(pending, args);
        }
        catch (Exception ex)
        {
            // Never block startup on an update; the running version stays usable.
            AppLog.Error("update_apply_on_start_failed", ex);
        }
    }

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
