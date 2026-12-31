using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using NETworkManager.Models;

namespace NETworkManager.Services;

/// <summary>
/// File output for a run, matching the Python edition's <c>output/</c> folder: every check as CSV,
/// open ports as plain lines, and the verified proxies both as <c>type://host:port</c> and as a CSV
/// carrying the stability columns.
/// </summary>
public static class ExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string OutputDirectory => Path.Combine(AppSettings.RootDirectory, "output");

    public static string Csv(IEnumerable<ScanResult> results)
    {
        var sb = new StringBuilder("Host,Port,Status,LatencyMs,Service,Label,Exit,CheckedAt\r\n");
        foreach (var r in results)
        {
            sb.AppendLine(string.Join(',', Quote(r.Host), r.Port.ToString(CultureInfo.InvariantCulture), r.Status,
                r.LatencyMs.ToString(CultureInfo.InvariantCulture), Quote(r.Service), Quote(r.Label), Quote(r.Exit),
                r.CheckedAt.ToString("O", CultureInfo.InvariantCulture)));
        }
        return sb.ToString();
    }

    public static string VerifiedList(IEnumerable<VerifiedProxy> proxies, bool withScheme)
    {
        var lines = proxies.Select(p => withScheme ? p.Url : p.Plain);
        return string.Join("\r\n", lines);
    }

    public static string VerifiedCsv(IEnumerable<VerifiedProxy> proxies)
    {
        var sb = new StringBuilder("proxy,type,exit_ip,verified,stability,flaps,checks,avg_ms,method,checked_at\r\n");
        foreach (var p in proxies)
        {
            sb.AppendLine(string.Join(',', Quote(p.Plain), Quote(p.Type), Quote(p.ExitIp), "true",
                p.Stability.ToString(CultureInfo.InvariantCulture), p.Flaps.ToString(CultureInfo.InvariantCulture),
                Quote(p.Checks), p.AvgMs.ToString(CultureInfo.InvariantCulture), Quote(p.Method),
                p.At.ToString("O", CultureInfo.InvariantCulture)));
        }
        return sb.ToString();
    }

    public static string Json(IReadOnlyList<ScanResult> results, IReadOnlyList<VerifiedProxy> proxies, ScanRunInfo info)
    {
        var payload = new
        {
            startedAt = info.StartedAt.ToString("O", CultureInfo.InvariantCulture),
            finishedAt = info.FinishedAt.ToString("O", CultureInfo.InvariantCulture),
            durationMs = (long)info.Duration.TotalMilliseconds,
            mode = info.Mode,
            hosts = info.Hosts,
            ports = info.Ports,
            rules = info.Rules,
            portsChecked = info.PortsChecked,
            openPorts = info.OpenCount,
            verified = info.VerifiedCount,
            ramMb = Math.Round(info.RamMb, 1),
            results,
            proxies
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    /// <summary>Writes the standard artefacts and returns the file names that were created.</summary>
    public static List<string> WriteRun(ScanRunInfo info, IReadOnlyList<ScanResult> results, IReadOnlyList<VerifiedProxy> proxies)
    {
        var written = new List<string>();
        try
        {
            Directory.CreateDirectory(OutputDirectory);
            WriteIf(Path.Combine(OutputDirectory, "open_ports.txt"),
                string.Join("\r\n", results.Where(r => r.Status == "Open").Select(r => r.Host + ":" + r.Port)), written);
            WriteIf(Path.Combine(OutputDirectory, "results.csv"), Csv(results), written);
            WriteIf(Path.Combine(OutputDirectory, "verified_proxies.txt"), VerifiedList(proxies, true), written);
            WriteIf(Path.Combine(OutputDirectory, "verified_proxies.csv"), VerifiedCsv(proxies), written);
            WriteIf(Path.Combine(OutputDirectory, "run-" + info.StartedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json"),
                Json(results, proxies, info), written);
        }
        catch { /* output is best effort; everything is already visible in the window */ }
        return written;
    }

    public static bool SaveTo(string path, string content)
    {
        try
        {
            File.WriteAllText(path, content, new UTF8Encoding(true));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string Filter(bool persian) => persian
        ? "فایل CSV (*.csv)|*.csv|فایل متنی (*.txt)|*.txt|فایل JSON (*.json)|*.json|همهٔ فایل‌ها (*.*)|*.*"
        : "CSV file (*.csv)|*.csv|Text file (*.txt)|*.txt|JSON file (*.json)|*.json|All files (*.*)|*.*";

    private static void WriteIf(string path, string content, List<string> tracker)
    {
        File.WriteAllText(path, string.IsNullOrEmpty(content) ? "\r\n" : content + "\r\n", new UTF8Encoding(false));
        tracker.Add(Path.GetFileName(path));
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}

/// <summary>Metadata about one run, written into the JSON export.</summary>
public sealed class ScanRunInfo
{
    public DateTime StartedAt { get; init; }
    public DateTime FinishedAt { get; init; }
    public TimeSpan Duration => FinishedAt >= StartedAt ? FinishedAt - StartedAt : TimeSpan.Zero;
    public string Mode { get; init; } = "pipeline";
    public int Rules { get; init; }
    public int PortsChecked { get; init; }
    public int OpenCount { get; init; }
    public int VerifiedCount { get; init; }
    public double RamMb { get; init; }
    public string Ports { get; init; } = "";
    public string Hosts { get; init; } = "";
}
