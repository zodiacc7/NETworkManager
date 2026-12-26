# Release readiness

## Verified state — 2026-12-26

The reviewed source of both implementations is committed to this branch
(`arena/cd3179e2-networkmanager`). What was actually executed while preparing
this state:

| Check | Result |
|---|---|
| `python -m compileall -q python-version tests` | pass |
| `python -m pytest -q` (Python 3.11.2, Linux) | 58 passed |
| Import of `desktop_scanner`, `proto`, `monitor` without a display server | pass |
| `benchmarks/bench_target_stream.py` smoke run | pass (lazy generator: 0.0 MB RSS delta over 50k targets) |
| Web dashboard smoke test through `fastapi.testclient` (scan, stop, auth, validation) | pass |
| Rust `cargo test --all-targets` + `cargo build --release` | pass — verified by CI on `windows-latest` (run 51959139600) for the commit containing the strict-SOCKS/HTTP-reader changes and the new unit tests. Not compiled in the preparation environment (no Rust toolchain). |
| Rust `cargo fmt --check` | **fails** — the imported sources have not been reformatted yet. The step is advisory in CI. |
| Rust `cargo clippy --all-targets -- -D warnings` | **fails** — style lints only: Win32 FFI acronym type names (now silenced in `win_gui.rs`), needless parentheses, and similar. Advisory in CI. |
| Windows GUI startup on a clean machine | **not verified** — requires a Windows host |

Do not publish a production release until the unchecked items below are closed.

## Imported from the reviewed archive

- Python: `main.py`, `desktop_scanner.py`, `index.html`, `methods.json`,
  `requirements*.txt`, launch scripts, plus new `proto.py`, `monitor.py`,
  `serve.py`.
- Rust: `Cargo.toml`, `build.rs`, `app.rc`, `app.manifest`, `src/**`,
  `methods_rust.cfg`, `build_windows.bat`.
- Excluded: `__pycache__/`, `*.pyc`, `.pytest_cache/`, `output/`, and the
  prebuilt Windows executable from the original ZIP. The executable was never
  committed; release binaries must be rebuilt from tagged source.

## Required work before the first release

- [x] Import the reviewed Python source (source only, no caches or generated
      files).
- [x] Import the Rust project source (manifest, build script, resources, `src/`;
      no prebuilt executable).
- [x] Reconcile the fixes from the review package with tests in this repository
      (strict SOCKS negotiation, bounded HTTP parsing, monitoring semantics,
      bounded UI/WebSocket delivery, cancellation, auth/CORS/bind defaults).
- [x] Run Python syntax checks and unit tests.
- [x] Add CI for both implementations, including a Windows Rust release build
      and a repository-hygiene job.
- [x] `cargo test --all-targets` and `cargo build --release` are green on a
      Windows runner for the current commit (CI).
- [ ] Run `cargo fmt --all` once, clear the remaining `cargo clippy -D warnings`
      style lints, then promote both steps from advisory to blocking in CI.
- [ ] Verify the application manifest, icon/resources, configuration defaults
      and clean-machine startup on Windows 10 and 11.
- [ ] Review dependency licences and choose a project licence
      (see `docs/DEPENDENCIES.md`); no distribution before that.
- [x] Version aligned to `4.0.0` across `Cargo.toml`, `app.manifest`
      (`4.0.0.0`) and the HTTP API (`VERSION` in `main.py`).
- [ ] Add release notes: supported Windows versions, known limitations
      (IPv4 only, Rust GUI event backlog, single static token), checksums, and
      upgrade instructions.

### Pre-release v4.0.0-rc.1 (2026-12-26)

A pre-release (`v4.0.0-rc.1`) was tagged from `main` after CI went green, and
`build-windows.yml` builds and attaches the Windows executable with its SHA-256
checksum. It is explicitly a testing build: the licence, clean-machine check and
the blocking `fmt`/`clippy` gates are still open, so **no stable release** may be
cut until they are closed.

### Suggested first-release procedure

1. Merge this branch into `main` with all CI jobs green.
2. Tag an annotated version (`v1.0.0` or the decided number) from a clean commit.
3. `build-windows.yml` builds the executable, writes
   `NETworkManager-Pro.exe.sha256` and attaches both to the GitHub Release.
4. Verify the release page and download the asset from a clean browser session.
5. Publish a source archive of the tagged commit alongside the binary.

## Security / publication gate

Only scan systems for which the operator has explicit authorization. Before
exposing the dashboard, re-check: loopback bind, `NETWORKMANAGER_API_TOKEN`,
CORS allowlist, and that demo servers are disabled. Never publish `output/`,
`methods.json` edits, logs, `.env` files or scan results — they describe real
hosts and can contain personal data.
