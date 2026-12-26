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

- **One theme, no default WPF chrome.** Everything visual lives in
  `NETworkManager/Themes/Dark.xaml` (`Bg #0B1020`, panels `#111A2D`, accent `#55A6FF`,
  mint for open ports). Buttons, text boxes, combo boxes, scroll bars, the data grid,
  progress bars and tooltips are all re-templated, so no light Windows control can leak
  into the layout.
- **Embedded app icon.** `Assets/app.ico` (16–256 px) is used for the executable, the
  taskbar and the window title bar.
- **Dense, purposeful dashboard.** Four metric cards, an inline notice bar instead of
  modal message boxes, a progress bar and empty-state panel for the results grid.
- **RTL-safe layout.** Persian mode mirrors the window but keeps hosts, ports, latencies
  and timestamps left-to-right, so IPs and numbers are never re-ordered. Status and
  service names are translated for display while the CSV export stays machine readable.
- **DPI aware.** `app.manifest` opts into PerMonitorV2 (and long paths), so the window is
  not bitmap-stretched at 150 %/200 % scaling or on mixed-DPI multi-monitor setups.
- **Dark title bar.** The DWM immersive-dark attribute (and Windows 11 caption colours)
  are applied at startup so the caption matches the theme.

Keyboard: `Ctrl+Enter` starts a scan, `Esc` stops a running scan.

## Build locally (Windows)

- Smaller package: `dotnet publish dotnet-version/NETworkManager/NETworkManager.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o artifacts/framework-dependent`
- Standalone package: `dotnet publish dotnet-version/NETworkManager/NETworkManager.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o artifacts/self-contained`

Only scan systems you own or are explicitly authorized to assess.
