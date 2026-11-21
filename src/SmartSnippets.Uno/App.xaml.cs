using Microsoft.UI.Xaml;
using SmartSnippets.Core.Logging;
namespace SmartSnippets.Uno;
public partial class App : Application
{
    private readonly UnoAppHost _host = new(new WindowsHostBoundary(), AppProfile.OpenDefault);
    public App()
    {
        InitializeComponent();
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, e) => { AppLog.Error("task_unobserved_exception", e.Exception); e.SetObserved(); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLog.Error("domain_unhandled_exception", e.ExceptionObject as Exception);
    }
    // Keep the app alive after a UI error XAML reports as recoverable; logs type and HRESULT only.
    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        AppLog.Error("ui_unhandled_exception", e.Exception);
        e.Handled = true;
        try { Controls.HoverDetailsSurface.CancelActive(); }
        catch (Exception ex) { AppLog.Error("ui_unhandled_recovery_failed", ex); }
    }
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        await _host.StartAsync(Program.StartInBackground, Program.InitialOptions);
#if SMARTSNIPPETS_MEASURE
        _host.StartMeasurementCommands();
#endif
        Program.Activations.Attach(new Services.UiDispatcher(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()),
            options => _host.ApplyLaunchOptionsAsync(options));
    }
}
