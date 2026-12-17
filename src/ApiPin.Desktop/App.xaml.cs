using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using ApiPin.Storage.Logging;
using ApiPin.UI;
using ApiPin.UI.Services;
using ApiPin.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ApiPin.Desktop;

public partial class App : Application
{
    private ServiceProvider? _services;
    private ILogger? _log;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Report crashes even if start-up itself fails.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) ReportCrash(ex, "unhandled exception", fatal: args.IsTerminating);
        };
        TaskScheduler.UnobservedTaskException += (_, args) => _log?.LogError(args.Exception, "Unobserved task exception");

        var host = new DesktopAppHost();
        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
#if DEBUG
            logging.SetMinimumLevel(LogLevel.Debug);
#endif
            logging.AddProvider(new FileLoggerProvider(FileLoggerProvider.DefaultDirectory));
        });
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        services.AddSingleton<IPlatformServices, WpfPlatformServices>();
        services.AddSingleton<IAppHost>(host);
        // ApiPin.exe [workspace-folder] opens that workspace instead of the last one.
        services.AddApiPin(startupWorkspace: e.Args.FirstOrDefault());
        _services = services.BuildServiceProvider();
        host.BeforeRestart = () => _services.GetRequiredService<WorkspaceState>().SaveNow();

        _log = _services.GetRequiredService<ILoggerFactory>().CreateLogger("ApiPin.Desktop");
        _log.LogInformation("ApiPin {Version} starting ({Host})", AppVersion.Display, host.HostName);

        new MainWindow(_services).Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the app running: most UI-thread errors are recoverable, and the open tabs are worth keeping.
        e.Handled = true;
        ReportCrash(e.Exception, "UI thread", fatal: false);
    }

    /// <summary>Saves a crash report and tells the user where it is, offering to open the logs folder.</summary>
    private void ReportCrash(Exception exception, string context, bool fatal)
    {
        _log?.LogCritical(exception, "Unhandled exception ({Context})", context);
        if (fatal) TrySaveTabs();
        var path = CrashLog.Write(exception, context, version: AppVersion.Display);

        var message = (fatal
                ? "ApiPin ran into an unexpected error and has to close. Your open tabs were saved."
                : "ApiPin ran into an unexpected error. You can keep working, but save your changes soon.")
            + $"\n\n{exception.GetType().Name}: {exception.Message}"
            + (path is null ? "" : $"\n\nDetails were saved to:\n{path}\n\nOpen the logs folder?");
        try
        {
            var answer = MessageBox.Show(message, "ApiPin", path is null ? MessageBoxButton.OK : MessageBoxButton.YesNo, MessageBoxImage.Error);
            if (answer == MessageBoxResult.Yes && path is not null)
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", path } })?.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // No UI to show the message on; the crash file is still there.
        }
    }

    private void TrySaveTabs()
    {
        try { _services?.GetService<WorkspaceState>()?.SaveNow(); }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _log?.LogInformation("ApiPin exiting");
        _services?.Dispose();
        base.OnExit(e);
    }
}
