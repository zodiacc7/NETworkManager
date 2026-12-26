# Dependency and licence review

Reviewed 2026-12-26 against `python-version/requirements*.txt` and
`rust-version/Cargo.toml`. This is an engineering inventory, not legal advice.

## Python runtime

| Package | Used by | Purpose | Licence |
|---|---|---|---|
| `fastapi` | `main.py` | HTTP router, validation plumbing, WebSocket support | MIT |
| `starlette` (transitive) | FastAPI | ASGI toolkit | BSD-3-Clause |
| `pydantic` / `pydantic-core` (transitive) | `main.py` | Request models and limits | MIT |
| `uvicorn[standard]` | `serve.py` | ASGI server (uvloop/httptools/watchfiles extras) | BSD-3-Clause (extras have their own licences) |
| `uvloop` / `httptools` / `watchfiles` (optional extras) | uvicorn | Performance/reload extras. Only needed with `--reload` or for speed; they are not required for correctness. | MIT / MIT / MIT |

Removed during the review: `aiohttp` and `aiohttp-socks` were declared but never
imported (the engine uses raw asyncio sockets), so they were dropped to reduce
the supply-chain surface. The desktop application itself imports **only the
Python standard library** (`tkinter`, `asyncio`, `socket`).

## Python development

| Package | Purpose | Licence |
|---|---|---|
| `pytest` | test runner | MIT |
| `httpx` | required by `fastapi.testclient` | BSD-3-Clause |

## Rust

`rust-version/Cargo.toml` declares **no dependencies and no build-dependencies**:
`engine.rs` and `win_gui.rs` use only `std` and direct `extern "system"` Win32
declarations. `build.rs` shells out to `windres` (from the MinGW toolchain) to
embed the manifest/resources; MinGW-w64 tools are GPL-licensed with a runtime
exception and are a build-time requirement only.

## Assets

- `index.html` is self-contained (inline CSS/JS, no CDN, no web fonts, no
  analytics). No third-party JavaScript is loaded at runtime.
- `methods.json` / `methods_rust.cfg` contain user-editable scan presets, not
  third-party content.

## Pending decisions

- **Project licence:** none has been chosen. Until one is added, all rights are
  reserved and binaries must not be distributed. Common options for a tool like
  this are MIT, Apache-2.0 or GPL-3.0; the choice belongs to the copyright
  holder.
- **Version string:** `Cargo.toml` (`4.0.0`), the HTTP API (`3.1.0`) and the
  Windows manifest (`4.0.0.0`) must be aligned before the first release.
- **Windows icon:** `app.rc` embeds only the manifest (`1 24 "app.manifest"`).
  Add an icon (`IDI_ICON1 ICON "app.ico"`) if a branded executable is required,
  and confirm the icon file's provenance/licence.
