namespace NETworkManager.Models;

/// <summary>
/// A row of the per-target queue grid: the rule plus the port summary and the number of checks
/// it expands to, so the cost of a rule is visible before the scan starts.
/// </summary>
public sealed record RuleRow(string Target, string PortsSummary, string Label, int WorkItems);
