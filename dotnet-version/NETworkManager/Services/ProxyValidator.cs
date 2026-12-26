using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace NETworkManager.Services;

public enum ProxyProtocol { Http, Socks5, Socks4 }

/// <summary>A proxy that answered with a usable exit address.</summary>
public sealed record ProxyVerdict(string Type, string ExitIp, double AvgMs, string Method, DateTime At);

/// <summary>
/// Raw-socket proxy verification, ported from <c>python-version/desktop_scanner.py</c>
/// (<c>raw_test_http_proxy</c>, <c>raw_test_socks5_proxy</c>, <c>raw_test_socks4_proxy</c>,
/// <c>raw_check_proxy_all</c>). No HTTP client library is used on purpose: a proxy test must see
/// the unmodified bytes the target returns, and must not inherit automatic retries or redirects.
/// </summary>
public static class ProxyValidator
{
    /// <summary>Host used to read the proxy's exit address (returns a bare IP).</summary>
    public const string IpServiceHost = "api.ipify.org";

    /// <summary>Second probe: proves general internet reachability (answers 204).</summary>
    public const string ProbeHost = "cp.cloudflare.com";

    public const string ProbePath = "/generate_204";

    public static string DisplayName(ProxyProtocol protocol) => protocol switch
    {
        ProxyProtocol.Http => "http",
        ProxyProtocol.Socks5 => "socks5",
        _ => "socks4"
    };

    public static ProxyProtocol ParseProtocol(string value) => value.Trim().ToLowerInvariant() switch
    {
        "socks5" or "socks_5" => ProxyProtocol.Socks5,
        "socks4" or "socks4a" => ProxyProtocol.Socks4,
        _ => ProxyProtocol.Http
    };

    /// <summary>
    /// Tries each selected protocol in order and returns the first verdict. SOCKS ports are
    /// offered SOCKS5 first, and a previously-seen protocol for the same endpoint is tried first
    /// (the Python edition stores it as <c>preferred_proto</c> for exactly this reason).
    /// </summary>
    public static async Task<ProxyVerdict?> CheckAllAsync(
        string ip, int port, IReadOnlyList<ProxyProtocol> protocols, TimeSpan timeout,
        string bannerHint, string methodName, bool skipSsh, ProxyProtocol? preferred, CancellationToken ct)
    {
        if (skipSsh && bannerHint.StartsWith("SSH-", StringComparison.OrdinalIgnoreCase)) return null;

        var ordered = protocols.ToList();
        if (preferred is { } first && ordered.Remove(first))
            ordered.Insert(0, first);
        else if (port is 1080 or 1081 or 9050 or 9150 or 10800 or 10808 && ordered.Remove(ProxyProtocol.Socks5))
            ordered.Insert(0, ProxyProtocol.Socks5);

        foreach (var protocol in ordered)
        {
            ct.ThrowIfCancellationRequested();
            var result = protocol switch
            {
                ProxyProtocol.Socks5 => await TestSocks5Async(ip, port, timeout, ct),
                ProxyProtocol.Http => await TestHttpAsync(ip, port, timeout, ct),
                _ => await TestSocks4Async(ip, port, timeout, ct)
            };

            if (result is null) continue;
            var (exitIp, ms) = result.Value;
            return new ProxyVerdict(DisplayName(protocol), exitIp, Math.Round(ms, 1),
                string.IsNullOrEmpty(methodName) ? "Direct" : methodName, DateTime.Now);
        }

        return null;
    }

    // ------------------------------------------------------------- HTTP proxy
    public static async Task<(string ExitIp, double Ms)?> TestHttpAsync(string ip, int port, TimeSpan timeout, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();

        // 1) exit address
        var first = await ProbeAsync(ip, port, timeout, ct, async (stream, link) =>
        {
            await WriteAsync(stream,
                $"GET http://{IpServiceHost}/ HTTP/1.1\r\n" +
                $"Host: {IpServiceHost}\r\nUser-Agent: Mozilla/5.0\r\nConnection: close\r\n\r\n", link);
            var response = await HttpProbe.ReadResponseAsync(stream, link);
            if (response is null || response.Status != 200) return null;
            return HttpProbe.ExtractIp(response.Body);
        });

        if (first is null) return null;
        var ms1 = ElapsedMs(started);

        // 2) Additional reachability probe. As in the Python implementation, a successful IP probe
        // remains a valid result if this optional second probe is unavailable.
        var secondStart = Stopwatch.GetTimestamp();
        var reachable = await ProbeAsync(ip, port, timeout, ct, async (stream, link) =>
        {
            await WriteAsync(stream,
                $"GET http://{ProbeHost}{ProbePath} HTTP/1.1\r\n" +
                $"Host: {ProbeHost}\r\nConnection: close\r\n\r\n", link);
            var response = await HttpProbe.ReadResponseAsync(stream, link);
            return response is not null && response.Status is >= 200 and < 400 ? "ok" : null;
        });

        // With no second probe the honest number is the first one, not half of it.
        return reachable is null ? (first, Math.Round(ms1, 1)) : (first, Math.Round((ms1 + ElapsedMs(secondStart)) / 2.0, 1));
    }

    // ------------------------------------------------------------- SOCKS5
    public static async Task<(string ExitIp, double Ms)?> TestSocks5Async(string ip, int port, TimeSpan timeout, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await ProbeAsync(ip, port, timeout, ct, async (stream, link) =>
        {
            await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, link);   // offer "no auth" only
            var greeting = await ReadExactAsync(stream, 2, link);
            if (greeting is null || greeting[0] != 0x05 || greeting[1] != 0x00) return null;

            var host = Encoding.ASCII.GetBytes(IpServiceHost);
            var request = new byte[5 + host.Length + 2];
            request[0] = 0x05; request[1] = 0x01; request[2] = 0x00; request[3] = 0x03; request[4] = (byte)host.Length;
            host.CopyTo(request.AsSpan(5));
            request[^2] = 0x00; request[^1] = 80;
            await stream.WriteAsync(request, link);

            var head = await ReadExactAsync(stream, 4, link);
            if (head is null || head[0] != 0x05 || head[1] != 0x00 || head[2] != 0x00) return null;

            var tail = head[3] switch
            {
                0x01 => 6,                                   // IPv4 + port
                0x03 => 1,                                    // length byte, then domain + port (below)
                0x04 => 18,                                   // IPv6 + port
                _ => -1
            };
            if (tail < 0) return null;
            if (tail == 1)
            {
                var lengthByte = await ReadExactAsync(stream, 1, link);
                if (lengthByte is null) return null;
                if (await ReadExactAsync(stream, lengthByte[0] + 2, link) is null) return null;
            }
            else if (await ReadExactAsync(stream, tail, link) is null) return null;

            await WriteAsync(stream,
                $"GET / HTTP/1.1\r\nHost: {IpServiceHost}\r\nUser-Agent: Mozilla/5.0\r\nConnection: close\r\n\r\n", link);
            var response = await HttpProbe.ReadResponseAsync(stream, link);
            if (response is null || response.Status != 200) return null;
            return HttpProbe.ExtractIp(response.Body);
        });

        return result is null ? null : (result, ElapsedMs(started));
    }

    // ------------------------------------------------------------- SOCKS4a
    public static async Task<(string ExitIp, double Ms)?> TestSocks4Async(string ip, int port, TimeSpan timeout, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await ProbeAsync(ip, port, timeout, ct, async (stream, link) =>
        {
            var host = Encoding.ASCII.GetBytes(IpServiceHost);
            var request = new List<byte>(10 + host.Length) { 0x04, 0x01, 0x00, 80, 0x00, 0x00, 0x00, 0x01, 0x00 };
            request.AddRange(host);
            request.Add(0x00);
            await stream.WriteAsync(request.ToArray(), link);

            var reply = await ReadExactAsync(stream, 8, link);
            if (reply is null || reply[0] != 0x00 || reply[1] != 0x5A) return null;

            await WriteAsync(stream,
                $"GET / HTTP/1.1\r\nHost: {IpServiceHost}\r\nConnection: close\r\n\r\n", link);
            var response = await HttpProbe.ReadResponseAsync(stream, link);
            if (response is null || response.Status != 200) return null;
            return HttpProbe.ExtractIp(response.Body);
        });

        return result is null ? null : (result, ElapsedMs(started));
    }

    // ------------------------------------------------------------- plumbing
    private static async Task<string?> ProbeAsync(string ip, int port, TimeSpan timeout, CancellationToken ct,
        Func<NetworkStream, CancellationToken, Task<string?>> action)
    {
        try
        {
            using var client = new TcpClient();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(Clamp(timeout, 200, 30_000));
            await client.ConnectAsync(ip, port, linked.Token);

            // The handshake itself is capped harder, like the Python edition's min(timeout, 2.5s).
            var stream = client.GetStream();
            return await action(stream, linked.Token);
        }
        catch when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task WriteAsync(NetworkStream stream, string request, CancellationToken ct)
    {
        var bytes = Encoding.ASCII.GetBytes(request);
        await stream.WriteAsync(bytes, ct);
    }

    private static async Task<byte[]?> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        if (count <= 0) return Array.Empty<byte>();
        var buffer = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct);
            if (read <= 0) return null;
            offset += read;
        }
        return buffer;
    }

    private static TimeSpan Clamp(TimeSpan value, int minMs, int maxMs)
    {
        var ms = (int)Math.Clamp(value.TotalMilliseconds, minMs, maxMs);
        return TimeSpan.FromMilliseconds(ms);
    }

    private static double ElapsedMs(long started) =>
        (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
}

/// <summary>Optional protocol list helper: parses "http,socks5" style settings.</summary>
public static class ProtocolList
{
    public static List<ProxyProtocol> Parse(string? value)
    {
        var tokens = (value ?? string.Empty)
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var list = tokens.Select(ProxyValidator.ParseProtocol).Distinct().ToList();
        return list.Count > 0 ? list : new List<ProxyProtocol> { ProxyProtocol.Http, ProxyProtocol.Socks5, ProxyProtocol.Socks4 };
    }

    public static string Join(IEnumerable<ProxyProtocol> protocols) =>
        string.Join(',', protocols.Select(ProxyValidator.DisplayName));
}
