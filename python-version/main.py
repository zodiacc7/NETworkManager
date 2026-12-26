#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
NETworkManager Pro — FastAPI web dashboard.

Security and robustness defaults:

* The dashboard is meant to be reachable from the local machine only. Requests
  from non-loopback clients are rejected unless ``NETWORKMANAGER_API_TOKEN`` is
  set, in which case a valid token is required for every API call and for the
  WebSocket stream.
* CORS is restricted to local development origins (configurable with
  ``NETWORKMANAGER_CORS_ORIGINS``) and never allows credentials.
* The local demo servers are opt-in (``NETWORKMANAGER_ENABLE_DEMO=1``) so the
  app does not open listening sockets unless asked to.
* WebSocket delivery is bounded per client: slow browsers cannot stall a scan,
  and dropped events are counted.
* Scan requests are validated and capped (``NETWORKMANAGER_MAX_TARGETS``).

Use this software only against systems you own or are explicitly authorized to
test.
"""

from __future__ import annotations

import asyncio
import csv
import gc
import hmac
import ipaddress
import os
import time
import uuid
from collections import deque
from contextlib import asynccontextmanager
from pathlib import Path
from typing import Deque, Dict, List, Literal, Optional

from fastapi import FastAPI, HTTPException, Request, WebSocket, WebSocketDisconnect
from fastapi.middleware.cors import CORSMiddleware
from fastapi.responses import FileResponse, HTMLResponse, JSONResponse
from pydantic import BaseModel, Field

from desktop_scanner import (
    DEFAULT_METHODS,
    OPEN_PORTS_FILE,
    VERIFIED_PROXIES_CSV,
    VERIFIED_PROXIES_FILE,
    LocalDemoManager,
    count_and_validate_targets,
    count_ports_in_spec,
    get_process_ram_mb,
    iter_ports_from_spec,
    iter_target_combinations,
    load_methods,
    raw_check_proxy_all,
    raw_tcp_port_scan,
    save_methods,
)
from monitor import ProxyMonitor

BASE_DIR = Path(__file__).resolve().parent
INDEX_FILE = BASE_DIR / "index.html"

VERSION = "4.0.0"

# Strict caps on in-memory lists so RAM stays flat even if millions of ports or
# proxies are found: everything is streamed to disk in OUTPUT_DIR.
MAX_RAM_OPEN_PORTS = 300
MAX_RAM_PROXIES = 500
MAX_RECURRING_TRACKED = 3000

# Request limits
MAX_RULES = 50
MAX_TARGET_TEXT = 64 * 1024
MAX_PORT_SPEC = 2048
MAX_LABEL_LEN = 200
MAX_TARGETS = max(1, int(os.environ.get("NETWORKMANAGER_MAX_TARGETS", "2000000")))

# Per-client WebSocket backlog (events, not bytes). Slow clients lose the oldest
# events instead of blocking the scan pipeline.
CLIENT_QUEUE_SIZE = 256

LOOPBACK_HOSTS = {"127.0.0.1", "::1", "localhost", "testclient", ""}

ScanMode = Literal["pipeline", "port_only", "proxy_only", "recurring"]
Protocol = Literal["http", "socks5", "socks4"]
DEFAULT_PROTOCOLS: List[str] = ["http", "socks5", "socks4"]


# ---------------------------------------------------------------------------
# Security helpers
# ---------------------------------------------------------------------------
def api_token() -> str:
    """Returns the configured API token (empty when unset)."""
    return os.environ.get("NETWORKMANAGER_API_TOKEN", "").strip()


def demo_enabled() -> bool:
    return os.environ.get("NETWORKMANAGER_ENABLE_DEMO", "").strip().lower() in {
        "1",
        "true",
        "yes",
        "on",
    }


def cors_origins() -> List[str]:
    raw = os.environ.get("NETWORKMANAGER_CORS_ORIGINS", "")
    if raw.strip():
        return [origin.strip() for origin in raw.split(",") if origin.strip()]
    return [
        "http://127.0.0.1:8000",
        "http://localhost:8000",
        "http://127.0.0.1:5500",
        "http://localhost:5500",
        "http://127.0.0.1:5173",
        "http://localhost:5173",
    ]


def is_loopback_host(host: Optional[str]) -> bool:
    if host is None:
        return False
    if host in LOOPBACK_HOSTS:
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def token_matches(provided: str) -> bool:
    token = api_token()
    if not token:
        return False
    return hmac.compare_digest(provided.encode("utf-8"), token.encode("utf-8"))


def request_token(request: Request) -> str:
    header = request.headers.get("x-api-token")
    if header:
        return header.strip()
    return request.query_params.get("token", "").strip()


def authorize_request(request: Request) -> Optional[JSONResponse]:
    """Returns a JSON error response when the request must be rejected."""
    if api_token():
        if not token_matches(request_token(request)):
            return JSONResponse({"detail": "Unauthorized"}, status_code=401)
        return None
    if not is_loopback_host(request.client.host if request.client else None):
        return JSONResponse(
            {
                "detail": (
                    "Remote access is disabled. Bind to 127.0.0.1, or set "
                    "NETWORKMANAGER_API_TOKEN and send it in the X-API-Token header."
                )
            },
            status_code=403,
        )
    return None


PUBLIC_PATHS = {"/", "/api/health", "/favicon.ico"}


# ---------------------------------------------------------------------------
# Bounded WebSocket fan-out
# ---------------------------------------------------------------------------
class _Client:
    """Per-connection bounded outbox drained by its own task."""

    def __init__(self, websocket: WebSocket, max_queue: int) -> None:
        self.websocket = websocket
        self.messages: Deque[dict] = deque(maxlen=max_queue)
        self._wake = asyncio.Event()
        self._closed = False
        self.task: Optional[asyncio.Task] = None

    def push(self, message: dict) -> bool:
        """Queues a message. Returns False when an older event had to be dropped."""
        if self._closed:
            return True
        dropped = len(self.messages) == self.messages.maxlen
        self.messages.append(message)  # deque(maxlen) evicts the oldest entry
        self._wake.set()
        return not dropped

    def close(self) -> None:
        self._closed = True
        self._wake.set()
        if self.task is not None and not self.task.done():
            self.task.cancel()

    async def pump(self) -> None:
        try:
            while not self._closed:
                await self._wake.wait()
                self._wake.clear()
                while self.messages and not self._closed:
                    message = self.messages.popleft()
                    await self.websocket.send_json(message)
        except asyncio.CancelledError:
            raise
        except Exception:
            self._closed = True


class ClientHub:
    def __init__(self, max_queue: int = CLIENT_QUEUE_SIZE) -> None:
        self.max_queue = max(1, int(max_queue))
        self._clients: Dict[WebSocket, _Client] = {}
        self.dropped = 0

    @property
    def count(self) -> int:
        return len(self._clients)

    def register(self, websocket: WebSocket) -> _Client:
        client = _Client(websocket, self.max_queue)
        self._clients[websocket] = client
        client.task = asyncio.create_task(client.pump())
        return client

    def unregister(self, websocket: WebSocket) -> None:
        client = self._clients.pop(websocket, None)
        if client is not None:
            client.close()

    def publish(self, message: dict) -> None:
        """Non-blocking publish; never awaits a slow client."""
        for client in list(self._clients.values()):
            if not client.push(message):
                self.dropped += 1


# ---------------------------------------------------------------------------
# Scan manager
# ---------------------------------------------------------------------------
def _initial_state() -> dict:
    return {
        "running": False,
        "phase": "idle",
        "mode": "pipeline",
        "round": 1,
        "ram_mb": 0.0,
        "started_at": 0.0,
        "port_total": 0,
        "port_checked": 0,
        "open_ports_count": 0,
        "proxy_total": 0,
        "proxy_checked": 0,
        "working_proxies_count": 0,
        "online_proxies_count": 0,
        "flapping_proxies_count": 0,
        "unchecked_proxies_count": 0,
        "dropped_events": 0,
        "open_ports": [],
        "working_proxies": [],
    }


class ScanManager:
    def __init__(self, hub: ClientHub) -> None:
        self.hub = hub
        self.state = _initial_state()
        self.stop_event = asyncio.Event()
        self.task: Optional[asyncio.Task] = None
        self.monitor = ProxyMonitor(max_tracked=MAX_RECURRING_TRACKED)

    # -- lifecycle -----------------------------------------------------------
    def publish(self, message: dict) -> None:
        self.hub.publish(message)

    def snapshot(self) -> dict:
        self.state["ram_mb"] = get_process_ram_mb()
        self.state["dropped_events"] = self.hub.dropped
        return self.state

    async def stop(self, timeout: float = 3.0) -> None:
        """Requests a graceful stop; cancels the runner only as a last resort."""
        self.stop_event.set()
        task = self.task
        self.task = None
        if task is not None and not task.done():
            try:
                await asyncio.wait_for(asyncio.shield(task), timeout=timeout)
            except (asyncio.TimeoutError, asyncio.CancelledError):
                task.cancel()
                await asyncio.gather(task, return_exceptions=True)
            except Exception:
                pass
        self.state["running"] = False
        if self.state["phase"] not in ("completed",):
            self.state["phase"] = "stopped"

    async def start(
        self,
        rules: List[dict],
        *,
        mode: str,
        port_concurrency: int,
        proxy_concurrency: int,
        port_timeout: float,
        proxy_timeout: float,
        protocols: List[str],
        skip_ssh: bool,
        recurring_interval: int,
        recurring_max_rounds: int,
    ) -> int:
        await self.stop()

        methods_map = {m["id"]: m for m in load_methods()}
        try:
            total = count_and_validate_targets(rules, methods_map)
        except ValueError as exc:
            raise HTTPException(status_code=400, detail=f"Invalid target: {exc}") from exc
        if total <= 0:
            raise HTTPException(status_code=400, detail="No valid targets found")
        if total > MAX_TARGETS:
            raise HTTPException(
                status_code=400,
                detail=(
                    f"Target count {total} exceeds the configured limit of {MAX_TARGETS}. "
                    "Narrow the range or raise NETWORKMANAGER_MAX_TARGETS."
                ),
            )

        self.stop_event = asyncio.Event()
        self.monitor = ProxyMonitor(max_tracked=MAX_RECURRING_TRACKED)
        self.state = _initial_state()
        self.state.update(
            {
                "mode": mode,
                "port_total": total,
                "proxy_total": 0,
                "started_at": time.time(),
                "phase": "port_scan" if mode != "proxy_only" else "proxy_check",
            }
        )
        self.task = asyncio.create_task(
            self._run(
                rules=rules,
                mode=mode,
                port_concurrency=port_concurrency,
                proxy_concurrency=proxy_concurrency,
                port_timeout=port_timeout,
                proxy_timeout=proxy_timeout,
                protocols=protocols,
                skip_ssh=skip_ssh,
                recurring_interval=recurring_interval,
                recurring_max_rounds=recurring_max_rounds,
                total_targets=total,
            )
        )
        return total

    # -- pipeline ------------------------------------------------------------
    async def _run(
        self,
        *,
        rules: List[dict],
        mode: str,
        port_concurrency: int,
        proxy_concurrency: int,
        port_timeout: float,
        proxy_timeout: float,
        protocols: List[str],
        skip_ssh: bool,
        recurring_interval: int,
        recurring_max_rounds: int,
        total_targets: int,
    ) -> None:
        state = self.state
        monitor = self.monitor
        stop = self.stop_event
        is_recurring = mode == "recurring"
        round_num = 0

        methods_map = {m["id"]: m for m in load_methods()}

        f_open = open(OPEN_PORTS_FILE, "w", encoding="utf-8")
        f_proxy = open(VERIFIED_PROXIES_FILE, "w", encoding="utf-8")
        f_csv = open(VERIFIED_PROXIES_CSV, "w", newline="", encoding="utf-8")
        csv_writer = csv.writer(f_csv)
        csv_writer.writerow(
            [
                "Proxy",
                "Protocol",
                "Exit_IP",
                "Online",
                "Stability",
                "Flaps",
                "Uptime",
                "Ping_ms",
                "Method",
            ]
        )

        async def put_bounded(queue_obj: asyncio.Queue, item) -> bool:
            """Cancellation-aware bounded put; returns False when a stop was requested."""
            while not stop.is_set():
                try:
                    await asyncio.wait_for(queue_obj.put(item), timeout=0.25)
                    return True
                except asyncio.TimeoutError:
                    continue
            return False

        try:
            while not stop.is_set():
                round_num += 1
                state["round"] = round_num
                state["ram_mb"] = get_process_ram_mb()
                monitor.begin_round(round_num)

                if is_recurring and recurring_max_rounds > 0 and round_num > recurring_max_rounds:
                    break

                state["phase"] = "port_scan" if mode != "proxy_only" else "proxy_check"
                state["port_checked"] = 0
                state["proxy_checked"] = 0
                state["proxy_total"] = 0 if mode != "proxy_only" else total_targets

                self.publish(
                    {
                        "type": "phase",
                        "phase": state["phase"],
                        "round": round_num,
                        "mode": mode,
                        "ram_mb": state["ram_mb"],
                        "message": (
                            f"[Round #{round_num}] Scanning {total_targets} targets "
                            "(direct-to-disk low-RAM engine)..."
                        ),
                        "total": total_targets,
                    }
                )

                s1_queue: asyncio.Queue = asyncio.Queue(
                    maxsize=max(1, port_concurrency * 2)
                )
                s2_queue: asyncio.Queue = asyncio.Queue(
                    maxsize=max(1, proxy_concurrency * 3)
                )
                s1_done = asyncio.Event()
                feeder_done = asyncio.Event()
                last_bcast = 0.0
                round_start_t = time.time()

                async def s1_feeder() -> None:
                    try:
                        for item in iter_target_combinations(rules, methods_map):
                            if stop.is_set():
                                return
                            if not await put_bounded(s1_queue, item):
                                return
                    except Exception as exc:  # pragma: no cover - defensive
                        self.publish({"type": "error", "message": f"Target stream error: {exc}"})
                    finally:
                        feeder_done.set()

                async def s1_worker() -> None:
                    nonlocal last_bcast
                    while not stop.is_set():
                        try:
                            item = await asyncio.wait_for(s1_queue.get(), timeout=0.25)
                        except asyncio.TimeoutError:
                            if feeder_done.is_set() and s1_queue.empty():
                                return
                            continue
                        try:
                            ip, port, m_label = item
                            key = f"{ip}:{port}"
                            if mode == "proxy_only":
                                if not await put_bounded(
                                    s2_queue,
                                    {
                                        "target": key,
                                        "ip": ip,
                                        "port": port,
                                        "tcp_ms": 0,
                                        "service": "Direct",
                                        "banner": "",
                                        "method": m_label,
                                    },
                                ):
                                    return
                            else:
                                res = await raw_tcp_port_scan(ip, port, port_timeout, m_label)
                                state["port_checked"] += 1
                                if res:
                                    f_open.write(
                                        f"{res['target']}\t{res['service']}\t{res['tcp_ms']}ms\t{res['banner']}\n"
                                    )
                                    f_open.flush()
                                    if round_num == 1:
                                        state["open_ports_count"] += 1
                                        open_ports = state["open_ports"]
                                        if len(open_ports) >= MAX_RAM_OPEN_PORTS:
                                            open_ports.pop(0)
                                        open_ports.append(res)
                                        self.publish({"type": "open_port", "data": res})
                                    if mode in ("pipeline", "recurring"):
                                        state["proxy_total"] += 1
                                        if not await put_bounded(s2_queue, res):
                                            return
                                else:
                                    # Remember ports that were reached but closed so a
                                    # tracked proxy is only marked down when tested.
                                    monitor.note_scanned(key)

                                now = time.monotonic()
                                if now - last_bcast >= 0.2 or state["port_checked"] == total_targets:
                                    last_bcast = now
                                    elapsed = max(0.001, time.time() - round_start_t)
                                    rate = round(state["port_checked"] / elapsed, 1)
                                    pct = round(
                                        state["port_checked"] / max(1, total_targets) * 100, 1
                                    )
                                    state["ram_mb"] = get_process_ram_mb()
                                    self.publish(
                                        {
                                            "type": "progress",
                                            "phase": "port_scan",
                                            "round": round_num,
                                            "ram_mb": state["ram_mb"],
                                            "checked": state["port_checked"],
                                            "total": total_targets,
                                            "percent": pct,
                                            "open_count": state["open_ports_count"],
                                            "proxy_count": state["online_proxies_count"],
                                            "flapping_count": state["flapping_proxies_count"],
                                            "rate": rate,
                                        }
                                    )
                        except Exception as exc:  # pragma: no cover - defensive
                            self.publish({"type": "error", "message": f"Port scan error: {exc}"})
                        finally:
                            s1_queue.task_done()

                async def s2_worker() -> None:
                    while not stop.is_set():
                        try:
                            entry = await asyncio.wait_for(s2_queue.get(), timeout=0.2)
                        except asyncio.TimeoutError:
                            if s1_done.is_set() and s2_queue.empty():
                                return
                            continue
                        try:
                            key = entry["target"]
                            res = await raw_check_proxy_all(
                                ip=entry["ip"],
                                port=entry["port"],
                                protocols=protocols,
                                timeout_sec=proxy_timeout,
                                banner_hint=entry.get("banner", ""),
                                method_name=entry.get("method", ""),
                                skip_ssh=skip_ssh,
                                preferred_proto=monitor.preferred_proto(key),
                            )
                            state["proxy_checked"] += 1

                            if res:
                                res["tcp_ms"] = entry.get("tcp_ms", 0)
                                public, is_new = monitor.record_up(key, res)
                                if public is not None:
                                    if is_new:
                                        f_proxy.write(f"{res['type']}://{res['proxy']}\n")
                                        f_proxy.flush()
                                        csv_writer.writerow(
                                            [
                                                res["proxy"],
                                                res["type"],
                                                res["exit_ip"],
                                                True,
                                                public["stability"],
                                                public["flaps"],
                                                f"{public['checks_up']}/{public['checks_total']}",
                                                res["avg"],
                                                res["method"],
                                            ]
                                        )
                                        f_csv.flush()
                                    self.publish(
                                        {"type": "result", "data": public, "round": round_num}
                                    )
                            else:
                                updated = monitor.record_down(key)
                                if updated is not None:
                                    self.publish(
                                        {"type": "result", "data": updated, "round": round_num}
                                    )

                            self._refresh_proxy_counters()
                        except Exception as exc:  # pragma: no cover - defensive
                            self.publish({"type": "error", "message": f"Proxy check error: {exc}"})
                        finally:
                            s2_queue.task_done()

                num_s1 = min(port_concurrency, max(1, total_targets))
                num_s2 = min(proxy_concurrency, max(1, total_targets)) if mode != "port_only" else 0

                s2_tasks = [asyncio.create_task(s2_worker()) for _ in range(num_s2)]
                feeder_t = asyncio.create_task(s1_feeder())
                s1_tasks = [asyncio.create_task(s1_worker()) for _ in range(num_s1)]
                all_tasks = [feeder_t, *s1_tasks, *s2_tasks]

                try:
                    await asyncio.gather(feeder_t, *s1_tasks, return_exceptions=True)
                    s1_done.set()
                    if s2_tasks:
                        await asyncio.gather(*s2_tasks, return_exceptions=True)
                finally:
                    # Always cancel leftovers: a stopped scan must not leak tasks.
                    for task in all_tasks:
                        if not task.done():
                            task.cancel()
                    await asyncio.gather(*all_tasks, return_exceptions=True)

                processed = state["proxy_checked"] if mode == "proxy_only" else state["port_checked"]
                round_complete = (not stop.is_set()) and processed >= total_targets
                for record in monitor.finish_round(round_complete):
                    self.publish({"type": "result", "data": record, "round": round_num})

                self._refresh_proxy_counters()
                gc.collect()

                if not is_recurring or stop.is_set():
                    break
                if recurring_max_rounds > 0 and round_num >= recurring_max_rounds:
                    break

                state["phase"] = "waiting_next_round"
                for remaining in range(recurring_interval, 0, -1):
                    if stop.is_set():
                        break
                    self.publish(
                        {
                            "type": "countdown",
                            "round": round_num,
                            "next_round": round_num + 1,
                            "remaining": remaining,
                            "interval": recurring_interval,
                            "ram_mb": get_process_ram_mb(),
                        }
                    )
                    await asyncio.sleep(1.0)

            state["running"] = False
            state["phase"] = "stopped" if stop.is_set() else "completed"
            state["ram_mb"] = get_process_ram_mb()
            self.publish(
                {
                    "type": "completed",
                    "phase": state["phase"],
                    "round": round_num,
                    "ram_mb": state["ram_mb"],
                    "elapsed": round(time.time() - state["started_at"], 2),
                    "open_count": state["open_ports_count"],
                    "proxy_count": state["online_proxies_count"],
                    "flapping_count": state["flapping_proxies_count"],
                }
            )
        finally:
            f_open.close()
            f_proxy.close()
            f_csv.close()
            state["running"] = False
            gc.collect()

    def _refresh_proxy_counters(self) -> None:
        stats = self.monitor.stats()
        snapshot = self.monitor.snapshot(MAX_RAM_PROXIES)
        unchecked = sum(1 for record in snapshot if not record.get("checked", True))
        self.state["working_proxies"] = snapshot
        self.state["working_proxies_count"] = stats["tracked"]
        self.state["online_proxies_count"] = stats["online"]
        self.state["flapping_proxies_count"] = stats["flapping"]
        self.state["unchecked_proxies_count"] = unchecked


# ---------------------------------------------------------------------------
# Request models
# ---------------------------------------------------------------------------
class MethodCreateUpdate(BaseModel):
    id: Optional[str] = Field(default=None, max_length=64)
    name: str = Field(..., min_length=1, max_length=200)
    name_en: Optional[str] = Field(default="", max_length=200)
    ports: str = Field(..., min_length=1, max_length=MAX_PORT_SPEC)
    description: Optional[str] = Field(default="", max_length=1000)
    description_en: Optional[str] = Field(default="", max_length=1000)


class TargetRule(BaseModel):
    target: str = Field(..., min_length=1, max_length=MAX_TARGET_TEXT)
    method_id: Optional[str] = Field(default=None, max_length=64)
    custom_ports: Optional[str] = Field(default=None, max_length=MAX_PORT_SPEC)
    label: str = Field(default="", max_length=MAX_LABEL_LEN)


class ScanStartRequest(BaseModel):
    rules: Optional[List[TargetRule]] = Field(default=None, max_length=MAX_RULES)
    targets: Optional[str] = Field(default=None, max_length=MAX_TARGET_TEXT)
    method_id: Optional[str] = Field(default=None, max_length=64)
    custom_ports: Optional[str] = Field(default=None, max_length=MAX_PORT_SPEC)

    mode: ScanMode = "pipeline"
    recurring_interval: int = Field(default=10, ge=2, le=3600)
    recurring_max_rounds: int = Field(default=0, ge=0, le=10000)

    port_concurrency: int = Field(default=128, ge=1, le=256)
    proxy_concurrency: int = Field(default=100, ge=1, le=500)
    port_timeout: float = Field(default=1.5, ge=0.2, le=15.0)
    proxy_timeout: float = Field(default=4.5, ge=1.0, le=30.0)
    protocols: List[Protocol] = Field(default_factory=lambda: list(DEFAULT_PROTOCOLS), min_length=1)
    skip_ssh_banner_ports: bool = True


class VerifyOpenPortsRequest(BaseModel):
    targets: List[str] = Field(..., min_length=1, max_length=5000)
    mode: Literal["proxy_only", "recurring"] = "proxy_only"
    recurring_interval: int = Field(default=10, ge=2, le=3600)
    recurring_max_rounds: int = Field(default=0, ge=0, le=10000)
    proxy_concurrency: int = Field(default=100, ge=1, le=500)
    proxy_timeout: float = Field(default=4.5, ge=1.0, le=30.0)
    port_concurrency: int = Field(default=100, ge=1, le=256)
    protocols: List[Protocol] = Field(default_factory=lambda: list(DEFAULT_PROTOCOLS), min_length=1)


# ---------------------------------------------------------------------------
# App
# ---------------------------------------------------------------------------
hub = ClientHub()
manager = ScanManager(hub)
demo_mgr = LocalDemoManager()


@asynccontextmanager
async def lifespan(app: FastAPI):
    load_methods()
    if demo_enabled():
        await demo_mgr.start()
    try:
        yield
    finally:
        await manager.stop()
        await demo_mgr.stop()


app = FastAPI(
    title="NETworkManager Pro - Ultra-Low RAM Engine",
    version=VERSION,
    lifespan=lifespan,
)

app.add_middleware(
    CORSMiddleware,
    allow_origins=cors_origins(),
    allow_credentials=False,
    allow_methods=["GET", "POST", "DELETE", "OPTIONS"],
    allow_headers=["Content-Type", "X-API-Token"],
)


@app.middleware("http")
async def security_middleware(request: Request, call_next):
    if request.method == "OPTIONS" or request.url.path in PUBLIC_PATHS:
        return await call_next(request)
    rejection = authorize_request(request)
    if rejection is not None:
        return rejection
    return await call_next(request)


def enrich_method(method: dict) -> dict:
    try:
        parsed = list(iter_ports_from_spec(method.get("ports", "")))
        count = len(parsed)
        preview = ", ".join(str(port) for port in parsed[:8]) + (
            f" ... (+{count - 8})" if count > 8 else ""
        )
    except Exception:
        count = 0
        preview = "Invalid"
    return {**method, "port_count": count, "port_preview": preview}


def _methods_payload() -> List[dict]:
    return [enrich_method(method) for method in load_methods()]


@app.get("/")
async def serve_index():
    if INDEX_FILE.exists():
        return FileResponse(INDEX_FILE, media_type="text/html; charset=utf-8")
    return HTMLResponse("<h1>index.html not found</h1>", status_code=404)


@app.get("/favicon.ico")
async def favicon():
    return HTMLResponse("", status_code=204)


@app.get("/api/health")
async def health():
    return {
        "status": "ok",
        "version": VERSION,
        "auth_required": bool(api_token()),
        "demo_enabled": demo_enabled(),
        "max_targets": MAX_TARGETS,
    }


@app.get("/api/methods")
async def get_methods():
    return {"methods": _methods_payload()}


@app.post("/api/methods")
async def save_method_api(item: MethodCreateUpdate):
    if count_ports_in_spec(item.ports) == 0:
        raise HTTPException(status_code=400, detail="Invalid port specification")
    methods = load_methods()
    method_id = item.id or f"method-{uuid.uuid4().hex[:8]}"
    new_entry = {
        "id": method_id,
        "name": item.name.strip(),
        "name_en": (item.name_en or item.name).strip(),
        "ports": item.ports.strip(),
        "description": (item.description or "").strip(),
        "description_en": (item.description_en or item.description or "").strip(),
    }
    updated = False
    for index, method in enumerate(methods):
        if method.get("id") == method_id:
            methods[index] = new_entry
            updated = True
            break
    if not updated:
        methods.append(new_entry)
    save_methods(methods)
    return {"status": "ok", "method": enrich_method(new_entry), "methods": _methods_payload()}


@app.delete("/api/methods/{method_id}")
async def delete_method_api(method_id: str):
    methods = [m for m in load_methods() if m.get("id") != method_id]
    save_methods(methods)
    return {"status": "ok", "methods": _methods_payload()}


@app.post("/api/methods/reset")
async def reset_methods_api():
    save_methods(DEFAULT_METHODS)
    return {"status": "ok", "methods": _methods_payload()}


@app.get("/api/state")
async def get_state_api():
    return manager.snapshot()


@app.post("/start")
async def start_scan_api(req: ScanStartRequest):
    rules_dicts: List[dict] = []
    if req.rules:
        rules_dicts = [rule.model_dump() for rule in req.rules]
    elif req.targets:
        rules_dicts = [
            {
                "target": req.targets,
                "method_id": req.method_id,
                "custom_ports": req.custom_ports,
                "label": "Selected",
            }
        ]
    if not rules_dicts:
        raise HTTPException(status_code=400, detail="No targets provided")

    total = await manager.start(
        rules_dicts,
        mode=req.mode,
        port_concurrency=req.port_concurrency,
        proxy_concurrency=req.proxy_concurrency,
        port_timeout=req.port_timeout,
        proxy_timeout=req.proxy_timeout,
        protocols=list(dict.fromkeys(req.protocols)),
        skip_ssh=req.skip_ssh_banner_ports,
        recurring_interval=req.recurring_interval,
        recurring_max_rounds=req.recurring_max_rounds,
    )
    return {"status": "started", "count": total, "mode": req.mode}


@app.post("/api/verify-open")
async def verify_open_api(req: VerifyOpenPortsRequest):
    cleaned = [target.strip() for target in req.targets if target.strip()]
    if not cleaned:
        raise HTTPException(status_code=400, detail="No open ports supplied")
    rules_dicts = [
        {
            "target": "\n".join(cleaned),
            "method_id": None,
            "custom_ports": None,
            "label": "OpenPorts",
        }
    ]
    total = await manager.start(
        rules_dicts,
        mode=req.mode,
        port_concurrency=req.port_concurrency,
        proxy_concurrency=req.proxy_concurrency,
        port_timeout=1.5,
        proxy_timeout=req.proxy_timeout,
        protocols=list(dict.fromkeys(req.protocols)),
        skip_ssh=False,
        recurring_interval=req.recurring_interval,
        recurring_max_rounds=req.recurring_max_rounds,
    )
    return {"status": "started", "count": len(cleaned), "mode": req.mode, "targets": total}


@app.post("/stop")
async def stop_scan_api():
    await manager.stop()
    manager.publish(
        {"type": "completed", "phase": "stopped", "round": manager.state.get("round", 1)}
    )
    return {"status": "stopped"}


@app.post("/api/demo/start")
async def start_demo_api():
    """Starts the loopback-only demo servers on demand (authorized callers only)."""
    await demo_mgr.start()
    return {"status": "ok", "demo_servers": len(demo_mgr.servers), "demo_enabled": demo_enabled()}


def websocket_authorized(websocket: WebSocket) -> bool:
    if api_token():
        provided = websocket.query_params.get("token", "") or websocket.headers.get(
            "x-api-token", ""
        )
        return token_matches(provided.strip())
    return is_loopback_host(websocket.client.host if websocket.client else None)


@app.websocket("/ws")
async def ws_endpoint(websocket: WebSocket):
    if not websocket_authorized(websocket):
        await websocket.close(code=1008)
        return
    await websocket.accept()
    hub.register(websocket)
    try:
        await websocket.send_json({"type": "init", "state": manager.snapshot()})
        while True:
            await websocket.receive_text()
    except WebSocketDisconnect:
        pass
    except Exception:
        pass
    finally:
        hub.unregister(websocket)
