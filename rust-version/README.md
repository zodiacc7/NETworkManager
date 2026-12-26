# NETworkManager Pro — Rust desktop edition

The Rust edition uses the existing Rust scanning pipeline behind a modern Tauri 2 desktop interface.

## Requirements

- Windows 10/11 x64
- Rust stable with the **MSVC** target (`x86_64-pc-windows-msvc`)
- Microsoft C++ Build Tools (MSVC)
- Microsoft Edge WebView2 Runtime (normally present on supported Windows 11 systems)

## Build and run

From this directory:

```powershell
cargo test --all-targets
cargo build --release
.\\target\\release\\NETworkManager-Pro.exe
```

The desktop UI is served locally by Tauri from `ui-redesign/`. No local web server or Python installation is needed at runtime. The first Cargo build downloads and compiles the Tauri/WebView dependencies.

## UI ↔ engine integration

- `src/tauri_app.rs`: Tauri commands, scan lifecycle, stop requests, and event serialization.
- `src/engine.rs`: existing Rust scan/proxy engine; its pipeline remains independent of the UI.
- `ui-redesign/index.html`, `app.css`, `app.js`: responsive Persian RTL dashboard, scanner form, live results, and theme.
- `tauri.conf.json`: desktop window and local frontend configuration.
- `src/win_gui.rs`: legacy Win32 implementation retained temporarily for reference; it is no longer the Windows application entry point.

The frontend invokes `start_scan`, `stop_scan`, and `get_methods`. Engine events are emitted on the `scan-event` channel (status, progress, open ports, proxy updates, counters, finished).

## Scan safety and limits

Only scan systems you own or have explicit permission to test. The desktop bridge validates required target input and clamps concurrency and timeout settings before starting the engine. The engine retains its own concurrency bounds and output files under `output/`.

## Notes

- The HTML opened directly in a browser is only a visual preview; live scanning requires the packaged Tauri desktop app.
- A release build must be validated on a clean Windows 10/11 machine with WebView2 installed.
- The previous native Win32 UI remains in source until the Tauri build and Windows smoke tests are confirmed.
