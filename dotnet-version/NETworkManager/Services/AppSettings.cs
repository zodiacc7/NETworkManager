using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NETworkManager.Services;

/// <summary>
/// User preferences, persisted as plain JSON under <c>%APPDATA%\NETworkManager\settings.json</c>.
/// Everything has a safe default so a missing or corrupted file never blocks startup.
/// </summary>
public sealed class AppSettings
{
    // ------------------------------------------------------------- appearance
    /// <summary>"en" or "fa".</summary>
    public string Language { get; set; } = "en";

    /// <summary>"dark" or "light".</summary>
    public string Theme { get; set; } = ThemeManager.DarkMode;

    /// <summary>Identifier of the accent palette (see <see cref="ThemeManager.Accents"/>).</summary>
    public string Accent { get; set; } = ThemeManager.DefaultAccentId;

    // --------------------------------------------------------------- scanner
    public string DefaultHosts { get; set; } = "127.0.0.1";
    public string DefaultPorts { get; set; } = "80,443,1080,3128,8080,8443";
    public int TimeoutMs { get; set; } = 2500;
    public int Concurrency { get; set; } = 128;

    // ---------------------------------------------------------- monitor/history
    public int MonitorIntervalSeconds { get; set; } = 15;
    public bool SaveHistory { get; set; } = true;
    public int HistoryLimit { get; set; } = 60;

    // ----------------------------------------------------------------- storage
    [JsonIgnore]
    public static string RootDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NETworkManager");

    [JsonIgnore]
    public static string FilePath => Path.Combine(RootDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
            if (loaded is null) return new AppSettings();

            // Normalise anything a hand-edited file could break.
            var defaults = new AppSettings();
            loaded.Language = loaded.Language == "fa" ? "fa" : "en";
            loaded.Theme = loaded.Theme == ThemeManager.LightMode ? ThemeManager.LightMode : ThemeManager.DarkMode;
            if (!ThemeManager.IsValidAccent(loaded.Accent)) loaded.Accent = defaults.Accent;
            loaded.TimeoutMs = Math.Clamp(loaded.TimeoutMs, 100, 30_000);
            loaded.Concurrency = Math.Clamp(loaded.Concurrency, 1, 512);
            loaded.MonitorIntervalSeconds = Math.Clamp(loaded.MonitorIntervalSeconds, 3, 600);
            loaded.HistoryLimit = Math.Clamp(loaded.HistoryLimit, 5, 500);
            if (string.IsNullOrWhiteSpace(loaded.DefaultHosts)) loaded.DefaultHosts = defaults.DefaultHosts;
            if (string.IsNullOrWhiteSpace(loaded.DefaultPorts)) loaded.DefaultPorts = defaults.DefaultPorts;
            return loaded;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(RootDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Settings are a convenience; failing to persist must never crash the scan.
        }
    }

    /// <summary>Overwrite every value with a fresh default instance (used by "reset").</summary>
    public void ResetToDefaults()
    {
        var d = new AppSettings();
        Language = d.Language;
        Theme = d.Theme;
        Accent = d.Accent;
        DefaultHosts = d.DefaultHosts;
        DefaultPorts = d.DefaultPorts;
        TimeoutMs = d.TimeoutMs;
        Concurrency = d.Concurrency;
        MonitorIntervalSeconds = d.MonitorIntervalSeconds;
        SaveHistory = d.SaveHistory;
        HistoryLimit = d.HistoryLimit;
    }
}
