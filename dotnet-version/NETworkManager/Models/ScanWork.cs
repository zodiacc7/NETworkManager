namespace NETworkManager.Models;

/// <summary>A single unit of work: one host, one port, plus where it came from.</summary>
public sealed record WorkItem(string Host, int Port, string Label, string Method);

/// <summary>Stage-one outcome: TCP reachability and, when asked, the first banner bytes.</summary>
public sealed record PortCheck(WorkItem Item, string Status, double TcpMs, string Banner, string Service, DateTime At);

/// <summary>Stage-two outcome: a proxy that answered with a usable exit address.</summary>
public sealed record ProxyCheck(WorkItem Item, ProxyVerdictInfo Verdict, double TcpMs);

public sealed record ProxyVerdictInfo(string Type, string ExitIp, double AvgMs, string Method, DateTime At);

/// <summary>Progress of the recurring loop, reported once per round and during the countdown.</summary>
public sealed record RoundInfo(int Round, int TotalRounds, int PortsChecked, int OpenCount, int Verified, int SecondsToNext);

public enum ScanModeKind { Pipeline, PortOnly, ProxyOnly, Recurring }
