# NETworkManager Pro — egui edition

The native Rust desktop UI is being migrated from Tauri/WebView to **egui/eframe**.
The scan engine in `src/engine.rs` remains the source of truth and is called directly
from a background worker; UI events are consumed on the egui frame loop.

## Build
```powershell
cd rust-version
cargo build --release
.\target\release\NETworkManager-Pro.exe
```

No WebView2 runtime is required. The Windows UI uses Segoe UI when available.
The first egui preview includes dashboard, scanner controls, live open-port and
proxy tables, progress/status, output file locations, and light/dark themes.

## Persian / RTL note
This first UI pass aligns navigation and layout for Persian. Full Unicode shaping,
bidirectional input behavior, and bundled-font coverage still require a Windows
10/11 visual smoke test; the current build prefers the system Segoe UI font.
