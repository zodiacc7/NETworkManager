using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using NETworkManager.Models;

namespace NETworkManager.Services;

/// <summary>Tunables of one scan, mirroring the fields of Python's <c>ScanStartRequest</c>.</summary>
public sealed class PipelineOptions
{
    public ScanModeKind Mode { get; init; } = ScanModeKind.Pipeline;
    public int PortTimeoutMs { get; init; } = 2500;
    public int PortConcurrency { get; init; } = 128;
    public int ProxyTimeoutMs { get; init; } = 4500;
    public int ProxyConcurrency { get; init; } = 100;
    public IReadOnlyList<ProxyProtocol> Protocols { get; init; } =
        new[] { ProxyProtocol.Http, ProxyProtocol.Socks5, ProxyProtocol.Socks4 };
    public bool SkipSshBanner { get; init; } = true;
    public bool GrabBanners { get; init; } = true;

    /// <summary>Delay between recurring rounds, and how many rounds to run (0 = unbounded).</summary>
    public int RoundIntervalSeconds { get; init; } = 15;
    public int MaxRounds { get; init; } = 0;
}

public sealed record ScanSummary(int Rounds, int PortsChecked, int OpenCount, int Verified, TimeSpan Elapsed);

/// <summary>
/// Two-stage scanner: stage one finds open TCP ports (optionally grabbing a banner), stage two
/// verifies them as HTTP/SOCKS4/SOCKS5 proxies. The stages run concurrently and are joined by a
/// channel, which is what makes the "pipeline" mode meaningfully faster than scanning ports and
/// then verifying them one round later.
/// </summary>
public sealed class ScanPipeline
{
    public async Task<ScanSummary> RunAsync(
        IReadOnlyList<WorkItem> items,
        PipelineOptions options,
        Func<PortCheck, Task> onPort,
        Func<ProxyCheck, Task> onProxy,
        Func<RoundInfo, Task>? onRound = null,
        CancellationToken cancellationToken = default)
    {
        var totalRounds = options.Mode == ScanModeKind.Recurring ? options.MaxRounds : 1;
        var proxyGate = new SemaphoreSlim(Math.Clamp(options.ProxyConcurrency, 1, 500));

        // Remembered protocol per endpoint: a SOCKS5 port that answered before is offered SOCKS5 first.
        var preferred = new ConcurrentDictionary<string, ProxyProtocol>(StringComparer.OrdinalIgnoreCase);

        var checkedCount = 0;
        var openCount = 0;
        var verified = 0;
        var round = 0;
        var stopwatch = Stopwatch.StartNew();

        try
        {
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                round++;

                // Bound the hand-off queue as well as both worker pools. Backpressure prevents a fast
                // TCP stage from accumulating an unbounded number of proxy candidates in memory.
                var channel = Channel.CreateBounded<PortCheck>(new BoundedChannelOptions(
                    Math.Clamp(options.ProxyConcurrency, 1, 500) * 2)
                {
                    FullMode = BoundedChannelFullMode.Wait,
                    SingleReader = false,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false
                });

                // ---- stage 2 (proxy verification), consuming what stage 1 finds
                var verifiers = Enumerable.Range(0, options.Mode == ScanModeKind.PortOnly
                        ? 0
                        : Math.Clamp(options.ProxyConcurrency, 1, 500))
                    .Select(_ => Task.Run(async () =>
                    {
                        try
                        {
                            await foreach (var probe in channel.Reader.ReadAllAsync(cancellationToken))
                            {
                                var key = EndpointStats.Key(probe.Item.Host, probe.Item.Port);
                                preferred.TryGetValue(key, out var known);
                                var verdict = await ProxyValidator.CheckAllAsync(
                                    probe.Item.Host, probe.Item.Port, options.Protocols,
                                    TimeSpan.FromMilliseconds(options.ProxyTimeoutMs), probe.Banner,
                                    probe.Item.Method, options.SkipSshBanner, known, cancellationToken);

                                if (verdict is null)
                                {
                                    if (probe.Status == "Open") preferred.TryRemove(key, out _);
                                    continue;
                                }

                                Interlocked.Increment(ref verified);
                                preferred[key] = ProxyValidator.ParseProtocol(verdict.Type);
                                await onProxy(new ProxyCheck(probe.Item,
                                    new ProxyVerdictInfo(verdict.Type, verdict.ExitIp, verdict.AvgMs, verdict.Method, verdict.At),
                                    probe.TcpMs));
                            }
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            // unwinding on stop
                        }
                    }))
                    .ToArray();

                // ---- stage 1 (TCP reachability)
                // A fixed-size producer pool processes the input list without creating one Task
                // per endpoint. The bounded channel applies backpressure while proxy workers catch up.
                try
                {
                    await Parallel.ForEachAsync(items, new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Math.Clamp(options.PortConcurrency, 1, 512),
                        CancellationToken = cancellationToken
                    }, async (item, token) =>
                    {
                        PortCheck result;
                        if (options.Mode == ScanModeKind.ProxyOnly)
                        {
                            // Skip TCP entirely: the caller already knows these endpoints answer.
                            result = new PortCheck(item, "Open", 0, "", ScanEngine.GuessService(item.Port), DateTime.Now);
                        }
                        else
                        {
                            result = await CheckPortAsync(item, options, token);
                        }

                        Interlocked.Increment(ref checkedCount);
                        if (result.Status == "Open") Interlocked.Increment(ref openCount);
                        await onPort(result);

                        if (options.Mode != ScanModeKind.PortOnly && result.Status == "Open")
                            await channel.Writer.WriteAsync(result, token);
                    });
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Complete the queue below, then join the verifier workers before returning.
                }
                finally
                {
                    channel.Writer.TryComplete();
                }

                await Task.WhenAll(verifiers);
                cancellationToken.ThrowIfCancellationRequested();

                await PublishRound(onRound, new RoundInfo(round, totalRounds,
                    Volatile.Read(ref checkedCount), Volatile.Read(ref openCount), Volatile.Read(ref verified), 0), cancellationToken);

                if (options.Mode != ScanModeKind.Recurring) break;
                if (options.MaxRounds > 0 && round >= options.MaxRounds) break;

                // Countdown to the next round, still reporting progress every second.
                for (var remaining = Math.Max(2, options.RoundIntervalSeconds); remaining > 0; remaining--)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await PublishRound(onRound, new RoundInfo(round, totalRounds,
                        Volatile.Read(ref checkedCount), Volatile.Read(ref openCount), Volatile.Read(ref verified), remaining), cancellationToken);
                    await Task.Delay(1000, cancellationToken);
                }
            }
            while (true);

            stopwatch.Stop();
            return new ScanSummary(round, Volatile.Read(ref checkedCount), Volatile.Read(ref openCount),
                Volatile.Read(ref verified), stopwatch.Elapsed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return new ScanSummary(round, Volatile.Read(ref checkedCount), Volatile.Read(ref openCount),
                Volatile.Read(ref verified), stopwatch.Elapsed);
        }
        finally
        {
            proxyGate.Dispose();
        }
    }

    private static async Task PublishRound(Func<RoundInfo, Task>? onRound, RoundInfo info, CancellationToken ct)
    {
        if (onRound is null) return;
        try { await onRound(info); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private static async Task<PortCheck> CheckPortAsync(WorkItem item, PipelineOptions options, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var status = "Closed";
        var banner = string.Empty;

        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(Math.Clamp(options.PortTimeoutMs, 100, 30_000));
            await client.ConnectAsync(item.Host, item.Port, linked.Token);

            status = "Open";
            if (options.GrabBanners) banner = await ReadBannerAsync(client, linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            status = "Timeout";
        }
        catch (System.Net.Sockets.SocketException)
        {
            status = "Closed";
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            status = "Error";
        }

        var ms = Math.Round((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency, 1);

        return new PortCheck(item, status, ms, banner, ScanEngine.GuessService(item.Port), DateTime.Now);
    }

    /// <summary>
    /// First bytes a service sends unprompted (SSH-2.0-…, 220 FTP …). Bounded to 128 bytes and a
    /// short slice of the remaining connect deadline, so a silent service does not stall the round.
    /// </summary>
    private static async Task<string> ReadBannerAsync(System.Net.Sockets.TcpClient client, CancellationToken connectToken)
    {
        using var bannerToken = CancellationTokenSource.CreateLinkedTokenSource(connectToken);
        bannerToken.CancelAfter(600);
        try
        {
            var stream = client.GetStream();
            var buffer = new byte[128];
            var read = await stream.ReadAsync(buffer, bannerToken.Token);
            if (read <= 0) return string.Empty;
            return System.Text.Encoding.ASCII.GetString(buffer, 0, read)
                .Split('\n')[0].TrimEnd('\r').Trim();
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }
}
