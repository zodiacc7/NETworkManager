# NETworkManager

A network scanning and proxy-monitoring toolkit with a Python implementation
(desktop GUI + FastAPI dashboard) and a native Rust/Win32 implementation.

> **Repository status (2026-12-26):** the reviewed source of both
> implementations is now imported into this repository. The Python test suite
> passes locally; the Rust crate is compiled and tested by CI on a Windows
> runner. There are still **no published binaries or version tags** — see
> [docs/RELEASE_READINESS.md](docs/RELEASE_READINESS.md) before publishing
> anything.

## Implementations

| Implementation | Directory | Status |
|---|---|---|
| Python desktop (Tkinter) + web dashboard (FastAPI/WebSocket) | `python-version/` | Maintained, tested |
| Native Rust/Win32 application | `rust-version/` | Existing implementation (maintenance / evaluation) |
| Native C# / WPF desktop (new) | `dotnet-version/` | Alpha 1 foundation; Windows CI build in progress |

## Repository layout

```text
NETworkManager/
├── python-version/        # Python scanner engine, desktop GUI, web dashboard
│   ├── desktop_scanner.py # Raw-socket engine + Tkinter desktop app (stdlib only)
│   ├── main.py            # FastAPI dashboard, bounded WebSocket fan-out
│   ├── proto.py           # Strict, bounded HTTP/SOCKS protocol helpers
│   ├── monitor.py         # Recurring proxy monitoring state machine
│   ├── serve.py           # Safe launcher (loopback bind + token policy)
│   └── index.html         # Dashboard UI
├── rust-version/          # Existing Rust engine / Win32 GUI
├── dotnet-version/        # New C# / WPF Windows desktop (alpha)
├── tests/                 # pytest suite for the Python implementation
├── benchmarks/            # Reproducible micro-benchmarks (no invented numbers)
├── docs/                  # Architecture, security, roadmap, release readiness
└── .github/workflows/     # CI (Linux Python matrix, Windows Rust build)
```

## Quick start

Python (no third-party packages needed for the desktop app):

```bash
cd python-version
python desktop_scanner.py          # desktop GUI (falls back to --cli without a display)
python -m pip install -r requirements.txt
python serve.py                    # dashboard on http://127.0.0.1:8000
```

Rust (Windows):

```bat
cd rust-version
cargo build --release
target\release\NETworkManager-Pro.exe
```

Run the tests:

```bash
python -m pip install -r python-version/requirements-dev.txt
python -m pytest -q
```

## Goals

- Reliable TCP and proxy-protocol verification (strict SOCKS4/SOCKS5
  negotiation, bounded HTTP parsing).
- Bounded resource usage during large scans: lazy target generation, bounded
  queues, bounded UI/WebSocket delivery, direct-to-disk result streaming.
- Accurate monitoring that distinguishes offline targets from targets that
  were simply not checked in a scan cycle.
- Reproducible tests and benchmarks across implementations.
- Clear security boundaries and safe defaults.

## Security and authorized use

Use this software only on networks and systems you own or are explicitly
authorized to assess. Do not use it to scan third-party networks without
written permission.

Dashboard defaults:

- binds to `127.0.0.1` and rejects non-loopback clients;
- CORS restricted to local development origins, credentials disabled;
- demo servers opt-in (`NETWORKMANAGER_ENABLE_DEMO=1`);
- optional static token (`NETWORKMANAGER_API_TOKEN`) required for any remote
  access, and the launcher refuses to bind a public interface without it.

Read [docs/SECURITY.md](docs/SECURITY.md) before exposing anything to a network.

## Documentation

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — components, data flow, limits.
- [docs/SECURITY.md](docs/SECURITY.md) — threat model, defaults, reporting.
- [docs/ROADMAP.md](docs/ROADMAP.md) — planned work and what is already done.
- [docs/RELEASE_READINESS.md](docs/RELEASE_READINESS.md) — verified state and
  publication checklist.
- [docs/DEPENDENCIES.md](docs/DEPENDENCIES.md) — dependency and licence review.

## License

No license has been selected yet. Until a license is added, all rights are
reserved by the respective copyright holder. See
[docs/DEPENDENCIES.md](docs/DEPENDENCIES.md) for the pending decision.
