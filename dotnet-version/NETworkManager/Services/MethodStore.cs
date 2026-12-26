using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NETworkManager.Models;

namespace NETworkManager.Services;

/// <summary>
/// A saved scan profile ("متود" in the Python edition): a name plus a port expression.
/// Ported from <c>python-version/methods.json</c> so both editions read the same idea,
/// but stored per-user under <c>%APPDATA%\NETworkManager\methods.json</c>.
/// </summary>
public sealed class ScanMethod
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string Ports { get; set; } = "";
    public string Description { get; set; } = "";
    public string DescriptionEn { get; set; } = "";

    [JsonIgnore] public int PortCount => PortSpec.Count(Ports);

    /// <summary>Display label for the active UI language.</summary>
    public string Label(bool persian) =>
        persian && Name.Length > 0 ? Name : (NameEn.Length > 0 ? NameEn : Name);

    public string Detail(bool persian) =>
        persian && Description.Length > 0 ? Description : (DescriptionEn.Length > 0 ? DescriptionEn : Description);

    public ScanMethod Clone() => new()
    {
        Id = Id, Name = Name, NameEn = NameEn, Ports = Ports, Description = Description, DescriptionEn = DescriptionEn
    };
}

/// <summary>One queued target: which host(s), which port set, and a free-form label.</summary>
public sealed class TargetRule
{
    public string Target { get; set; } = "";
    public string MethodId { get; set; } = "";
    public string CustomPorts { get; set; } = "";
    public string Label { get; set; } = "";

    /// <summary>Ports this rule expands to: the custom expression wins, otherwise the method's.</summary>
    public List<int> ResolvePorts(IReadOnlyList<ScanMethod> methods)
    {
        if (!string.IsNullOrWhiteSpace(CustomPorts)) return PortSpec.Parse(CustomPorts);
        var method = methods.FirstOrDefault(m => m.Id == MethodId);
        return method is null ? new List<int>() : PortSpec.Parse(method.Ports);
    }
}

/// <summary>
/// Load/save for scan profiles with the defaults shipped by the Python edition, so a first run
/// of either app offers the same five profiles.
/// </summary>
public static class MethodStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string FilePath => Path.Combine(AppSettings.RootDirectory, "methods.json");

    public static IReadOnlyList<ScanMethod> Defaults() => new List<ScanMethod>
    {
        New("method-1", "متود ۱ - تک پورت SSH (22)", "Method 1 - Single SSH Port (22)", "22",
            "اسکن سریع پورت ۲۲", "Quick scan for port 22"),
        New("method-2", "متود ۲ - پورت‌های وب و SSH (22 443 80)", "Method 2 - Web & SSH (22 443 80)", "22 443 80",
            "پورت‌های کلیدی 22، 443 و 80", "Core ports 22, 443, and 80"),
        New("method-3", "متود ۳ - رنج پورت ۱ تا ۱۰۰۰", "Method 3 - Port Range 1-1000", "1-1000",
            "اسکن کامل پورت‌های ۱ تا ۱۰۰۰", "Full scan of ports 1-1000"),
        New("method-proxy-common", "متود ۴ - پورت‌های رایج پراکسی (HTTP/SOCKS)", "Method 4 - Common Proxy Ports",
            "80 81 443 1080 1081 10808 10809 2080 3128 7890 8000 8080 8081 8118 8443 8888 9050 9150",
            "پرتکرارترین پورت‌های پراکسی HTTP و SOCKS", "Most frequent HTTP & SOCKS proxy ports"),
        New("method-wide", "متود ۵ - پورت‌های مدیریتی", "Method 5 - Administrative Ports",
            "21 22 23 25 53 110 135 139 445 1433 3306 3389 5432 5900 6379 9200 11211 27017",
            "سرویس‌های مدیریتی و پایگاه داده", "Admin and database services"),
    };

    private static ScanMethod New(string id, string name, string nameEn, string ports, string description, string descriptionEn) =>
        new() { Id = id, Name = name, NameEn = nameEn, Ports = ports, Description = description, DescriptionEn = descriptionEn };

    public static List<ScanMethod> Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                var seeded = Defaults().ToList();
                Save(seeded);
                return seeded;
            }
            var loaded = JsonSerializer.Deserialize<List<ScanMethod>>(File.ReadAllText(FilePath), Options);
            if (loaded is null || loaded.Count == 0) return Defaults().ToList();
            loaded.RemoveAll(m => string.IsNullOrWhiteSpace(m.Id) || string.IsNullOrWhiteSpace(m.Ports));
            return loaded.Count > 0 ? loaded : Defaults().ToList();
        }
        catch
        {
            return Defaults().ToList();
        }
    }

    public static bool Save(IList<ScanMethod> methods)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.RootDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(methods, Options));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string NewId(string name)
    {
        var slug = new string(name.Trim().ToLowerInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        if (slug.Length > 24) slug = slug[..24];
        if (slug.Length == 0) slug = "method";
        return $"{slug}-{DateTime.Now:HHmmss}";
    }

    /// <summary>
    /// Expands the queued rules into concrete (host, port) work items. Mirrors
    /// <c>count_and_validate_targets</c>: a rule with an unresolvable port set is reported
    /// instead of silently contributing nothing.
    /// </summary>
    public static List<WorkItem> Expand(IEnumerable<TargetRule> rules, IReadOnlyList<ScanMethod> methods)
    {
        var items = new List<WorkItem>();
        foreach (var rule in rules)
        {
            var ports = rule.ResolvePorts(methods);
            if (ports.Count == 0) continue;

            var label = Clamp(rule.Label);
            var method = MethodLabel(methods, rule, ports.Count);
            foreach (var target in TargetSpec.Parse(rule.Target))
            {
                // an explicit ip:port in the rule beats both the method and the port override
                var chosen = target.Port is int explicitPort ? new List<int> { explicitPort } : ports;
                foreach (var port in chosen)
                    items.Add(new WorkItem(target.Host, port, label, method));
            }
        }
        return items;
    }

    /// <summary>Splits on comma, semicolon and whitespace, de-duplicated, capped at <c>MAX_TARGETS</c>.</summary>
    public static IEnumerable<string> SplitTargets(string? text) => (text ?? string.Empty)
        .Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(Limits.MaxTargets);

    /// <summary>
    /// Host count × port count for a rule, shown next to it in the queue. Hosts are counted after
    /// CIDR / range expansion, but an <c>ip:port</c> entry is one check whatever the port list says.
    /// </summary>
    public static int WorkItemCount(TargetRule rule, IReadOnlyList<ScanMethod> methods)
    {
        var ports = rule.ResolvePorts(methods);
        var (hosts, withPort) = TargetSpec.CountPlan(rule.Target);
        return withPort + (hosts - withPort) * Math.Max(ports.Count, 1);
    }

    /// <summary><c>MAX_LABEL_LEN</c> — a rule label never outlives its usefulness.</summary>
    private static string Clamp(string label) =>
        label.Length <= Limits.MaxLabelLength ? label : label[..Limits.MaxLabelLength];

    private static string MethodLabel(IReadOnlyList<ScanMethod> methods, TargetRule rule, int portCount)
    {
        if (!string.IsNullOrWhiteSpace(rule.CustomPorts))
            return string.Format(CultureInfo.InvariantCulture, "Custom ({0})", portCount);
        var method = methods.FirstOrDefault(m => m.Id == rule.MethodId);
        return method is null ? "Direct" : (method.NameEn.Length > 0 ? method.NameEn : method.Name);
    }
}
