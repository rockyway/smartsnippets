using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SmartSnippets.Core.Settings;
using SmartSnippets.Presentation.Services;
using SmartSnippets.Presentation.Text;

namespace SmartSnippets.Presentation.ViewModels;

/// <summary>Settings page model. Every change is applied and saved immediately; there is no Save button.</summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    public const string InvalidGestureMessage = "Include Ctrl, Alt or Win and a non-modifier key";

    /// <summary>Theme radio order in the design: Light, Dark, System.</summary>
    private static readonly ThemeMode[] ThemeOrder = [ThemeMode.Light, ThemeMode.Dark, ThemeMode.System];

    private static readonly ColorPalette[] PaletteOrder = [ColorPalette.Default, ColorPalette.Ocean, ColorPalette.Forest, ColorPalette.Plum];

    private static readonly string[] ModifierPrefixes = ["Ctrl+", "Alt+", "Shift+", "Win+"];

    private readonly ISettingsStore _settingsStore;
    private readonly IThemeService _theme;
    private readonly IStartupRegistration _startup;
    private readonly IHotkeyManager _hotkey;
    private readonly IElevation _elevation;
    private readonly Action? _requestExit;
    private readonly Action? _previewGlobalDialog;
    private readonly IUpdateService _updates;
    private readonly Func<Task>? _restartToUpdate;

    private AppSettings _settings;
    private bool _suppressStartupToggle;

    [ObservableProperty]
    private ThemeMode _selectedTheme;

    [ObservableProperty]
    private ColorPalette _selectedPalette;

    [ObservableProperty]
    private TextSizePreset _selectedTextSizePreset;

    [ObservableProperty]
    private double _customTextSize;

    [ObservableProperty]
    private bool _isCustomTextSize;

    [ObservableProperty]
    private bool _startAtLogin;

    [ObservableProperty]
    private bool _updateCheckEnabled;

    [ObservableProperty]
    private HotkeyGesture? _candidateGesture;

    [ObservableProperty]
    private string _candidateDisplay = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentHotkeyParts))]
    private string _currentHotkeyDisplay;

    /// <summary>Text under the hotkey: the hint when idle, otherwise the outcome of the last change.</summary>
    [ObservableProperty]
    private string _hotkeyFeedback = UiText.HotkeyHint;

    [ObservableProperty]
    private StatusSeverity _hotkeyFeedbackSeverity = StatusSeverity.Info;

    [ObservableProperty]
    private string _hotkeyStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _isHotkeyBannerVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusVisible))]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private StatusSeverity _statusSeverity = StatusSeverity.Info;

    public SettingsViewModel(
        AppSettings initial,
        ISettingsStore settingsStore,
        IThemeService theme,
        ITextSizeService textSize,
        IStartupRegistration startup,
        IHotkeyManager hotkey,
        IElevation elevation,
        Action? requestExit = null,
        Action? previewGlobalDialog = null,
        IUpdateService? updates = null,
        Func<Task>? restartToUpdate = null,
        IDialogService? dialogs = null,
        string? appVersion = null)
    {
        _dialogs = dialogs;
        AppVersion = string.IsNullOrWhiteSpace(appVersion) ? "unknown" : appVersion;
        _settings = initial;
        _settingsStore = settingsStore;
        _theme = theme;
        TextSize = textSize;
        _startup = startup;
        _hotkey = hotkey;
        _elevation = elevation;
        _requestExit = requestExit;
        _previewGlobalDialog = previewGlobalDialog;
        _updates = updates ?? new UnavailableUpdateService();
        _restartToUpdate = restartToUpdate;
        _updateCheckEnabled = initial.UpdateCheckEnabled;

        _selectedTheme = initial.Theme;
        _selectedPalette = initial.ColorPalette;
        _selectedTextSizePreset = initial.TextSizePreset;
        _customTextSize = TextSizeService.Clamp(initial.CustomTextSize);
        _isCustomTextSize = initial.TextSizePreset == TextSizePreset.Custom;
        _startAtLogin = startup.IsEnabled();
        _currentHotkeyDisplay = initial.Hotkey.ToDisplayString();

        RefreshHotkeyStatus();
        _hotkey.StatusChanged += OnHotkeyStatusChanged;
        _updates.StateChanged += OnUpdateStateChanged;
    }

    public ITextSizeService TextSize { get; }

    private readonly IDialogService? _dialogs;

    /// <summary>The running build's version, without build metadata (for example 0.2.1).</summary>
    public string AppVersion { get; }

    public string VersionText => UiText.VersionLabel(AppVersion);

    public string AboutButtonText => UiText.AboutButton;

    public bool CanRestartAsAdmin => !_elevation.IsElevated;

    /// <summary>One entry per key of the current hotkey (for example Ctrl, Shift, Space), shown as keycaps.</summary>
    public List<string> CurrentHotkeyParts => [.. SplitKeys(CurrentHotkeyDisplay)];

    public string StartAtLoginHint => UiText.StartAtLoginHint;

    /// <summary>False for copies that were not installed (zip or debug); the update controls stay hidden.</summary>
    public bool UpdatesSupported => _updates.State != UpdateState.Unsupported;

    public bool CanRestartToUpdate => _updates.State == UpdateState.Downloaded;

    public string UpdateStatusText => UiText.UpdateStatus(_updates.State, UpdateCheckEnabled, _updates.PendingVersion);

    public string UpdateCheckHint => UiText.UpdateCheckHint;

    public string UpdateCheckToggleName => UiText.UpdateCheckToggleName;

    public string UpdateRestartButtonText => UiText.UpdateRestartButton;

    public string PreviewGlobalDialogText => UiText.PreviewGlobalDialog;

    /// <summary>Hint under the text size options.</summary>
    public string TextSizeHint => UiText.TextSizeHint(TextSize.FontSize);

    /// <summary>Index of <paramref name="mode"/> in the Light, Dark, System radio order.</summary>
    /// <summary>Radio index for a theme; unknown values map to System, matching <see cref="IndexToTheme"/>.</summary>
    public static int ThemeToIndex(ThemeMode mode)
    {
        var index = Array.IndexOf(ThemeOrder, mode);
        return index >= 0 ? index : Array.IndexOf(ThemeOrder, ThemeMode.System);
    }

    /// <summary>Inverse of <see cref="ThemeToIndex"/>; out-of-range indexes fall back to System.</summary>
    public static ThemeMode IndexToTheme(int index) =>
        index >= 0 && index < ThemeOrder.Length ? ThemeOrder[index] : ThemeMode.System;

    public static int PaletteToIndex(ColorPalette palette)
    {
        var index = Array.IndexOf(PaletteOrder, palette);
        return index >= 0 ? index : 0;
    }

    public static ColorPalette IndexToPalette(int index) =>
        index >= 0 && index < PaletteOrder.Length ? PaletteOrder[index] : ColorPalette.Default;

    public bool IsStatusVisible => StatusMessage.Length > 0;

    public void Dispose()
    {
        _hotkey.StatusChanged -= OnHotkeyStatusChanged;
        _updates.StateChanged -= OnUpdateStateChanged;
    }

    /// <summary>
    /// Called by the shortcut recorder with the captured keys. A valid gesture is applied immediately;
    /// an invalid one is rejected without registering.
    /// </summary>
    public void SetCandidate(HotkeyGesture gesture)
    {
        if (!gesture.IsValid)
        {
            ClearCandidate();
            SetHotkeyFeedback(InvalidGestureMessage, StatusSeverity.Warning);
            return;
        }

        CandidateGesture = gesture;
        CandidateDisplay = gesture.ToDisplayString();
        CommitHotkey(_hotkey.TryChange(gesture), gesture);
    }

    public void ClearCandidate()
    {
        CandidateGesture = null;
        CandidateDisplay = string.Empty;
    }

    partial void OnSelectedThemeChanged(ThemeMode value)
    {
        _theme.Apply(value);
        _settings = _settings with { Theme = value };
        Persist();
    }

    partial void OnSelectedPaletteChanged(ColorPalette value)
    {
        _theme.ApplyPalette(value);
        _settings = _settings with { ColorPalette = value };
        Persist();
    }

    partial void OnSelectedTextSizePresetChanged(TextSizePreset value)
    {
        IsCustomTextSize = value == TextSizePreset.Custom;
        _settings = _settings with { TextSizePreset = value };
        ApplyTextSize();
    }

    partial void OnCustomTextSizeChanged(double value)
    {
        var normalized = TextSizeService.Clamp(value);
        if (normalized != value)
        {
            CustomTextSize = normalized;
            return;
        }

        _settings = _settings with { CustomTextSize = normalized };
        ApplyTextSize();
    }

    partial void OnStartAtLoginChanged(bool value)
    {
        if (_suppressStartupToggle)
        {
            return;
        }

        var result = value ? _startup.Enable() : _startup.Disable();
        if (result.Success)
        {
            ClearStatus();
            return;
        }

        _suppressStartupToggle = true;
        StartAtLogin = !value;
        _suppressStartupToggle = false;
        SetStatus(result.Message, StatusSeverity.Error);
    }

    partial void OnUpdateCheckEnabledChanged(bool value)
    {
        _updates.Enabled = value;
        _settings = _settings with { UpdateCheckEnabled = value };
        Persist();
        OnPropertyChanged(nameof(UpdateStatusText));
    }

    [RelayCommand]
    private async Task RestartToUpdate()
    {
        if (_restartToUpdate is not null && CanRestartToUpdate) await _restartToUpdate();
    }

    private void OnUpdateStateChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(UpdatesSupported));
        OnPropertyChanged(nameof(CanRestartToUpdate));
        OnPropertyChanged(nameof(UpdateStatusText));
    }

    [RelayCommand]
    private void PreviewGlobalDialog() => _previewGlobalDialog?.Invoke();

    [RelayCommand]
    private Task ShowAbout() =>
        _dialogs?.ShowInfoAsync(UiText.AboutTitle, UiText.AboutBody(AppVersion)) ?? Task.CompletedTask;

    [RelayCommand]
    private void RestoreDefaultHotkey() =>
        CommitHotkey(_hotkey.RestoreDefault(), HotkeyGesture.Default);

    [RelayCommand]
    private async Task RestartAsAdministrator()
    {
        var result = await _elevation.RestartAsAdministratorAsync();
        switch (result.Outcome)
        {
            case ElevationOutcome.Started:
                _requestExit?.Invoke();
                break;
            case ElevationOutcome.Cancelled:
                SetStatus(result.Message, StatusSeverity.Info);
                break;
            default:
                SetStatus(result.Message, StatusSeverity.Error);
                break;
        }
    }

    private void CommitHotkey(HotkeyChangeResult result, HotkeyGesture gesture)
    {
        if (!result.Success)
        {
            ClearCandidate();
            SetHotkeyFeedback(result.Message, StatusSeverity.Error);
            return;
        }

        _settings = _settings.WithHotkey(gesture);
        Persist();
        CurrentHotkeyDisplay = gesture.ToDisplayString();
        ClearCandidate();
        SetHotkeyFeedback($"Shortcut set to {CurrentHotkeyDisplay}", StatusSeverity.Success);
    }

    private void ApplyTextSize()
    {
        TextSize.Apply(_settings.TextSizePreset, _settings.CustomTextSize);
        OnPropertyChanged(nameof(TextSizeHint));
        Persist();
    }

    private void Persist() => _settings.SaveShell(_settingsStore);

    private void SetStatus(string message, StatusSeverity severity)
    {
        StatusSeverity = severity;
        StatusMessage = message;
    }

    private void SetHotkeyFeedback(string message, StatusSeverity severity)
    {
        HotkeyFeedbackSeverity = severity;
        HotkeyFeedback = message;
    }

    private static string[] SplitKeys(string display)
    {
        var parts = new List<string>();
        var rest = display;
        foreach (var prefix in ModifierPrefixes)
        {
            if (rest.StartsWith(prefix, StringComparison.Ordinal))
            {
                parts.Add(prefix[..^1]);
                rest = rest[prefix.Length..];
            }
        }

        parts.Add(rest);
        return [.. parts];
    }

    private void ClearStatus() => StatusMessage = string.Empty;

    private void OnHotkeyStatusChanged(object? sender, EventArgs e) => RefreshHotkeyStatus();

    private void RefreshHotkeyStatus()
    {
        var status = _hotkey.Status;
        IsHotkeyBannerVisible = !status.IsRegistered;
        HotkeyStatusMessage = status.IsRegistered ? string.Empty : status.Message;
    }
}
