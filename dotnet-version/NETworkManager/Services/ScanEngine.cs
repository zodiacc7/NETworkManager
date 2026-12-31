using System.Net.Sockets;
using NETworkManager.Models;

namespace NETworkManager.Services;

/// <summary>Bounded asynchronous TCP reachability scanner.</summary>
public sealed class ScanEngine
{
    public async Task RunAsync(IEnumerable<string> hosts, IEnumerable<int> ports, int concurrency,
        int timeoutMs, Func<ScanResult, Task> onResult, CancellationToken cancellationToken)
    {
        var uniqueHosts = hosts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var uniquePorts = ports.Distinct().ToArray();

        // Bound both active connections and scheduled work. A semaphore around one Task per
        // endpoint still allocates an unbounded task array for large host × port combinations.
        await Parallel.ForEachAsync(EnumerateWork(uniqueHosts, uniquePorts), new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(concurrency, 1, 512),
            CancellationToken = cancellationToken
        }, async (item, token) =>
        {
            await CheckOne(item.Host, item.Port, timeoutMs, onResult, token);
        });
    }

    private static IEnumerable<(string Host, int Port)> EnumerateWork(string[] hosts, int[] ports)
    {
        foreach (var host in hosts)
            foreach (var port in ports)
                yield return (host, port);
    }

    private static async Task CheckOne(string host, int port, int timeoutMs,
        Func<ScanResult, Task> onResult, CancellationToken token)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        string status = "Closed", service = GuessService(port);
        try
        {
            using var client = new TcpClient();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            linked.CancelAfter(Math.Clamp(timeoutMs, 100, 30_000));
            await client.ConnectAsync(host, port, linked.Token);
            status = "Open";
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { status = "Timeout"; }
        catch (SocketException) { status = "Closed"; }
        catch (Exception) when (!token.IsCancellationRequested) { status = "Error"; }
        started.Stop();
        if (!token.IsCancellationRequested)
            await onResult(new ScanResult(host, port, status, Math.Round(started.Elapsed.TotalMilliseconds, 1), service, DateTime.Now));
    }

    /// <summary>Static service guesses for the ports this app scans; shared with the pipeline.</summary>
    public static string GuessService(int port) => port switch
    {
        21 => "FTP", 22 => "SSH", 23 => "Telnet", 25 => "SMTP", 53 => "DNS",
        80 => "HTTP", 110 => "POP3", 143 => "IMAP", 443 => "HTTPS", 445 => "SMB",
        1080 => "SOCKS", 3128 => "HTTP Proxy", 8080 => "HTTP Alt", 8443 => "HTTPS Alt",
        _ => "Unknown"
    };
}
