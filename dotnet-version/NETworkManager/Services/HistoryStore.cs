using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NETworkManager.Models;

namespace NETworkManager.Services;

/// <summary>One completed scan, stored as a single JSON document.</summary>
public sealed class HistoryEntry
{
    public string Id { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public DateTime FinishedAt { get; set; }
    public string Hosts { get; set; } = "";
    public string Ports { get; set; } = "";
    public int Checks { get; set; }
    public int Open { get; set; }
    public int Verified { get; set; }
    public string Mode { get; set; } = "pipeline";
    public int Rules { get; set; }
    public List<ScanResult> Results { get; set; } = new();
    public List<VerifiedProxy> Proxies { get; set; } = new();

    [JsonIgnore] public TimeSpan Duration => FinishedAt >= StartedAt ? FinishedAt - StartedAt : TimeSpan.Zero;
    [JsonIgnore] public int HostCount => Hosts.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Length;

    // Pre-formatted values: XAML StringFormat with escaped colons is easy to get wrong,
    // and the grid must render the same text regardless of the OS culture.
    [JsonIgnore] public string StartedText => StartedAt.ToString("yyyy-MM-dd  HH:mm", CultureInfo.InvariantCulture);
    [JsonIgnore] public string DurationText =>
        Duration.ToString(Duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
}

/// <summary>
/// File-backed scan archive under <c>%APPDATA%\NETworkManager\history</c>. One JSON file per scan
/// keeps the format trivially inspectable and lets a corrupt file be skipped instead of losing
/// the whole history.
/// </summary>
public static class HistoryStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static string FolderPath => Path.Combine(AppSettings.RootDirectory, "history");

    private static bool IsSafeId(string id) =>
        id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static HistoryEntry? Save(HistoryEntry entry, int limit)
    {
        try
        {
            Directory.CreateDirectory(FolderPath);
            if (string.IsNullOrEmpty(entry.Id) || !IsSafeId(entry.Id)) return null;
            File.WriteAllText(Path.Combine(FolderPath, entry.Id + ".json"), JsonSerializer.Serialize(entry, Options));
            Trim(limit);
            return entry;
        }
        catch
        {
            return null;
        }
    }

    public static List<HistoryEntry> LoadAll(int limit)
    {
        var list = new List<HistoryEntry>();
        try
        {
            if (!Directory.Exists(FolderPath)) return list;
            foreach (var file in new DirectoryInfo(FolderPath).GlobJson().OrderByDescending(f => f.Name))
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<HistoryEntry>(File.ReadAllText(file.FullName), Options);
                    if (entry is not null && !string.IsNullOrEmpty(entry.Id)) list.Add(entry);
                }
                catch
                {
                    // ignore unreadable individual files
                }
            }
        }
        catch
        {
            // unreadable folder -> empty history
        }

        if (limit > 0 && list.Count > limit) list.RemoveRange(limit, list.Count - limit);
        return list;
    }

    public static bool Delete(string id)
    {
        if (!IsSafeId(id)) return false;
        try
        {
            var path = Path.Combine(FolderPath, id + ".json");
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static int Clear()
    {
        var removed = 0;
        try
        {
            if (!Directory.Exists(FolderPath)) return 0;
            foreach (var file in new DirectoryInfo(FolderPath).GlobJson())
            {
                try { File.Delete(file.FullName); removed++; } catch { /* locked or gone */ }
            }
        }
        catch { /* nothing to do */ }
        return removed;
    }

    private static void Trim(int limit)
    {
        if (limit <= 0) return;
        try
        {
            var files = new DirectoryInfo(FolderPath).GlobJson().OrderByDescending(f => f.Name).Skip(limit).ToList();
            foreach (var file in files)
            {
                try { File.Delete(file.FullName); } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
    }

    public static string NewId(DateTime startedAt) =>
        startedAt.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) +
        "-" + Guid.NewGuid().ToString("N")[..6];
}

internal static class DirectoryEnumeration
{
    public static IEnumerable<FileInfo> GlobJson(this DirectoryInfo directory) =>
        directory.Exists ? directory.EnumerateFiles("*.json") : Array.Empty<FileInfo>();
}
