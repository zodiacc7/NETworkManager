# Security model

## Authorized use

This is a scanning tool. Use it only against systems you own or have explicit,
written permission to test. Scanning third-party networks may be illegal and is
out of scope for any support.

## What the tool does on your machine

- Opens TCP connections to the targets you specify (no raw sockets, no packet
  crafting, no spoofing).
- Sends HTTP `GET` requests to `api.ipify.org` and `cp.cloudflare.com` **through
  the tested proxy** to confirm internet access and read the exit IP. No
  credentials or local data are sent; a generic `Mozilla/5.0` user agent is used.
- Optionally starts local demo listeners on `127.0.0.1` (ports 12222, 10800,
  18080, 18081) so you can test the UI without scanning anything:
  - desktop app: demo servers start with the app;
  - web app: opt-in via `NETWORKMANAGER_ENABLE_DEMO=1` or `POST /api/demo/start`.
- Writes results to `python-version/output/` or `rust-version/output/`
  (`open_ports.txt`, `verified_proxies.txt`, `verified_proxies.csv`). These paths
  are git-ignored — never commit them, they describe real hosts.

## Dashboard defaults

| Control | Default | How to change |
|---|---|---|
| Bind address | `127.0.0.1` | `python serve.py --host …` (non-loopback requires a token) |
| Non-loopback HTTP requests | rejected with `403` | set `NETWORKMANAGER_API_TOKEN` |
| API authentication | none (loopback only) | `NETWORKMANAGER_API_TOKEN` → `X-API-Token` header or `?token=` |
| CORS | `127.0.0.1`/`localhost` dev origins, no credentials | `NETWORKMANAGER_CORS_ORIGINS` (comma separated) |
| Demo servers | disabled | `NETWORKMANAGER_ENABLE_DEMO=1` |
| Scan size | 2,000,000 target ports | `NETWORKMANAGER_MAX_TARGETS` |

The token is a shared static secret, compared in constant time. It protects the
API from casual access; it is **not** a user account system and it is sent over
plain HTTP unless you terminate TLS yourself. For remote use, prefer an SSH
tunnel (`ssh -L 8000:127.0.0.1:8000 host`) or a TLS reverse proxy that adds
authentication, and keep the bind address on loopback.

## Hardening checklist before exposing the dashboard

1. Keep `--host 127.0.0.1` unless you have a specific reason not to.
2. Set a long random `NETWORKMANAGER_API_TOKEN` and pass it to the browser once
   as `http://127.0.0.1:8000/?token=…` (it is then kept in `sessionStorage`).
3. Do not enable demo servers on shared hosts.
4. Treat `output/` as sensitive: it lists open ports and working proxies.
5. Run the tool as an unprivileged user; no elevated privileges are required.

## Data handling

- No telemetry, no analytics, no outbound calls other than the proxy probes
  described above and (optionally) the demo servers on loopback.
- `methods.json` (Python) and `methods_rust.cfg` (Rust) store your scan presets
  locally; they are plain text and are rewritten when you edit methods.
- Logs written by the desktop app stay in the UI, not on disk.

## Input validation and resource bounds

- Requests are validated with Pydantic: mode/protocol enums, concurrency ranges
  (port ≤ 256, proxy ≤ 500), timeouts, rule count (≤ 50), target text (≤ 64 KiB),
  port-spec size (≤ 2 KiB) and a global target cap.
- HTTP responses from scanned hosts are parsed with header/body byte caps and a
  deadline, so a hostile endpoint cannot make the scanner buffer without bound.
- The dashboard escapes all host-controlled strings before inserting them into
  the DOM (banners, services, IPs).

## Reporting a vulnerability

Open a private security advisory on the repository
(`Security` → `Advisories` → `Report a vulnerability`) or contact the
maintainer directly. Please include a minimal reproduction and the affected
version/commit. Do not file public issues for unfixed vulnerabilities.

## Known gaps

- No CSRF tokens: state-changing endpoints rely on the same-origin policy and
  the loopback/token gate. If you expose the dashboard through a proxy on
  another origin, understand the risk before adding it to the CORS list.
- The static token does not expire; rotate it by restarting with a new value.
- The Rust GUI has no networking surface; its risk profile is limited to scanned
  banner strings rendered in the Win32 list views.
