# Rust / Windows implementation

Native Win32 application (no GUI framework, no external crates) with the same
scan/proxy pipeline as the Python engine. Persian notes: `README-FA.md`.

## Build

```bat
cargo build --release
target\release\NETworkManager-Pro.exe
```

Requirements: Rust stable with the GNU toolchain (`stable-x86_64-pc-windows-gnu`)
and `windres` from MinGW-w64, which `build.rs` uses to embed `app.manifest` via
`app.rc`. `build_windows.bat` wraps the release build for convenience.

On non-Windows targets the crate compiles a small console harness instead of the
GUI (`src/main.rs`), which is what CI's `cargo test` exercises for the engine.

## Layout

| File | Purpose |
|---|---|
| `src/engine.rs` | Target expansion, TCP scan, proxy verification, threaded pipeline, unit tests |
| `src/win_gui.rs` | Win32 GUI (owner-drawn dark theme, timer-driven event pump) |
| `src/main.rs` | Entry point; console harness on non-Windows targets |
| `build.rs` | Embeds the application manifest/manifest resources on Windows |
| `app.manifest`, `app.rc` | Per-monitor DPI awareness and common-controls v6 |
| `methods_rust.cfg` | Editable scan presets (pipe-separated) |
| `output/` | Generated results (git-ignored) |

## Behaviour notes

- **Protocols.** SOCKS5 accepts only the "no authentication" method it offers and
  validates `RSV`/`ATYP`; SOCKS4 requires `VN=0x00`, `CD=0x5A`. HTTP responses
  are read incrementally with an 8 KiB cap and the socket read deadline.
- **Monitoring.** Tracked proxies are marked offline only when their port was
  actually scanned in a fully completed round; aborted rounds leave state
  untouched.
- **Limits.** Port concurrency is clamped to 4–1000, proxy concurrency to 4–400,
  tracked proxies to 5000, results stream to `output/` with buffered writers.
- **Known limitation.** The GUI drains at most 80 UI events per timer tick from an
  unbounded channel; very fast scans can build a backlog. See
  `../docs/ROADMAP.md`.

## Tests

```bat
cargo test          # pure helpers: port expansion, HTTP head parsing, service names
cargo fmt --check
cargo clippy --all-targets -- -D warnings
```

CI runs `cargo test` and `cargo build --release` on `windows-latest`; `fmt` and
`clippy` are advisory until they pass cleanly (see `../docs/RELEASE_READINESS.md`).

## Authorized use

Scan only systems you own or have written permission to test.
