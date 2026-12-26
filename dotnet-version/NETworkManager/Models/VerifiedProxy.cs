using System.Globalization;

namespace NETworkManager.Models;

/// <summary>
/// A proxy that survived stage two. <see cref="Url"/> is the scheme-qualified form the Python
/// edition writes to <c>verified_proxies.txt</c>; <see cref="Plain"/> is the copy-without-scheme.
/// </summary>
public sealed record VerifiedProxy(
    string Host, int Port, string Type, string ExitIp, double AvgMs, string Method,
    int Stability, int Flaps, string Checks, DateTime At)
{
    public string Url => Type + "://" + Host + ":" + Port;
    public string Plain => Host + ":" + Port;
    public string Endpoint => Host + ":" + Port;

    /// <summary>Uppercase protocol, for the badge column.</summary>
    public string ProxyType => Type.ToUpperInvariant();

    /// <summary>Exit address, with a dash when a proxy answered without reporting one.</summary>
    public string Exit => ExitIp.Length > 0 ? ExitIp : "—";

    public string MsText => AvgMs.ToString("0.0", CultureInfo.InvariantCulture);
    public string MethodOrDash => Method.Length > 0 ? Method : "—";
    public string StabilityText => Stability + "%";
    public string TimeText => At.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
}
