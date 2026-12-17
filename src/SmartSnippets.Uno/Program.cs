using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using SmartSnippets.Core.Logging;
using SmartSnippets.Presentation.Navigation;

namespace SmartSnippets.Uno;

public static class Program
{
    private static AppInstance? _instance;
    private static EventHandler<AppActivationArguments>? _activated;
    internal static ActivationQueue Activations { get; } = new();
#if SMARTSNIPPETS_MEASURE
    private static readonly string InstanceKey = AppProfile.Identity;
#else
    private const string InstanceKey = AppProfile.Identity;
#endif

    internal static bool StartInBackground { get; private set; }

    internal static LaunchOptions InitialOptions { get; private set; } = new(null, false, null);


    [STAThread]
    private static void Main(string[] args)
    {
#if !SMARTSNIPPETS_MEASURE
        // Must run before any other startup work: installer hooks launch this exe with --veloapp-* arguments.
        // Velopack's own auto-apply is off because it runs before the single-instance check, where a second launch
        // would swap the files under the running instance. ApplyPendingUpdate below does it once this process owns
        // the instance key.
        Velopack.VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnBeforeUninstallFastCallback(_ => Services.InstallerHooks.RemoveStartupEntry())
            .Run();
#endif
        WinRT.ComWrappersSupport.InitializeComWrappers();

        StartInBackground = args.Contains("--background", StringComparer.OrdinalIgnoreCase);
        InitialOptions = LaunchOptions.Parse(args);


        WaitForPreviousInstance();
        var mainInstance = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (!mainInstance.IsCurrent)
        {
            AppLog.Info("second_instance_redirect");
            if (!StartInBackground || InitialOptions.HasRequest)
            {
                Redirect(mainInstance);
            }

            return;
        }

#if !SMARTSNIPPETS_MEASURE
        // An update downloaded by an earlier run is applied here, because Windows sign-out and shutdown end the app
        // without running its Exit path. This restarts the app (same arguments) and does not return when it applies.
        if (AdministratorRestart.PreviousProcessId(args) is null) Services.VelopackUpdateEngine.ApplyPendingUpdate(args);
#endif
        _instance = mainInstance;
        _activated = (_, activation) =>
        {
            var launch = activation.Data as Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs;
            var options = launch is null ? new LaunchOptions(null, false, null)
                : LaunchOptions.Parse(LaunchOptions.SplitCommandLine(launch.Arguments));
            Activations.Enqueue(options);
        };
        mainInstance.Activated += _activated;
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }

    internal static void StopActivations()
    {
        Activations.Close();
        if (_instance is not null && _activated is not null) _instance.Activated -= _activated;
        _instance = null; _activated = null;
    }

    // Restart-as-administrator hand-off: the old instance is exiting, so wait for it before claiming the instance key.
    private static void WaitForPreviousInstance()
    {
        if (AdministratorRestart.PreviousProcessId(Environment.GetCommandLineArgs()) is not { } pid)
        {
            return;
        }

        try
        {
            using var previous = Process.GetProcessById(pid);
            var exited = previous.WaitForExit(TimeSpan.FromSeconds(5));
            AppLog.Info("after_pid_wait", $"exited={exited}");
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
        catch (Exception ex)
        {
            AppLog.Error("after_pid_wait_failed", ex);
        }
    }

    // RedirectActivationToAsync completes through the apartment, so it runs on a worker thread
    // while this STA thread blocks in Join, which keeps pumping COM messages.
    private static void Redirect(AppInstance mainInstance)
    {
        var worker = new Thread(() =>
        {
            try
            {
                var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
                mainInstance.RedirectActivationToAsync(activation).AsTask().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                AppLog.Error("redirect_failed", ex);
            }
        });
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        worker.Join(TimeSpan.FromSeconds(10));
    }
}
