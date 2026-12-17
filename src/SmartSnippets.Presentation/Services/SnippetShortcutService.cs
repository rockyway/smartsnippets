using SmartSnippets.Core.Logging;
using SmartSnippets.Core.Settings;
using SmartSnippets.Core.Store;
using SmartSnippets.Presentation.Text;

namespace SmartSnippets.Presentation.Services;

/// <summary>What editors and import need to know about snippet shortcuts.</summary>
public interface ISnippetShortcuts
{
    /// <summary>Why <paramref name="gesture"/> cannot be assigned to this snippet (null id for a new one), or null when it can.</summary>
    string? Validate(HotkeyGesture gesture, long? snippetId);

    /// <summary>The saved shortcut could not be registered, usually because another app holds it.</summary>
    bool IsInactive(long snippetId);

    /// <summary>Set while a recorder has focus: registered combinations reach it instead of firing.</summary>
    Action<HotkeyGesture>? Recorder { get; set; }
}

/// <summary>Keeps one global registration per snippet shortcut in step with the store. UI thread only.</summary>
public sealed class SnippetShortcutService(
    Func<int, HotkeyGesture, bool> register, Action<int> unregister, Func<HotkeyGesture> popupGesture,
    Func<bool> ownsForeground) : ISnippetShortcuts, IDisposable
{
    private const int ProbeId = 99;
    private readonly Dictionary<long, (int Id, HotkeyGesture Gesture)> _active = [];
    private readonly HashSet<long> _inactive = [];
    private ISnippetStore? _store;
    private int _nextId = 100;

    public Action<HotkeyGesture>? Recorder { get; set; }

    /// <summary>Raised with the snippet id when its shortcut is pressed.</summary>
    public Action<long>? Triggered { get; set; }

    public IReadOnlyList<HotkeyGesture> InactiveGestures => _store is null ? [] :
        [.. _store.Snippets.Where(v => _inactive.Contains(v.Snippet.Id)).Select(v => v.Snippet.Shortcut!.Value)];

    public void Start(ISnippetStore store)
    {
        _store = store;
        store.Changed += OnStoreChanged;
        Sync();
    }

    public bool IsInactive(long snippetId) => _inactive.Contains(snippetId);

    public string? Validate(HotkeyGesture gesture, long? snippetId)
    {
        var text = gesture.ToDisplayString();
        if (gesture.IsReservedForEditing) return UiText.ShortcutReserved(text);
        if (!gesture.IsValid) return UiText.ShortcutNeedsModifier(text);
        if (gesture == popupGesture()) return UiText.ShortcutUsedByPopup(text);
        if (OwnedBy(gesture, snippetId) is { } label) return UiText.ShortcutUsedBySnippet(text, label);
        if (snippetId is { } id && _active.TryGetValue(id, out var own) && own.Gesture == gesture) return null;
        if (!register(ProbeId, gesture)) return UiText.ShortcutUsedByOtherApp(text);
        unregister(ProbeId);
        return null;
    }

    /// <summary>Label of another snippet holding the gesture, or null.</summary>
    public string? OwnedBy(HotkeyGesture gesture, long? exceptId = null) =>
        _store?.Snippets.FirstOrDefault(v => v.Snippet.Id != exceptId && v.Snippet.Shortcut == gesture)?.Snippet.Label;

    /// <summary>Hands an already-registered combination to a focused recorder.</summary>
    public bool TryRecord(HotkeyGesture gesture)
    {
        if (Recorder is not { } recorder || !ownsForeground()) return false;
        recorder(gesture);
        return true;
    }

    public void OnHotkey(int registrationId)
    {
        foreach (var (snippetId, entry) in _active)
        {
            if (entry.Id != registrationId) continue;
            if (!TryRecord(entry.Gesture)) Triggered?.Invoke(snippetId);
            return;
        }
    }

    public void Dispose()
    {
        if (_store is not null) _store.Changed -= OnStoreChanged;
        foreach (var entry in _active.Values) unregister(entry.Id);
        _active.Clear();
        _inactive.Clear();
        _store = null;
    }

    private void OnStoreChanged(object? sender, StoreChangedEventArgs args) => Sync();

    private void Sync()
    {
        var wanted = _store!.Snippets.Where(v => v.Snippet.Shortcut is not null)
            .ToDictionary(v => v.Snippet.Id, v => v.Snippet.Shortcut!.Value);
        foreach (var (snippetId, entry) in _active.ToArray())
        {
            if (wanted.TryGetValue(snippetId, out var gesture) && gesture == entry.Gesture) continue;
            unregister(entry.Id);
            _active.Remove(snippetId);
        }

        _inactive.RemoveWhere(id => !wanted.ContainsKey(id));
        foreach (var (snippetId, gesture) in wanted)
        {
            if (_active.ContainsKey(snippetId)) continue;
            var registration = _nextId++;
            if (register(registration, gesture))
            {
                _active[snippetId] = (registration, gesture);
                _inactive.Remove(snippetId);
            }
            else if (_inactive.Add(snippetId)) AppLog.Info("snippet_shortcut_failed", $"id={snippetId}");
        }
    }
}
