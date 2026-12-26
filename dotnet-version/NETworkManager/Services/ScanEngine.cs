using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using NETworkManager.Models;

namespace NETworkManager.Services;

/// <summary>Bounded asynchronous TCP reachability scanner. Only scan systems you own or are authorized to assess.</summary>
public sealed class ScanEngine
{
    public async Task RunAsync(IEnumerable<string> hosts, IEnumerable<int> ports, int concurrency,
        int timeoutMs, Func<ScanResult, Task> onResult, CancellationToken cancellationToken)
    {
        var work = from host in hosts.Distinct(StringComparer.OrdinalIgnoreCase)
                   from port in ports.Distinct()
                   select (host, port);
        using var gate = new SemaphoreSlim(Math.Clamp(concurrency, 1, 512));
        var tasks = new List<Task>();
        foreach (var item in work)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await gate.WaitAsync(cancellationToken);
            tasks.Add(CheckOne(item.host, item.port, timeoutMs, onResult, cancellationToken)
                .ContinueWith(_ => gate.Release(), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
        }
        await Task.WhenAll(tasks);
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

    private static string GuessService(int port) => port switch
    {
        21 => "FTP", 22 => "SSH", 23 => "Telnet", 25 => "SMTP", 53 => "DNS",
        80 => "HTTP", 110 => "POP3", 143 => "IMAP", 443 => "HTTPS", 445 => "SMB",
        1080 => "SOCKS", 3128 => "HTTP Proxy", 8080 => "HTTP Alt", 8443 => "HTTPS Alt",
        _ => "Unknown"
    };
}
