# Rust UI redesign preview

This folder contains the first visual prototype for replacing the current Win32-only presentation with a modern desktop interface.

## Preview

Open `index.html` in a browser. The prototype includes:
- Persian RTL layout with responsive sidebar navigation
- Dark and light themes
- Dashboard KPI cards, recent activity, and a results table
- Scanner quick-action panel and page placeholders for scanner, proxy monitoring, results, and settings

## Important scope boundary

This is a **visual prototype only**. The sample metrics and table rows are illustrative, and the quick-action button does not start a scan. It is not wired to the Rust engine and must not be presented as a working scanner UI.

## Integration plan

1. Confirm the visual direction and information architecture.
2. Port the interface into a desktop webview shell (Tauri is the preferred candidate).
3. Add typed Rust commands/events for scan start/stop, progress, port results, proxy updates, and settings.
4. Replace all illustrative data with live engine events; preserve cancellation, recurring monitoring, result export, and existing scan limits.
5. Add packaging and Windows CI coverage, then compare startup time and memory use against the current Win32 GUI.

The current native Win32 application remains the production entry point until the integration and Windows smoke tests are complete.
