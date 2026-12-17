using SmartSnippets.Core.Data;
using SmartSnippets.Core.Domain;
using SmartSnippets.Core.Settings;
using SmartSnippets.Core.Store;
using SmartSnippets.Presentation.Services;
using SmartSnippets.Presentation.Tests.Fakes;
using SmartSnippets.Presentation.ViewModels;

namespace SmartSnippets.Presentation.Tests;

public sealed class SnippetShortcutServiceTests : IDisposable
{
    private static readonly HotkeyGesture One = new(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, '1');
    private static readonly HotkeyGesture Two = new(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, '2');

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ss-shortcut-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<int, HotkeyGesture> _registered = [];
    private readonly HashSet<HotkeyGesture> _takenElsewhere = [];
    private readonly SnippetStore _store;
    private readonly SnippetShortcutService _service;
    private bool _foreground;

    public SnippetShortcutServiceTests()
    {
        var factory = new SqliteConnectionFactory(Path.Combine(_directory, "test.db"));
        new Migrator(factory).MigrateToLatest();
        _store = new SnippetStore(factory, TimeProvider.System);
        _store.Load();
        _service = new SnippetShortcutService(
            (id, gesture) => !_takenElsewhere.Contains(gesture) && !_registered.ContainsValue(gesture) && _registered.TryAdd(id, gesture),
            id => _registered.Remove(id), () => HotkeyGesture.Default, () => _foreground);
        _service.Start(_store);
    }

    public void Dispose()
    {
        _service.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, true);
    }

    private long Add(string text, HotkeyGesture? shortcut) =>
        _store.CreateSnippet(new SnippetDraft(text, text, true, null, "", false, shortcut)).Value!.Id;

    [Fact]
    public void Registrations_follow_the_store_and_fire_the_owning_snippet()
    {
        long pressed = 0;
        _service.Triggered = id => pressed = id;
        var id = Add("one", One);
        _service.OnHotkey(_registered.Single().Key);
        Assert.Equal(id, pressed);

        _store.UpdateSnippet(id, new SnippetDraft("one", "one", true, null, "", false, Two));
        Assert.Equal(Two, _registered.Single().Value);

        _store.DeleteSnippet(id);
        Assert.Empty(_registered);
    }

    [Fact]
    public void Validation_names_the_owner_of_a_conflict()
    {
        var id = Add("one", One);
        _takenElsewhere.Add(Two);

        Assert.Contains("one", _service.Validate(One, null));
        Assert.Null(_service.Validate(One, id));
        Assert.Contains("Another app", _service.Validate(Two, null));
        Assert.Contains("popup", _service.Validate(HotkeyGesture.Default, null));
        Assert.Contains("reserved", _service.Validate(new(HotkeyGesture.ModControl, 'V'), null));
    }

    [Fact]
    public async Task Editor_refuses_a_conflict_and_keeps_an_inactive_shortcut_on_save()
    {
        _takenElsewhere.Add(Two);
        var id = Add("held", Two);
        Add("one", One);
        using var editor = new SnippetEditorViewModel(_store, new ScriptedDialogService(), id, shortcuts: _service);
        Assert.True(editor.ShowShortcutInactive);

        editor.Text = "changed";
        Assert.True(await editor.SaveAsync());
        Assert.Equal(Two, editor.Shortcut);

        editor.SetShortcut(One);
        Assert.Contains("one", editor.ShortcutError);
        Assert.Equal(Two, editor.Shortcut);

        // A stray bare key neither enters the draft nor hides why the combination was refused.
        editor.SetShortcut(new(0, '1'));
        Assert.Contains("one", editor.ShortcutError);
        Assert.Equal(Two, editor.Shortcut);
    }

    [Fact]
    public void Focused_recorder_receives_a_registered_combination_instead_of_pasting()
    {
        Add("one", One);
        var pressed = 0;
        HotkeyGesture? recorded = null;
        _service.Triggered = _ => pressed++;
        _service.Recorder = gesture => recorded = gesture;

        _foreground = true;
        _service.OnHotkey(_registered.Single().Key);
        Assert.Equal((One, 0), (recorded!.Value, pressed));

        _foreground = false;
        _service.OnHotkey(_registered.Single().Key);
        Assert.Equal(1, pressed);
    }
}
