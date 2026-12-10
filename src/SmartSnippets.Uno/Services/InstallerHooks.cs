using System.Runtime.Versioning;
using System.Security;

namespace SmartSnippets.Uno.Services;

/// <summary>Work the installer asks the app to do while it runs hooks, before the app has started normally.</summary>
internal static class InstallerHooks
{
    [SupportedOSPlatform("windows")]
    internal static void RemoveStartupEntry() => RemoveStartupEntry(new StartupRegistration());

    // Removes the Start at login entry only when it points at this executable, so an entry owned by another
    // copy (for example a zip install) is left alone. Hooks have a short time limit and no UI.
    internal static void RemoveStartupEntry(StartupRegistration registration)
    {
        try
        {
            if (registration.IsEnabled()) registration.Disable();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
        }
    }
}
