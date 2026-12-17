using SmartSnippets.Core.Data;
using SmartSnippets.Core.Domain;
using SmartSnippets.Core.Porting;
using SmartSnippets.Core.Settings;
using SmartSnippets.Core.Store;

namespace SmartSnippets.Core.Tests.Data;

public sealed class SnippetShortcutPersistenceTests
{
    private static readonly HotkeyGesture Gesture = new(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, '1');

    private static SnippetStore Open(TempDatabase db)
    {
        new Migrator(db.Factory).MigrateToLatest();
        var store = new SnippetStore(db.Factory, TimeProvider.System);
        store.Load();
        return store;
    }

    private static SnippetDraft Draft(string text, HotkeyGesture? shortcut) => new(text, text, true, null, "", false, shortcut);

    [Fact]
    public void Shortcut_survives_reload_and_can_be_cleared()
    {
        using var db = new TempDatabase();
        var store = Open(db);
        var id = store.CreateSnippet(Draft("one", Gesture)).Value!.Id;
        Assert.Equal(Gesture, Open(db).Snippets.Single().Snippet.Shortcut);

        Assert.True(store.UpdateSnippet(id, Draft("one", null)).Success);
        Assert.Null(Open(db).Snippets.Single().Snippet.Shortcut);
    }

    [Fact]
    public void Duplicate_and_reserved_shortcuts_are_refused()
    {
        using var db = new TempDatabase();
        var store = Open(db);
        store.CreateSnippet(Draft("one", Gesture));

        Assert.Equal(ValidationError.ShortcutDuplicate, store.CreateSnippet(Draft("two", Gesture)).Error);
        Assert.Equal(ValidationError.ShortcutInvalid,
            store.CreateSnippet(Draft("two", new(HotkeyGesture.ModControl, 'V'))).Error);
        Assert.Single(store.Snippets);
    }

    [Fact]
    public void Export_then_import_restores_shortcuts_and_drops_conflicts()
    {
        using var source = new TempDatabase();
        var store = Open(source);
        store.CreateSnippet(Draft("one", Gesture));
        var json = NativeExport.Write(store.Folders, store.Snippets, DateTimeOffset.UnixEpoch).Utf8Json!;
        var parsed = ImportParser.Parse(json, DateTimeOffset.UnixEpoch).Parsed!;

        using var clean = new TempDatabase();
        var target = Open(clean);
        Assert.Equal(0, SnippetImport.Commit(parsed, target).ShortcutsDropped);
        Assert.Equal(Gesture, target.Snippets.Single().Snippet.Shortcut);

        using var taken = new TempDatabase();
        var other = Open(taken);
        var summary = SnippetImport.Commit(parsed, other, _ => false);
        Assert.Equal((1, 1), (summary.Imported, summary.ShortcutsDropped));
        Assert.Null(other.Snippets.Single().Snippet.Shortcut);
    }
}
