"""Strict SOCKS4/SOCKS5/HTTP negotiation tests against local fake servers."""

import asyncio

import desktop_scanner as scanner
from proto import socks4_reply_ok, socks5_connect_reply_ok, socks5_method_reply_is_no_auth

IPIFY_BODY = b"203.0.113.7"
IPIFY_RESPONSE = (
    b"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: "
    + str(len(IPIFY_BODY)).encode()
    + b"\r\nConnection: close\r\n\r\n"
    + IPIFY_BODY
)
GENERATE_204 = b"HTTP/1.1 204 No Content\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"


async def _read_connect_request(reader):
    header = await reader.readexactly(4)
    atyp = header[3]
    if atyp == 0x01:
        await reader.readexactly(4)
    elif atyp == 0x03:
        length = (await reader.readexactly(1))[0]
        await reader.readexactly(length)
    elif atyp == 0x04:
        await reader.readexactly(16)
    await reader.readexactly(2)
    return header


def _serve(handler):
    """Runs an asyncio test scenario with a real loopback listener."""

    async def scenario(test_body):
        server = await asyncio.start_server(handler, "127.0.0.1", 0)
        port = server.sockets[0].getsockname()[1]
        try:
            return await asyncio.wait_for(test_body(port), timeout=10)
        finally:
            server.close()
            await server.wait_closed()

    return scenario


def run(handler, test_body):
    return asyncio.run(_serve(handler)(test_body))


# ---------------------------------------------------------------------------
# Unit level checks
# ---------------------------------------------------------------------------
def test_socks5_greeting_requires_no_auth_selection():
    assert socks5_method_reply_is_no_auth(b"\x05\x00")
    assert not socks5_method_reply_is_no_auth(b"\x05\x02")  # username/password
    assert not socks5_method_reply_is_no_auth(b"\x05\xff")  # nothing acceptable
    assert not socks5_method_reply_is_no_auth(b"\x04\x00")
    assert not socks5_method_reply_is_no_auth(b"")


def test_socks5_connect_reply_validation():
    assert socks5_connect_reply_ok(b"\x05\x00\x00\x01")
    assert socks5_connect_reply_ok(b"\x05\x00\x00\x03")
    assert not socks5_connect_reply_ok(b"\x05\x00\x01\x01")  # RSV must be zero
    assert not socks5_connect_reply_ok(b"\x05\x05\x00\x01")  # host unreachable
    assert not socks5_connect_reply_ok(b"\x05\x00\x00\x09")  # unknown address type


def test_socks4_reply_validation():
    assert socks4_reply_ok(b"\x00\x5a\x00\x00\x00\x00\x00\x00")
    assert not socks4_reply_ok(b"\x04\x5a\x00\x00\x00\x00\x00\x00")
    assert not socks4_reply_ok(b"\x00\x5b\x00\x00\x00\x00\x00\x00")
    assert not socks4_reply_ok(b"\x00\x5a")


# ---------------------------------------------------------------------------
# SOCKS5
# ---------------------------------------------------------------------------
def test_socks5_rejects_username_password_method():
    async def handler(reader, writer):
        try:
            await reader.readexactly(3)  # version + nmethods + method
            writer.write(b"\x05\x02")  # server wants username/password
            await writer.drain()
        finally:
            writer.close()

    async def body(port):
        return await scanner.raw_test_socks5_proxy("127.0.0.1", port, 2.0)

    assert run(handler, body) is None


def test_socks5_rejects_nonzero_reserved_byte():
    async def handler(reader, writer):
        try:
            await reader.readexactly(3)
            writer.write(b"\x05\x00")
            await writer.drain()
            await _read_connect_request(reader)
            writer.write(b"\x05\x00\x01\x01\x00\x00\x00\x00\x00\x00")  # RSV=0x01
            await writer.drain()
        finally:
            writer.close()

    async def body(port):
        return await scanner.raw_test_socks5_proxy("127.0.0.1", port, 2.0)

    assert run(handler, body) is None


def test_socks5_rejects_unknown_address_type():
    async def handler(reader, writer):
        try:
            await reader.readexactly(3)
            writer.write(b"\x05\x00")
            await writer.drain()
            await _read_connect_request(reader)
            writer.write(b"\x05\x00\x00\x09\x00\x00\x00\x00\x00\x00")
            await writer.drain()
        finally:
            writer.close()

    async def body(port):
        return await scanner.raw_test_socks5_proxy("127.0.0.1", port, 2.0)

    assert run(handler, body) is None


def test_socks5_happy_path_returns_exit_ip():
    async def handler(reader, writer):
        try:
            await reader.readexactly(3)
            writer.write(b"\x05\x00")
            await writer.drain()
            await _read_connect_request(reader)
            writer.write(b"\x05\x00\x00\x01\x7f\x00\x00\x01\x1f\x90")
            await writer.drain()
            await reader.read(4096)  # tunneled HTTP request
            writer.write(IPIFY_RESPONSE)
            await writer.drain()
        finally:
            writer.close()

    async def body(port):
        return await scanner.raw_test_socks5_proxy("127.0.0.1", port, 2.0)

    result = run(handler, body)
    assert result is not None
    exit_ip, avg_ms = result
    assert exit_ip == "203.0.113.7"
    assert avg_ms >= 0


# ---------------------------------------------------------------------------
# SOCKS4
# ---------------------------------------------------------------------------
def test_socks4_rejects_legacy_version_byte():
    async def handler(reader, writer):
        try:
            await reader.readexactly(9)
            await reader.readexactly(len(b"api.ipify.org") + 1)
            writer.write(b"\x04\x5a" + b"\x00" * 6)  # VN must be 0x00
            await writer.drain()
        finally:
            writer.close()

    async def body(port):
        return await scanner.raw_test_socks4_proxy("127.0.0.1", port, 2.0)

    assert run(handler, body) is None


def test_socks4_happy_path_returns_exit_ip():
    async def handler(reader, writer):
        try:
            await reader.readexactly(9)
            await reader.readexactly(len(b"api.ipify.org") + 1)
            writer.write(b"\x00\x5a" + b"\x00" * 6)
            await writer.drain()
            await reader.read(4096)
            writer.write(IPIFY_RESPONSE)
            await writer.drain()
        finally:
            writer.close()

    async def body(port):
        return await scanner.raw_test_socks4_proxy("127.0.0.1", port, 2.0)

    result = run(handler, body)
    assert result is not None
    assert result[0] == "203.0.113.7"


# ---------------------------------------------------------------------------
# HTTP proxy
# ---------------------------------------------------------------------------
def test_http_proxy_reassembles_split_response():
    async def handler(reader, writer):
        try:
            await reader.read(4096)
            writer.write(IPIFY_RESPONSE[:20])
            await writer.drain()
            await asyncio.sleep(0.05)
            writer.write(IPIFY_RESPONSE[20:])
            await writer.drain()
        finally:
            writer.close()

    async def body(port):
        return await scanner.raw_test_http_proxy("127.0.0.1", port, 2.0)

    result = run(handler, body)
    assert result is not None
    assert result[0] == "203.0.113.7"


def test_http_proxy_rejects_non_200_and_invalid_body():
    async def handler(reader, writer):
        try:
            await reader.read(4096)
            writer.write(b"HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n")
            await writer.drain()
        finally:
            writer.close()

    async def body(port):
        return await scanner.raw_test_http_proxy("127.0.0.1", port, 2.0)

    assert run(handler, body) is None


def test_http_proxy_falls_back_to_failed_second_probe():
    """A valid exit IP is still reported when the second probe fails."""

    connections = {"count": 0}

    async def handler(reader, writer):
        try:
            await reader.read(4096)
            connections["count"] += 1
            if connections["count"] == 1:
                writer.write(IPIFY_RESPONSE)
            else:
                writer.write(b"HTTP/1.1 500 Server Error\r\nContent-Length: 0\r\n\r\n")
            await writer.drain()
        finally:
            writer.close()

    async def body(port):
        return await scanner.raw_test_http_proxy("127.0.0.1", port, 2.0)

    result = run(handler, body)
    assert result is not None
    assert result[0] == "203.0.113.7"
