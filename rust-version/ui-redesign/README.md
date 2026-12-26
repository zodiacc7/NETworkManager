# Rust desktop interface

This directory contains the Tauri desktop frontend for NETworkManager Pro.

## Features

- Persian RTL dashboard with responsive layout and dark/light themes.
- Scanner configuration for target lists, ports, scan mode, concurrency and timeouts.
- Live port and proxy tables fed by Rust engine events.
- Separate scanner, proxy monitor and results navigation pages.

## Runtime integration

The frontend uses the Tauri v2 global APIs exposed by `withGlobalTauri`:

- `start_scan` starts the Rust pipeline in a background thread.
- `stop_scan` requests cancellation.
- `get_methods` loads the engine's configured scan profiles.
- `scan-event` streams status, progress, open-port records, proxy records, counters and completion.

Opening `index.html` in a normal browser displays the visual preview only. Tauri IPC and live scanning are available only inside the Windows desktop application.

The frontend contains no sample scan results; result rows are populated by engine events.
