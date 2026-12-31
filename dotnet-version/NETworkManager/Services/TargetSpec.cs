using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace NETworkManager.Services;

/// <summary>
/// Target grammar shared by the scanner plan and the rule queue, ported from
/// <c>python-version/desktop_scanner.py</c> (<c>iter_target_combinations</c> /
/// <c>count_target_combinations</c>, lines 196-309). Each entry may be:
/// a hostname or plain IP, <c>scheme://host:port</c> (the explicit port wins),
/// an IPv4 CIDR block (<c>192.168.1.0/24</c>, host addresses only) or an IPv4 range
/// (<c>192.168.1.10-20</c>, or <c>10.0.0.5-9</c> where the right side is the last octet).
/// Lines starting with <c>#</c> are comments; the rest splits on comma, semicolon and space.
/// </summary>
public static class TargetSpec
{
    private static readonly Regex Scheme = new("^[a-zA-Z0-9]+://", RegexOptions.Compiled);

    /// <summary>One expanded host plus the port the target itself carried, when it had one.</summary>
    public readonly record struct Target(string Host, int? Port);

    /// <summary>All hosts a plan selects, in the order they were written, de-duplicated.</summary>
    public static List<Target> Parse(string? text)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new List<Target>();

        foreach (var token in Tokens(text))
        foreach (var target in Expand(token))
        {
            if (targets.Count >= Limits.MaxExpandedTargets) return targets;
            var key = target.Port is int port ? target.Host + ":" + port : target.Host;
            if (seen.Add(key)) targets.Add(target);
        }

        return targets;
    }

    /// <summary>
    /// How many hosts the text selects. Counts arithmetically instead of building strings, because
    /// the plan label refreshes on every keystroke and a /16 is 65 534 hosts.
    /// </summary>
    public static int Count(string? text)
    {
        var total = 0;
        foreach (var token in Tokens(text))
        {
            if (HostCount(token) is not int hosts) continue;
            total += hosts;
            if (total >= Limits.MaxTargets) return Limits.MaxTargets;
        }
        return total;
    }

    /// <summary>
    /// Host count split by whether the token carried its own port, so a plan can price an
    /// <c>ip:port</c> entry as one check and a plain host as one check per selected port.
    /// </summary>
    public static (int Hosts, int WithExplicitPort) CountPlan(string? text)
    {
        var hosts = 0;
        var explicitPorts = 0;
        foreach (var token in Tokens(text))
        {
            if (IsExplicitHostPort(token, out _, out _))
            {
                explicitPorts++;
                hosts++;
                continue;
            }
            hosts += HostCount(token) ?? 1;
            if (hosts >= Limits.MaxExpandedTargets) return (Limits.MaxExpandedTargets, explicitPorts);
        }
        return (hosts, explicitPorts);
    }

    private static int? HostCount(string token)
    {
        if (IsExplicitHostPort(token, out _, out _)) return 1;
        if (token.Contains('/')) return Cidr(token) is { } block ? block.Count : 1;
        if (TryRange(token, out var start, out var end))
        {
            var span = ToUInt32(end) - ToUInt32(start) + 1;
            return (int)Math.Min(span, (uint)Limits.MaxExpandedTargets);
        }
        return 1;
    }

    private static IEnumerable<Target> Expand(string token)
    {
        // Explicit host:port — the port beats the plan's port expression, as in the Python edition.
        if (IsExplicitHostPort(token, out var host, out var port))
        {
            yield return new Target(host, port);
            yield break;
        }

        if (token.Contains('/'))
        {
            if (Cidr(token) is { } block)
            {
                foreach (var address in block) yield return new Target(address, null);
            }
            else
            {
                yield return new Target(token, null);
            }
            yield break;
        }

        if (TryRange(token, out var start, out var end))
        {
            var last = ToUInt32(end);
            for (var value = ToUInt32(start); value <= last && value < uint.MaxValue; value++)
                yield return new Target(FromUInt32(value), null);
            yield break;
        }

        yield return new Target(token, null);
    }

    /// <summary>
    /// IPv4 CIDR block, host addresses only (network and broadcast dropped for /0-/30, both kept
    /// for /31 and a single address for /32) — the same rule as <c>ipaddress.ip_network</c> usage
    /// in the Python edition.
    /// </summary>
    private static List<string>? Cidr(string token)
    {
        var parts = token.Split('/', 2);
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var address) ||
            address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) ||
            prefix is < 0 or > 32)
            return null;

        var hosts = new List<string>();
        var size = 1L << (32 - prefix);

        // a /8 is far past what a desktop scan should ever queue, so the block is truncated
        if (size > Limits.MaxExpandedTargets) size = Limits.MaxExpandedTargets;

        var network = ToUInt32(address) & Mask(prefix);
        var broadcast = network + (uint)(size - 1);
        var skipEndpoints = size > 2; // network + broadcast are not usable hosts, except on /31 and /32
        for (var value = network; value <= broadcast; value++)
        {
            if (skipEndpoints && (value == network || value == broadcast)) continue;
            hosts.Add(FromUInt32(value));
        }
        return hosts;
    }

    private static bool TryRange(string token, out IPAddress start, out IPAddress end)
    {
        start = end = IPAddress.Any;
        var parts = token.Split('-', 2);
        if (parts.Length != 2) return false;

        var left = parts[0].Trim();
        var right = parts[1].Trim();
        if (!IPAddress.TryParse(left, out IPAddress? first) || first is null ||
            first.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            return false;

        // "10.0.0.5-9" carries only the last octet on the right; "10.0.0.5-10.0.0.20" does not.
        string? rebuilt = null;
        if (!right.Contains('.'))
        {
            if (!byte.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var lastOctet)) return false;
            var octets = left.Split('.');
            if (octets.Length != 4) return false;
            rebuilt = octets[0] + "." + octets[1] + "." + octets[2] + "." + lastOctet;
        }

        if (!IPAddress.TryParse(rebuilt ?? right, out IPAddress? second) || second is null ||
            second.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            return false;

        (start, end) = ToUInt32(first) <= ToUInt32(second) ? (first, second) : (second, first);
        return true;
    }

    private static bool IsExplicitHostPort(string token, out string host, out int port)
    {
        host = token;
        port = 0;
        if (token.Contains('/') || token.Contains('-')) return false;

        // More than one colon means an IPv6 literal, not a host:port pair.
        if (token.Count(c => c == ':') != 1) return false;

        var index = token.LastIndexOf(':');
        var tail = token[(index + 1)..];
        if (index <= 0 || tail.Length == 0 || !tail.All(char.IsDigit) ||
            !int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ||
            parsed is < PortSpec.MinPort or > PortSpec.MaxPort)
            return false;

        host = token[..index];
        port = parsed;
        return true;
    }

    private static IEnumerable<string> Tokens(string? text)
    {
        foreach (var rawLine in (text ?? string.Empty).Split('\n'))
        {
            var line = rawLine;
            var comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];

            line = line.Replace(" -", "-").Replace("- ", "-");
            foreach (var piece in line.Split(new[] { ',', ';', ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var token = Scheme.Replace(piece, string.Empty).Trim().Trim('/');
                if (token.Length > 0) yield return token;
            }
        }
    }

    private static uint Mask(int prefix) => prefix == 0 ? 0u : (uint)(0xFFFFFFFF << (32 - prefix));

    private static uint ToUInt32(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4
            ? ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3]
            : 0u;
    }

    private static string FromUInt32(uint value) =>
        string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}",
            (value >> 24) & 0xFF, (value >> 16) & 0xFF, (value >> 8) & 0xFF, value & 0xFF);
}
