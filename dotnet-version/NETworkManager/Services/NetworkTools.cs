using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace NETworkManager.Services;

public enum ToolKind { Ping, Trace, Dns, Interfaces, Wol }

/// <summary>
/// Implementations for the Network Tools page. Everything uses the BCL only — no elevation and no
/// external processes — and each call streams its output through <see cref="IProgress{T}"/> so the
/// console in the window updates while the work is still running.
/// </summary>
public static class NetworkTools
{
    public static async Task RunAsync(ToolKind kind, string target, string argument, int timeoutMs,
        IProgress<string> log, CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case ToolKind.Ping: await PingAsync(target, argument, timeoutMs, log, cancellationToken); break;
            case ToolKind.Trace: await TraceAsync(target, argument, timeoutMs, log, cancellationToken); break;
            case ToolKind.Dns: await DnsAsync(target, log, cancellationToken); break;
            case ToolKind.Interfaces: await Task.Run(() => Interfaces(log), cancellationToken); break;
            case ToolKind.Wol: await WakeOnLanAsync(target, argument, log, cancellationToken); break;
        }
    }

    // ---------------------------------------------------------------- ping
    private static async Task PingAsync(string host, string argument, int timeoutMs, IProgress<string> log, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException(nameof(host));
        var count = ParseInt(argument, 4, 1, 30);
        var buffer = Encoding.UTF8.GetBytes(new string('n', 24));

        log.Report($"PING {host} — {count} attempts, {timeoutMs} ms timeout");
        log.Report("");

        using var ping = new Ping();
        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 100, 30_000));
        var replies = 0;
        double total = 0, best = double.MaxValue, worst = 0;

        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var reply = await ping.SendPingAsync(host, timeout, buffer, null, ct);
            if (reply.Status == IPStatus.Success)
            {
                replies++;
                total += reply.RoundtripTime;
                best = Math.Min(best, reply.RoundtripTime);
                worst = Math.Max(worst, reply.RoundtripTime);
                var ttl = reply.Options is null ? "" : $"  ttl={reply.Options.Ttl}";
                log.Report($"reply from {reply.Address}: bytes={reply.Buffer.Length}  time={reply.RoundtripTime} ms{ttl}");
            }
            else
            {
                log.Report($"no answer ({reply.Status})");
            }
        }

        log.Report("");
        log.Report($"{count} sent, {replies} received, {count - replies} lost ({(count - replies) * 100.0 / count:0.#}%)");
        if (replies > 0)
            log.Report($"round-trip min/avg/max = {best:0} / {total / replies:0.0} / {worst:0} ms");
    }

    // ---------------------------------------------------------- traceroute
    private static async Task TraceAsync(string host, string argument, int timeoutMs, IProgress<string> log, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException(nameof(host));
        var maxHops = ParseInt(argument, 20, 1, 40);

        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0)
        {
            log.Report($"could not resolve {host}");
            return;
        }

        var endpoint = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        endpoint ??= addresses[0];
        log.Report($"traceroute to {host} ({endpoint}), {maxHops} hops max");
        log.Report("");

        using var ping = new Ping();
        var buffer = Encoding.UTF8.GetBytes(new string('*', 24));
        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 100, 30_000));

        for (var ttl = 1; ttl <= maxHops; ttl++)
        {
            ct.ThrowIfCancellationRequested();
            var options = new PingOptions(ttl, true);
            var reply = await ping.SendPingAsync(endpoint, timeout, buffer, options, ct);

            string hop;
            if (reply.Address is not null && reply.Status != IPStatus.TimedOut)
                hop = $"{reply.Address,-16} {reply.RoundtripTime,5} ms  {reply.Status}";
            else
                hop = $"{new string(' ', 16)}     * *  timeout";

            log.Report($"{ttl,2}  {hop}");

            if (reply.Status == IPStatus.Success)
            {
                log.Report("");
                log.Report($"reached {host} in {ttl} hops");
                return;
            }
        }

        log.Report("");
        log.Report($"destination not reached within {maxHops} hops");
    }

    // ---------------------------------------------------------- name lookup
    private static async Task DnsAsync(string host, IProgress<string> log, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException(nameof(host));
        log.Report($"resolving {host}");
        log.Report("");

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, ct);
            if (addresses.Length == 0) log.Report("  (no records returned)");
            foreach (var address in addresses)
                log.Report($"  {RecordLabel(address.AddressFamily),-8} {address}");
        }
        catch (Exception ex)
        {
            log.Report($"  lookup failed: {ex.Message}");
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var entry = await Dns.GetHostEntryAsync(ip.ToString(), ct);
                log.Report($"  PTR      {entry.HostName}");
                foreach (var alias in entry.Aliases) log.Report($"  alias    {alias}");
            }
            catch (Exception ex)
            {
                log.Report($"  PTR lookup failed: {ex.Message}");
            }
        }

        log.Report("");
        log.Report($"this machine: {Dns.GetHostName()}");
    }

    private static string RecordLabel(AddressFamily family) => family switch
    {
        AddressFamily.InterNetwork => "A",
        AddressFamily.InterNetworkV6 => "AAAA",
        _ => family.ToString()
    };

    // ----------------------------------------------------- local interfaces
    private static void Interfaces(IProgress<string> log)
    {
        log.Report("Network adapters");
        log.Report("");

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            var properties = nic.GetIPProperties();
            var ipv4 = properties.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.PrefixLength > 0 ? $"{a.Address}/{a.PrefixLength}" : $"{a.Address} ({a.IPv4Mask})")
                .ToArray();
            var ipv6 = properties.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6)
                .Select(a => a.Address.ToString())
                .Take(3)
                .ToArray();
            var gateways = properties.GatewayAddresses
                .Select(g => g.Address.ToString())
                .Where(g => !string.IsNullOrEmpty(g))
                .ToArray();
            var dns = properties.DnsAddresses.Select(s => s.Address.ToString()).ToArray();
            var mac = nic.GetPhysicalAddress().ToString();

            log.Report($"{nic.Name}  [{nic.OperationalStatus}]  {nic.NetworkInterfaceType}");
            log.Report($"  description {nic.Description}");
            if (nic.OperationalStatus != OperationalStatus.Down && nic.Speed > 0)
                log.Report($"  link speed  {FormatSpeed(nic.Speed)}");
            log.Report($"  mac         {(mac.Length == 0 ? "—" : FormatMac(mac))}");
            if (ipv4.Length > 0) log.Report($"  ipv4        {string.Join(",  ", ipv4)}");
            if (ipv6.Length > 0) log.Report($"  ipv6        {string.Join(",  ", ipv6)}");
            if (gateways.Length > 0) log.Report($"  gateway     {string.Join(",  ", gateways)}");
            if (dns.Length > 0) log.Report($"  dns         {string.Join(",  ", dns)}");
            log.Report("");
        }

        try
        {
            var machine = IPGlobalProperties.GetIPGlobalProperties();
            var domain = string.IsNullOrEmpty(machine.DomainName) ? "" : $".{machine.DomainName}";
            log.Report($"this machine: {machine.HostName}{domain}  ({machine.NodeType})");
        }
        catch { /* informational only */ }
    }

    private static string FormatSpeed(long bitsPerSecond) =>
        bitsPerSecond >= 1_000_000_000 ? $"{bitsPerSecond / 1_000_000_000.0:0.#} Gbit/s"
        : bitsPerSecond >= 1_000_000 ? $"{bitsPerSecond / 1_000_000.0:0} Mbit/s"
        : $"{bitsPerSecond} bit/s";

    private static string FormatMac(string raw) =>
        string.Join(":", Enumerable.Range(0, raw.Length / 2).Select(i => raw.Substring(i * 2, 2)));

    // ------------------------------------------------------- Wake-on-LAN
    private static async Task WakeOnLanAsync(string mac, string argument, IProgress<string> log, CancellationToken ct)
    {
        var bytes = ParseMac(mac);
        if (bytes is null)
        {
            log.Report("Invalid MAC address — use the form AA:BB:CC:DD:EE:FF.");
            return;
        }

        var value = argument.Trim();
        var port = 9;
        string? directed = null;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedPort) && parsedPort is > 0 and <= 65535)
            port = parsedPort;
        else if (IPAddress.TryParse(value, out var explicitTarget))
            directed = explicitTarget.ToString();

        var packet = new byte[17 * 6];
        for (var i = 0; i < 6; i++) packet[i] = 0xFF;
        for (var i = 1; i < 17; i++)
            for (var j = 0; j < 6; j++)
                packet[i * 6 + j] = bytes[j];

        using var udp = new UdpClient { EnableBroadcast = true };
        var targets = directed is null
            ? new[] { $"255.255.255.255:{port}" }
            : new[] { $"{directed}:{port}", $"255.255.255.255:{port}" };

        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            var split = target.LastIndexOf(':');
            var endPoint = new IPEndPoint(IPAddress.Parse(target[..split]), int.Parse(target[(split + 1)..], CultureInfo.InvariantCulture));
            try
            {
                await udp.SendAsync(packet, packet.Length, endPoint);
                log.Report($"magic packet → {endPoint}  ({packet.Length} bytes, target {FormatMac(mac)})");
            }
            catch (Exception ex)
            {
                log.Report($"could not send to {target}: {ex.Message}");
            }
        }

        log.Report("");
        log.Report("The target must have Wake-on-LAN enabled on its NIC and stay powered (S5 / standby).");
    }

    private static byte[]? ParseMac(string value)
    {
        var hex = new string(value.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) return null;
        return Enumerable.Range(0, 6).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
    }

    // ------------------------------------------------------------- helpers
    private static int ParseInt(string? value, int fallback, int min, int max) =>
        int.TryParse(value?.Trim() ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? Math.Clamp(parsed, min, max)
            : Math.Clamp(fallback, min, max);
}
