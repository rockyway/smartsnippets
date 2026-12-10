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
        public bool ThrowOnApply;
        public void ScheduleApplyOnExit(bool restart) { if (ThrowOnApply) throw new FileNotFoundException("Update.exe"); Applied.Add(restart); }
    }

    private static async Task<(HostFixture f, Engine engine)> StartWithDownloadedUpdate(Action<HostFixture>? arrange = null)
    {
        var f = new HostFixture(); var engine = new Engine(); f.Boundary.UpdateEngine = engine;
        arrange?.Invoke(f);
        await f.Start();
        f.Boundary.TickUpdates(); // first check fires, the fake engine reports 0.1.1
        Assert.DoesNotContain(f.Boundary.Notices, n => n.Title == "Update ready"); // not before the dispatcher runs
        f.Boundary.Drain();       // state changes reach the UI thread through the dispatcher
        return (f, engine);
    }

    [Fact]
    public Task DownloadedUpdate_NotifiesTrayOnce_AndNormalExitHandsItOverWithoutRestart() => HostThread.RunAsync(async () =>
    {
        var (f, engine) = await StartWithDownloadedUpdate();
        using var _ = f;
        Assert.Equal(1, engine.Checks);
        Assert.Contains("0.1.1", f.Host.SettingsPage.UpdateStatusText);
        var notice = Assert.Single(f.Boundary.Notices, n => n.Title == "Update ready");
        Assert.Contains("0.1.1", notice.Message);
        Assert.True(f.Host.SettingsPage.CanRestartToUpdate);
        f.Boundary.TickUpdates(); // a downloaded update stops further checks
        f.Boundary.Drain();
        Assert.Equal(1, engine.Checks);
        Assert.Single(f.Boundary.Notices, n => n.Title == "Update ready"); // still announced once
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
    public Task CancelledAdministratorRestart_DoesNotBlockALaterNormalExitFromApplyingTheUpdate() => HostThread.RunAsync(async () =>
    {
        var native = new ActionAuditNative(); var elevation = new Elevation { Outcome = ElevationOutcome.Cancelled };
        var (f, engine) = await StartWithDownloadedUpdate(x => x.Boundary.DesktopFactory = (_, _) => new Desktop(native, elevation));
        using var _ = f;
        await f.Host.RestartAsAdministratorAsync();
        Assert.Empty(engine.Applied); Assert.Equal(0, f.Boundary.Exits);
        await f.Host.ExitAsync();
        Assert.Equal([false], engine.Applied);
        Assert.Equal(1, f.Boundary.Exits);
    });

    [Fact]
    public Task InstallerThatCannotBeLaunched_DoesNotKeepTheAppFromExiting() => HostThread.RunAsync(async () =>
    {
        var (f, engine) = await StartWithDownloadedUpdate();
        using var _ = f;
        engine.ThrowOnApply = true;
        await f.Host.ExitAsync();
        Assert.Equal(1, f.Boundary.Exits);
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
        f.Host.SettingsPage.UpdateCheckEnabled = true;
        f.Boundary.TickUpdates();
        Assert.Equal(1, engine.Checks);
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

    private sealed class NotInstalledManager(Velopack.Locators.IVelopackLocator locator)
        : Velopack.UpdateManager(Path.GetTempPath(), null, locator)
    {
        public override bool IsInstalled => false;
    }

    private static Velopack.Locators.IVelopackLocator Locator() =>
        new Velopack.Locators.TestVelopackLocator("PMTLabs.SmartSnippets", "0.1.0", Path.GetTempPath());

    [Fact]
    public void VelopackEngine_ReadsInstalledStateFromTheManager()
    {
        Assert.True(new VelopackUpdateEngine(() => new Velopack.UpdateManager(Path.GetTempPath(), null, Locator())).IsInstalled);
        Assert.False(new VelopackUpdateEngine(() => new NotInstalledManager(Locator())).IsInstalled);
        Assert.False(new VelopackUpdateEngine(() => throw new InvalidOperationException("no locator")).IsInstalled);
    }

    [Fact]
    public void VelopackEngine_ApplyWithNothingDownloadedDoesNothing()
    {
        var created = 0;
        var engine = new VelopackUpdateEngine(() => { created++; return new Velopack.UpdateManager(Path.GetTempPath(), null, Locator()); });
        engine.ScheduleApplyOnExit(true);
        Assert.Equal(0, created);
    }

    [Fact]
    public void UninstallHook_RemovesTheStartupEntryOnlyWhenItPointsAtThisExecutable()
    {
        var exe = Path.Combine(Path.GetTempPath(), "PMTLabs.SmartSnippets", "current", "SmartSnippets.exe");
        var stored = new Dictionary<string, object?>();
        StartupRegistration Make(string? runningExe) =>
            new(() => runningExe, name => stored.GetValueOrDefault(name), (name, value) => stored[name] = value, name => stored.Remove(name));
        stored[StartupRegistration.ValueName] = StartupRegistration.Command(exe);
        InstallerHooks.RemoveStartupEntry(Make(Path.Combine(Path.GetTempPath(), "Programs", "SmartSnippets", "SmartSnippets.exe"))); // another copy runs the hook
        Assert.True(stored.ContainsKey(StartupRegistration.ValueName));
        InstallerHooks.RemoveStartupEntry(Make(exe));
        Assert.False(stored.ContainsKey(StartupRegistration.ValueName));
        InstallerHooks.RemoveStartupEntry(Make(exe)); // nothing left: no throw
    }

    private sealed class Elevation : IElevation
    {
        public bool IsElevated => false;
        public ElevationOutcome Outcome = ElevationOutcome.Started;
        public ElevationResult RestartAsAdministrator() => new(Outcome, "synthetic outcome");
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
