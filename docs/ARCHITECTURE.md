# Architecture

## Components

| Component | File | Responsibility |
|---|---|---|
| Scan engine | `python-version/desktop_scanner.py` | Target/port expansion, raw-socket TCP connect + banner peek, proxy verification, file streaming, Tkinter desktop UI |
| Protocol helpers | `python-version/proto.py` | Incremental HTTP response reading with byte/time limits, strict SOCKS4/SOCKS5 validators |
| Monitor state | `python-version/monitor.py` | Per-round proxy tracking: online/offline/not-checked, flaps, uptime, bounded history |
| Web API | `python-version/main.py` | FastAPI routes, request validation, bounded per-client WebSocket outboxes, scan lifecycle |
| Launcher | `python-version/serve.py` | Bind-address and token policy before handing control to uvicorn |
| Dashboard | `python-version/index.html` | UI; batched (coalesced) table rendering, optional token handling |
| Rust engine | `rust-version/src/engine.rs` | Same pipeline in Rust: threads + bounded `sync_channel`s, strict protocol validation, unit tests |
| Rust GUI | `rust-version/src/win_gui.rs` | Win32 GUI, owner-drawn dark theme, timer-driven event pump |

## Scan pipeline

```text
rules ──► lazy target generator ──► stage 1 workers (TCP connect + banner)
                                          │
                                          ├─ closed / filtered ──► remembered as
                                          │                        "scanned, not open"
                                          └─ open ──► stage 2 workers (proxy verify)
                                                          │
                                                          ├─ verified ──► ProxyMonitor.record_up
                                                          └─ failed   ──► ProxyMonitor.record_down
                                                                              │
   results are flushed to output/open_ports.txt, verified_proxies.txt,    ◄───┘
   verified_proxies.csv on every write; only capped ring buffers are kept in RAM.
```

Key properties:

- **Lazy generation.** `iter_target_combinations` yields `(ip, port, label)` one
  at a time; a `/8` with 1000 ports does not allocate 16 million tuples.
- **Bounded queues.** Stage-1 → stage-2 transfer uses `asyncio.Queue(maxsize=…)`
  and cancellation-aware `put` helpers, so a stop request cannot deadlock a
  producer waiting on a full queue.
- **Direct-to-disk streaming.** Every accepted result is written and flushed
  immediately. In-memory lists are capped (`MAX_RAM_OPEN_PORTS`,
  `MAX_RAM_PROXIES`, `MAX_RECURRING_TRACKED`) and act as a UI ring buffer.
- **Bounded UI delivery.** The desktop app uses a `queue.Queue(maxsize=2000)`
  with oldest-event eviction and a drop counter; the web app gives every
  WebSocket client a `deque(maxlen=256)` outbox drained by its own task, so a
  slow browser cannot stall scanning.

## Monitoring semantics

`ProxyMonitor` implements the rule "never mark an untested target offline":

| Situation in the current round | Result |
|---|---|
| Proxy verified | `online = true`, `checks_up += 1`, `checked = true` |
| Port open, proxy check failed | `online = false`, `checks_down += 1`, `flaps += 1` (once) |
| Tracked proxy's port was scanned and closed (round completed) | `online = false`, `checks_down += 1` |
| Target not reached (aborted round, stop request, concurrency cap, range not scanned) | state unchanged, `checked = false` |

Counters are updated at most once per round per target, so uptime percentages
are not inflated by repeated bookkeeping passes. New proxies start with
`checks_total = 1` — earlier rounds in which the proxy was unknown are *not*
counted as failures.

## Protocol validation

- **SOCKS5.** Only the "no authentication" (0x00) method is offered and only
  0x00 is accepted, so a server requesting username/password (0x02) is rejected.
  The CONNECT reply must have `VER=0x05`, `REP=0x00`, `RSV=0x00` and a known
  address type.
- **SOCKS4.** The reply must be 8 bytes with `VN=0x00` (0x04 is a protocol
  violation, not a success) and `CD=0x5A`.
- **HTTP.** Responses are read incrementally until `\r\n\r\n`, then until
  `Content-Length` is satisfied or the chunked stream ends. Headers are capped
  at 8 KiB, bodies at 4 KiB, and every read shares a hard deadline. A single
  `read()` is never treated as a complete response.

## Failure handling

- A stop request sets the stop flag, lets rounds unwind, cancels leftover
  tasks/threads after a short grace period (3 s for the web app) and always
  closes result files in `finally` blocks.
- Web requests are validated and capped (`MAX_TARGETS`, rule count, target text
  size, port-spec size, mode and protocol enums).
- Result files always live under `output/`, which is git-ignored.

## Known limitations

- Only IPv4 targets are accepted by both engines (IPv6 is a roadmap item).
- The Rust GUI drains at most 80 UI events per timer tick from an **unbounded**
  `mpsc::channel`; very fast scans against large target sets can build an event
  backlog in RAM. Bounding this channel is tracked in `docs/ROADMAP.md`.
- The Python web dashboard has a single static token and no user accounts; it
  is not a multi-user service.
- No history database yet; results are files, not queries.
