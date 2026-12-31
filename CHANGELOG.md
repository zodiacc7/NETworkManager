# Changelog

## Unreleased

### Changed (.NET/WPF edition) — "Graphite Console" visual pass
The WPF appearance was rebuilt around the design the user selected from four mockups
(`designs/*.png`); the behaviour of every section is unchanged.
- `Themes/Palette.Dark.xaml` is now a neutral graphite scheme (`#131417` / `#1B1D21` / hairline
  `#2A2D32`) with amber `#FFB454` as the only saturated hue; `Themes/Palette.Light.xaml` got the
  same family in warm paper tones (`#F4F4F1`) with darkened accents, and the accent table's amber
  entry matches it. **Amber is the shipped default accent** (`ThemeManager.DefaultAccentId`,
  `AppSettings.Accent`), so a first run and a stale `settings.json` both land on the new identity.
- All control geometry is squared: card/button/input/combo/chip/badge radii went from 10–18 px to
  3–4 px, and the nav rail marks its active row with a 3 px leading bar instead of a filled pill.
- Typography is instrument-grade: section labels, field labels, KPI values, table headers and the
  new footer are monospaced; KPI values are 27 px, table rows are 30 px with a raised header strip.
- New header **status pill** (`READY` / `SCANNING` / …) driven by the same switch as the sidebar
  engine widget, so the two can never disagree.
- New header **search box** that live-filters the results and proxies tables on raw record data
  (host, port, state, service, protocol, label, exit) — display only, never affects a scan — and a
  **bottom instrument line** showing throughput, round, filtered row count, memory and build.
- Empty-state tiles and status badges squared to match.
- Keyboard: `Ctrl+F` focuses the header filter, `Esc` clears it first (only then stops the run),
  and `Ctrl+1`…`Ctrl+5` jump between the five sections.

### Changed (.NET/WPF edition) — scanner page rebuilt into three bands
The user judged the first page still unfinished (especially the scan-plan block), picked the
"bands across the width" layout from three proposals, and required that the advanced options stay
permanently visible and that no result column be dropped to buy height.
- Band 1 is one hairline **metric strip**: the six live counters (targets, checked, open, verified,
  stability, elapsed) in a single 70 px row with a 24 px status disc each, replacing six boxes in two
  rows.
- Band 2 splits the width between a **Scan plan** card (target grammar with a wide input, port
  expression and live port count, saved scan methods, run mode and its hint) and a **Scan options**
  card (stage-two protocols, six timeout/round/concurrency/interval controls, three behaviour
  toggles, the safety note and Start/Stop). Nothing is collapsed and nothing moved to Settings.
- Band 3 gives the result tables the **full window width**. Four header rows became two — one
  toolbar (title, live hint, endpoints / verified-proxy tabs) and one control row (progress, exports,
  clipboard, output folder, queue, log) — which returned 45 px to the table. The per-target queue and
  the event log are folded behind toolbar toggles so they cost height only when opened.
- **Layout is now asserted in CI.** `LogScannerLayout()` measures the strip, both band cards, the
  results card, the table area and the actual table, logs one `layout:` line, and the workflow throws
  unless it reads `layout: ok`; the geometry is also published as a `::notice::` annotation. The gate
  caught its first bad signal immediately (`table<80` fired on the results grid that is legitimately
  collapsed while empty), which was replaced with area/visibility-aware checks.
- **CI publishes a real render of the app.** `NETWORKMANAGER_SMOKE_SEED` / `NETWORKMANAGER_SMOKE_SHOT`
  seed the grids from RFC 5737 documentation addresses, force a layout pass and rasterise the window
  with `RenderTargetBitmap` (no screen capture, works headless) into the `scanner-page-screenshot`
  artifact, so a visual change can be reviewed without a Windows machine.

### Added (.NET/WPF edition)
- **Python feature parity for the scanner.** The proxy scanner now runs the same two-stage
  pipeline as `python-version/desktop_scanner.py`: an asynchronous TCP port stage streams its open
  endpoints into a raw HTTP `CONNECT` / SOCKS5 / SOCKS4a verification stage that resolves the exit
  address through `api.ipify.org` and confirms real internet access with
  `cp.cloudflare.com/generate_204` (`Services/ScanPipeline.cs`, `ProxyValidator.cs`, `HttpProbe.cs`).
- Port expression parser with single ports, inclusive ranges, lists and mixed input, plus a live
  port count and an inline error for the offending token (`Services/PortSpec.cs`).
- Target grammar matching the Python edition: hostnames, plain IPs, explicit `ip:port` entries
  (which override the port list), IPv4 ranges such as `10.0.0.5-20` and CIDR blocks such as
  `192.168.1.0/24`, one entry per line or comma-separated, with `#` comments and
  `scheme://` prefixes stripped (`Services/TargetSpec.cs`).
- Editable port methods (add / delete / restore the built-in five, persisted to
  `%APPDATA%\NETworkManager\methods.json` in the same shape as the Python `methods.json`) and a
  per-target rule queue that overrides ports, method and label for individual hosts.
- Four run modes — pipeline, ports only, proxies only and recurring — with a round interval,
  max-round cap and a countdown label between rounds; stage-two protocol selection (HTTP, SOCKS5,
  SOCKS4a), separate port/proxy timeouts and concurrency, `skip SSH banner ports`, banner capture
  and a stability/flap index per endpoint (`Services/EndpointStats.cs`).
- Exports: `open_ports.txt`, `results.csv`, `verified_proxies.txt`, `verified_proxies.csv` and a
  timestamped `run-*.json`, written to `%APPDATA%\NETworkManager\output` **after every round** of a
  recurring run (so a stopped scan still leaves complete files) and again at the end, plus Save-As
  CSV / proxy-list buttons, clipboard copy in both Python formats (`type://ip:port` and raw
  `ip:port`) and an "open output folder" shortcut. Verified proxies get their own tab next to the
  endpoint grid, with exit IP, average latency, stability, `up/total` checks and the method name.
- Scanner page rebuilt around six metric cards (targets, checked, open ports, verified proxies,
  stability, elapsed), a collapsible event log, tabbed result grids and a rounded multi-line
  target box; `Services/Limits.cs` mirrors the Python ceilings for rules, port specs, target text
  and table rows.
- Scan history records the run mode, rule count and verified proxies, and the history grid gained
  MODE and PROXIES columns.
- Runtime appearance switching: `Themes/Palette.Dark.xaml` and `Themes/Palette.Light.xaml`
  plus seven accent colours, applied by `ThemeManager` through merged `DynamicResource`
  dictionaries; the DWM title bar recolours with them and the choice is persisted.
- The four workspace sections that were placeholders are now real: **Live Monitor**
  (scheduled re-scan with an up/down change log), **Scan History** (JSON archive with
  load / delete / clear / open folder), **Network Tools** (ping, traceroute, DNS lookup,
  adapter inventory, Wake-on-LAN) and **Settings** (language, theme, accent, scanner
  defaults, archive and interval options stored in `%APPDATA%\NETworkManager`).
- Preferences are loaded at start and saved on change (`Services/AppSettings.cs`).

### Fixed (.NET/WPF edition)
- **Startup crash fixed — the app used to exit without ever showing a window.** WPF raises
  `TextChanged` / `SelectionChanged` *while it is still parsing* the window, so the initial
  `Text="80,443,..."` on the port box fired `UpdatePortsCount()` before the `PortsCount` element
  existed (NullReferenceException inside `InitializeComponent`). Every XAML-time handler now returns
  early until the window is built, the refresh helpers null-check their targets, and
  `OnClosing` can no longer throw a second time when construction failed. The same class of failure
  is now impossible to miss: `startup.log` records each stage and a dialog names the file.
- `OnClosing` runs its cancellation and settings save inside try/finally, and `_monitorTimer` is a
  field initializer, so closing a half-built window is safe.
- `.github/workflows/dotnet-ci.yml` gained a smoke test that runs the published self-contained exe
  with `NETWORKMANAGER_SMOKE_EXIT_MS` set: the window must construct itself, log
  `smoke: constructed`, and close — so a compile-clean-but-dead-on-arrival build fails CI.
- The application now reports why it could not open: `App` builds the main window itself (no
  `StartupUri`), catches construction failures, and every launch plus unhandled exception (UI
  thread, AppDomain, unobserved task) is appended to `%APPDATA%\NETworkManager\startup.log`
  (`Services/CrashLog.cs`), with a dialog naming that file. Previously a startup exception simply
  ended the process, which looked exactly like "the exe does not run".
- Added `RollForward=LatestMajor`, so the framework-dependent package also runs on a newer Desktop
  Runtime than the one it was built against.
- Both CI packages now carry a bilingual `README.txt` covering the two real reasons the lightweight
  exe refuses to start: running it from inside the zip / a blocked download, and a missing
  `Microsoft.WindowsDesktop.App` 10.x runtime (with the check command and the download link).
- Every control (buttons, inputs, combo boxes, scroll bars, data grid, progress bar,
  tooltip) is re-templated, so the light default WPF chrome no longer breaks the layout.
- Added an embedded application icon (`Assets/app.ico`, 16–256 px) for the executable,
  taskbar and title bar.
- Enabled PerMonitorV2 DPI awareness and long-path awareness in `app.manifest`, and made
  the title bar follow the active theme through the DWM attributes.
- Replaced modal message boxes with an inline notice bar (validation, stop, completion,
  export feedback) and localized every string, including dialog filters and the results
  counter.
- Elapsed time now updates from a timer instead of only when a result arrives; the
  progress bar tracks `checked / total`; counters reset per scan and on language switch.
- Results grid: status badges are colour-coded (open/timeout/error), Latin cells stay
  LTR in Persian mode, and the empty state explains what to do next.
- `Ctrl+Enter` starts the action of the visible section (scan / watch / run tool) and `Esc`
  stops it; inputs are disabled while an operation runs.
- All five navigation entries are clickable and drive the visible section; previously four
  of them were inert placeholders labelled "available in a later alpha".

## v4.0.0-rc.1 — 2026-12-26

First tagged pre-release: Windows x64 executable built from the tag by GitHub
Actions, with the fixes below. No project licence has been chosen yet, so this
build is for evaluation only. See `docs/RELEASE_NOTES_v4.0.0-rc.1.md`.

### Added
- Committed the reviewed Python and Rust sources (source only; caches, scan
  output and the prebuilt executable are excluded).
- `python-version/proto.py`: incremental HTTP response reading with header
  (8 KiB), body (4 KiB) and deadline limits, chunked/Content-Length handling,
  and strict SOCKS5/SOCKS4 reply validators.
- `python-version/monitor.py`: monitoring state machine that never marks an
  untested target offline and counts each round at most once.
- `python-version/serve.py`: launcher that defaults to loopback and refuses a
  non-loopback bind without `NETWORKMANAGER_API_TOKEN`.
- Optional static API token for REST and WebSocket access, plus a
  `POST /api/demo/start` endpoint so demo servers can be started explicitly.
- Tests: 58 pytest cases covering protocol parsing, SOCKS negotiation against
  fake local servers, monitoring semantics, API limits/auth and an end-to-end
  loopback scan (including stop/cancellation).
- CI: Python 3.11/3.12/3.13 matrix, Windows Rust `cargo test` + release build,
  repository-hygiene job, release workflow with SHA-256 checksums.
- `benchmarks/bench_target_stream.py` with a documented methodology.
- `docs/ARCHITECTURE.md`, `docs/SECURITY.md`, `docs/DEPENDENCIES.md`.

### Changed
- HTTP proxy verification no longer trusts a single `read()`; responses are
  reassembled incrementally (both implementations).
- SOCKS5 now requires the server to select "no authentication" (0x00) and
  validates `RSV`/`ATYP`; SOCKS4 requires `VN=0x00`.
- WebSocket fan-out is bounded per client (256 events, oldest dropped, drops
  counted in `/api/state`); the dashboard coalesces table renders to stay
  responsive under heavy event streams.
- Pipeline shutdown is cancellation-aware: bounded queue puts, stop checks,
  task cleanup in `finally`, and a 3 s grace period before cancellation.
- Requests are validated and capped: mode/protocol enums, ≤ 50 rules,
  64 KiB target text, 2 KiB port spec, `NETWORKMANAGER_MAX_TARGETS` (default
  2,000,000).
- CORS restricted to explicit local origins with credentials disabled;
  `aiohttp`/`aiohttp-socks` removed from the requirements (never imported).
- Demo servers are opt-in for the web dashboard.
- Desktop UI queue no longer raises `queue.Full` inside the scan coroutine;
  the oldest event is evicted and drops are counted.

### Fixed
- Deadlock risk when a stop request arrived while a producer was blocked on a
  full stage-1 queue.
- Double-counting of failures for proxies that were both checked and listed as
  "not open" in the same recurring round (Python and Rust).
- Duplicate `stop_event`/task races between `/start`, `/api/verify-open` and
  `/stop` (stop now awaits the runner).
- Deprecated `@app.on_event("startup")` replaced with a lifespan context that
  also closes demo servers and cancels a running scan on shutdown.
