# Release readiness

## Current UI direction — 2026-12-26

The Rust desktop UI is being migrated to **egui/eframe** in PR #3. Tauri and
WebView2 are no longer runtime/build dependencies of the egui branch. The
existing Rust scan engine remains in `src/engine.rs`; the desktop UI consumes
its `UiEvent` channel from a background worker.

## egui preview scope

- Persian dashboard with scan counters and progress.
- Target/port input, scan mode, concurrency and timeout controls.
- Start/stop controls connected to the existing scan engine.
- Live open-port and proxy result tables with text filtering.
- Light/dark appearance toggle.
- Existing engine output files under `output/`.

This is a first functional UI pass, not a release candidate. Persian glyph
shaping, bidirectional text entry and exact RTL behavior still need visual
verification on Windows 10/11. The UI currently prefers the system Segoe UI
font on Windows; a bundled Persian font is a follow-up improvement.

## Validation status

| Check | Result |
|---|---|
| Python syntax checks and unit tests | Previously passed on CI |
| Rust engine tests | Previously passed on Windows CI before egui migration |
| egui compilation and tests | Pending PR #3 Windows CI |
| Windows 10/11 visual startup and resize | Not yet manually verified |
| Persian shaping / RTL | Not yet manually verified |
| Scan start/stop and live event delivery in egui | Not yet manually verified |
| Light/dark theme and output files | Not yet manually verified |
| Dependency licence review / project licence | Still required before distribution |

Do not publish a production release until all required checks are closed.

## Required work before release

- [x] Preserve the Rust scanning engine and its existing output formats.
- [x] Add an egui desktop shell with a background scan worker and live UI events.
- [x] Add dashboard, scan controls, result/proxy views, search and theme toggle.
- [x] Remove Tauri and WebView2 from the active Rust crate dependencies.
- [x] Update Windows CI and release workflow for the egui executable.
- [ ] Pass PR #3 Windows CI: `cargo fmt`, `cargo clippy`, tests, release check and build.
- [ ] Verify startup, resizing, scan start/stop, live event delivery and output files on Windows 10/11.
- [ ] Verify Persian shaping, right-to-left labels/input, and both themes on Windows.
- [ ] Bundle a redistributable Persian font with its licence/attribution, rather than relying only on system fonts.
- [ ] Review dependency licences and choose a project licence (see `docs/DEPENDENCIES.md`).
- [ ] Finalize release notes, supported Windows versions, limitations, checksums and upgrade instructions.

## Security / publication gate

Only scan systems for which the operator has explicit authorization. Do not
publish `output/`, methods files containing private edits, logs, environment
files or scan results. They may describe real hosts and contain personal data.
