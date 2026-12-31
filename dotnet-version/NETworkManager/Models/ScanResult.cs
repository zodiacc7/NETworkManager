namespace NETworkManager.Models;

/// <summary>
/// One checked endpoint. <paramref name="Label"/> carries the queue rule's label and
/// <paramref name="Exit"/> the proxy exit address once stage two verifies it, and
/// <paramref name="Banner"/> the first service bytes read in stage one.
/// </summary>
public sealed record ScanResult(
    string Host, int Port, string Status, double LatencyMs, string Service, DateTime CheckedAt,
    string Label = "", string Exit = "", string Banner = "")
{
    /// <summary>Exit address when stage two verified the proxy, otherwise the rule label.</summary>
    public string ExitOrLabel => Exit.Length > 0 ? (Label.Length > 0 ? Exit + " · " + Label : Exit) : Label;
}
