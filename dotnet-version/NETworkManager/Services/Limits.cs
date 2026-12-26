namespace NETworkManager.Services;

/// <summary>
/// Input and memory ceilings, ported from <c>python-version/main.py</c> (lines 69-78) and
/// <c>python-version/desktop_scanner.py</c> (lines 63-65) so both editions refuse the same runs.
/// </summary>
public static class Limits
{
    /// <summary>
    /// Ceiling on hosts a single plan may expand to. <c>MAX_TARGETS</c> (2 000 000) is a server-side
    /// guard; a desktop scan stops well before that, so blocks larger than this are truncated.
    /// </summary>
    public const int MaxExpandedTargets = 100_000;

    /// <summary><c>MAX_TARGETS</c> — the Python edition reads it from <c>NETWORKMANAGER_MAX_TARGETS</c>.</summary>
    public const int MaxTargets = 2_000_000;

    /// <summary><c>MAX_PORT_SPEC</c> — characters accepted in a port expression.</summary>
    public const int MaxPortSpec = 2048;

    /// <summary><c>MAX_RULES</c> — entries in the per-target queue.</summary>
    public const int MaxRules = 50;

    /// <summary><c>MAX_TARGET_TEXT</c> — 64 KiB of host text per run.</summary>
    public const int MaxTargetText = 64 * 1024;

    /// <summary><c>MAX_LABEL_LEN</c> — characters kept from a rule label.</summary>
    public const int MaxLabelLength = 200;

    /// <summary><c>MAX_RAM_OPEN_PORTS</c> / <c>MAX_RAM_PROXIES</c> — rows held for export.</summary>
    public const int MaxStoredOpenPorts = 300;
    public const int MaxStoredProxies = 500;

    /// <summary><c>MAX_UI_TABLE_ROWS</c> — rows drawn by a grid; older rows are dropped from the view only.</summary>
    public const int MaxUiTableRows = 500;

    /// <summary><c>MAX_RECURRING_TRACKED</c> — endpoints whose stability is remembered across rounds.</summary>
    public const int MaxRecurringTracked = 5000;

    /// <summary>
    /// Ceiling on host × port checks in one plan. The Python edition bounds targets instead
    /// (<c>MAX_TARGETS</c>), which is far above what a desktop grid can use; this guard refuses a
    /// plan whose cost is silly (for example <c>1-65535</c> across a /16) before sockets open.
    /// </summary>
    public const int MaxScanWork = 250_000;
}
