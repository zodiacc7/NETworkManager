namespace NETworkManager.Models;

/// <summary>
/// One row of the live monitor log. The text is formatted when the event happens (a log is a
/// historical record), so switching the interface language later never rewrites old entries.
/// </summary>
/// <param name="Time">Wall-clock time of the observation, HH:mm:ss.</param>
/// <param name="Endpoint">host:port as seen on the wire.</param>
/// <param name="ChangeKey">"up", "down" or "" for neutral rows — drives the badge colour.</param>
/// <param name="ChangeText">Localised label for the badge.</param>
/// <param name="Detail">Latency or the reason nothing answered.</param>
public sealed record MonitorEvent(string Time, string Endpoint, string ChangeKey, string ChangeText, string Detail);
