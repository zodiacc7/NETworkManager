using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace NETworkManager.Services;

/// <summary>
/// Startup and crash trail. A WPF application that throws while its window is being built simply
/// vanishes — from the outside that is indistinguishable from "the exe does not run" — so every
/// launch, and every unhandled exception, is appended to <c>startup.log</c> under
/// <c>%APPDATA%\NETworkManager</c> (falling back to the temp folder when that is not writable).
/// </summary>
public static class CrashLog
{
    private static readonly object Gate = new();
    private static readonly StringBuilder Deferred = new();
    private static int _reported;

    /// <summary>Folded log file: the app data folder first, the temp folder as a fallback.</summary>
    public static string LogPath { get; private set; } = "";

    /// <summary>Version reported in the window title, resolved once for the log header.</summary>
    public static string Version { get; } =
        typeof(CrashLog).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static void Start()
    {
        lock (Gate)
        {
            LogPath = PickPath();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.AppendAllText(LogPath,
                    $"{Stamp()}  start  v{Version}  {RuntimeInformation.FrameworkDescription}  " +
                    $"{RuntimeInformation.OSDescription}  pid {Environment.ProcessId}  " +
                    $"args {(Environment.GetCommandLineArgs().Length > 1 ? string.Join(' ', Environment.GetCommandLineArgs()[1..]) : "-")}\r\n",
                    Encoding.UTF8);
                FlushDeferred();
            }
            catch { /* a broken log must never be the reason the app will not open */ }
        }
    }

    /// <summary>One timestamped line in the log; safe to call before the log file is resolved.</summary>
    public static void Write(string line)
    {
        lock (Gate)
        {
            if (string.IsNullOrEmpty(LogPath))
            {
                Deferred.Append(line).Append('\n');
                return;
            }
            try { File.AppendAllText(LogPath, $"{Stamp()}  {line}\r\n", Encoding.UTF8); Trim(); }
            catch { /* ignored on purpose */ }
        }
    }

    /// <summary>
    /// Logs a failure and, the first three times, shows it in a dialog. Returns whether the caller
    /// may swallow the exception and stay alive — later duplicates are only logged.
    /// </summary>
    public static bool Report(Exception error, string where)
    {
        Write($"UNHANDLED ({where}): {error}");
        if (Interlocked.Increment(ref _reported) > 3) return true;

        var detail = $"{where}\r\n{error.GetType().Name}: {error.Message}\r\n\r\n" +
                     $"لاگ کامل: {LogPath}\r\nFull log: {LogPath}";
        try
        {
            MessageBox.Show(detail,
                "NETworkManager — خطای غیرمنتظره / Unexpected error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch { /* the dialog is a courtesy; the log already has the truth */ }
        return true;
    }

    private static void FlushDeferred()
    {
        if (Deferred.Length == 0) return;
        File.AppendAllText(LogPath, $"{Stamp()}  {Deferred}", Encoding.UTF8);
        Deferred.Clear();
    }

    /// <summary>Keeps the trail small: the last 400 KB are enough to explain any launch.</summary>
    private static void Trim()
    {
        try
        {
            var info = new FileInfo(LogPath);
            if (info.Length < 400 * 1024) return;
            var all = File.ReadAllLines(LogPath);
            File.WriteAllLines(LogPath, all[(all.Length - 2000)..], Encoding.UTF8);
        }
        catch { /* best effort */ }
    }

    private static string PickPath()
    {
        foreach (var folder in new[] { AppSettings.RootDirectory, Path.GetTempPath() })
        {
            try
            {
                if (folder.Length == 0) continue;
                var candidate = Path.Combine(folder, "startup.log");
                Directory.CreateDirectory(Path.GetDirectoryName(candidate)!);
                return candidate;
            }
            catch { /* that location is not writable, try the next one */ }
        }
        return Path.Combine(Path.GetTempPath(), "NETworkManager-startup.log");
    }

    private static string Stamp() =>
        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
}
