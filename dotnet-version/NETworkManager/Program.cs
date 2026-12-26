using System;
using System.Windows;
using NETworkManager.Services;

namespace NETworkManager;

/// <summary>
/// Explicit entry point. WPF's generated <c>Main</c> loads <c>App.xaml</c> (palette + control
/// styles) before <c>Application.Run</c> starts, so an exception there happens before any handler
/// can be attached and the process simply exits — which looks exactly like "the exe does nothing".
/// Taking the entry point over means every startup failure is logged and reported instead.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main()
    {
        CrashLog.Start();
        try
        {
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
        catch (Exception ex)
        {
            // Also written to the Windows Application event log by WPF itself:
            // Event Viewer → Windows Logs → Application → source .NET Runtime.
            CrashLog.Report(ex, "راه‌اندازی برنامه / application startup");
            return 1;
        }
    }
}
