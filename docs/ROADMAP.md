# Engineering roadmap

Status updated 2026-12-26. `[x]` means implemented in this repository and (for
Python) covered by tests; it does not mean "verified on every platform".

## Phase 1 — Repository and source audit
- [x] Add both source implementations without generated binaries or secrets.
- [x] Normalize documentation and add a dependency/licence review
      (`docs/DEPENDENCIES.md`).
- [x] Align the version number across `Cargo.toml`, `app.manifest` and
      `main.py` (all `4.0.0`).
- [ ] Choose and record the project licence.
- [ ] Add reproducible build instructions verified on a clean Windows machine.

## Phase 2 — Correctness and safety
- [x] Bounded event delivery and UI backpressure (Python: bounded outboxes with
      drop counters and coalesced rendering; desktop queue evicts oldest events).
- [x] Correct monitoring semantics for checked, unchecked, open and offline
      targets (`python-version/monitor.py`, mirrored in the Rust pipeline).
- [x] Read HTTP responses incrementally with explicit size and time limits
      (`python-version/proto.py`, `read_http_response` in `engine.rs`).
- [x] Validate SOCKS5 negotiation and authentication methods strictly, and
      require SOCKS4 `VN=0x00`.
- [x] Implement graceful cancellation and shutdown (stop flag + task cancel with
      grace period, files always closed, GUI/lifespan cleanup).
- [x] Review web API authentication, CORS and bind-address defaults (loopback
      default, optional static token, restricted CORS, opt-in demo servers).
- [ ] Bound the Rust GUI's `mpsc::channel` event backlog (currently drained 80
      events per timer tick from an unbounded channel).

## Phase 3 — Performance and observability
- [x] Provide reproducible benchmarks (`benchmarks/bench_target_stream.py`) that
      report the machine's own numbers instead of borrowed claims.
- [ ] Benchmark throughput, latency, CPU and peak memory on reference hardware
      and record results in the release notes.
- [x] Replace unbounded queue growth with controlled concurrency in the Python
      pipeline (bounded `asyncio.Queue`s, semaphore-free worker pools sized by
      concurrency limits).
- [ ] Add structured logs and actionable error reporting (currently UI text and
      `{type: "error"}` WebSocket events).
- [x] Add regression tests for protocol parsing, monitoring and the web API
      (`tests/`, 58 cases).

## Phase 4 — Product capabilities
- [ ] Evaluate SQLite-backed history.
- [ ] Evaluate IPv6 support (both engines currently accept IPv4 only).
- [ ] Improve HTTPS CONNECT and TLS diagnostics.
- [ ] Improve export and reporting.

## Principles
- Do not claim performance improvements without repeatable benchmarks.
- Do not mark an untested target as offline.
- Keep network concurrency configurable and bounded.
- Scan only systems for which the operator has authorization.
