namespace SmartSnippets.Presentation.Services;

/// <summary>
/// Schedules update checks and tracks the result. It keeps no engine objects between checks and never applies
/// anything itself: the host decides when the process exits. Only one check runs at a time, even when the
/// setting is toggled while a check is still in flight.
/// </summary>
public sealed class UpdateCoordinator : IUpdateService, IDisposable
{
    private readonly IUpdateEngine _engine;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action<Exception> _logFailure;
    private readonly TimeSpan _firstDelay, _interval;
    private readonly Action<Action> _post;
    private CancellationTokenSource? _loop;
    private Task _lastLoop = Task.CompletedTask;
    private bool _started, _applyScheduled, _disposed;
    private bool _enabled;

    /// <param name="post">Runs <see cref="StateChanged"/> on the UI thread; inline by default (tests).</param>
    public UpdateCoordinator(
        IUpdateEngine engine,
        bool enabled,
        Func<TimeSpan, CancellationToken, Task> delay,
        Action<Exception> logFailure,
        TimeSpan firstDelay,
        TimeSpan interval,
        Action<Action>? post = null)
    {
        _engine = engine;
        _enabled = enabled;
        _delay = delay;
        _logFailure = logFailure;
        _firstDelay = firstDelay;
        _interval = interval;
        _post = post ?? (action => action());
        // Decided up front so a copy that cannot update never shows update controls, not even for a moment.
        State = engine.IsInstalled ? UpdateState.Idle : UpdateState.Unsupported;
    }

    public UpdateState State { get; private set; }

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
        if (State != UpdateState.Unsupported && _enabled) BeginLoop();
    }

    public void ScheduleApplyOnExit(bool restart)
    {
        if (State != UpdateState.Downloaded || _applyScheduled) return;
        _engine.ScheduleApplyOnExit(restart);
        _applyScheduled = true;
    }

    public void Dispose()
    {
        _disposed = true;
        StopLoop();
    }

    private void BeginLoop()
    {
        if (_loop is not null || State == UpdateState.Downloaded) return;
        var source = _loop = new CancellationTokenSource();
        _lastLoop = RunAsync(_lastLoop, source);
    }

    private void StopLoop()
    {
        _loop?.Cancel();
        _loop = null;
        if (State is UpdateState.Checking or UpdateState.Failed) Set(UpdateState.Idle);
    }

    // Runs on the thread that called Start (the UI thread): every await resumes on its context, so State and
    // PendingVersion are only touched there and `post` exists for hosts whose context is not that thread.
    private async Task RunAsync(Task previous, CancellationTokenSource source)
    {
        var token = source.Token;
        try
        {
            // A superseded loop may still be inside a check that cannot be cancelled; wait for it so checks never overlap.
            try { await previous; }
            catch (Exception) { }
            token.ThrowIfCancellationRequested();
            await _delay(_firstDelay, token);
            while (!token.IsCancellationRequested)
            {
                await CheckOnceAsync(token);
                if (State == UpdateState.Downloaded) return;
                await _delay(_interval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_loop, source)) _loop = null;
            source.Dispose();
        }
    }

    private async Task CheckOnceAsync(CancellationToken token)
    {
        if (State == UpdateState.Downloaded || token.IsCancellationRequested) return;
        Set(UpdateState.Checking);
        try
        {
            var version = await _engine.CheckAndDownloadAsync(token);
            if (token.IsCancellationRequested || _disposed) return;
            PendingVersion = version;
            Set(version is null ? UpdateState.Idle : UpdateState.Downloaded);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A timeout surfaces as OperationCanceledException without our token being cancelled; it is a failed check.
            if (token.IsCancellationRequested || _disposed) return;
            _logFailure(ex);
            Set(UpdateState.Failed);
        }
    }

    private void Set(UpdateState state)
    {
        if (State == state) return;
        State = state;
        _post(() =>
        {
            if (!_disposed) StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }
}
