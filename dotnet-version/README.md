# NETworkManager — .NET Edition (Alpha 1)

A new native Windows desktop implementation built with C# and WPF, taking architectural and UX lessons from the sibling [NetSanj](https://github.com/zodiacc7/NetSanj) project.

## Feature scope
- Native WPF dashboard with Persian/English UI switching and RTL/LTR layout.
- **Two-stage scan pipeline, ported from the Python edition**: an asynchronous TCP port stage that
  feeds an open-ended proxy verification stage (HTTP `CONNECT`, SOCKS5 and SOCKS4a) which asks
  `api.ipify.org` for the exit address and `cp.cloudflare.com/generate_204` for real internet access.
- Port expressions (`22`, `1-1024`, `80,443,8080-8090`), editable port methods stored in
  `methods.json`, and a per-target rule queue that overrides ports/method/label for one host.
- Four run modes — pipeline, ports only, proxies only, recurring with a countdown between rounds —
  plus per-endpoint stability, flap counting and an uptime percentage across rounds.
- Bounded concurrency per stage, per-connection timeouts, cancellation, live results, an event log
  and CSV / proxy-list / JSON exports written to `%APPDATA%\NETworkManager\output`.
- Live monitoring, JSON scan history, network tools (ping, traceroute, DNS, adapters, WoL) and
  settings — see the table below.

Target input accepts a hostname, an IP, an explicit `host:port` (that port wins), an IPv4 range
(`10.0.0.5-20` or `10.0.0.5-9`) and a CIDR block (`192.168.1.0/24`), one entry per line or
comma-separated, with `#` comments — the same grammar as the Python edition's target box. What the
Windows app does not carry over yet is the terminal/Tk front-end and the mitmproxy-style listener.

## Why an event handler can crash the whole window

WPF fires `TextChanged` and `SelectionChanged` while the XAML is still being parsed: setting
`Text="80,443"` on the port box runs `PortsBox_Changed` at a moment when the `PortsCount`
`TextBlock` further down the file has not been created yet. Every handler wired in the markup
therefore starts with `if (!_uiReady) return;`, and the shared refresh methods also null-check the
element they write to. The CI smoke test below is what keeps that rule from regressing.

## Windows x64 packages

Each package ships with a `README.txt` next to the exe. If `NETworkManager.exe` opens nothing at
all, the order of things to check is: **extract the whole zip first** (running the exe from inside
the archive, or from a file Windows marked as downloaded, does nothing visible), then **unblock**
it (`right-click → Properties → Unblock`, or `Unblock-File .\NETworkManager.exe`), then — for the
lightweight package — confirm the **.NET Desktop Runtime 10 x64** is installed
(`dotnet --list-runtimes` must show `Microsoft.WindowsDesktop.App 10.x`; install it with
`winget install Microsoft.DotNet.DesktopRuntime.10`, or without admin rights via
`dotnet-install.ps1 -Channel 10 -Runtime windowsdesktop`). On Windows N/KN editions WPF also needs
the Media Feature Pack. Every launch and every
unhandled exception is appended to `%APPDATA%\NETworkManager\startup.log`, so a failure that shows
no window still leaves a trail; the app also reports fatal errors in a dialog instead of
disappearing.

GitHub Actions builds two separate packages:

1. **Framework-dependent (smaller):** requires the .NET 10 Desktop Runtime to be installed on the target Windows PC.
2. **Self-contained (standalone):** includes the .NET runtime and does not require a separate .NET installation; its download is larger.

Both are published as single-file Release builds. Download the matching artifact from the successful [.NET Windows CI workflow run](https://github.com/zodiacc7/NETworkManager/actions/workflows/dotnet-ci.yml).

The smoke run also publishes a third artifact, **`scanner-page-screenshot`**: the built window
rasterised by `RenderTargetBitmap` at 1.5x with the result grids seeded from RFC 5737
documentation addresses. It is the real WPF layout — not a mockup — rendered on the build
machine, and it is the fastest way to review a visual change without installing anything. The
same run logs one `layout:` line with the measured height of every band; the workflow fails if
that line does not read `layout: ok`.

## Visual design

The look is **"Graphite Console"**, chosen from four mockups in `designs/` (A Midnight Studio,
B Fluent Light, C Graphite Console, D Nordic Teal) — `designs/C-graphite-console.png` is the
reference for the shipped appearance.

- **Neutral graphite surfaces, one warm signal hue.** `#131417` canvas, `#1B1D21` cards, hairline
  `#2A2D32` strokes, amber `#FFB454` for the accent, terminal green for an open port, coral for a
  refused one. Nothing else is coloured: a colour on screen always means something.
- **Squared geometry.** Cards, buttons, inputs, chips, badges and the nav rail use 3–4 px radii and
  1 px borders instead of the soft 10–18 px rounding of the earlier drafts.
- **Monospaced instrumentation.** Section labels, field labels, KPI numbers, table headers, the
  header filter and the whole footer are set in `Cascadia Mono, Consolas` so digits and addresses
  line up in columns.
- **Navigation marks its active row with a 3 px leading bar** rather than a filled blob, so the rail
  stays aligned and mirrors correctly in RTL.
- **Header carries the state, the footer carries the numbers.** A status pill (`READY` /
  `SCANNING` / `STOPPING` / `COMPLETED` / `STOPPED` / `ERROR`) sits beside the page title, and a
  bottom instrument line shows throughput, round counter, visible rows under the filter, memory and
  build version — every value refreshed from live counters.
- **The scanner is three bands, not three columns.** Across the top a single hairline strip
  carries the six live counters (targets, checked, open, verified, stability, elapsed) with a 24 px
  status disc each; below it one row holds the two working cards — **Scan plan** (target grammar,
  port expression, saved methods, run mode) on the left and **Scan options** (stage-two protocols,
  timeouts, rounds, concurrency, interval, behaviour toggles, safety note, Start/Stop) on the
  right; the results table then takes the full remaining width. Nothing about the scan plan is
  hidden behind a dialog or a settings page.
- **The results card has one toolbar line and one control line.** Title, live hint, the
  endpoints/verified-proxies tabs, the progress bar, the export and clipboard buttons and the
  `Queue`/`Log` panels all sit on two rows, because every row of chrome there is a row taken from
  the table. The per-target queue and the event log are folded away until asked for.
- **Layout is a build assertion, not a hope.** While the smoke test runs, `LogScannerLayout()`
  measures the strip, both plan cards, the results card and the area left for the table, and writes
  `layout: ok` (or `layout: BAD` with the numbers). CI throws on anything but `ok`, so a change
  that silently squeezes the results table out of the window fails the build.
- **Live result filter.** The search box in the header filters the result and proxy tables on
  `host:port`, state, service, protocol, label and exit address. It matches raw data, so the same
  query works in both UI languages, and it never changes what the engine scans.
- **Two palettes, seven accents, switchable at runtime.** Colours live in
  `NETworkManager/Themes/Palette.Dark.xaml` and `Themes/Palette.Light.xaml`; every control
  style in `Themes/Controls.xaml` reaches them through `DynamicResource`. `ThemeManager`
  swaps the merged palette and merges an accent override (blue, sky, mint, amber, violet,
  rose, slate) right after it, so already-painted windows recolour immediately — no restart
  and no window recreation.
- **No default WPF chrome.** Buttons, text boxes, combo boxes, scroll bars, the data grid,
  progress bars, tooltips, chips and the console box are re-templated, so no light Windows
  control leaks into the layout in either theme.
- **Title bar follows the theme.** The DWM immersive-dark attribute plus the Windows 11
  caption/border/text colours are re-applied whenever the theme changes.
- **Embedded app icon.** `Assets/app.ico` (16–256 px) is used for the executable, the
  taskbar and the window title bar.
- **DPI aware.** `app.manifest` opts into PerMonitorV2 (and long paths), so the window is
  not bitmap-stretched at 150 %/200 % scaling or on mixed-DPI multi-monitor setups.
- **RTL-safe layout.** Persian mode mirrors the window but keeps hosts, ports, latencies and
  timestamps left-to-right, so IPs and numbers are never re-ordered. Status and service names
  are translated for display while the CSV export and the archive stay machine readable.
  Counts use Persian digits; stored data stays invariant.

## Workspace sections

| Section | What it does |
| --- | --- |
| **Proxy Scanner** | The full pipeline: hosts × ports TCP stage, live HTTP/SOCKS5/SOCKS4a verification stage, editable port methods, per-target rule queue, run modes, stability tracking, live rows, a hairline metric strip, progress, event log and CSV / proxy / JSON exports. |
| **Live Monitor** | Re-runs the selected host/port set on an interval and logs every open→closed / closed→open transition with latency. |
| **Scan History** | Finished scans archived as JSON under `%APPDATA%\NETworkManager\history`; load back into the scanner, delete, clear (two-step confirm), open folder. |
| **Network Tools** | Ping, traceroute (TTL walk), DNS/A/AAAA + PTR lookup, local adapter inventory and Wake-on-LAN, streamed into a themed console. BCL only — no elevation, no external processes. |
| **Settings** | Language, theme, accent colour, scanner defaults (hosts, ports, timeout, concurrency), archive options and monitor interval; written to `%APPDATA%\NETworkManager\settings.json`. |

Keyboard: `Ctrl+Enter` starts the action of the visible section (scan / watch / run tool),
`Ctrl+1`…`Ctrl+5` switch between the five sections, `Ctrl+F` focuses the header filter and `Esc`
empties it; with no text selected `Esc` stops the running task, then closes an inline notice.

## Scanner parity with the Python edition

| Python (`python-version/desktop_scanner.py`) | .NET (`dotnet-version/NETworkManager`) |
| --- | --- |
| `parse_port_ranges` / `count_ports_in_spec` | `Services/PortSpec.cs` (`Parse`, `Count`, `Summarize`, `Validate`) |
| `iter_target_combinations` (host, `ip:port`, IPv4 range, CIDR) | `Services/TargetSpec.cs` (`Parse`, `Count`, `CountPlan`) |
| `WELL_KNOWN_SERVICES`, banner → service guess | `Services/ScanEngine.GuessService`, banner sniffing in `ScanPipeline` |
| `raw_check_proxy_all` (HTTP / SOCKS5 / SOCKS4a) | `Services/ProxyValidator.cs`, `Services/HttpProbe.cs` |
| `methods.json` CRUD in the sidebar | `Services/MethodStore.cs` + the editable method combo (add / delete / restore defaults) |
| per-target rules queue | `RulesGrid` + `TargetRule` / `RuleRow`, expanded by `MethodStore.Expand` |
| scan modes and the recurring countdown | `ScanModeKind` + `ScanPipeline.RunAsync`, published through `RoundInfo` |
| stability / flap tracking | `Services/EndpointStats.cs` (uptime %, flaps, `up/total` checks) |
| `open_ports.txt`, `results.csv`, `verified_proxies.txt/.csv`, timestamped JSON | `Services/ExportService.cs` (same names, in `%APPDATA%\NETworkManager\output`, rewritten after every round) |
| copy buttons `type://ip:port` and raw `ip:port` | the two clipboard buttons on the export bar |
| `MAX_RULES`, `MAX_PORT_SPEC`, `MAX_TARGET_TEXT`, `MAX_UI_TABLE_ROWS`, `MAX_RECURRING_TRACKED` | `Services/Limits.cs` |

Everything runs on the base class library only — no new NuGet packages, no elevation, and no
spawned processes (the Python edition's `proxy`/`curl` fallbacks are replaced by raw socket probes).

## Build locally (Windows)

- Smaller package: `dotnet publish dotnet-version/NETworkManager/NETworkManager.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o artifacts/framework-dependent`
- Standalone package: `dotnet publish dotnet-version/NETworkManager/NETworkManager.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/self-contained`

Only scan systems you own or are explicitly authorized to assess.
