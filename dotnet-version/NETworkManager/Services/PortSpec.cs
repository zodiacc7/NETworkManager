using System.Globalization;
using System.Text;

namespace NETworkManager.Services;

/// <summary>
/// Port expression parser, mirroring <c>python-version/desktop_scanner.py</c>
/// (<c>parse_port_ranges</c> / <c>count_ports_in_spec</c> / <c>iter_ports_from_spec</c>).
/// Supports single ports and inclusive ranges separated by comma, semicolon, whitespace or
/// newlines: <c>22 443, 1080, 1000-1010</c>. Whitespace around the dash is allowed.
/// </summary>
public static class PortSpec
{
    public const int MinPort = 1;
    public const int MaxPort = 65535;

    /// <summary>Ordered, de-duplicated ports. Invalid tokens are skipped (use <see cref="Validate"/> for errors).</summary>
    public static List<int> Parse(string? spec)
    {
        var seen = new HashSet<int>();
        var ports = new List<int>();
        foreach (var (start, end) in Intervals(spec))
        {
            for (var p = start; p <= end; p++)
                if (seen.Add(p))
                    ports.Add(p);
        }
        return ports;
    }

    /// <summary>Number of distinct ports a spec selects — the figure shown next to the input.</summary>
    public static int Count(string? spec) => Parse(spec).Count;

    /// <summary>Compact interval form, used for labels so a 1-1000 method does not print 1000 numbers.</summary>
    public static string Summarize(string? spec, int maxTokens = 6)
    {
        var ports = Parse(spec);
        if (ports.Count == 0) return "—";
        if (ports.Count <= maxTokens) return string.Join(',', ports.Select(p => p.ToString(CultureInfo.InvariantCulture)));

        var ranges = Compact(ports);
        if (ranges.Count <= maxTokens)
            return string.Join(',', ranges.Select(r => r.Start == r.End
                ? r.Start.ToString(CultureInfo.InvariantCulture)
                : $"{r.Start}-{r.End}"));

        return $"{ports.Count} ports";
    }

    /// <summary>
    /// Returns the error message for the first invalid token, or <see langword="null"/> when the
    /// whole spec parses. Empty tokens are ignored on purpose (an empty field is not an error).
    /// </summary>
    public static string? Validate(string? spec)
    {
        // MAX_PORT_SPEC in main.py: a longer expression is refused rather than silently truncated.
        if (spec is not null && spec.Length > Limits.MaxPortSpec) return Bad(spec[..24] + "…");

        foreach (var token in Tokens(spec))
        {
            if (!token.Contains('-'))
            {
                if (!TryPort(token, out var port)) return Bad(token);
                _ = port;
                continue;
            }

            var parts = token.Split('-', 2);
            if (!TryPort(parts[0], out var start) || !TryPort(parts[1], out var end)) return Bad(token);
            if (start > MaxPort || end > MaxPort) return Bad(token);
        }
        return null;
    }

    private static string Bad(string token) =>
        $"Invalid port expression: \"{token}\" (expected {MinPort}-{MaxPort}, ranges like 1000-1010)";

    private static bool TryPort(string text, out int port) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port)
        && port is >= MinPort and <= MaxPort;

    private static IEnumerable<(int Start, int End)> Intervals(string? spec)
    {
        var list = new List<(int, int)>();
        foreach (var token in Tokens(spec))
        {
            if (!token.Contains('-'))
            {
                if (TryPort(token, out var single)) list.Add((single, single));
                continue;
            }

            var parts = token.Split('-', 2);
            if (TryPort(parts[0], out var a) && TryPort(parts[1], out var b))
            {
                if (a > b) (a, b) = (b, a);
                list.Add((a, b));
            }
        }
        return list;
    }

    private static IEnumerable<string> Tokens(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return Array.Empty<string>();
        var normalized = new StringBuilder(spec.Length);
        foreach (var c in spec)
            normalized.Append(c is ',' or ';' or '\r' or '\n' or '\t' ? ' ' : c);

        return normalized.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.Replace(" -", "-").Replace("- ", "-"))
            .Where(t => t.Length > 0);
    }

    private sealed record Range(int Start, int End);

    private static List<Range> Compact(List<int> sortedPorts)
    {
        var ranges = new List<Range>();
        var start = sortedPorts[0];
        var previous = start;
        foreach (var port in sortedPorts.Skip(1))
        {
            if (port == previous + 1)
            {
                previous = port;
                continue;
            }
            ranges.Add(new Range(start, previous));
            start = previous = port;
        }
        ranges.Add(new Range(start, previous));
        return ranges;
    }
}
