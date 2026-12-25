# Engineering roadmap

## Phase 1 — Repository and source audit
- [ ] Add both source implementations without generated binaries or secrets.
- [ ] Review dependencies, licenses, and third-party notices.
- [ ] Normalize version numbers and documentation.
- [ ] Add reproducible build instructions.

## Phase 2 — Correctness and safety
- [ ] Fix bounded event delivery and UI backpressure.
- [ ] Correct monitoring semantics for checked, unchecked, open, and offline targets.
- [ ] Read HTTP responses incrementally with explicit size and time limits.
- [ ] Validate SOCKS5 negotiation and authentication methods strictly.
- [ ] Implement graceful cancellation and shutdown.
- [ ] Review web API authentication, CORS, and bind-address defaults.

## Phase 3 — Performance and observability
- [ ] Benchmark throughput, latency, CPU, and peak memory.
- [ ] Replace unbounded thread creation with controlled concurrency.
- [ ] Add structured logs and actionable error reporting.
- [ ] Add regression tests for protocol parsing and monitoring.

## Phase 4 — Product capabilities
- [ ] Evaluate SQLite-backed history.
- [ ] Evaluate IPv6 support.
- [ ] Improve HTTPS CONNECT and TLS diagnostics.
- [ ] Improve export and reporting.

## Principles
- Do not claim performance improvements without repeatable benchmarks.
- Do not mark an untested target as offline.
- Keep network concurrency configurable and bounded.
- Scan only systems for which the operator has authorization.
