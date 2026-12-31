using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NETworkManager.Services;

/// <summary>
/// A deliberately bounded HTTP/1.x reader for proxy probing — the same limits as
/// <c>python-version/proto.py</c> (8 KiB of headers, 4 KiB of body, one deadline for the whole
/// response). A hostile or misbehaving endpoint must never be able to grow this buffer.
/// </summary>
public sealed record HttpResponse(int Status, Dictionary<string, string> Headers, byte[] Body, bool Truncated)
{
    public string Header(string name) =>
        Headers.TryGetValue(name, out var value) ? value : string.Empty;
}

public static class HttpProbe
{
    public const int MaxHeaderBytes = 8 * 1024;
    public const int MaxBodyBytes = 4 * 1024;

    /// <summary>Reads one response, or returns <see langword="null"/> on any protocol error.</summary>
    public static async Task<HttpResponse?> ReadResponseAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new List<byte>(512);
        var chunk = new byte[1024];
        var headerEnd = -1;

        while (headerEnd < 0)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken);
            if (read <= 0) return null;
            buffer.AddRange(chunk.AsSpan(0, read));
            if (buffer.Count > MaxHeaderBytes) return null;
            headerEnd = IndexOfHeaderTerminator(buffer);
        }

        var headerText = Encoding.ASCII.GetString(buffer.ToArray(), 0, headerEnd);
        if (!TryParseStatusLine(headerText, out var status)) return null;
        var headers = ParseHeaders(headerText);

        var bodyStart = buffer.Count;
        var rest = new List<byte>();
        if (bodyStart > headerEnd + 4)
            rest.AddRange(buffer.GetRange(headerEnd + 4, bodyStart - headerEnd - 4));

        var truncated = false;
        byte[] body;
        if (IsChunked(headers))
        {
            var (decoded, complete, hitCap) = await ReadChunkedAsync(stream, rest, cancellationToken);
            body = decoded;
            truncated = hitCap || !complete;
        }
        else
        {
            var expected = ContentLength(headers);
            var (data, hitCap) = await ReadFixedAsync(stream, rest, expected, cancellationToken);
            body = data;
            truncated = hitCap;
        }

        return new HttpResponse(status, headers, body, truncated);
    }

    /// <summary>First line of the payload that is a bare IP address (the exit-IP convention).</summary>
    public static string? ExtractIp(byte[] payload)
    {
        var text = Encoding.UTF8.GetString(payload);
        foreach (var line in text.Split('\n'))
        {
            var candidate = line.Trim();
            if (candidate.Length == 0) continue;
            if (IPAddress.TryParse(candidate, out var address)) return address.ToString();
        }
        return null;
    }

    private static int IndexOfHeaderTerminator(List<byte> buffer)
    {
        for (var i = 3; i < buffer.Count; i++)
        {
            if (buffer[i] == (byte)'\n' && buffer[i - 1] == (byte)'\r' && buffer[i - 2] == (byte)'\n' && buffer[i - 3] == (byte)'\r')
                return i - 3;
        }
        return -1;
    }

    private static bool TryParseStatusLine(string headerText, out int status)
    {
        status = 0;
        var line = headerText.Split('\r', '\n').FirstOrDefault() ?? string.Empty;
        var parts = line.Split(' ', 3);
        if (parts.Length < 2) return false;
        if (!parts[0].StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase)) return false;
        return int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out status) && status is >= 100 and <= 599;
    }

    private static Dictionary<string, string> ParseHeaders(string headerText)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = headerText.Split("\r\n");
        for (var i = 1; i < lines.Length; i++)
        {
            var split = lines[i].IndexOf(':');
            if (split <= 0) continue;
            var name = lines[i][..split].Trim();
            var value = lines[i][(split + 1)..].Trim();
            if (name.Length > 0) headers[name] = value;
        }
        return headers;
    }

    private static int? ContentLength(IReadOnlyDictionary<string, string> headers) =>
        headers.TryGetValue("Content-Length", out var raw)
        && int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length)
        && length is >= 0 and <= MaxBodyBytes + 1024 ? length : null;

    private static bool IsChunked(IReadOnlyDictionary<string, string> headers) =>
        headers.TryGetValue("Transfer-Encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase);

    private static async Task<(byte[] Body, bool Truncated)> ReadFixedAsync(
        NetworkStream stream, List<byte> already, int? expected, CancellationToken ct)
    {
        var data = new List<byte>(already);
        var chunk = new byte[2048];

        while (data.Count < MaxBodyBytes)
        {
            if (expected is not null && data.Count >= expected.Value) break;
            var want = Math.Min(chunk.Length, MaxBodyBytes - data.Count);
            if (expected is not null) want = Math.Min(want, expected.Value - data.Count);
            if (want <= 0) break;

            var read = await stream.ReadAsync(chunk.AsMemory(0, want), ct);
            if (read <= 0) break;
            data.AddRange(chunk.AsSpan(0, read));
        }

        var truncated = data.Count >= MaxBodyBytes && (expected is null || data.Count < expected.Value);
        return (data.ToArray(), truncated);
    }

    private static async Task<(byte[] Body, bool Complete, bool Truncated)> ReadChunkedAsync(
        NetworkStream stream, List<byte> already, CancellationToken ct)
    {
        var raw = new List<byte>(already);
        var output = new List<byte>();
        var position = 0;
        var finished = false;

        while (!finished && raw.Count - position < MaxBodyBytes + 4096)
        {
            var header = ReadLine(raw, ref position);
            if (header is null)
            {
                var more = await FillAsync(stream, raw, ct);
                if (!more) break;
                continue;
            }

            var sizeText = header.Split(';')[0].Trim();
            if (!int.TryParse(sizeText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var size) || size < 0)
                return (output.ToArray(), false, true);

            if (size == 0)
            {
                finished = true;
                break;
            }

            while (raw.Count - position < size + 2)
            {
                if (!await FillAsync(stream, raw, ct)) break;
            }

            if (raw.Count - position < size + 2) return (output.ToArray(), false, true);

            var take = Math.Min(size, MaxBodyBytes - output.Count);
            output.AddRange(raw.GetRange(position, take));
            position += size + 2;

            if (output.Count >= MaxBodyBytes) return (output.ToArray(), false, true);
        }

        return (output.ToArray(), finished, output.Count >= MaxBodyBytes);
    }

    private static async Task<bool> FillAsync(NetworkStream stream, List<byte> raw, CancellationToken ct)
    {
        if (raw.Count >= MaxBodyBytes + 8192) return false;
        var chunk = new byte[2048];
        var read = await stream.ReadAsync(chunk, ct);
        if (read <= 0) return false;
        raw.AddRange(chunk.AsSpan(0, read));
        return true;
    }

    private static string? ReadLine(List<byte> buffer, ref int position)
    {
        for (var i = position; i + 1 < buffer.Count; i++)
        {
            if (buffer[i] != (byte)'\r' || buffer[i + 1] != (byte)'\n') continue;
            var line = Encoding.ASCII.GetString(buffer.ToArray(), position, i - position);
            position = i + 2;
            return line;
        }
        return null;
    }
}
