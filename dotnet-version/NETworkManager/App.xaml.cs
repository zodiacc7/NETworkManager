using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using NETworkManager.Services;

namespace NETworkManager;

/// <summary>
/// Application entry point. The window is created here rather than through <c>StartupUri</c> so a
/// failure during construction is reported instead of silently ending the process, and so every
/// unhandled exception — UI thread, background task or finalizer — leaves a line in the log.
/// </summary>
public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        CrashLog.Start();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        base.OnStartup(e);

        MainWindow window;
        try
        {
            window = new MainWindow();
        }
        catch (Exception ex)
        {
            // Most often a missing/mismatched .NET Desktop Runtime symptom is a silent exit; this
            // path only runs for real managed failures such as a broken theme dictionary.
            CrashLog.Report(ex, "ساخت پنجره اصلی / main window construction");
            Shutdown(1);
            return;
        }

        MainWindow = window;
        window.Show();
        CrashLog.Write("ready — main window shown");
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = CrashLog.Report(e.Exception, "رشتهٔ رابط کاربری / UI thread");
    }

    private static void OnDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex) CrashLog.Report(ex, "حوضچهٔ اپ‌دامین / AppDomain");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashLog.Write($"task: {e.Exception?.GetBaseException().Message}");
        e.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CrashLog.Write($"exit code {e.ApplicationExitCode}");
        base.OnExit(e);
    }
}
