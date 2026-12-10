using SmartSnippets.Core.Settings;
using SmartSnippets.Presentation.Services;
using SmartSnippets.Presentation.Tests.Fakes;
using SmartSnippets.Presentation.ViewModels;

namespace SmartSnippets.Presentation.Tests;

public sealed class UpdateCoordinatorTests
{
    private sealed class FakeEngine : IUpdateEngine
    {
        public bool IsInstalled { get; set; } = true;
        public Queue<Func<string?>> Results { get; } = new();
        public int Checks;
        public List<bool> Applied { get; } = [];
        public Task<string?> CheckAndDownloadAsync(CancellationToken cancellationToken)
        {
            Checks++;
            var next = Results.Count > 0 ? Results.Dequeue() : () => null;
            try { return Task.FromResult(next()); }
            catch (Exception ex) { return Task.FromException<string?>(ex); }
        }
        public void ScheduleApplyOnExit(bool restart) => Applied.Add(restart);
    }

    // A delay the test completes by hand, so every tick of the loop is deterministic.
    private sealed class ManualClock
    {
        private TaskCompletionSource _tick = new();
        public int Waits;
        public Task Delay(TimeSpan span, CancellationToken token)
        {
            Waits++;
            var tick = _tick;
            token.Register(() => tick.TrySetCanceled(token));
            return tick.Task;
        }
        public void Tick()
        {
            var tick = _tick;
            _tick = new();
            tick.TrySetResult();
        }
    }

    private readonly FakeEngine _engine = new();
    private readonly ManualClock _clock = new();
    private readonly List<Exception> _failures = [];

    private UpdateCoordinator Create(bool enabled = true) =>
        new(_engine, enabled, _clock.Delay, _failures.Add, TimeSpan.FromMinutes(1), TimeSpan.FromHours(6));

    [Fact]
    public void NotInstalled_IsUnsupportedAndNeverChecks()
    {
        _engine.IsInstalled = false;
        using var updates = Create();
        updates.Start();
        _clock.Tick();
        Assert.Equal(UpdateState.Unsupported, updates.State);
        Assert.Equal(0, _engine.Checks);
        Assert.Equal(0, _clock.Waits);
    }

    [Fact]
    public void Disabled_MakesNoRequests()
    {
        using var updates = Create(enabled: false);
        updates.Start();
        _clock.Tick();
        Assert.Equal(UpdateState.Idle, updates.State);
        Assert.Equal(0, _engine.Checks);
        Assert.Equal(0, _clock.Waits);
    }

    [Fact]
    public void FirstCheckWaitsForTheStartupDelay_ThenRepeats()
    {
        using var updates = Create();
        updates.Start();
        Assert.Equal(0, _engine.Checks);
        _clock.Tick();
        Assert.Equal(1, _engine.Checks);
        _clock.Tick();
        Assert.Equal(2, _engine.Checks);
        Assert.Equal(UpdateState.Idle, updates.State);
    }

    [Fact]
    public void NewerVersion_BecomesDownloadedAndStopsFurtherChecks()
    {
        _engine.Results.Enqueue(() => "0.1.1");
        using var updates = Create();
        var changes = 0;
        updates.StateChanged += (_, _) => changes++;
        updates.Start();
        _clock.Tick();
        Assert.Equal(UpdateState.Downloaded, updates.State);
        Assert.Equal("0.1.1", updates.PendingVersion);
        Assert.True(changes >= 2);
        _clock.Tick();
        Assert.Equal(1, _engine.Checks);
    }

    [Fact]
    public void FailedCheck_IsRecordedWithoutThrowing_AndRetriesNextInterval()
    {
        _engine.Results.Enqueue(() => throw new HttpRequestException("offline"));
        _engine.Results.Enqueue(() => null);
        using var updates = Create();
        updates.Start();
        _clock.Tick();
        Assert.Equal(UpdateState.Failed, updates.State);
        Assert.Single(_failures);
        _clock.Tick();
        Assert.Equal(UpdateState.Idle, updates.State);
        Assert.Equal(2, _engine.Checks);
    }

    [Fact]
    public void TurningItOffStopsTheLoop_AndOnStartsItAgain()
    {
        using var updates = Create();
        updates.Start();
        updates.Enabled = false;
        _clock.Tick();
        Assert.Equal(0, _engine.Checks);
        updates.Enabled = true;
        _clock.Tick();
        Assert.Equal(1, _engine.Checks);
    }

    [Fact]
    public void ApplyOnExit_OnlyWhenDownloaded_AndOnlyOnce()
    {
        _engine.Results.Enqueue(() => "0.1.1");
        using var updates = Create();
        updates.ScheduleApplyOnExit(false);
        updates.Start();
        updates.ScheduleApplyOnExit(false);
        Assert.Empty(_engine.Applied);
        _clock.Tick();
        updates.ScheduleApplyOnExit(true);
        updates.ScheduleApplyOnExit(false);
        Assert.Equal([true], _engine.Applied);
    }

    [Fact]
    public void ApplyOnExit_StillWorksAfterAutomaticChecksAreTurnedOff()
    {
        _engine.Results.Enqueue(() => "0.1.1");
        using var updates = Create();
        updates.Start();
        _clock.Tick();
        updates.Enabled = false;
        updates.ScheduleApplyOnExit(false);
        Assert.Equal([false], _engine.Applied);
    }
}

public sealed class SettingsUpdateTests
{
    private sealed class FakeUpdates : IUpdateService
    {
        public UpdateState State { get; set; } = UpdateState.Idle;
        public string? PendingVersion { get; set; }
        public bool Enabled { get; set; } = true;
        public event EventHandler? StateChanged;
        public void Start() { }
        public void ScheduleApplyOnExit(bool restart) { }
        public void Raise(UpdateState state, string? version = null) { State = state; PendingVersion = version; StateChanged?.Invoke(this, EventArgs.Empty); }
    }

    private readonly MemorySettingsStore _store = new();
    private readonly FakeUpdates _updates = new();

    private SettingsViewModel Create(Func<Task>? restart = null, AppSettings? initial = null) =>
        new(initial ?? new AppSettings(), _store, new FakeThemeService(), new TextSizeService(), new FakeStartupRegistration(),
            new FakeHotkeyManager(), new FakeElevation(), updates: _updates, restartToUpdate: restart);

    [Fact]
    public void Toggle_PersistsAndReachesTheService()
    {
        using var vm = Create();
        Assert.True(vm.UpdateCheckEnabled);
        vm.UpdateCheckEnabled = false;
        Assert.False(_updates.Enabled);
        Assert.Equal("false", _store.Values[SettingsKeys.UpdateCheckEnabled]);
    }

    [Fact]
    public void ControlsAreHiddenWhenNotInstalled()
    {
        _updates.State = UpdateState.Unsupported;
        using var vm = Create();
        Assert.False(vm.UpdatesSupported);
        Assert.False(vm.CanRestartToUpdate);
    }

    [Fact]
    public void DownloadedUpdate_EnablesRestartAndShowsTheVersion()
    {
        var restarts = 0;
        using var vm = Create(() => { restarts++; return Task.CompletedTask; });
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.False(vm.CanRestartToUpdate);
        vm.RestartToUpdateCommand.Execute(null);
        Assert.Equal(0, restarts);

        _updates.Raise(UpdateState.Downloaded, "0.1.1");
        Assert.True(vm.CanRestartToUpdate);
        Assert.Contains("0.1.1", vm.UpdateStatusText);
        Assert.Contains(nameof(SettingsViewModel.CanRestartToUpdate), changed);
        vm.RestartToUpdateCommand.Execute(null);
        Assert.Equal(1, restarts);
    }

    [Fact]
    public void DisposedViewModelStopsListening()
    {
        var vm = Create();
        vm.Dispose();
        var changed = 0;
        vm.PropertyChanged += (_, _) => changed++;
        _updates.Raise(UpdateState.Downloaded, "0.1.1");
        Assert.Equal(0, changed);
    }
}
