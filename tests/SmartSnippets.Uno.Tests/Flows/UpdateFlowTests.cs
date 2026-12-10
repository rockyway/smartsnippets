using SmartSnippets.Presentation.Services;
using SmartSnippets.Uno.Platforms.Windows;
using SmartSnippets.Uno.Services;
using SmartSnippets.Uno.Tests.Composition;
using SmartSnippets.Uno.Tests.Wiring;

namespace SmartSnippets.Uno.Tests.Flows;

// Installer-backed updates: the host decides when the process exits, and an update is only handed to the
// installer on a normal exit or an explicit "Restart to update", never next to an administrator relaunch.
public sealed class UpdateFlowTests
{
    private sealed class Engine : IUpdateEngine
    {
        public bool IsInstalled { get; set; } = true;
        public string? Version = "0.1.1";
        public int Checks;
        public List<bool> Applied { get; } = [];
        public Task<string?> CheckAndDownloadAsync(CancellationToken cancellationToken) { Checks++; return Task.FromResult(Version); }
        public void ScheduleApplyOnExit(bool restart) => Applied.Add(restart);
    }

    private static async Task<(HostFixture f, Engine engine)> StartWithDownloadedUpdate(Action<HostFixture>? arrange = null)
    {
        var f = new HostFixture(); var engine = new Engine(); f.Boundary.UpdateEngine = engine;
        arrange?.Invoke(f);
        await f.Start();
        f.Boundary.TickUpdates(); // first check fires, the fake engine reports 0.1.1
        return (f, engine);
    }

    [Fact]
    public Task DownloadedUpdate_NotifiesTrayOnce_AndNormalExitHandsItOverWithoutRestart() => HostThread.RunAsync(async () =>
    {
        var (f, engine) = await StartWithDownloadedUpdate();
        using var _ = f;
        Assert.Equal(1, engine.Checks);
        Assert.Equal("0.1.1", f.Host.SettingsPage.UpdateStatusText.Split(' ')[1]);
        Assert.True(f.Host.SettingsPage.CanRestartToUpdate);
        f.Boundary.TickUpdates(); // a downloaded update stops further checks
        Assert.Equal(1, engine.Checks);
        Assert.Empty(engine.Applied);
        await f.Host.ExitAsync();
        Assert.Equal([false], engine.Applied); Assert.Equal(1, f.Boundary.Exits);
    });

    [Fact]
    public Task RestartToUpdate_ExitsThroughTheGuardedPathAndAsksForARestart() => HostThread.RunAsync(async () =>
    {
        var (f, engine) = await StartWithDownloadedUpdate();
        using var _ = f;
        await f.Host.SettingsPage.RestartToUpdateCommand.ExecuteAsync(null);
        Assert.Equal([true], engine.Applied); Assert.Equal(1, f.Boundary.Exits);
    });

    [Fact]
    public Task RestartToUpdate_DirtyEditorCancelKeepsTheAppRunningAndTheUpdatePending() => HostThread.RunAsync(async () =>
    {
        var (f, engine) = await StartWithDownloadedUpdate();
        using var _ = f;
        await f.Host.Snippets.NewAsync(); f.Host.Snippets.Editor!.Text = "synthetic draft";
        f.Boundary.Dialogs.Choices.Enqueue(SaveChoice.Cancel);
        await f.Host.SettingsPage.RestartToUpdateCommand.ExecuteAsync(null);
        Assert.Empty(engine.Applied); Assert.Equal(0, f.Boundary.Exits);
        Assert.True(f.Host.SettingsPage.CanRestartToUpdate); Assert.True(f.Host.Snippets.Editor.IsDirty);
        // Cancelling must not leave the restart flag behind: a later plain exit does not restart.
        f.Boundary.Dialogs.Choices.Enqueue(SaveChoice.Discard);
        await f.Host.ExitAsync(); Assert.Equal([false], engine.Applied);
    });

    [Fact]
    public Task AdministratorRestart_NeverHandsTheUpdateToTheInstaller() => HostThread.RunAsync(async () =>
    {
        var native = new ActionAuditNative(); var elevation = new Elevation();
        var (f, engine) = await StartWithDownloadedUpdate(x => x.Boundary.DesktopFactory = (_, _) => new Desktop(native, elevation));
        using var _ = f;
        var result = await f.Host.RestartAsAdministratorAsync();
        Assert.Equal(ElevationOutcome.Started, result.Outcome);
        Assert.Empty(engine.Applied); Assert.Equal(1, f.Boundary.Exits);
    });

    [Fact]
    public Task TurningTheToggleOffStopsChecks_AndPersists() => HostThread.RunAsync(async () =>
    {
        using var f = new HostFixture(); var engine = new Engine { Version = null }; f.Boundary.UpdateEngine = engine;
        await f.Start();
        f.Host.SettingsPage.UpdateCheckEnabled = false;
        f.Boundary.TickUpdates();
        Assert.Equal(0, engine.Checks);
        Assert.False(SmartSnippets.Core.Settings.AppSettings.Load(f.Host.SettingsStore).UpdateCheckEnabled);
    });

    [Fact]
    public Task CopyThatIsNotInstalled_HasNoUpdateControlsAndNeverChecks() => HostThread.RunAsync(async () =>
    {
        using var f = new HostFixture(); var engine = new Engine { IsInstalled = false }; f.Boundary.UpdateEngine = engine;
        await f.Start();
        f.Boundary.TickUpdates();
        Assert.False(f.Host.SettingsPage.UpdatesSupported); Assert.Equal(0, engine.Checks);
        await f.Host.ExitAsync(); Assert.Empty(engine.Applied);
    });

    [Fact]
    public Task WithoutAnEngine_UpdatesAreUnsupported() => HostThread.RunAsync(async () =>
    {
        using var f = new HostFixture();
        await f.Start();
        Assert.False(f.Host.SettingsPage.UpdatesSupported);
    });

    [Fact]
    public void VelopackEngine_ReportsNotInstalledForANonInstalledCopy()
    {
        var engine = new VelopackUpdateEngine(() => new Velopack.UpdateManager(Path.GetTempPath()));
        Assert.False(engine.IsInstalled);
        engine.ScheduleApplyOnExit(false); // nothing pending: must be a no-op, not a throw
    }

    private sealed class Elevation : IElevation
    {
        public bool IsElevated => false;
        public ElevationResult RestartAsAdministrator() => new(ElevationOutcome.Started, "synthetic outcome");
    }

    private sealed class Desktop(ActionAuditNative native, IElevation elevation) : IDesktopServices
    {
        public IDailyOperations Operations => native;
        public IHotkeyManager Hotkeys { get; } = new UnavailableHotkeyManager(SmartSnippets.Core.Settings.HotkeyGesture.Default);
        public IStartupRegistration Startup { get; } = new UnavailableStartupRegistration();
        public IElevation Elevation => elevation;
        public void Dispose() { }
    }
}
