using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MyDitto.App.Services;

namespace MyDitto.App;

public partial class App : Application
{
    private SingleInstance? _single;
    private AppHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _single = new SingleInstance();
        if (!_single.IsFirst)
        {
            _single.SignalFirstInstance(); // APP-2
            _single.Dispose();
            Shutdown();
            return;
        }

        Log.Init(AppPaths.Logs);
        Log.Info($"myDitto {typeof(App).Assembly.GetName().Version} starting " +
                 $"({(AppPaths.IsPortable ? "portable" : "installed")}, data in {AppPaths.DataDir})");
        if (AppPaths.PortableFallbackReason != null) Log.Warn(AppPaths.PortableFallbackReason);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        try
        {
            Theme.Apply(Resources);
            _host = new AppHost(this);
            _host.Start();
        }
        catch (Exception ex)
        {
            // Without a working host the app would linger invisibly (ShutdownMode is explicit): exit instead.
            Log.Error("Startup failed", ex);
            MessageBox.Show($"myDitto could not start.\n\n{ex.Message}", "myDitto", MessageBoxButton.OK, MessageBoxImage.Error);
            _host?.Dispose();
            _host = null;
            Shutdown(1);
            return;
        }
        var host = _host;
        _single.Listen(() => Dispatcher.BeginInvoke(() => host.ShowPopup(Native.WindowHelper.Foreground)));
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true; // REL-1: never crash on a single failure
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        _single?.Dispose();
        Log.Info("myDitto exited");
        base.OnExit(e);
    }
}
