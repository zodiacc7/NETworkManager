import asyncio

import pytest

from proto import (
    decode_chunked,
    extract_ip,
    parse_headers,
    read_http_response,
)


def run(coro):
    return asyncio.run(coro)


def feed_reader(chunks, delay=0.0):
    """Builds a StreamReader that yields ``chunks`` one by one."""
    reader = asyncio.StreamReader()

    async def producer():
        for chunk in chunks:
            reader.feed_data(chunk)
            if delay:
                await asyncio.sleep(delay)
        reader.feed_eof()

    return reader, producer


def test_response_split_across_many_packets_is_reassembled():
    async def scenario():
        reader, producer = feed_reader(
            [
                b"HTTP/1.1 200",
                b" OK\r\nContent-",
                b"Length: 11\r\n\r\n",
                b"203.0.11",
                b"3.7\n",
            ]
        )
        task = asyncio.create_task(producer())
        response = await read_http_response(reader, timeout=2.0)
        await task
        return response

    response = run(scenario())
    assert response is not None
    assert response.status == 200
    assert response.header("content-length") == "11"
    assert extract_ip(response.body) == "203.0.113.7"
    assert response.truncated is False


def test_missing_header_terminator_returns_none():
    async def scenario():
        reader, producer = feed_reader([b"HTTP/1.1 200 OK\r\nContent-Length: 5\r\n"])
        task = asyncio.create_task(producer())
        response = await read_http_response(reader, timeout=2.0)
        await task
        return response

    assert run(scenario()) is None


def test_oversized_header_block_is_rejected():
    async def scenario():
        reader, producer = feed_reader([b"HTTP/1.1 200 OK\r\n", b"X-Pad: " + b"a" * 9000])
        task = asyncio.create_task(producer())
        response = await read_http_response(reader, timeout=2.0, max_header_bytes=1024)
        await task
        return response

    assert run(scenario()) is None


def test_body_is_capped_and_flagged_as_truncated():
    async def scenario():
        payload = b"9" * 10000
        reader, producer = feed_reader(
            [b"HTTP/1.1 200 OK\r\nContent-Length: 10000\r\n\r\n", payload]
        )
        task = asyncio.create_task(producer())
        response = await read_http_response(reader, timeout=2.0, max_body_bytes=256)
        await task
        return response

    response = run(scenario())
    assert response is not None
    assert len(response.body) == 256
    assert response.truncated is True


def test_chunked_body_is_decoded():
    async def scenario():
        reader, producer = feed_reader(
            [
                b"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n",
                b"4\r\n203.\r\n",
                b"8\r\n0.113.7\n\r\n",
                b"0\r\n\r\n",
            ]
        )
        task = asyncio.create_task(producer())
        response = await read_http_response(reader, timeout=2.0)
        await task
        return response

    response = run(scenario())
    assert response is not None
    assert extract_ip(response.body) == "203.0.113.7"


def test_chunked_decoder_reports_incomplete_payload():
    payload, complete = decode_chunked(b"5\r\nhello\r\n")
    assert payload == b"hello"
    assert complete is False


def test_deadline_is_enforced_for_silent_peer():
    async def scenario():
        reader, producer = feed_reader([b"HTTP/1.1 200 OK\r\n"])  # never finishes
        task = asyncio.create_task(producer())
        try:
            return await read_http_response(reader, timeout=0.2)
        finally:
            await task

    assert run(scenario()) is None


def test_non_ip_body_is_not_reported_as_exit_ip():
    assert extract_ip(b"<html>proxy error</html>") is None


def test_headers_are_normalised():
    headers = parse_headers(b"HTTP/1.1 200 OK\r\nX-Test: 1\r\nContent-Type: text/plain")
    assert headers["x-test"] == "1"
    assert headers["content-type"] == "text/plain"


def test_invalid_status_line_yields_zero():
    async def scenario():
        reader, producer = feed_reader([b"NOT-HTTP\r\n\r\n"])
        task = asyncio.create_task(producer())
        response = await read_http_response(reader, timeout=1.0)
        await task
        return response

    response = run(scenario())
    assert response is not None
    assert response.status == 0


@pytest.mark.parametrize("raw", [b"", b"0\r\n\r\n"])
def test_empty_chunked_body(raw):
    payload, complete = decode_chunked(raw)
    if raw:
        assert payload == b"" and complete is True
    else:
        assert payload == b"" and complete is False
