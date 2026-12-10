namespace SmartSnippets.Presentation.Tests;

/// <summary>Source regression guards for the snippet editor layout and the narrow Back button; not rendered evidence.</summary>
public sealed class EditorLayoutSourceTests
{
    private static string Source(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "UiContracts", path));

    [Fact]
    public void BackToListResolvesUnsavedEditsBeforeLeavingTheEditor()
    {
        var source = Source("SnippetsPage.xaml.cs");
        var start = source.IndexOf("private async Task BackToListAsync()", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("\n    private ", start + 10, StringComparison.Ordinal);
        var seam = source[start..end];
        var guard = seam.IndexOf("await vm.CanLeaveAsync()", StringComparison.Ordinal);
        Assert.True(guard >= 0);
        Assert.True(guard < seam.IndexOf("_narrowShowsEditor = false", StringComparison.Ordinal));
        Assert.Contains("RunOperation(BackToListAsync)", source);
    }

    [Fact]
    public void PasswordToggleSitsBelowTextAndHintIsATooltipOnly()
    {
        var xaml = Source("Controls/SnippetEditor.xaml");
        Assert.True(xaml.IndexOf("x:Name=\"SnippetTextBox\"", StringComparison.Ordinal)
            < xaml.IndexOf("x:Name=\"PasswordCheckBox\"", StringComparison.Ordinal));
        Assert.Contains("ToolTipService.ToolTip=\"{x:Bind PasswordAccountHint}\"", xaml);
        Assert.DoesNotContain("<TextBlock Text=\"{x:Bind PasswordAccountHint}\"", xaml);
    }

    [Fact]
    public void MainWindowHasNoShortcutStatusHeader()
    {
        var xaml = Source("MainWindow.xaml");
        Assert.DoesNotContain("NativeStatusText", xaml);
        Assert.DoesNotContain("<NavigationView.Header>", xaml);
        Assert.Contains("AlwaysShowHeader=\"False\"", xaml);
    }
}
