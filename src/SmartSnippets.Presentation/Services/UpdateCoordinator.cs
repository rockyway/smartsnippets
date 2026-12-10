namespace SmartSnippets.Presentation.Services;

/// <summary>
/// Schedules update checks and tracks the result. It never holds the engine's objects between checks and never
/// applies anything itself: the host decides when the process exits.
/// </summary>
public sealed class UpdateCoordinator(
    IUpdateEngine engine,
    bool enabled,
    Func<TimeSpan, CancellationToken, Task> delay,
    Action<Exception> logFailure,
    TimeSpan firstDelay,
    TimeSpan interval) : IUpdateService, IDisposable
{
    private CancellationTokenSource? _loop;
    private bool _started, _applyScheduled, _disposed;
    private bool _enabled = enabled;

    public UpdateState State { get; private set; } = UpdateState.Idle;

    public string? PendingVersion { get; private set; }

    public event EventHandler? StateChanged;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            if (!_started || State == UpdateState.Unsupported || _disposed) return;
            if (value) BeginLoop(); else StopLoop();
        }
    }

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        if (!engine.IsInstalled)
        {
            Set(UpdateState.Unsupported);
            return;
        }

        if (_enabled) BeginLoop();
    }

    public void ScheduleApplyOnExit(bool restart)
    {
        if (State != UpdateState.Downloaded || _applyScheduled) return;
        _applyScheduled = true;
        engine.ScheduleApplyOnExit(restart);
    }

    public void Dispose()
    {
        _disposed = true;
        StopLoop();
    }

    private void BeginLoop()
    {
        if (_loop is not null) return;
        var source = _loop = new CancellationTokenSource();
        _ = RunAsync(source.Token);
    }

    private void StopLoop()
    {
        _loop?.Cancel();
        _loop?.Dispose();
        _loop = null;
        if (State is UpdateState.Checking or UpdateState.Failed) Set(UpdateState.Idle);
    }

    private async Task RunAsync(CancellationToken token)
    {
        try
        {
            await delay(firstDelay, token);
            while (!token.IsCancellationRequested)
            {
                await CheckOnceAsync(token);
                await delay(interval, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task CheckOnceAsync(CancellationToken token)
    {
        if (State == UpdateState.Downloaded) return;
        Set(UpdateState.Checking);
        try
        {
            var version = await engine.CheckAndDownloadAsync(token);
            if (token.IsCancellationRequested) return;
            PendingVersion = version;
            Set(version is null ? UpdateState.Idle : UpdateState.Downloaded);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logFailure(ex);
            Set(UpdateState.Failed);
        }
    }

    private void Set(UpdateState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
