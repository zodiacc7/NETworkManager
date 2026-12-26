# NETworkManager

A network scanning and proxy-monitoring toolkit with Python and native Rust/Windows implementations.

> **Repository status:** Initial monorepo setup. The original source archives are being reviewed before being added. No binaries or release artifacts are published yet.

## Implementations

| Implementation | Directory | Status |
|---|---|---|
| Python desktop and web scanner | `python-version/` | Legacy / maintenance |
| Native Rust Windows application | `rust-version/` | Primary development |

## Repository layout

```text
NETworkManager/
├── python-version/       # Python desktop and FastAPI implementations
├── rust-version/         # Native Rust/Win32 application
├── docs/                 # Architecture, development and security notes
├── benchmarks/           # Reproducible performance comparisons
└── .github/workflows/    # CI workflows
```

## Goals

- Reliable TCP and proxy-protocol verification.
- Bounded resource usage during large scans.
- Accurate monitoring that distinguishes offline targets from targets not checked in a scan cycle.
- Reproducible tests and benchmarks across implementations.
- Clear security boundaries and safe defaults.

## Security and authorized use

Use this software only on networks and systems you own or are explicitly authorized to assess. Do not use it to scan third-party networks without permission.

Before running a web interface on a network, review its authentication, CORS, and network-binding configuration. Do not expose an unauthenticated service to untrusted networks.

## Development status

The Rust implementation is the intended primary development path. The Python implementation is retained for compatibility, maintenance, and behavioral comparison while the Rust engine is hardened.

See [docs/ROADMAP.md](docs/ROADMAP.md) for planned work and [docs/RELEASE_READINESS.md](docs/RELEASE_READINESS.md) for the verified release status and publication checklist. See each implementation directory for its own setup and usage instructions.

## License

No license has been selected yet. Until a license is added, all rights are reserved by the respective copyright holder.
