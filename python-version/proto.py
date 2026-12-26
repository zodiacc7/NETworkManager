#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Strict, bounded protocol helpers shared by the desktop and web implementations.

Everything here is standard library only and works on asyncio streams.

Design rules (see docs/ROADMAP.md, Phase 2):
  * HTTP responses are read incrementally with explicit header/body/total byte
    limits and a hard deadline. A single ``reader.read()`` call is never
    treated as a complete response.
  * SOCKS5 negotiation is validated strictly: the server must select the
    "no authentication" method that we actually offered, and the CONNECT reply
    must carry RESV=0x00 and a known address type.
  * SOCKS4 replies must use VN=0x00 (not 0x04) and CD=0x5A.
"""

from __future__ import annotations

import asyncio
import ipaddress
import time
from dataclasses import dataclass, field
from typing import Dict, Optional, Tuple

# ---------------------------------------------------------------------------
# Limits
# ---------------------------------------------------------------------------
DEFAULT_MAX_HEADER_BYTES = 8 * 1024
DEFAULT_MAX_BODY_BYTES = 4 * 1024

DEFAULT_HTTP_PORTS = (80, 443, 1080, 3128, 8080)

SOCKS5_VERSION = 0x05
SOCKS5_METHOD_NO_AUTH = 0x00
SOCKS5_METHOD_NO_ACCEPTABLE = 0xFF
SOCKS5_REPLY_SUCCEEDED = 0x00
SOCKS5_RSV = 0x00
SOCKS5_ATYP_IPV4 = 0x01
SOCKS5_ATYP_DOMAIN = 0x03
SOCKS5_ATYP_IPV6 = 0x04

SOCKS4_VERSION = 0x04
SOCKS4_REPLY_VERSION = 0x00
SOCKS4_GRANTED = 0x5A


class ProtocolError(Exception):
    """Raised when a peer sends data that violates the protocol contract."""


# ---------------------------------------------------------------------------
# HTTP
# ---------------------------------------------------------------------------
@dataclass
class HttpResponse:
    status: int = 0
    headers: Dict[str, str] = field(default_factory=dict)
    body: bytes = b""
    truncated: bool = False

    def header(self, name: str, default: str = "") -> str:
        return self.headers.get(name.lower(), default)


def _parse_status_line(line: bytes) -> int:
    parts = line.decode("latin-1", errors="replace").split()
    if len(parts) < 2:
        return 0
    try:
        code = int(parts[1])
    except ValueError:
        return 0
    if 100 <= code <= 599:
        return code
    return 0


def parse_headers(raw: bytes) -> Dict[str, str]:
    """Parses header block (without the terminating blank line)."""
    headers: Dict[str, str] = {}
    # The first line is the status line and is skipped.
    for line in raw.split(b"\r\n")[1:]:
        if not line or b":" not in line:
            continue
        name, value = line.split(b":", 1)
        headers[name.decode("latin-1").strip().lower()] = value.decode(
            "latin-1"
        ).strip()
    return headers


def _content_length(headers: Dict[str, str]) -> Optional[int]:
    raw = headers.get("content-length")
    if raw is None:
        return None
    raw = raw.split(",")[0].strip()
    if not raw.isdigit():
        return None
    return int(raw)


def _is_chunked(headers: Dict[str, str]) -> bool:
    return "chunked" in headers.get("transfer-encoding", "").lower()


def decode_chunked(raw: bytes) -> Tuple[bytes, bool]:
    """
    Decodes a chunked body.

    Returns ``(payload, complete)`` where ``complete`` is False when the body
    ended prematurely or a declared chunk is missing. Malformed chunk sizes make
    the rest of the payload unusable, so decoding stops there.
    """
    out = bytearray()
    pos = 0
    total = len(raw)
    while True:
        line_end = raw.find(b"\r\n", pos)
        if line_end < 0:
            return bytes(out), False
        size_token = raw[pos:line_end].split(b";")[0].strip()
        try:
            size = int(size_token or b"0", 16)
        except ValueError:
            return bytes(out), False
        pos = line_end + 2
        if size == 0:
            # Trailer section ends with CRLF (possibly empty).
            return bytes(out), True
        if pos + size > total:
            out.extend(raw[pos:])
            return bytes(out), False
        out.extend(raw[pos : pos + size])
        pos += size
        if raw[pos : pos + 2] != b"\r\n":
            return bytes(out), False
        pos += 2


def extract_ip(payload: bytes) -> Optional[str]:
    """Returns the first line of the payload that is a plain IP address."""
    text = payload.decode("utf-8", errors="ignore")
    for line in text.splitlines():
        candidate = line.strip()
        if not candidate:
            continue
        try:
            return str(ipaddress.ip_address(candidate))
        except ValueError:
            continue
    return None


async def _read_chunk(reader: asyncio.StreamReader, deadline: float) -> bytes:
    remaining = deadline - time.monotonic()
    if remaining <= 0:
        raise asyncio.TimeoutError("HTTP response deadline exceeded")
    return await asyncio.wait_for(reader.read(1024), timeout=remaining)


async def read_http_response(
    reader: asyncio.StreamReader,
    timeout: float,
    max_header_bytes: int = DEFAULT_MAX_HEADER_BYTES,
    max_body_bytes: int = DEFAULT_MAX_BODY_BYTES,
) -> Optional[HttpResponse]:
    """
    Reads one HTTP/1.x response incrementally.

    Returns ``None`` when no usable response arrived (connection closed before
    the header terminator, deadline exceeded, or the header block exceeded
    ``max_header_bytes``). Body reads are capped and flagged via
    ``HttpResponse.truncated`` instead of growing without bound.
    """
    deadline = time.monotonic() + max(0.05, timeout)
    buf = bytearray()
    header_end = -1

    while header_end < 0:
        if len(buf) > max_header_bytes:
            return None
        try:
            chunk = await _read_chunk(reader, deadline)
        except (asyncio.TimeoutError, OSError):
            return None
        if not chunk:
            return None
        buf.extend(chunk)
        header_end = buf.find(b"\r\n\r\n")
        if header_end < 0 and len(buf) > max_header_bytes:
            return None

    head = bytes(buf[:header_end])
    body = bytearray(buf[header_end + 4 :])
    status = _parse_status_line(head.split(b"\r\n", 1)[0])
    headers = parse_headers(head)
    truncated = False

    if _is_chunked(headers):
        while True:
            payload, complete = decode_chunked(bytes(body))
            if complete:
                body = bytearray(payload)
                break
            if len(body) >= max_body_bytes:
                truncated = True
                body = bytearray(payload[:max_body_bytes])
                break
            try:
                chunk = await _read_chunk(reader, deadline)
            except (asyncio.TimeoutError, OSError):
                truncated = True
                body = bytearray(payload[:max_body_bytes])
                break
            if not chunk:
                truncated = True
                body = bytearray(payload[:max_body_bytes])
                break
            body.extend(chunk)
    else:
        length = _content_length(headers)
        target = None
        if length is not None:
            target = min(length, max_body_bytes)
            if length > max_body_bytes:
                truncated = True
        while len(body) < (target if target is not None else max_body_bytes):
            try:
                chunk = await _read_chunk(reader, deadline)
            except (asyncio.TimeoutError, OSError):
                if target is not None:
                    truncated = True
                break
            if not chunk:
                break
            body.extend(chunk)
        if len(body) > max_body_bytes:
            body = body[:max_body_bytes]
            truncated = True

    return HttpResponse(status=status, headers=headers, body=bytes(body), truncated=truncated)


# ---------------------------------------------------------------------------
# SOCKS5
# ---------------------------------------------------------------------------
def socks5_method_reply_is_no_auth(reply: bytes) -> bool:
    """True only for a 2-byte greeting reply selecting method 0x00."""
    return (
        len(reply) == 2
        and reply[0] == SOCKS5_VERSION
        and reply[1] == SOCKS5_METHOD_NO_AUTH
    )


def socks5_address_length(atyp: int) -> Optional[int]:
    """Length of the BND.ADDR field, excluding the 2 trailing port bytes."""
    if atyp == SOCKS5_ATYP_IPV4:
        return 4
    if atyp == SOCKS5_ATYP_IPV6:
        return 16
    if atyp == SOCKS5_ATYP_DOMAIN:
        return None  # variable length, read the length byte first
    return None


def socks5_connect_reply_ok(header: bytes) -> bool:
    """Validates VER/REP/RSV/ATYP of the first four CONNECT reply bytes."""
    if len(header) != 4:
        return False
    ver, rep, rsv, atyp = header
    if ver != SOCKS5_VERSION or rep != SOCKS5_REPLY_SUCCEEDED or rsv != SOCKS5_RSV:
        return False
    return atyp in (SOCKS5_ATYP_IPV4, SOCKS5_ATYP_DOMAIN, SOCKS5_ATYP_IPV6)


def socks4_reply_ok(reply: bytes) -> bool:
    """SOCKS4 reply: VN=0x00, CD=0x5A and 8 bytes in total."""
    return len(reply) >= 8 and reply[0] == SOCKS4_REPLY_VERSION and reply[1] == SOCKS4_GRANTED


__all__ = [
    "DEFAULT_HTTP_PORTS",
    "DEFAULT_MAX_BODY_BYTES",
    "DEFAULT_MAX_HEADER_BYTES",
    "HttpResponse",
    "ProtocolError",
    "decode_chunked",
    "extract_ip",
    "parse_headers",
    "read_http_response",
    "socks4_reply_ok",
    "socks5_address_length",
    "socks5_connect_reply_ok",
    "socks5_method_reply_is_no_auth",
]
