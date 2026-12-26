# Python implementation

Two front-ends over one raw-socket engine:

| Entry point | What it is |
|---|---|
| `desktop_scanner.py` | Standalone Tkinter desktop app. Standard library only — no `pip install` required. Run with `--cli` for a headless self-test. |
| `main.py` + `serve.py` | FastAPI dashboard (`index.html`) with a WebSocket event stream. |

## Quick start

```bash
# desktop (no dependencies)
python desktop_scanner.py

# web dashboard
python -m pip install -r requirements.txt
python serve.py                       # http://127.0.0.1:8000
```

Windows: `run_desktop.bat` / `run_web.bat`. Linux/macOS: `run_desktop.sh` /
`run.sh`.

## Layout

| File | Purpose |
|---|---|
| `desktop_scanner.py` | Target/port expansion, TCP connect + banner peek, proxy verification (HTTP/SOCKS4/SOCKS5), direct-to-disk streaming, Tkinter UI |
| `proto.py` | Bounded HTTP response reader, SOCKS reply validators |
| `monitor.py` | Recurring-monitor state machine (online/offline/not-checked, flaps, uptime) |
| `main.py` | FastAPI app: request models, bounded WebSocket hub, scan lifecycle |
| `serve.py` | Launcher that enforces the loopback/token policy |
| `index.html` | Dashboard (self-contained; no CDN) |
| `methods.json` | Editable scan presets (rewritten by the UI) |
| `output/` | Generated results (git-ignored) |

## API

| Method | Path | Notes |
|---|---|---|
| `GET` | `/` | Dashboard |
| `GET` | `/api/health` | Version, auth/demo status, target cap (public) |
| `GET` | `/api/state` | Current scan state and capped result buffers |
| `GET`/`POST` | `/api/methods`, `/api/methods/{id}` (`DELETE`), `/api/methods/reset` | Manage scan presets |
| `POST` | `/start` | Start a scan (`pipeline`, `port_only`, `proxy_only`, `recurring`) |
| `POST` | `/api/verify-open` | Re-test a list of `ip:port` targets |
| `POST` | `/stop` | Graceful stop (cancels after a 3 s grace period) |
| `POST` | `/api/demo/start` | Start the loopback-only demo servers on demand |
| `WS` | `/ws` | `init`, `phase`, `progress`, `open_port`, `result`, `countdown`, `completed`, `error` |

`result` records carry `online`, `checked`, `stability`, `flaps`,
`checks_up/checks_total`, `uptime_pct` and the last 12 outcomes. `checked=false`
means "not tested in this round" — it is **not** an offline verdict.

## Configuration

| Variable | Default | Meaning |
|---|---|---|
| `NETWORKMANAGER_HOST` / `--host` | `127.0.0.1` | Bind address |
| `NETWORKMANAGER_PORT` / `--port` | `8000` | Bind port |
| `NETWORKMANAGER_API_TOKEN` | unset | Require `X-API-Token` (REST) / `?token=` (WS) |
| `NETWORKMANAGER_CORS_ORIGINS` | local dev origins | Comma-separated allowlist |
| `NETWORKMANAGER_ENABLE_DEMO` | off | Start demo servers at startup |
| `NETWORKMANAGER_MAX_TARGETS` | `2000000` | Reject larger scans |

Open the dashboard with `?token=…` once if a token is configured; the value is
kept in `sessionStorage` for that tab. See `../docs/SECURITY.md`.

## Tests

```bash
python -m pip install -r requirements-dev.txt
cd .. && python -m pytest -q
```

The suite covers protocol parsing, SOCKS negotiation against fake servers,
monitoring semantics, request limits/authentication and a real loopback scan.

## استفاده سریع (فارسی)

- نسخه دسکتاپ: `python desktop_scanner.py` (بدون نصب هیچ پکیجی).
- نسخه وب: `pip install -r requirements.txt` سپس `python serve.py` و باز کردن
  `http://127.0.0.1:8000`.
- پیش‌فرض فقط روی `127.0.0.1` گوش می‌دهد. برای دسترسی از راه دور ابتدا
  `NETWORKMANAGER_API_TOKEN` را تنظیم کنید و آدرس را با `?token=...` باز کنید؛
  لانچر بدون توکن اجازه bind روی آدرس عمومی نمی‌دهد.
- تنها روی شبکه‌هایی اسکن کنید که مالک آن هستید یا اجازه کتبی دارید.
