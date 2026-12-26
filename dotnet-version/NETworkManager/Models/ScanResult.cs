namespace NETworkManager.Models;
public sealed record ScanResult(string Host, int Port, string Status, double LatencyMs, string Service, DateTime CheckedAt);
