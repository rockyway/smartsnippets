namespace SmartSnippets.Uno;

/// <summary>The running executable's product version, read from its file resources (no reflection).</summary>
internal static class AppVersionInfo
{
    internal static string Current { get; } = Read();

    private static string Read()
    {
        try
        {
            if (Environment.ProcessPath is not { } path) return string.Empty;
            var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion ?? string.Empty;
            // Release builds append "+<commit>"; users only need the version.
            var plus = version.IndexOf('+');
            return plus < 0 ? version : version[..plus];
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }
}
