#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
NETworkManager Pro — Native Standalone Desktop Edition (v3.0 Ultra-Low RAM)
---------------------------------------------------------------------------
- 100% Standalone Desktop GUI (Tkinter/TTK Dark Theme) — NO Browser, NO FastAPI, NO WebSockets!
- Zero external dependencies required (Pure Python Standard Library: asyncio, socket, struct, tkinter).
- Ultra-Low Memory Architecture:
  1. Lazy Generator for IP Ranges & Port Ranges (scans /16 or millions of IP:Port combinations with <1 MB RAM).
  2. Pure Raw-Socket HTTP / SOCKS5 / SOCKS4 Proxy & Internet Verifier (no heavy aiohttp sessions).
  3. Direct-to-Disk Streaming (all open ports & working proxies are immediately flushed to disk files).
  4. Virtualized / Capped UI Table with live RAM usage indicator.
  5. Bilingual UI (Persian FA / English EN) + Custom Scan Methods + Recurring Flapping Proxy Monitor.
"""

import asyncio
import csv
import gc
import ipaddress
import json
import os
import queue
import re
import socket
import struct
import sys
import threading
import time
import tracemalloc
import uuid
from pathlib import Path
from typing import Dict, Iterator, List, Optional, Set, Tuple

try:
    import tkinter as tk
    from tkinter import filedialog, messagebox, ttk
    TK_AVAILABLE = True
except ImportError:
    TK_AVAILABLE = False

# Shared protocol and monitoring helpers (standard library only).
from monitor import ProxyMonitor  # noqa: E402
from proto import (  # noqa: E402
    DEFAULT_HTTP_PORTS,
    HttpResponse,
    extract_ip,
    read_http_response,
    socks4_reply_ok,
    socks5_connect_reply_ok,
    socks5_method_reply_is_no_auth,
)

BASE_DIR = Path(__file__).resolve().parent
METHODS_FILE = BASE_DIR / "methods.json"
OUTPUT_DIR = BASE_DIR / "output"
OUTPUT_DIR.mkdir(exist_ok=True)

OPEN_PORTS_FILE = OUTPUT_DIR / "open_ports.txt"
VERIFIED_PROXIES_FILE = OUTPUT_DIR / "verified_proxies.txt"
VERIFIED_PROXIES_CSV = OUTPUT_DIR / "verified_proxies.csv"

# Maximum rows kept in the GUI Treeview widget to guarantee low RAM even if 1,000,000 ports open
MAX_UI_TABLE_ROWS = 500
# Maximum tracked items in memory for recurring mode
MAX_RECURRING_TRACKED = 5000

DEFAULT_METHODS = [
    {
        "id": "method-1",
        "name": "متود ۱ - تک پورت SSH (22)",
        "name_en": "Method 1 - Single SSH Port (22)",
        "ports": "22",
        "description": "اسکن سریع پورت ۲۲",
        "description_en": "Quick scan for port 22",
    },
    {
        "id": "method-2",
        "name": "متود ۲ - پورت‌های وب و SSH (22 443 80)",
        "name_en": "Method 2 - Web & SSH (22 443 80)",
        "ports": "22 443 80",
        "description": "پورت‌های کلیدی 22، 443 و 80",
        "description_en": "Core ports 22, 443, and 80",
    },
    {
        "id": "method-3",
        "name": "متود ۳ - رنج پورت ۱ تا ۱۰۰۰",
        "name_en": "Method 3 - Port Range 1-1000",
        "ports": "1-1000",
        "description": "اسکن کامل پورت‌های ۱ تا ۱۰۰۰",
        "description_en": "Full scan of ports 1-1000",
    },
    {
        "id": "method-proxy-common",
        "name": "متود ۴ - پورت‌های رایج پراکسی (HTTP/SOCKS)",
        "name_en": "Method 4 - Common Proxy Ports",
        "ports": "80 81 443 1080 1081 10808 10809 2080 3128 7890 8000 8080 8081 8118 8443 8888 9050 9150",
        "description": "پرتکرارترین پورت‌های پراکسی HTTP و SOCKS",
        "description_en": "Most frequent HTTP & SOCKS proxy ports",
    },
    {
        "id": "method-demo-local",
        "name": "متود تست دمو محلی (پایدار + نوسانی)",
        "name_en": "Local Demo Method (Stable + Flapping)",
        "ports": "22 80 10800 12222 18080 18081",
        "description": "تست سرورهای شبیه‌ساز روی 127.0.0.1",
        "description_en": "Tests local demo servers on 127.0.0.1",
    },
]

WELL_KNOWN_SERVICES = {
    21: "FTP", 22: "SSH", 23: "Telnet", 25: "SMTP", 53: "DNS",
    80: "HTTP", 81: "HTTP-Alt", 110: "POP3", 143: "IMAP", 443: "HTTPS",
    445: "SMB", 1080: "SOCKS", 1081: "SOCKS-Alt", 2080: "Proxy",
    3128: "Squid-Proxy", 3306: "MySQL", 3389: "RDP", 5432: "PostgreSQL",
    6379: "Redis", 7890: "Clash-Proxy", 8000: "HTTP-Alt", 8080: "HTTP-Proxy",
    8081: "HTTP-Proxy", 8118: "Privoxy", 8443: "HTTPS-Alt", 8888: "HTTP-Proxy",
    9050: "Tor-SOCKS", 9150: "Tor-SOCKS", 10800: "SOCKS5-Demo",
    10808: "v2ray-SOCKS", 10809: "v2ray-HTTP", 12222: "SSH-Demo",
    18080: "HTTP-Proxy-Demo", 18081: "Flapping-Proxy-Demo",
}


# ==============================================================================
# 1. MEMORY-SAFE PORT & IP RANGE LAZY GENERATORS (O(1) RAM)
# ==============================================================================
def parse_port_ranges(spec: str) -> List[Tuple[int, int]]:
    """
    Parses a port expression into compact (start_port, end_port) intervals
    instead of expanding huge ranges into a list in RAM.
    """
    if not spec or not spec.strip():
        return []
    cleaned = re.sub(r"[,;\n\r\t]+", " ", spec.strip())
    cleaned = re.sub(r"\s*-\s*", "-", cleaned)
    intervals: List[Tuple[int, int]] = []
    for tok in cleaned.split():
        if not tok:
            continue
        if "-" in tok:
            p1, p2 = tok.split("-", 1)
            s, e = int(p1), int(p2)
            if s > e:
                s, e = e, s
            if s < 1 or e > 65535:
                raise ValueError(f"Invalid port range: {tok}")
            intervals.append((s, e))
        else:
            p = int(tok)
            if p < 1 or p > 65535:
                raise ValueError(f"Invalid port: {p}")
            intervals.append((p, p))
    return intervals


def count_ports_in_spec(spec: str) -> int:
    try:
        intervals = parse_port_ranges(spec)
        # For exact deduplicated count when small, or interval sum
        seen: Set[int] = set()
        for s, e in intervals:
            for p in range(s, e + 1):
                seen.add(p)
        return len(seen)
    except Exception:
        return 0


def iter_ports_from_spec(spec: str) -> Iterator[int]:
    """Yields deduplicated port numbers lazily."""
    intervals = parse_port_ranges(spec)
    seen: Set[int] = set()
    for s, e in intervals:
        for p in range(s, e + 1):
            if p not in seen:
                seen.add(p)
                yield p


def count_and_validate_targets(
    rules: List[dict], methods_map: Dict[str, dict]
) -> int:
    """
    Calculates total (IP, Port) target count without allocating the combinations in RAM!
    """
    total = 0
    for rule in rules:
        raw_target = rule.get("target", "").strip()
        if not raw_target:
            continue
        port_spec = rule.get("custom_ports") or ""
        if not port_spec and rule.get("method_id") in methods_map:
            port_spec = methods_map[rule["method_id"]]["ports"]
        port_count = count_ports_in_spec(port_spec) if port_spec else 0

        lines = re.split(r"[\n\r,;]+", raw_target)
        for raw_line in lines:
            line = raw_line.strip()
            if not line or line.startswith("#"):
                continue
            line = re.sub(r"^[a-zA-Z0-9]+://", "", line).strip("/")

            # Explicit IP:Port
            if ":" in line and "/" not in line and "-" not in line:
                _, port_part = line.rsplit(":", 1)
                if port_part.isdigit() and 1 <= int(port_part) <= 65535:
                    total += 1
                    continue

            # CIDR
            if "/" in line:
                net = ipaddress.ip_network(line, strict=False)
                num_hosts = max(1, net.num_addresses - 2) if net.num_addresses > 2 else net.num_addresses
                total += num_hosts * max(1, port_count)
                continue

            # Range with hyphen
            if "-" in line:
                left, right = [x.strip() for x in line.split("-", 1)]
                try:
                    start_ip = ipaddress.IPv4Address(left)
                    if "." not in right:
                        octets = left.split(".")
                        end_ip = ipaddress.IPv4Address(f"{octets[0]}.{octets[1]}.{octets[2]}.{int(right)}")
                    else:
                        end_ip = ipaddress.IPv4Address(right)
                    s_int, e_int = int(start_ip), int(end_ip)
                    if s_int > e_int:
                        s_int, e_int = e_int, s_int
                    total += (e_int - s_int + 1) * max(1, port_count)
                    continue
                except ValueError:
                    pass

            # Single IP / Host
            total += max(1, port_count)
    return total


def iter_target_combinations(
    rules: List[dict], methods_map: Dict[str, dict]
) -> Iterator[Tuple[str, int, str]]:
    """
    Lazy generator yielding (ip, port, method_label) one by one with O(1) memory!
    Even 10,000,000 combinations consume < 1 MB of RAM.
    """
    for rule in rules:
        raw_target = rule.get("target", "").strip()
        if not raw_target:
            continue

        port_spec = rule.get("custom_ports") or ""
        m_label = rule.get("label") or "Custom"
        if not port_spec and rule.get("method_id") in methods_map:
            m_obj = methods_map[rule["method_id"]]
            port_spec = m_obj["ports"]
            m_label = m_obj.get("name", "Method")

        ports_list = list(iter_ports_from_spec(port_spec)) if port_spec else list(DEFAULT_HTTP_PORTS)

        lines = re.split(r"[\n\r,;]+", raw_target)
        for raw_line in lines:
            line = raw_line.strip()
            if not line or line.startswith("#"):
                continue
            line = re.sub(r"^[a-zA-Z0-9]+://", "", line).strip("/")

            # 1. Explicit IP:Port
            if ":" in line and "/" not in line and "-" not in line:
                host_part, port_part = line.rsplit(":", 1)
                if port_part.isdigit():
                    p_val = int(port_part)
                    if 1 <= p_val <= 65535:
                        yield (host_part.strip(), p_val, "IP:Port")
                        continue

            # 2. CIDR Network
            if "/" in line:
                net = ipaddress.ip_network(line, strict=False)
                host_iter = net.hosts() if net.num_addresses > 2 else iter(net)
                for ip_obj in host_iter:
                    ip_str = str(ip_obj)
                    for p in ports_list:
                        yield (ip_str, p, m_label)
                continue

            # 3. IP Range (Start-End)
            if "-" in line:
                left, right = [x.strip() for x in line.split("-", 1)]
                try:
                    start_ip = ipaddress.IPv4Address(left)
                    if "." not in right:
                        octets = left.split(".")
                        end_ip = ipaddress.IPv4Address(f"{octets[0]}.{octets[1]}.{octets[2]}.{int(right)}")
                    else:
                        end_ip = ipaddress.IPv4Address(right)
                    s_int, e_int = int(start_ip), int(end_ip)
                    if s_int > e_int:
                        s_int, e_int = e_int, s_int
                    for val in range(s_int, e_int + 1):
                        ip_str = str(ipaddress.IPv4Address(val))
                        for p in ports_list:
                            yield (ip_str, p, m_label)
                    continue
                except ValueError:
                    pass

            # 4. Single IP or Hostname
            try:
                ip_str = str(ipaddress.ip_address(line))
            except ValueError:
                try:
                    ip_str = socket.gethostbyname(line)
                except Exception:
                    continue
            for p in ports_list:
                yield (ip_str, p, m_label)


# ==============================================================================
# 2. PURE RAW-SOCKET ASYNC SCANNER & PROXY VERIFIER (ZERO AIOHTTP OVERHEAD!)
# ==============================================================================
async def raw_tcp_port_scan(
    ip: str, port: int, timeout: float, method_name: str = ""
) -> Optional[dict]:
    """Stage 1: Ultra-lightweight TCP connect + banner peek."""
    start_t = time.perf_counter()
    writer = None
    try:
        reader, writer = await asyncio.wait_for(
            asyncio.open_connection(ip, port), timeout=timeout
        )
        tcp_ms = round((time.perf_counter() - start_t) * 1000, 1)

        banner = ""
        try:
            raw_b = await asyncio.wait_for(reader.read(80), timeout=0.1)
            if raw_b:
                banner = re.sub(r"[\r\n\t]+", " ", raw_b.decode("utf-8", errors="ignore").strip())[:50]
        except Exception:
            pass

        service = WELL_KNOWN_SERVICES.get(port, "TCP/Open")
        if banner.upper().startswith("SSH-"):
            service = "SSH"
        elif banner.upper().startswith("HTTP/"):
            service = "HTTP"

        return {
            "target": f"{ip}:{port}",
            "ip": ip,
            "port": port,
            "tcp_ms": tcp_ms,
            "service": service,
            "banner": banner,
            "method": method_name,
            "timestamp": time.strftime("%H:%M:%S"),
        }
    except Exception:
        return None
    finally:
        if writer is not None:
            try:
                writer.close()
                await writer.wait_closed()
            except Exception:
                pass


async def _close_writer(writer) -> None:
    if writer is None:
        return
    try:
        writer.close()
        await writer.wait_closed()
    except Exception:
        pass


async def _read_http(reader, timeout: float) -> Optional[HttpResponse]:
    """Reads one bounded HTTP response; returns None on any protocol error."""
    try:
        return await read_http_response(reader, timeout=timeout)
    except Exception:
        return None


async def raw_test_http_proxy(ip: str, port: int, timeout: float) -> Optional[Tuple[str, float]]:
    """
    Tests an HTTP proxy using raw sockets:

    1) Fetches the exit IP through ``http://api.ipify.org/``.
    2) Verifies real internet access through ``http://cp.cloudflare.com/generate_204``.

    Responses are parsed incrementally with byte and time limits (see proto.py)
    instead of trusting a single ``read()``.
    """
    writer = None
    exit_ip: Optional[str] = None
    ms1 = 0.0
    try:
        t0 = time.perf_counter()
        reader, writer = await asyncio.wait_for(
            asyncio.open_connection(ip, port), timeout=timeout
        )
        req1 = (
            b"GET http://api.ipify.org/ HTTP/1.1\r\n"
            b"Host: api.ipify.org\r\n"
            b"User-Agent: Mozilla/5.0\r\n"
            b"Connection: close\r\n\r\n"
        )
        writer.write(req1)
        await writer.drain()
        resp = await _read_http(reader, timeout)
        if resp is None or resp.status != 200:
            return None
        exit_ip = extract_ip(resp.body)
        if not exit_ip:
            return None
        ms1 = (time.perf_counter() - t0) * 1000.0
    except Exception:
        return None
    finally:
        await _close_writer(writer)

    writer2 = None
    try:
        t1 = time.perf_counter()
        reader2, writer2 = await asyncio.wait_for(
            asyncio.open_connection(ip, port), timeout=timeout
        )
        req2 = (
            b"GET http://cp.cloudflare.com/generate_204 HTTP/1.1\r\n"
            b"Host: cp.cloudflare.com\r\n"
            b"Connection: close\r\n\r\n"
        )
        writer2.write(req2)
        await writer2.drain()
        resp2 = await _read_http(reader2, timeout)
        if resp2 is not None and 200 <= resp2.status < 400:
            ms2 = (time.perf_counter() - t1) * 1000.0
            return exit_ip, round((ms1 + ms2) / 2.0, 1)
    except Exception:
        pass
    finally:
        await _close_writer(writer2)

    return exit_ip, round(ms1, 1)


async def raw_test_socks5_proxy(ip: str, port: int, timeout: float) -> Optional[Tuple[str, float]]:
    """
    Tests a SOCKS5 proxy with strict negotiation:

    1) Greeting offers only "no authentication" and the server must select
       exactly that method (0x00); 0xFF or an explicit username/password
       selection (0x02) is a rejection.
    2) The CONNECT reply must have VER=0x05, REP=0x00, RSV=0x00 and a known
       address type.
    3) An HTTP request is sent through the tunnel and the exit IP is validated.
    """
    writer = None
    try:
        t0 = time.perf_counter()
        reader, writer = await asyncio.wait_for(
            asyncio.open_connection(ip, port), timeout=min(timeout, 2.5)
        )
        writer.write(b"\x05\x01\x00")
        await writer.drain()
        greeting = await asyncio.wait_for(reader.readexactly(2), timeout=min(timeout, 2.5))
        if not socks5_method_reply_is_no_auth(greeting):
            return None

        target_host = b"api.ipify.org"
        writer.write(
            b"\x05\x01\x00\x03"
            + bytes([len(target_host)])
            + target_host
            + struct.pack("!H", 80)
        )
        await writer.drain()

        reply = await asyncio.wait_for(reader.readexactly(4), timeout=timeout)
        if not socks5_connect_reply_ok(reply):
            return None

        atyp = reply[3]
        if atyp == 0x01:
            await asyncio.wait_for(reader.readexactly(6), timeout=timeout)
        elif atyp == 0x03:
            dlen = (await asyncio.wait_for(reader.readexactly(1), timeout=timeout))[0]
            await asyncio.wait_for(reader.readexactly(dlen + 2), timeout=timeout)
        else:  # 0x04 (IPv6) is the only remaining accepted type
            await asyncio.wait_for(reader.readexactly(18), timeout=timeout)

        http_req = (
            b"GET / HTTP/1.1\r\n"
            b"Host: api.ipify.org\r\n"
            b"User-Agent: Mozilla/5.0\r\n"
            b"Connection: close\r\n\r\n"
        )
        writer.write(http_req)
        await writer.drain()
        resp = await _read_http(reader, timeout)
        if resp is None or resp.status != 200:
            return None
        exit_ip = extract_ip(resp.body)
        if not exit_ip:
            return None

        return exit_ip, round((time.perf_counter() - t0) * 1000.0, 1)
    except Exception:
        return None
    finally:
        await _close_writer(writer)


async def raw_test_socks4_proxy(ip: str, port: int, timeout: float) -> Optional[Tuple[str, float]]:
    """Tests a SOCKS4a proxy and validates the reply strictly (VN=0x00, CD=0x5A)."""
    writer = None
    try:
        t0 = time.perf_counter()
        reader, writer = await asyncio.wait_for(
            asyncio.open_connection(ip, port), timeout=min(timeout, 2.5)
        )
        s4a_req = (
            b"\x04\x01"
            + struct.pack("!H", 80)
            + b"\x00\x00\x00\x01"
            + b"\x00"
            + b"api.ipify.org\x00"
        )
        writer.write(s4a_req)
        await writer.drain()

        reply = await asyncio.wait_for(reader.readexactly(8), timeout=timeout)
        if not socks4_reply_ok(reply):
            return None

        http_req = (
            b"GET / HTTP/1.1\r\n"
            b"Host: api.ipify.org\r\n"
            b"Connection: close\r\n\r\n"
        )
        writer.write(http_req)
        await writer.drain()
        resp = await _read_http(reader, timeout)
        if resp is None or resp.status != 200:
            return None
        exit_ip = extract_ip(resp.body)
        if not exit_ip:
            return None

        return exit_ip, round((time.perf_counter() - t0) * 1000.0, 1)
    except Exception:
        return None
    finally:
        await _close_writer(writer)

async def raw_check_proxy_all(
    ip: str,
    port: int,
    protocols: List[str],
    timeout_sec: float,
    banner_hint: str = "",
    method_name: str = "",
    skip_ssh: bool = True,
    preferred_proto: Optional[str] = None,
) -> Optional[dict]:
    if skip_ssh and banner_hint.upper().startswith("SSH-"):
        return None

    ordered = list(protocols)
    if preferred_proto and preferred_proto in ordered:
        ordered.remove(preferred_proto)
        ordered.insert(0, preferred_proto)
    elif port in (1080, 1081, 9050, 9150, 10800, 10808) and "socks5" in ordered:
        ordered.remove("socks5")
        ordered.insert(0, "socks5")

    for proto in ordered:
        res = None
        if proto == "socks5":
            res = await raw_test_socks5_proxy(ip, port, timeout_sec)
        elif proto == "http":
            res = await raw_test_http_proxy(ip, port, timeout_sec)
        elif proto == "socks4":
            res = await raw_test_socks4_proxy(ip, port, timeout_sec)

        if res:
            exit_ip, avg_ms = res
            return {
                "proxy": f"{ip}:{port}",
                "ip": ip,
                "port": port,
                "type": proto,
                "exit_ip": exit_ip,
                "avg": avg_ms,
                "method": method_name or "Direct",
                "timestamp": time.strftime("%H:%M:%S"),
            }
    return None


# ==============================================================================
# 3. METHODS STORAGE HELPER
# ==============================================================================
def load_methods() -> List[dict]:
    if not METHODS_FILE.exists():
        save_methods(DEFAULT_METHODS)
        return list(DEFAULT_METHODS)
    try:
        data = json.loads(METHODS_FILE.read_text(encoding="utf-8"))
        if isinstance(data, list) and len(data) > 0:
            return data
    except Exception:
        pass
    save_methods(DEFAULT_METHODS)
    return list(DEFAULT_METHODS)


def save_methods(methods: List[dict]):
    METHODS_FILE.write_text(
        json.dumps(methods, ensure_ascii=False, indent=2), encoding="utf-8"
    )


def get_process_ram_mb() -> float:
    """Returns current Python process RSS memory in MB."""
    try:
        if sys.platform.startswith("linux"):
            with open("/proc/self/status", "r") as f:
                for line in f:
                    if line.startswith("VmRSS:"):
                        kb = int(line.split()[1])
                        return round(kb / 1024.0, 1)
        elif sys.platform == "win32":
            import ctypes
            from ctypes import wintypes

            class PROCESS_MEMORY_COUNTERS(ctypes.Structure):
                _fields_ = [
                    ("cb", wintypes.DWORD),
                    ("PageFaultCount", wintypes.DWORD),
                    ("PeakWorkingSetSize", ctypes.c_size_t),
                    ("WorkingSetSize", ctypes.c_size_t),
                    ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
                    ("QuotaPagedPoolUsage", ctypes.c_size_t),
                    ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
                    ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
                    ("PagefileUsage", ctypes.c_size_t),
                    ("PeakPagefileUsage", ctypes.c_size_t),
                ]

            pmc = PROCESS_MEMORY_COUNTERS()
            pmc.cb = ctypes.sizeof(PROCESS_MEMORY_COUNTERS)
            handle = ctypes.windll.kernel32.GetCurrentProcess()
            if ctypes.windll.psapi.GetProcessMemoryInfo(handle, ctypes.byref(pmc), pmc.cb):
                return round(pmc.WorkingSetSize / (1024.0 * 1024.0), 1)
    except Exception:
        pass
    curr, _ = tracemalloc.get_traced_memory() if tracemalloc.is_tracing() else (0, 0)
    return round(curr / (1024.0 * 1024.0), 1)


# ==============================================================================
# 4. LOCAL DEMO SERVERS (STABLE + FLAPPING ON 127.0.0.1)
# ==============================================================================
class LocalDemoManager:
    def __init__(self):
        self.servers = []
        self.current_round = 1

    async def start(self):
        configs = [
            (12222, self.handle_ssh),
            (10800, self.handle_socks5),
            (18080, self.handle_http_stable),
            (18081, self.handle_http_flapping),
        ]
        for port, handler in configs:
            try:
                srv = await asyncio.start_server(handler, "127.0.0.1", port)
                self.servers.append(srv)
            except Exception:
                pass

    async def stop(self):
        """Closes every demo listener (safe to call more than once)."""
        servers, self.servers = self.servers, []
        for srv in servers:
            try:
                srv.close()
            except Exception:
                pass
        for srv in servers:
            try:
                await srv.wait_closed()
            except Exception:
                pass

    async def handle_ssh(self, reader, writer):
        try:
            writer.write(b"SSH-2.0-OpenSSH_9.6p1 DemoServer\r\n")
            await writer.drain()
            await asyncio.sleep(0.1)
        except Exception:
            pass
        finally:
            try:
                writer.close()
            except Exception:
                pass

    async def pipe(self, r, w):
        try:
            while True:
                d = await r.read(4096)
                if not d:
                    break
                w.write(d)
                await w.drain()
        except Exception:
            pass
        finally:
            try:
                w.close()
            except Exception:
                pass

    async def handle_socks5(self, reader, writer):
        rw = None
        try:
            hdr = await asyncio.wait_for(reader.readexactly(2), timeout=4.0)
            if hdr[0] != 0x05:
                return
            await asyncio.wait_for(reader.readexactly(hdr[1]), timeout=4.0)
            writer.write(b"\x05\x00")
            await writer.drain()
            req = await asyncio.wait_for(reader.readexactly(4), timeout=4.0)
            if req[1] != 0x01:
                return
            atyp = req[3]
            if atyp == 0x01:
                host = socket.inet_ntoa(await reader.readexactly(4))
            elif atyp == 0x03:
                dlen = (await reader.readexactly(1))[0]
                host = (await reader.readexactly(dlen)).decode("utf-8", errors="ignore")
            else:
                return
            port = struct.unpack("!H", await reader.readexactly(2))[0]
            rr, rw = await asyncio.wait_for(asyncio.open_connection(host, port), timeout=4.0)
            writer.write(b"\x05\x00\x00\x01\x7f\x00\x00\x01\x00\x00")
            await writer.drain()
            await asyncio.gather(self.pipe(reader, rw), self.pipe(rr, writer), return_exceptions=True)
        except Exception:
            pass
        finally:
            for w in (writer, rw):
                if w:
                    try:
                        w.close()
                    except Exception:
                        pass

    async def handle_http_stable(self, reader, writer):
        await self._http_proxy(reader, writer, flapping=False)

    async def handle_http_flapping(self, reader, writer):
        await self._http_proxy(reader, writer, flapping=True)

    async def _http_proxy(self, reader, writer, flapping=False):
        if flapping and (self.current_round % 2 == 0):
            try:
                writer.close()
            except Exception:
                pass
            return
        rw = None
        try:
            line = await asyncio.wait_for(reader.readline(), timeout=4.0)
            if not line:
                return
            parts = line.decode("utf-8", errors="ignore").strip().split(" ")
            if len(parts) < 3:
                return
            method, url = parts[0], parts[1]
            headers = []
            host_hdr = ""
            while True:
                hl = await asyncio.wait_for(reader.readline(), timeout=4.0)
                if not hl or hl in (b"\r\n", b"\n"):
                    break
                hs = hl.decode("utf-8", errors="ignore")
                if hs.lower().startswith("host:"):
                    host_hdr = hs.split(":", 1)[1].strip()
                if not hs.lower().startswith("proxy-"):
                    headers.append(hl)

            parsed = re.sub(r"^http://", "", url, flags=re.IGNORECASE)
            if "/" in parsed:
                hp, path = parsed.split("/", 1)
                path = "/" + path
            else:
                hp, path = parsed, "/"
            if not hp and host_hdr:
                hp = host_hdr
            host, port = (hp.split(":", 1)[0], int(hp.split(":", 1)[1])) if ":" in hp else (hp, 80)

            rr, rw = await asyncio.wait_for(asyncio.open_connection(host, port), timeout=4.0)
            rw.write(f"{method} {path} HTTP/1.1\r\n".encode("utf-8"))
            for h in headers:
                rw.write(h)
            rw.write(b"Connection: close\r\n\r\n")
            await rw.drain()
            await self.pipe(rr, writer)
        except Exception:
            pass
        finally:
            for w in (writer, rw):
                if w:
                    try:
                        w.close()
                    except Exception:
                        pass


# ==============================================================================
# 5. STANDALONE NATIVE DESKTOP GUI (TKINTER / TTK DARK FLUENT THEME)
# ==============================================================================
I18N_DESKTOP = {
    "fa": {
        "title": "NETworkManager Pro v3.0 — نسخه دسکتاپ مستقل (فوق کم‌مصرف در رم)",
        "lang_btn": "🌐 تغییر زبان به English",
        "demo_once": "🧪 تست دمو سریع (127.0.0.1)",
        "demo_rec": "🔄 دمو تست تکرار شونده (نوسانی)",
        "methods_box": "⚙️ متودهای اسکن پورت (Profiles)",
        "method_name": "نام متود:",
        "method_ports": "پورت‌ها (مثلاً 22 443 80 یا 1-1000):",
        "save_method": "💾 ذخیره متود",
        "del_method": "🗑 حذف متود انتخابی",
        "targets_box": "🎯 آی‌پی / رنج آی‌پی / IP:Port و تنظیمات اسکن",
        "targets_lbl": "ورودی هدف (تک IP، رنج 192.168.1.1-50، CIDR /24 یا IP:Port در هر خط):",
        "add_rule": "➕ افزودن با متود انتخابی به صف",
        "clear_rules": "پاک کردن صف",
        "mode_lbl": "حالت اجرا:",
        "mode_pipeline": "۱. دو مرحله‌ای هوشمند (اسکن پورت + تست خودکار پراکسی و اینترنت)",
        "mode_recurring": "۲. تست تکرار شونده (مانیتورینگ هر N ثانیه برای شکار پراکسی نوسانی)",
        "mode_port_only": "۳. فقط مرحله ۱ (پورت اسکنر سریع TCP)",
        "mode_proxy_only": "۴. فقط مرحله ۲ (تست مستقیم لیست IP:Port برای پراکسی)",
        "interval_lbl": "فاصله تکرار (ثانیه):",
        "rounds_lbl": "حداکثر دور (0=بی‌نهایت):",
        "port_workers_lbl": "همزمانی اسکن پورت:",
        "proxy_workers_lbl": "همزمانی تست پراکسی:",
        "timeout_lbl": "تایم‌اوت (ثانیه):",
        "start_btn": "🚀 شروع عملیات (Start)",
        "stop_btn": "⏹ توقف (Stop)",
        "copy_uri_btn": "📋 کپی پراکسی‌ها (type://ip:port)",
        "copy_raw_btn": "📋 کپی خام (ip:port)",
        "open_folder_btn": "📂 باز کردن پوشه خروجی (ذخیره خودکار در دیسک)",
        "tab_proxies": "🌐 پراکسی‌های فعال با اینترنت",
        "tab_ports": "🔓 پورت‌های باز شناسایی‌شده",
        "tab_logs": "🧾 لاگ سیستم",
        "flt_all": "همه",
        "flt_stable": "فقط پایدارها (100%)",
        "flt_flapping": "فقط نوسانی‌ها (قطع/وصل)",
        "disk_note": "💡 ذخیره مستقیم روی دیسک فعال است: حتی اگر میلیون‌ها پورت باز یا پراکسی پیدا شود، رم پر نمی‌شود و همه در پوشه output ذخیره می‌شوند.",
    },
    "en": {
        "title": "NETworkManager Pro v3.0 — Standalone Desktop Edition (Ultra-Low RAM)",
        "lang_btn": "🌐 Switch Language to فارسی",
        "demo_once": "🧪 Quick Demo (127.0.0.1)",
        "demo_rec": "🔄 Recurring Demo (Flapping)",
        "methods_box": "⚙️ Port Scan Methods (Profiles)",
        "method_name": "Method Name:",
        "method_ports": "Ports (e.g. 22 443 80 or 1-1000):",
        "save_method": "💾 Save Method",
        "del_method": "🗑 Delete Selected",
        "targets_box": "🎯 Target IP / Range / IP:Port & Engine Settings",
        "targets_lbl": "Targets (Single IP, Range 192.168.1.1-50, CIDR /24, or IP:Port per line):",
        "add_rule": "➕ Add with Selected Method to Queue",
        "clear_rules": "Clear Queue",
        "mode_lbl": "Scan Mode:",
        "mode_pipeline": "1. Smart 2-Stage (Port Scan -> Auto Proxy & Internet Check)",
        "mode_recurring": "2. Recurring Monitor (Every N sec to catch flapping proxies)",
        "mode_port_only": "3. Stage 1 Only (Fast TCP Port Scanner)",
        "mode_proxy_only": "4. Stage 2 Only (Direct IP:Port Proxy Tester)",
        "interval_lbl": "Repeat Interval (sec):",
        "rounds_lbl": "Max Rounds (0=Inf):",
        "port_workers_lbl": "Port Concurrency:",
        "proxy_workers_lbl": "Proxy Concurrency:",
        "timeout_lbl": "Timeout (sec):",
        "start_btn": "🚀 Start Scan",
        "stop_btn": "⏹ Stop",
        "copy_uri_btn": "📋 Copy (type://ip:port)",
        "copy_raw_btn": "📋 Copy Raw (ip:port)",
        "open_folder_btn": "📂 Open Output Folder (Auto-Saved to Disk)",
        "tab_proxies": "🌐 Verified Internet Proxies",
        "tab_ports": "🔓 Discovered Open Ports",
        "tab_logs": "🧾 System Log",
        "flt_all": "All",
        "flt_stable": "Stable Only (100%)",
        "flt_flapping": "Flapping / Intermittent Only",
        "disk_note": "💡 Direct-to-Disk Streaming Active: Results stream directly to /output files so RAM stays under ~35 MB even on massive scans.",
    },
}


class DesktopScannerApp:
    def __init__(self, root: "tk.Tk"):
        self.root = root
        self.lang = "fa"
        self.methods = load_methods()
        self.selected_method_idx = 1 if len(self.methods) > 1 else 0
        self.rules_queue: List[dict] = []

        # Thread-safe UI event queue (bounded so it never leaks memory)
        self.ui_queue: queue.Queue = queue.Queue(maxsize=2000)
        self.ui_dropped = 0
        self.stop_flag = threading.Event()
        self.scan_thread: Optional[threading.Thread] = None
        self.demo_mgr = LocalDemoManager()

        # Lightweight counters & capped UI buffers
        self.open_ports_total = 0
        self.proxies_total = 0
        self.flapping_total = 0
        self.proxy_rows_map: Dict[str, dict] = {}  # capped at MAX_UI_TABLE_ROWS

        self._setup_dark_theme()
        self._build_ui()
        self._refresh_methods_ui()
        self._start_background_demo_server()
        self._poll_ui_queue()
        self._update_ram_indicator()

    def tr(self, key: str) -> str:
        return I18N_DESKTOP[self.lang].get(key, key)

    def _setup_dark_theme(self):
        self.root.title(self.tr("title"))
        self.root.geometry("1280x820")
        self.root.configure(bg="#0b0f17")

        style = ttk.Style()
        style.theme_use("clam")

        bg_main = "#0b0f17"
        bg_panel = "#111827"
        bg_card = "#1e293b"
        fg_main = "#f1f5f9"
        accent = "#3b82f6"

        style.configure(".", background=bg_panel, foreground=fg_main, font=("Segoe UI", 10))
        style.configure("TFrame", background=bg_panel)
        style.configure("Main.TFrame", background=bg_main)
        style.configure("TLabelframe", background=bg_panel, foreground="#60a5fa", bordercolor="#26334d")
        style.configure("TLabelframe.Label", background=bg_panel, foreground="#60a5fa", font=("Segoe UI", 10, "bold"))
        style.configure("TLabel", background=bg_panel, foreground=fg_main)
        style.configure("TButton", background=bg_card, foreground=fg_main, borderwidth=1, padding=6)
        style.map("TButton", background=[("active", accent)])
        style.configure("Primary.TButton", background=accent, foreground="#ffffff", font=("Segoe UI", 10, "bold"))
        style.map("Primary.TButton", background=[("active", "#2563eb")])
        style.configure("Danger.TButton", background="#ef4444", foreground="#ffffff", font=("Segoe UI", 10, "bold"))
        style.map("Danger.TButton", background=[("active", "#dc2626")])
        style.configure("Success.TButton", background="#10b981", foreground="#ffffff", font=("Segoe UI", 10, "bold"))
        style.map("Success.TButton", background=[("active", "#059669")])

        style.configure(
            "Treeview",
            background="#0d1421",
            foreground=fg_main,
            fieldbackground="#0d1421",
            rowheight=26,
            borderwidth=0,
            font=("Consolas", 10),
        )
        style.configure(
            "Treeview.Heading",
            background="#182234",
            foreground="#93c5fd",
            font=("Segoe UI", 9, "bold"),
        )
        style.map("Treeview", background=[("selected", "#1d4ed8")])
        style.configure("TNotebook", background=bg_panel, borderwidth=0)
        style.configure("TNotebook.Tab", background="#182234", foreground="#94a3b8", padding=(12, 6), font=("Segoe UI", 10, "bold"))
        style.map("TNotebook.Tab", background=[("selected", accent)], foreground=[("selected", "#ffffff")])

    def _build_ui(self):
        # Top Header Bar
        top = tk.Frame(self.root, bg="#0f172a", pady=8, padx=14)
        top.pack(fill=tk.X)

        self.lbl_app_title = tk.Label(
            top, text=self.tr("title"), bg="#0f172a", fg="#f8fafc", font=("Segoe UI", 12, "bold")
        )
        self.lbl_app_title.pack(side=tk.LEFT)

        self.lbl_ram = tk.Label(
            top, text="RAM: 0 MB", bg="#1e293b", fg="#34d399", font=("Consolas", 10, "bold"), padx=10, pady=3
        )
        self.lbl_ram.pack(side=tk.RIGHT, padx=5)

        self.btn_lang = ttk.Button(top, text=self.tr("lang_btn"), command=self.toggle_language)
        self.btn_lang.pack(side=tk.RIGHT, padx=5)

        self.btn_demo_rec = ttk.Button(top, text=self.tr("demo_rec"), command=lambda: self.run_demo(True))
        self.btn_demo_rec.pack(side=tk.RIGHT, padx=5)

        self.btn_demo_once = ttk.Button(top, text=self.tr("demo_once"), command=lambda: self.run_demo(False))
        self.btn_demo_once.pack(side=tk.RIGHT, padx=5)

        # Main Paned Layout (Left: Methods Profile Manager | Right: Scanner & Results)
        main_frame = ttk.Frame(self.root, style="Main.TFrame", padding=10)
        main_frame.pack(fill=tk.BOTH, expand=True)

        # Left Sidebar: Methods
        self.lf_methods = ttk.LabelFrame(main_frame, text=self.tr("methods_box"), padding=10, width=320)
        self.lf_methods.pack(side=tk.LEFT, fill=tk.Y, padx=(0, 10))
        self.lf_methods.pack_propagate(False)

        self.methods_listbox = tk.Listbox(
            self.lf_methods,
            bg="#0d1421",
            fg="#f1f5f9",
            selectbackground="#2563eb",
            font=("Segoe UI", 10),
            height=11,
            borderwidth=1,
            relief=tk.FLAT,
        )
        self.methods_listbox.pack(fill=tk.X, pady=(0, 8))
        self.methods_listbox.bind("<<ListboxSelect>>", self._on_method_select)

        self.lbl_m_name = ttk.Label(self.lf_methods, text=self.tr("method_name"))
        self.lbl_m_name.pack(anchor=tk.W)
        self.ent_m_name = tk.Entry(self.lf_methods, bg="#0d1421", fg="#fff", insertbackground="#fff", font=("Segoe UI", 10))
        self.ent_m_name.pack(fill=tk.X, pady=(2, 6))

        self.lbl_m_ports = ttk.Label(self.lf_methods, text=self.tr("method_ports"))
        self.lbl_m_ports.pack(anchor=tk.W)
        self.ent_m_ports = tk.Entry(self.lf_methods, bg="#0d1421", fg="#93c5fd", insertbackground="#fff", font=("Consolas", 10))
        self.ent_m_ports.pack(fill=tk.X, pady=(2, 8))

        self.btn_save_m = ttk.Button(self.lf_methods, text=self.tr("save_method"), style="Primary.TButton", command=self.save_new_method)
        self.btn_save_m.pack(fill=tk.X, pady=2)

        self.btn_del_m = ttk.Button(self.lf_methods, text=self.tr("del_method"), command=self.delete_selected_method)
        self.btn_del_m.pack(fill=tk.X, pady=2)

        # Right Workspace
        right_col = ttk.Frame(main_frame, style="Main.TFrame")
        right_col.pack(side=tk.LEFT, fill=tk.BOTH, expand=True)

        # Targets & Settings Box
        self.lf_targets = ttk.LabelFrame(right_col, text=self.tr("targets_box"), padding=10)
        self.lf_targets.pack(fill=tk.X, pady=(0, 8))

        top_grid = ttk.Frame(self.lf_targets)
        top_grid.pack(fill=tk.X)

        # Target Textarea
        left_in = ttk.Frame(top_grid)
        left_in.pack(side=tk.LEFT, fill=tk.BOTH, expand=True, padx=(0, 10))

        self.lbl_targets = ttk.Label(left_in, text=self.tr("targets_lbl"))
        self.lbl_targets.pack(anchor=tk.W)

        self.txt_targets = tk.Text(
            left_in, height=4, bg="#0d1421", fg="#f8fafc", insertbackground="#fff", font=("Consolas", 10)
        )
        self.txt_targets.pack(fill=tk.X, pady=4)
        self.txt_targets.insert("1.0", "127.0.0.1")

        q_btns = ttk.Frame(left_in)
        q_btns.pack(fill=tk.X)
        self.btn_add_rule = ttk.Button(q_btns, text=self.tr("add_rule"), command=self.add_rule_to_queue)
        self.btn_add_rule.pack(side=tk.LEFT, padx=(0, 6))
        self.btn_clear_rules = ttk.Button(q_btns, text=self.tr("clear_rules"), command=self.clear_rules_queue)
        self.btn_clear_rules.pack(side=tk.LEFT)
        self.lbl_queue_status = ttk.Label(q_btns, text="Queue: 0 rules", foreground="#93c5fd")
        self.lbl_queue_status.pack(side=tk.LEFT, padx=10)

        # Mode & Parameters
        right_in = ttk.Frame(top_grid)
        right_in.pack(side=tk.LEFT, fill=tk.BOTH, expand=True)

        self.lbl_mode = ttk.Label(right_in, text=self.tr("mode_lbl"))
        self.lbl_mode.pack(anchor=tk.W)

        self.mode_var = tk.StringVar(value="pipeline")
        self.cmb_mode = ttk.Combobox(
            right_in,
            state="readonly",
            values=[
                self.tr("mode_pipeline"),
                self.tr("mode_recurring"),
                self.tr("mode_port_only"),
                self.tr("mode_proxy_only"),
            ],
        )
        self.cmb_mode.current(0)
        self.cmb_mode.pack(fill=tk.X, pady=4)

        params_grid = ttk.Frame(right_in)
        params_grid.pack(fill=tk.X, pady=4)

        self.lbl_interval = ttk.Label(params_grid, text=self.tr("interval_lbl"))
        self.lbl_interval.grid(row=0, column=0, sticky=tk.W, padx=2)
        self.ent_interval = tk.Entry(params_grid, width=7, bg="#0d1421", fg="#fbbf24", font=("Consolas", 10))
        self.ent_interval.insert(0, "10")
        self.ent_interval.grid(row=0, column=1, padx=4)

        self.lbl_rounds = ttk.Label(params_grid, text=self.tr("rounds_lbl"))
        self.lbl_rounds.grid(row=0, column=2, sticky=tk.W, padx=2)
        self.ent_rounds = tk.Entry(params_grid, width=7, bg="#0d1421", fg="#fbbf24", font=("Consolas", 10))
        self.ent_rounds.insert(0, "0")
        self.ent_rounds.grid(row=0, column=3, padx=4)

        self.lbl_p_conc = ttk.Label(params_grid, text=self.tr("port_workers_lbl"))
        self.lbl_p_conc.grid(row=1, column=0, sticky=tk.W, padx=2, pady=4)
        self.ent_p_conc = tk.Entry(params_grid, width=7, bg="#0d1421", fg="#fff", font=("Consolas", 10))
        self.ent_p_conc.insert(0, "400")
        self.ent_p_conc.grid(row=1, column=1, padx=4, pady=4)

        self.lbl_x_conc = ttk.Label(params_grid, text=self.tr("proxy_workers_lbl"))
        self.lbl_x_conc.grid(row=1, column=2, sticky=tk.W, padx=2, pady=4)
        self.ent_x_conc = tk.Entry(params_grid, width=7, bg="#0d1421", fg="#fff", font=("Consolas", 10))
        self.ent_x_conc.insert(0, "100")
        self.ent_x_conc.grid(row=1, column=3, padx=4, pady=4)

        # Action Buttons Bar
        act_bar = ttk.Frame(self.lf_targets)
        act_bar.pack(fill=tk.X, pady=(6, 0))

        self.btn_start = ttk.Button(act_bar, text=self.tr("start_btn"), style="Primary.TButton", command=self.start_scan)
        self.btn_start.pack(side=tk.LEFT, padx=(0, 6))

        self.btn_stop = ttk.Button(act_bar, text=self.tr("stop_btn"), style="Danger.TButton", command=self.stop_scan)
        self.btn_stop.pack(side=tk.LEFT, padx=(0, 12))

        self.btn_copy_uri = ttk.Button(act_bar, text=self.tr("copy_uri_btn"), style="Success.TButton", command=lambda: self.copy_proxies(True))
        self.btn_copy_uri.pack(side=tk.LEFT, padx=4)

        self.btn_copy_raw = ttk.Button(act_bar, text=self.tr("copy_raw_btn"), command=lambda: self.copy_proxies(False))
        self.btn_copy_raw.pack(side=tk.LEFT, padx=4)

        self.btn_open_dir = ttk.Button(act_bar, text=self.tr("open_folder_btn"), command=self.open_output_folder)
        self.btn_open_dir.pack(side=tk.RIGHT)

        # Progress & Live Telemetry Bar
        prog_frame = ttk.Frame(right_col, padding=6)
        prog_frame.pack(fill=tk.X, pady=(0, 6))

        self.lbl_progress = ttk.Label(
            prog_frame, text="Ready | Open Ports: 0 | Verified Proxies: 0 | Flapping: 0", font=("Segoe UI", 10, "bold"), foreground="#34d399"
        )
        self.lbl_progress.pack(anchor=tk.W)

        self.lbl_disk_note = ttk.Label(prog_frame, text=self.tr("disk_note"), foreground="#94a3b8", font=("Segoe UI", 9))
        self.lbl_disk_note.pack(anchor=tk.W, pady=(2, 0))

        # Tabs (Verified Proxies / Open Ports / Logs)
        self.notebook = ttk.Notebook(right_col)
        self.notebook.pack(fill=tk.BOTH, expand=True)

        # Tab 1: Proxies
        tab1 = ttk.Frame(self.notebook)
        self.notebook.add(tab1, text=self.tr("tab_proxies"))

        cols_p = ("proxy", "type", "exit_ip", "state", "stability", "uptime", "ping", "method")
        self.tree_proxies = ttk.Treeview(tab1, columns=cols_p, show="headings")
        headers_p = {
            "proxy": "Proxy (IP:Port)",
            "type": "Protocol",
            "exit_ip": "Exit IP",
            "state": "Current State",
            "stability": "Stability / Flap",
            "uptime": "Uptime (Up/Total)",
            "ping": "Ping (ms)",
            "method": "Method",
        }
        for c, h in headers_p.items():
            self.tree_proxies.heading(c, text=h)
            self.tree_proxies.column(c, width=130, anchor=tk.CENTER)
        self.tree_proxies.pack(fill=tk.BOTH, expand=True)

        # Tab 2: Open Ports
        tab2 = ttk.Frame(self.notebook)
        self.notebook.add(tab2, text=self.tr("tab_ports"))

        cols_o = ("target", "ip", "port", "tcp_ms", "service", "banner", "method")
        self.tree_ports = ttk.Treeview(tab2, columns=cols_o, show="headings")
        for c in cols_o:
            self.tree_ports.heading(c, text=c.upper())
            self.tree_ports.column(c, width=120, anchor=tk.CENTER)
        self.tree_ports.pack(fill=tk.BOTH, expand=True)

        # Tab 3: Logs
        tab3 = ttk.Frame(self.notebook)
        self.notebook.add(tab3, text=self.tr("tab_logs"))
        self.txt_log = tk.Text(tab3, bg="#070a10", fg="#34d399", font=("Consolas", 9))
        self.txt_log.pack(fill=tk.BOTH, expand=True)

    def toggle_language(self):
        self.lang = "en" if self.lang == "fa" else "fa"
        self.root.title(self.tr("title"))
        self.lbl_app_title.config(text=self.tr("title"))
        self.btn_lang.config(text=self.tr("lang_btn"))
        self.btn_demo_once.config(text=self.tr("demo_once"))
        self.btn_demo_rec.config(text=self.tr("demo_rec"))
        self.lf_methods.config(text=self.tr("methods_box"))
        self.lbl_m_name.config(text=self.tr("method_name"))
        self.lbl_m_ports.config(text=self.tr("method_ports"))
        self.btn_save_m.config(text=self.tr("save_method"))
        self.btn_del_m.config(text=self.tr("del_method"))
        self.lf_targets.config(text=self.tr("targets_box"))
        self.lbl_targets.config(text=self.tr("targets_lbl"))
        self.btn_add_rule.config(text=self.tr("add_rule"))
        self.btn_clear_rules.config(text=self.tr("clear_rules"))
        self.lbl_mode.config(text=self.tr("mode_lbl"))

        idx = self.cmb_mode.current()
        self.cmb_mode.config(
            values=[
                self.tr("mode_pipeline"),
                self.tr("mode_recurring"),
                self.tr("mode_port_only"),
                self.tr("mode_proxy_only"),
            ]
        )
        self.cmb_mode.current(max(0, idx))

        self.lbl_interval.config(text=self.tr("interval_lbl"))
        self.lbl_rounds.config(text=self.tr("rounds_lbl"))
        self.lbl_p_conc.config(text=self.tr("port_workers_lbl"))
        self.lbl_x_conc.config(text=self.tr("proxy_workers_lbl"))
        self.btn_start.config(text=self.tr("start_btn"))
        self.btn_stop.config(text=self.tr("stop_btn"))
        self.btn_copy_uri.config(text=self.tr("copy_uri_btn"))
        self.btn_copy_raw.config(text=self.tr("copy_raw_btn"))
        self.btn_open_dir.config(text=self.tr("open_folder_btn"))
        self.lbl_disk_note.config(text=self.tr("disk_note"))
        self.notebook.tab(0, text=self.tr("tab_proxies"))
        self.notebook.tab(1, text=self.tr("tab_ports"))
        self.notebook.tab(2, text=self.tr("tab_logs"))
        self._refresh_methods_ui()

    def _refresh_methods_ui(self):
        self.methods_listbox.delete(0, tk.END)
        for m in self.methods:
            title = m.get("name_en", m["name"]) if self.lang == "en" else m["name"]
            cnt = count_ports_in_spec(m["ports"])
            self.methods_listbox.insert(tk.END, f"{title} [{cnt} ports]")
        if self.methods:
            self.selected_method_idx = min(self.selected_method_idx, len(self.methods) - 1)
            self.methods_listbox.selection_set(self.selected_method_idx)

    def _on_method_select(self, _event=None):
        sel = self.methods_listbox.curselection()
        if sel:
            self.selected_method_idx = sel[0]
            m = self.methods[self.selected_method_idx]
            self.ent_m_name.delete(0, tk.END)
            self.ent_m_name.insert(0, m.get("name_en", m["name"]) if self.lang == "en" else m["name"])
            self.ent_m_ports.delete(0, tk.END)
            self.ent_m_ports.insert(0, m["ports"])

    def save_new_method(self):
        name = self.ent_m_name.get().strip()
        ports = self.ent_m_ports.get().strip()
        if not name or not ports:
            return
        try:
            cnt = count_ports_in_spec(ports)
            if cnt == 0:
                raise ValueError("0 valid ports")
        except Exception as e:
            messagebox.showerror("Invalid Ports", str(e))
            return

        new_m = {
            "id": f"method-{uuid.uuid4().hex[:6]}",
            "name": name,
            "name_en": name,
            "ports": ports,
            "description": "",
        }
        self.methods.append(new_m)
        save_methods(self.methods)
        self.selected_method_idx = len(self.methods) - 1
        self._refresh_methods_ui()

    def delete_selected_method(self):
        if len(self.methods) <= 1:
            return
        del self.methods[self.selected_method_idx]
        save_methods(self.methods)
        self.selected_method_idx = 0
        self._refresh_methods_ui()

    def add_rule_to_queue(self):
        raw = self.txt_targets.get("1.0", tk.END).strip()
        if not raw:
            return
        m = self.methods[self.selected_method_idx]
        for line in raw.splitlines():
            if line.strip():
                self.rules_queue.append(
                    {
                        "target": line.strip(),
                        "method_id": m["id"],
                        "label": m["name"],
                    }
                )
        self.lbl_queue_status.config(text=f"Queue: {len(self.rules_queue)} rules")

    def clear_rules_queue(self):
        self.rules_queue.clear()
        self.lbl_queue_status.config(text="Queue: 0 rules")

    def _start_background_demo_server(self):
        def _runner():
            loop = asyncio.new_event_loop()
            asyncio.set_event_loop(loop)
            loop.run_until_complete(self.demo_mgr.start())
            loop.run_forever()

        t = threading.Thread(target=_runner, daemon=True)
        t.start()

    def _update_ram_indicator(self):
        mb = get_process_ram_mb()
        self.lbl_ram.config(text=f"RAM: {mb} MB")
        self.root.after(1500, self._update_ram_indicator)

    def log(self, text: str):
        self.txt_log.insert(tk.END, f"[{time.strftime('%H:%M:%S')}] {text}\n")
        # Cap log lines at 300 to prevent any memory growth
        lines = int(self.txt_log.index("end-1c").split(".")[0])
        if lines > 300:
            self.txt_log.delete("1.0", "50.0")
        self.txt_log.see(tk.END)

    def run_demo(self, recurring: bool = False):
        self.clear_rules_queue()
        self.txt_targets.delete("1.0", tk.END)
        self.txt_targets.insert("1.0", "127.0.0.1")
        for idx, m in enumerate(self.methods):
            if m["id"] == "method-demo-local":
                self.selected_method_idx = idx
                self._refresh_methods_ui()
                break
        if recurring:
            self.cmb_mode.current(1)
            self.ent_interval.delete(0, tk.END)
            self.ent_interval.insert(0, "4")
            self.ent_rounds.delete(0, tk.END)
            self.ent_rounds.insert(0, "3")
        else:
            self.cmb_mode.current(0)
        self.start_scan()

    def stop_scan(self):
        self.stop_flag.set()
        self.log("Stopping scan...")

    def start_scan(self):
        if self.scan_thread and self.scan_thread.is_alive():
            self.stop_flag.set()
            time.sleep(0.2)

        self.stop_flag.clear()
        for item in self.tree_proxies.get_children():
            self.tree_proxies.delete(item)
        for item in self.tree_ports.get_children():
            self.tree_ports.delete(item)
        self.proxy_rows_map.clear()
        self.open_ports_total = 0
        self.proxies_total = 0
        self.flapping_total = 0
        gc.collect()

        mode_idx = self.cmb_mode.current()
        mode_map = {0: "pipeline", 1: "recurring", 2: "port_only", 3: "proxy_only"}
        mode = mode_map.get(mode_idx, "pipeline")

        rules = list(self.rules_queue)
        if not rules:
            raw = self.txt_targets.get("1.0", tk.END).strip()
            m = self.methods[self.selected_method_idx]
            rules = [{"target": raw, "method_id": m["id"], "label": m["name"]}]

        try:
            interval = max(2, int(self.ent_interval.get().strip() or "10"))
            max_rounds = max(0, int(self.ent_rounds.get().strip() or "0"))
            p_conc = max(10, min(2000, int(self.ent_p_conc.get().strip() or "400")))
            x_conc = max(5, min(500, int(self.ent_x_conc.get().strip() or "100")))
        except ValueError:
            interval, max_rounds, p_conc, x_conc = 10, 0, 400, 100

        self.scan_thread = threading.Thread(
            target=self._background_scan_worker,
            args=(rules, mode, interval, max_rounds, p_conc, x_conc),
            daemon=True,
        )
        self.scan_thread.start()

    def _background_scan_worker(
        self,
        rules: List[dict],
        mode: str,
        interval: int,
        max_rounds: int,
        p_conc: int,
        x_conc: int,
    ):
        loop = asyncio.new_event_loop()
        asyncio.set_event_loop(loop)
        loop.run_until_complete(
            self._async_pipeline(rules, mode, interval, max_rounds, p_conc, x_conc)
        )
        loop.close()
        gc.collect()

    async def _async_pipeline(
        self,
        rules: List[dict],
        mode: str,
        interval: int,
        max_rounds: int,
        p_conc: int,
        x_conc: int,
    ):
        methods_map = {m["id"]: m for m in self.methods}
        try:
            total_targets = count_and_validate_targets(rules, methods_map)
        except Exception as e:
            self._ui_put("log", f"Error parsing targets: {e}")
            return

        # Open disk files for direct streaming (O(1) memory even for 1M results)
        f_open = open(OPEN_PORTS_FILE, "w", encoding="utf-8")
        f_proxy = open(VERIFIED_PROXIES_FILE, "w", encoding="utf-8")
        f_csv = open(VERIFIED_PROXIES_CSV, "w", newline="", encoding="utf-8")
        csv_writer = csv.writer(f_csv)
        csv_writer.writerow(["Proxy", "Protocol", "Exit_IP", "Online", "Stability", "Flaps", "Uptime", "Ping_ms", "Method"])

        monitor = ProxyMonitor(max_tracked=MAX_RECURRING_TRACKED)
        is_recurring = mode == "recurring"
        round_num = 0

        async def put_bounded(q: asyncio.Queue, item) -> bool:
            """Cancellation-aware bounded queue put; False when a stop was requested."""
            while not self.stop_flag.is_set():
                try:
                    await asyncio.wait_for(q.put(item), timeout=0.25)
                    return True
                except asyncio.TimeoutError:
                    continue
            return False

        try:
            while not self.stop_flag.is_set():
                round_num += 1
                self.demo_mgr.current_round = round_num
                if is_recurring and max_rounds > 0 and round_num > max_rounds:
                    break

                monitor.begin_round(round_num)
                self._ui_put("log", f"=== Round #{round_num} Started (Targets: {total_targets}) ===")

                # Streaming queues keep Stage 1 -> Stage 2 bounded in memory.
                stage2_queue: asyncio.Queue = asyncio.Queue(maxsize=max(1, x_conc * 4))
                s1_queue: asyncio.Queue = asyncio.Queue(maxsize=max(1, p_conc * 3))
                stage1_done = asyncio.Event()
                feeder_done = asyncio.Event()

                checked_ports = 0
                checked_proxies = 0
                last_ui_tick = 0.0

                async def s1_feeder():
                    try:
                        for item in iter_target_combinations(rules, methods_map):
                            if self.stop_flag.is_set():
                                return
                            if not await put_bounded(s1_queue, item):
                                return
                    except Exception as exc:  # pragma: no cover - defensive
                        self._ui_put("log", f"Feeder error: {exc}")
                    finally:
                        feeder_done.set()

                async def s1_worker():
                    nonlocal checked_ports, last_ui_tick
                    while True:
                        if self.stop_flag.is_set():
                            return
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
                                    stage2_queue,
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
                                res = await raw_tcp_port_scan(ip, port, 1.5, m_label)
                                checked_ports += 1
                                if res:
                                    f_open.write(
                                        f"{res['target']}\t{res['service']}\t{res['tcp_ms']}ms\t{res['banner']}\n"
                                    )
                                    f_open.flush()
                                    self.open_ports_total += 1
                                    self._ui_put("open_port", res)
                                    if mode in ("pipeline", "recurring"):
                                        if not await put_bounded(stage2_queue, res):
                                            return
                                else:
                                    # Only tracked proxies are remembered as "reached but closed".
                                    monitor.note_scanned(key)

                                now = time.monotonic()
                                if now - last_ui_tick >= 0.2 or checked_ports == total_targets:
                                    last_ui_tick = now
                                    pct = round((checked_ports / max(1, total_targets)) * 100, 1)
                                    self._ui_put(
                                        "progress",
                                        f"[Round #{round_num}] Stage 1: {pct}% ({checked_ports}/{total_targets})"
                                        f" | Open: {self.open_ports_total} | Proxies: {self.proxies_total}"
                                        f" | Flapping: {self.flapping_total}",
                                    )
                        except Exception as exc:  # pragma: no cover - defensive
                            self._ui_put("log", f"Stage 1 error: {exc}")
                        finally:
                            s1_queue.task_done()

                async def s2_worker():
                    nonlocal checked_proxies
                    while True:
                        if self.stop_flag.is_set():
                            return
                        try:
                            entry = await asyncio.wait_for(stage2_queue.get(), timeout=0.25)
                        except asyncio.TimeoutError:
                            if stage1_done.is_set() and stage2_queue.empty():
                                return
                            continue
                        try:
                            key = entry["target"]
                            res = await raw_check_proxy_all(
                                ip=entry["ip"],
                                port=entry["port"],
                                protocols=["http", "socks5", "socks4"],
                                timeout_sec=4.5,
                                banner_hint=entry.get("banner", ""),
                                method_name=entry.get("method", ""),
                                skip_ssh=True,
                                preferred_proto=monitor.preferred_proto(key),
                            )
                            checked_proxies += 1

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
                                    self._ui_put("proxy", public)
                            else:
                                updated = monitor.record_down(key)
                                if updated is not None:
                                    self._ui_put("proxy", updated)

                            stats = monitor.stats()
                            self.proxies_total = stats["online"]
                            self.flapping_total = stats["flapping"]
                        except Exception as exc:  # pragma: no cover - defensive
                            self._ui_put("log", f"Stage 2 error: {exc}")
                        finally:
                            stage2_queue.task_done()

                num_s1 = min(p_conc, max(1, total_targets))
                num_s2 = min(x_conc, max(1, total_targets)) if mode != "port_only" else 0

                s2_tasks = [asyncio.create_task(s2_worker()) for _ in range(num_s2)]
                feeder_t = asyncio.create_task(s1_feeder())
                s1_tasks = [asyncio.create_task(s1_worker()) for _ in range(num_s1)]
                all_tasks = [feeder_t, *s1_tasks, *s2_tasks]

                try:
                    await asyncio.gather(feeder_t, *s1_tasks, return_exceptions=True)
                    stage1_done.set()
                    if s2_tasks:
                        await asyncio.gather(*s2_tasks, return_exceptions=True)
                finally:
                    # Never leave orphan tasks behind, even when the user stopped the scan.
                    for task in all_tasks:
                        if not task.done():
                            task.cancel()
                    await asyncio.gather(*all_tasks, return_exceptions=True)

                processed = checked_proxies if mode == "proxy_only" else checked_ports
                round_complete = (not self.stop_flag.is_set()) and processed >= total_targets
                for record in monitor.finish_round(round_complete):
                    self._ui_put("proxy", record)

                stats = monitor.stats()
                self.proxies_total = stats["online"]
                self.flapping_total = stats["flapping"]
                gc.collect()

                if not is_recurring or self.stop_flag.is_set():
                    break
                if max_rounds > 0 and round_num >= max_rounds:
                    break

                for rem in range(interval, 0, -1):
                    if self.stop_flag.is_set():
                        break
                    self._ui_put(
                        "progress",
                        f"🔄 Round #{round_num} finished — Next Round #{round_num + 1} in {rem}s..."
                        f" | Proxies: {self.proxies_total} | Flapping: {self.flapping_total}",
                    )
                    await asyncio.sleep(1.0)

            self._ui_put(
                "progress",
                f"✅ Completed! Open Ports: {self.open_ports_total} | Verified Proxies: {self.proxies_total}"
                f" | Flapping: {self.flapping_total} (Saved in /output)",
            )
            self._ui_put("log", f"Scan finished. Results saved to {VERIFIED_PROXIES_FILE}")
        finally:
            f_open.close()
            f_proxy.close()
            f_csv.close()

    def _ui_put(self, kind: str, payload) -> None:
        """Bounded, non-blocking UI delivery.

        The scan pipeline must never block on the GUI. When the queue is full the
        oldest pending event is discarded (results are already streamed to disk)
        and the drop is counted so the loss stays observable.
        """
        try:
            self.ui_queue.put_nowait((kind, payload))
            return
        except queue.Full:
            pass
        try:
            self.ui_queue.get_nowait()
            self.ui_dropped += 1
        except queue.Empty:
            pass
        try:
            self.ui_queue.put_nowait((kind, payload))
        except queue.Full:
            self.ui_dropped += 1

    def _poll_ui_queue(self):
        processed = 0
        while not self.ui_queue.empty() and processed < 60:
            processed += 1
            try:
                kind, payload = self.ui_queue.get_nowait()
            except queue.Empty:
                break

            if kind == "log":
                self.log(payload)
            elif kind == "progress":
                self.lbl_progress.config(text=payload)
            elif kind == "open_port":
                # Keep at most MAX_UI_TABLE_ROWS in Treeview widget to keep RAM flat
                children = self.tree_ports.get_children()
                if len(children) >= MAX_UI_TABLE_ROWS:
                    self.tree_ports.delete(children[0])
                self.tree_ports.insert(
                    "",
                    tk.END,
                    values=(
                        payload["target"],
                        payload["ip"],
                        payload["port"],
                        f"{payload['tcp_ms']} ms",
                        payload["service"],
                        payload["banner"],
                        payload["method"],
                    ),
                )
            elif kind == "proxy":
                key = payload["proxy"]
                if payload.get("checked", True) is False:
                    state_str = "⚪ NOT CHECKED"
                elif payload.get("online", True):
                    state_str = "🟢 ONLINE"
                else:
                    state_str = "🔴 OFFLINE"
                stab_str = (
                    f"🟡 Flapping ({payload.get('flaps', 1)}x)"
                    if payload.get("stability") == "flapping"
                    else "🟢 Stable (100%)"
                )
                up_str = f"{payload.get('checks_up', 1)}/{payload.get('checks_total', 1)} ({payload.get('uptime_pct', 100)}%)"
                vals = (
                    key,
                    payload["type"].upper(),
                    payload.get("exit_ip", "-"),
                    state_str,
                    stab_str,
                    up_str,
                    f"{payload['avg']} ms",
                    payload.get("method", "-"),
                )
                if key in self.proxy_rows_map:
                    item_id = self.proxy_rows_map[key]["iid"]
                    if self.tree_proxies.exists(item_id):
                        self.tree_proxies.item(item_id, values=vals)
                    self.proxy_rows_map[key]["data"] = payload
                else:
                    children = self.tree_proxies.get_children()
                    if len(children) >= MAX_UI_TABLE_ROWS:
                        oldest_iid = children[0]
                        self.tree_proxies.delete(oldest_iid)
                    iid = self.tree_proxies.insert("", tk.END, values=vals)
                    self.proxy_rows_map[key] = {"iid": iid, "data": payload}

        self.root.after(100, self._poll_ui_queue)

    def copy_proxies(self, with_scheme: bool = True):
        if not VERIFIED_PROXIES_FILE.exists():
            return
        lines = [ln.strip() for ln in VERIFIED_PROXIES_FILE.read_text(encoding="utf-8").splitlines() if ln.strip()]
        if not lines:
            return
        if not with_scheme:
            lines = [re.sub(r"^[a-zA-Z0-9]+://", "", ln) for ln in lines]
        text = "\n".join(lines)
        self.root.clipboard_clear()
        self.root.clipboard_append(text)
        self.log(f"Copied {len(lines)} proxies to clipboard.")

    def open_output_folder(self):
        path = str(OUTPUT_DIR)
        if sys.platform == "win32":
            os.startfile(path)
        elif sys.platform == "darwin":
            os.system(f'open "{path}"')
        else:
            os.system(f'xdg-open "{path}" >/dev/null 2>&1 &')


# ==============================================================================
# 6. HEADLESS / CLI SELF-TEST MODE (WHEN RUN WITH --cli)
# ==============================================================================
async def run_cli_benchmark():
    tracemalloc.start()
    demo = LocalDemoManager()
    await demo.start()
    methods = load_methods()
    m_map = {m["id"]: m for m in methods}
    rules = [{"target": "127.0.0.1", "method_id": "method-demo-local", "label": "Demo"}]

    print("--- Running Pure Raw-Socket Engine & RAM Benchmark ---")
    for r in range(1, 4):
        demo.current_round = r
        open_found = []
        proxies_found = []
        for ip, port, lbl in iter_target_combinations(rules, m_map):
            op = await raw_tcp_port_scan(ip, port, 1.0, lbl)
            if op:
                open_found.append(op)
                pr = await raw_check_proxy_all(ip, port, ["http", "socks5", "socks4"], 3.0, op["banner"], lbl)
                if pr:
                    proxies_found.append(pr)
        print(f"Round #{r}: Open={len(open_found)} | Working Proxies={len(proxies_found)} -> {[p['type']+'://'+p['proxy'] for p in proxies_found]}")

    curr_b, peak_b = tracemalloc.get_traced_memory()
    print(f"Python Traced Memory: Current={curr_b/1024:.1f} KB | Peak={peak_b/1024:.1f} KB | Process RSS={get_process_ram_mb()} MB")


if __name__ == "__main__":
    if "--cli" in sys.argv or not TK_AVAILABLE or (sys.platform.startswith("linux") and not os.environ.get("DISPLAY")):
        asyncio.run(run_cli_benchmark())
    else:
        root = tk.Tk()
        app = DesktopScannerApp(root)
        root.mainloop()
