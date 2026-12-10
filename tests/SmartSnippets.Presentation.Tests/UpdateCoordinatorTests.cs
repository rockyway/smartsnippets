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
        public Func<CancellationToken, Task<string?>>? Custom;
        public int Running, MaxRunning;
        public Task<string?> CheckAndDownloadAsync(CancellationToken cancellationToken)
        {
            Checks++;
            if (Custom is not null) return Track(Custom(cancellationToken));
            var next = Results.Count > 0 ? Results.Dequeue() : () => null;
            try { return Task.FromResult(next()); }
            catch (Exception ex) { return Task.FromException<string?>(ex); }
        }
        public void ScheduleApplyOnExit(bool restart) => Applied.Add(restart);
        private async Task<string?> Track(Task<string?> work)
        {
            MaxRunning = Math.Max(MaxRunning, ++Running);
            try { return await work; } finally { Running--; }
        }
    }

    // Each call gets its own delay; Tick() completes every delay that is waiting. Cancelling one never disturbs another.
    private sealed class ManualClock
    {
        private readonly List<TaskCompletionSource> _pending = [];
        public int Waits;
        public List<TimeSpan> Spans { get; } = [];
        public Task Delay(TimeSpan span, CancellationToken token)
        {
            Waits++; Spans.Add(span);
            var delay = new TaskCompletionSource();
            _pending.Add(delay);
            token.Register(() => delay.TrySetCanceled(token));
            return delay.Task;
        }
        public void Tick()
        {
            var due = _pending.ToArray();
            _pending.Clear();
            foreach (var delay in due) delay.TrySetResult();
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
        Assert.Equal(UpdateState.Unsupported, updates.State); // already unsupported before Start, so no control ever flashes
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
        Assert.Equal([TimeSpan.FromMinutes(1), TimeSpan.FromHours(6)], _clock.Spans.Take(2));
    }

    [Fact]
    public void NewerVersion_BecomesDownloadedAndStopsFurtherChecks()
    {
        _engine.Results.Enqueue(() => "0.1.1");
        using var updates = Create();
        var seen = new List<UpdateState>();
        updates.StateChanged += (_, _) => seen.Add(updates.State);
        updates.Start();
        _clock.Tick();
        Assert.Equal(UpdateState.Downloaded, updates.State);
        Assert.Equal("0.1.1", updates.PendingVersion);
        Assert.Equal([UpdateState.Checking, UpdateState.Downloaded], seen);
        var waits = _clock.Waits;
        _clock.Tick();
        Assert.Equal(1, _engine.Checks);
        Assert.Equal(waits, _clock.Waits); // the loop ended; no timer keeps running after the download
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
    public void ATimeoutThatIsNotOurCancellation_FailsTheCheckAndTheLoopKeepsRetrying()
    {
        _engine.Results.Enqueue(() => throw new TaskCanceledException("request timed out"));
        _engine.Results.Enqueue(() => "0.1.1");
        using var updates = Create();
        updates.Start();
        _clock.Tick();
        Assert.Equal(UpdateState.Failed, updates.State);
        Assert.Single(_failures);
        Assert.IsType<TaskCanceledException>(_failures[0]);
        _clock.Tick();
        Assert.Equal(UpdateState.Downloaded, updates.State);
    }

    [Fact]
    public void TogglingWhileACheckIsInFlight_NeverRunsTwoChecksAtOnce_AndStaysQuietWhileOff()
    {
        var gate = new TaskCompletionSource<string?>();
        _engine.Custom = _ => gate.Task;
        using var updates = Create();
        updates.Start();
        _clock.Tick();                     // check 1 starts and hangs
        Assert.Equal(1, _engine.Checks);
        updates.Enabled = false;
        updates.Enabled = true;            // a second loop is created while check 1 is still running
        _clock.Tick();
        Assert.Equal(1, _engine.Checks);   // it waits for check 1 instead of overlapping it
        gate.SetException(new HttpRequestException("offline")); // a failure arriving after the toggle is not reported
        Assert.Empty(_failures);
        Assert.Equal(1, _engine.MaxRunning);
        _engine.Custom = null;
        _clock.Tick();
        Assert.Equal(2, _engine.Checks);
        Assert.Equal(1, _engine.MaxRunning);
    }

    [Fact]
    public void DisposeDuringACheck_RaisesNothingAfterwards()
    {
        var gate = new TaskCompletionSource<string?>();
        _engine.Custom = _ => gate.Task;
        var updates = Create();
        var raised = 0;
        updates.Start();
        _clock.Tick();
        updates.StateChanged += (_, _) => raised++;
        updates.Dispose();
        gate.SetException(new HttpRequestException("offline"));
        Assert.Equal(0, raised);
        Assert.Empty(_failures);
    }

    [Fact]
    public void StateChanged_GoesThroughThePostCallback_AndIsDroppedAfterDispose()
    {
        var queue = new Queue<Action>();
        var updates = new UpdateCoordinator(_engine, true, _clock.Delay, _failures.Add, TimeSpan.FromMinutes(1), TimeSpan.FromHours(6), queue.Enqueue);
        var raised = 0;
        updates.StateChanged += (_, _) => raised++;
        _engine.Results.Enqueue(() => "0.1.1");
        updates.Start();
        _clock.Tick();
        Assert.Equal(0, raised);          // nothing fires until the host's dispatcher runs the posted work
        Assert.Equal(2, queue.Count);     // Checking, then Downloaded
        updates.Dispose();
        while (queue.Count > 0) queue.Dequeue()();
        Assert.Equal(0, raised);          // queued before Dispose, so never delivered afterwards
    }

    [Fact]
    public void StateChanged_IsDeliveredWhenTheDispatcherRuns()
    {
        var queue = new Queue<Action>();
        using var updates = new UpdateCoordinator(_engine, true, _clock.Delay, _failures.Add, TimeSpan.FromMinutes(1), TimeSpan.FromHours(6), queue.Enqueue);
        var raised = 0;
        updates.StateChanged += (_, _) => raised++;
        _engine.Results.Enqueue(() => "0.1.1");
        updates.Start();
        _clock.Tick();
        while (queue.Count > 0) queue.Dequeue()();
        Assert.Equal(2, raised);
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
        vm.UpdateCheckEnabled = true;
        Assert.True(_updates.Enabled);
        Assert.Equal("true", _store.Values[SettingsKeys.UpdateCheckEnabled]);
    }

    [Fact]
    public void ControlsAreHiddenWhenNotInstalled()
    {
        _updates.State = UpdateState.Unsupported;
        using var vm = Create();
        Assert.False(vm.UpdatesSupported);
        Assert.False(vm.CanRestartToUpdate);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        _updates.Raise(UpdateState.Idle);
        Assert.True(vm.UpdatesSupported);
        Assert.Contains(nameof(SettingsViewModel.UpdatesSupported), changed);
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
        Assert.Contains(nameof(SettingsViewModel.UpdateStatusText), changed);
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
