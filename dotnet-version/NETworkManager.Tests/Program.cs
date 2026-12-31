using System.Net;
using System.Net.Sockets;
using System.Text;
using NETworkManager.Services;

var passed = 0;
await Run("HTTP forward proxy: exit IP + second reachability probe", TestHttpAsync);
await Run("SOCKS5: strict no-auth negotiation and CONNECT reply", TestSocks5Async);
await Run("SOCKS5: reject username/password-only server", TestSocks5RejectsAuthAsync);
await Run("SOCKS4a: strict successful reply", TestSocks4Async);
await Run("TCP scanner: cancellation interrupts the worker pool", TestScanCancellationAsync);
Console.WriteLine($"All {passed} regression tests passed.");

async Task Run(string name, Func<Task> test)
{
    await test();
    passed++;
    Console.WriteLine($"PASS  {name}");
}

static async Task TestHttpAsync()
{
    using var listener = StartListener(out var port);
    var server = Task.Run(async () =>
    {
        for (var i = 0; i < 2; i++)
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var request = await ReadHeadersAsync(stream);
            if (i == 0 && !request.StartsWith("GET http://api.ipify.org/", StringComparison.Ordinal))
                throw new InvalidOperationException("HTTP proxy request was not absolute-form.");
            if (i == 1 && !request.StartsWith("GET http://cp.cloudflare.com/generate_204", StringComparison.Ordinal))
                throw new InvalidOperationException("Second HTTP reachability probe was not sent.");

            var response = i == 0
                ? "HTTP/1.1 200 OK\r\nContent-Length: 11\r\nConnection: close\r\n\r\n203.0.113.7"
                : "HTTP/1.1 204 No Content\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
        }
    });

    var result = await ProxyValidator.TestHttpAsync("127.0.0.1", port, TimeSpan.FromSeconds(3), CancellationToken.None);
    await server.WaitAsync(TimeSpan.FromSeconds(5));
    Assert(result?.ExitIp == "203.0.113.7", "HTTP proxy did not return the expected exit IP.");
}

static async Task TestSocks5Async()
{
    using var listener = StartListener(out var port);
    var server = Task.Run(async () =>
    {
        using var client = await listener.AcceptTcpClientAsync();
        var stream = client.GetStream();
        var greeting = await ReadExactAsync(stream, 3);
        if (!greeting.SequenceEqual(new byte[] { 5, 1, 0 }))
            throw new InvalidOperationException("Unexpected SOCKS5 greeting.");
        await stream.WriteAsync(new byte[] { 5, 0 });

        var head = await ReadExactAsync(stream, 5);
        if (head[0] != 5 || head[1] != 1 || head[3] != 3)
            throw new InvalidOperationException("Unexpected SOCKS5 CONNECT request.");
        var tail = await ReadExactAsync(stream, head[4] + 2);
        var host = Encoding.ASCII.GetString(tail, 0, head[4]);
        if (host != "api.ipify.org") throw new InvalidOperationException("Unexpected SOCKS5 target.");

        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 80 });
        await ReadHeadersAsync(stream);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Length: 11\r\nConnection: close\r\n\r\n203.0.113.7"));
    });

    var result = await ProxyValidator.TestSocks5Async("127.0.0.1", port, TimeSpan.FromSeconds(3), CancellationToken.None);
    await server.WaitAsync(TimeSpan.FromSeconds(5));
    Assert(result?.ExitIp == "203.0.113.7", "SOCKS5 proxy did not return the expected exit IP.");
}

static async Task TestSocks5RejectsAuthAsync()
{
    using var listener = StartListener(out var port);
    var server = Task.Run(async () =>
    {
        using var client = await listener.AcceptTcpClientAsync();
        var stream = client.GetStream();
        await ReadExactAsync(stream, 3);
        await stream.WriteAsync(new byte[] { 5, 2 }); // username/password was selected, not no-auth
    });

    var result = await ProxyValidator.TestSocks5Async("127.0.0.1", port, TimeSpan.FromSeconds(2), CancellationToken.None);
    await server.WaitAsync(TimeSpan.FromSeconds(3));
    Assert(result is null, "SOCKS5 unexpectedly accepted a server requiring authentication.");
}

static async Task TestSocks4Async()
{
    using var listener = StartListener(out var port);
    var server = Task.Run(async () =>
    {
        using var client = await listener.AcceptTcpClientAsync();
        var stream = client.GetStream();
        var request = await ReadExactAsync(stream, 9);
        if (request[0] != 4 || request[1] != 1) throw new InvalidOperationException("Unexpected SOCKS4a request.");
        var domain = new List<byte>();
        while (true)
        {
            var b = (await ReadExactAsync(stream, 1))[0];
            if (b == 0) break;
            domain.Add(b);
        }
        if (Encoding.ASCII.GetString(domain.ToArray()) != "api.ipify.org")
            throw new InvalidOperationException("Unexpected SOCKS4a target.");

        await stream.WriteAsync(new byte[] { 0, 0x5A, 0, 80, 127, 0, 0, 1 });
        await ReadHeadersAsync(stream);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Length: 11\r\nConnection: close\r\n\r\n203.0.113.7"));
    });

    var result = await ProxyValidator.TestSocks4Async("127.0.0.1", port, TimeSpan.FromSeconds(3), CancellationToken.None);
    await server.WaitAsync(TimeSpan.FromSeconds(5));
    Assert(result?.ExitIp == "203.0.113.7", "SOCKS4a proxy did not return the expected exit IP.");
}

static async Task TestScanCancellationAsync()
{
    using var cts = new CancellationTokenSource();
    var callbackCount = 0;
    var scanner = new ScanEngine();
    try
    {
        await scanner.RunAsync(
            new[] { "127.0.0.1" },
            Enumerable.Range(1, 2000),
            8,
            500,
            _ =>
            {
                if (Interlocked.Increment(ref callbackCount) == 3) cts.Cancel();
                return Task.CompletedTask;
            },
            cts.Token);
    }
    catch (OperationCanceledException) when (cts.IsCancellationRequested)
    {
        Assert(callbackCount >= 3, "Cancellation occurred before the scanner produced any results.");
        return;
    }
    throw new InvalidOperationException("Scanner completed despite cancellation being requested.");
}

static TcpListener StartListener(out int port)
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    port = ((IPEndPoint)listener.LocalEndpoint).Port;
    return listener;
}

static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count)
{
    var buffer = new byte[count];
    var offset = 0;
    while (offset < count)
    {
        var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset));
        if (read == 0) throw new EndOfStreamException();
        offset += read;
    }
    return buffer;
}

static async Task<string> ReadHeadersAsync(NetworkStream stream)
{
    var bytes = new List<byte>();
    while (bytes.Count < 8192)
    {
        var one = await ReadExactAsync(stream, 1);
        bytes.Add(one[0]);
        var n = bytes.Count;
        if (n >= 4 && bytes[n - 4] == 13 && bytes[n - 3] == 10 && bytes[n - 2] == 13 && bytes[n - 1] == 10)
            return Encoding.ASCII.GetString(bytes.ToArray());
    }
    throw new InvalidOperationException("HTTP headers exceeded 8 KiB.");
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
