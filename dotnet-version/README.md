# NETworkManager — .NET Edition (Alpha 1)

A new native Windows desktop implementation built with C# and WPF, taking architectural and UX lessons from the sibling [NetSanj](https://github.com/zodiacc7/NetSanj) project.

## First alpha scope
- Native WPF dark dashboard with Persian/English UI switching and RTL/LTR layout.
- Asynchronous TCP reachability scanning for explicitly authorized hosts.
- Bounded concurrency, per-connection timeout, cancellation, live results and CSV export.
- Service labels for common ports.

This is the foundation, not feature parity with the Python edition yet. SOCKS4/5 and HTTP proxy protocol verification, CIDR/range input, monitoring, history and richer diagnostics are planned for subsequent alpha iterations.

## Windows x64 packages

GitHub Actions builds two separate packages:

1. **Framework-dependent (smaller):** requires the .NET 10 Desktop Runtime to be installed on the target Windows PC.
2. **Self-contained (standalone):** includes the .NET runtime and does not require a separate .NET installation; its download is larger.

Both are published as single-file Release builds. Download the matching artifact from the successful [.NET Windows CI workflow run](https://github.com/zodiacc7/NETworkManager/actions/workflows/dotnet-ci.yml).

## Visual design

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
| **Proxy Scanner** | Bounded TCP reachability scan of hosts × ports, live rows, metric cards, progress, CSV export. |
| **Live Monitor** | Re-runs the selected host/port set on an interval and logs every open→closed / closed→open transition with latency. |
| **Scan History** | Finished scans archived as JSON under `%APPDATA%\NETworkManager\history`; load back into the scanner, delete, clear (two-step confirm), open folder. |
| **Network Tools** | Ping, traceroute (TTL walk), DNS/A/AAAA + PTR lookup, local adapter inventory and Wake-on-LAN, streamed into a themed console. BCL only — no elevation, no external processes. |
| **Settings** | Language, theme, accent colour, scanner defaults (hosts, ports, timeout, concurrency), archive options and monitor interval; written to `%APPDATA%\NETworkManager\settings.json`. |

Keyboard: `Ctrl+Enter` starts the action of the visible section (scan / watch / run tool),
`Esc` stops it — and closes an inline notice if nothing is running.

## Build locally (Windows)

- Smaller package: `dotnet publish dotnet-version/NETworkManager/NETworkManager.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o artifacts/framework-dependent`
- Standalone package: `dotnet publish dotnet-version/NETworkManager/NETworkManager.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/self-contained`

Only scan systems you own or are explicitly authorized to assess.
