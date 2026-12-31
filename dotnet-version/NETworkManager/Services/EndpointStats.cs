using NETworkManager.Models;

namespace NETworkManager.Services;

/// <summary>Per-endpoint history: how often it was up, how often it flipped, last verdict.</summary>
public sealed record EndpointRecord(string Key, int ChecksTotal, int ChecksUp, int Flaps, bool LastUp,
    double AvgMs, string Type, string ExitIp, DateTime LastChange)
{
    public int Stability => ChecksTotal == 0 ? 0 : ChecksUp * 100 / ChecksTotal;
    public string Checks => $"{ChecksUp}/{ChecksTotal}";
}

/// <summary>
/// Stability bookkeeping, the compact form of <c>python-version/monitor.py</c>: an endpoint that
/// was never seen is never reported as offline, each round counts once, and a flip in verdict is
/// what increments the flap counter.
/// </summary>
public sealed class EndpointStats
{
    private readonly Dictionary<string, EndpointRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _maxTracked;

    public EndpointStats(int maxTracked = 5000) => _maxTracked = Math.Max(50, maxTracked);

    public int Count => _records.Count;
    public IReadOnlyCollection<EndpointRecord> Records => _records.Values.ToList();
    public bool TryGet(string key, out EndpointRecord record) => _records.TryGetValue(key, out record!);

    public static string Key(string host, int port) => $"{host}:{port}";

    /// <summary>Records an open/verified observation. Returns the new record plus whether the state flipped.</summary>
    public (EndpointRecord Record, bool Changed) RecordUp(string host, int port, double ms, string type = "", string exitIp = "")
    {
        var key = Key(host, port);
        _records.TryGetValue(key, out var previous);

        if (previous is null && _records.Count >= _maxTracked)
        {
            // Tracking cap reached: report the observation but stop the dictionary from growing,
            // exactly like the Python monitor which caps tracked targets at MAX_RECURRING_TRACKED.
            return (new EndpointRecord(key, 1, 1, 0, true, ms, type, exitIp, DateTime.Now), false);
        }

        var flaps = previous switch { null => 0, { LastUp: false } => previous.Flaps + 1, _ => previous.Flaps };
        var total = (previous?.ChecksTotal ?? 0) + 1;
        var up = (previous?.ChecksUp ?? 0) + 1;
        var avg = previous is null || previous.ChecksTotal == 0
            ? ms
            : Math.Round((previous.AvgMs * (previous.ChecksTotal - 1) + ms) / previous.ChecksTotal, 1);

        var changed = previous is null || !previous.LastUp;
        var record = new EndpointRecord(key, total, up, flaps, true, avg,
            type.Length > 0 ? type : previous?.Type ?? "", exitIp.Length > 0 ? exitIp : previous?.ExitIp ?? "",
            changed ? DateTime.Now : previous!.LastChange);

        _records[key] = record;
        return (record, changed);
    }

    /// <summary>Records a closed/unanswered observation for an endpoint that has been seen before.</summary>
    public (EndpointRecord Record, bool Changed) RecordDown(string host, int port, double ms = 0)
    {
        var key = Key(host, port);
        if (!_records.TryGetValue(key, out var previous))
        {
            // Never mark an untested target offline; register it as down so the next round has a baseline.
            var seed = new EndpointRecord(key, 1, 0, 0, false, ms, "", "", DateTime.Now);
            _records[key] = seed;
            return (seed, false);
        }

        var changed = previous.LastUp;
        var record = new EndpointRecord(key, previous.ChecksTotal + 1, previous.ChecksUp,
            changed ? previous.Flaps + 1 : previous.Flaps, false, previous.AvgMs, previous.Type, previous.ExitIp,
            changed ? DateTime.Now : previous.LastChange);
        _records[key] = record;
        return (record, changed);
    }

    public void Clear() => _records.Clear();
}
