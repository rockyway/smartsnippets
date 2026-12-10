namespace SmartSnippets.Presentation.Services;

public enum UpdateState { Unsupported, Idle, Checking, Downloaded, Failed }

/// <summary>Background update state shown in Settings and the tray. Only installed copies can update.</summary>
public interface IUpdateService
{
    UpdateState State { get; }

    /// <summary>Version already downloaded and waiting to be applied, otherwise null.</summary>
    string? PendingVersion { get; }

    /// <summary>The "Check for updates automatically" setting.</summary>
    bool Enabled { get; set; }

    event EventHandler? StateChanged;

    void Start();

    /// <summary>Hands a downloaded update to the installer so it is applied once this process exits.</summary>
    void ScheduleApplyOnExit(bool restart);
}

/// <summary>The part that talks to the installer and the release feed; kept apart so the state logic is testable.</summary>
public interface IUpdateEngine
{
    bool IsInstalled { get; }

    /// <summary>Downloads a newer version if one exists and returns its version, or null when up to date.</summary>
    Task<string?> CheckAndDownloadAsync(CancellationToken cancellationToken);

    void ScheduleApplyOnExit(bool restart);
}

public sealed class UnavailableUpdateService : IUpdateService
{
    public UpdateState State => UpdateState.Unsupported;
    public string? PendingVersion => null;
    public bool Enabled { get; set; }
    public event EventHandler? StateChanged { add { } remove { } }
    public void Start() { }
    public void ScheduleApplyOnExit(bool restart) { }
}
