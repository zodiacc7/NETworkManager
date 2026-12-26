"""End-to-end checks of the scan pipeline, cancellation and event backpressure."""

import asyncio
import time

import pytest
from fastapi.testclient import TestClient

import main


def wait_for_completion(client, timeout=25.0):
    deadline = time.time() + timeout
    state = {}
    while time.time() < deadline:
        state = client.get("/api/state").json()
        if not state["running"] and state["phase"] in ("completed", "stopped"):
            return state
        time.sleep(0.05)
    return state


@pytest.fixture()
def client():
    with TestClient(main.app) as test_client:
        yield test_client


def demo_listener_reachable(port=12222) -> bool:
    import socket

    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.settimeout(0.5)
        return sock.connect_ex(("127.0.0.1", port)) == 0


def test_scan_finds_local_demo_servers(client):
    demo = client.post("/api/demo/start").json()
    # A developer may already be running a dashboard instance that owns the demo
    # ports; in CI nothing else is listening, so a failed bind is a real failure.
    assert demo["demo_servers"] >= 1 or demo_listener_reachable(), (
        "demo servers could not bind loopback ports"
    )

    response = client.post(
        "/start",
        json={
            "targets": "127.0.0.1",
            "custom_ports": "12222 18080",
            "mode": "port_only",
            "port_concurrency": 4,
            "port_timeout": 1.0,
        },
    )
    assert response.status_code == 200
    assert response.json()["count"] == 2

    state = wait_for_completion(client)
    assert state["phase"] == "completed"
    assert state["open_ports_count"] >= 2
    assert state["port_checked"] == 2
    assert state["dropped_events"] == 0


def test_stop_cancels_a_running_scan(client):
    response = client.post(
        "/start",
        json={
            "targets": "10.255.255.0/28",
            "custom_ports": "1-4",
            "mode": "port_only",
            "port_concurrency": 4,
            "port_timeout": 15.0,
        },
    )
    assert response.status_code == 200

    time.sleep(0.3)
    started = time.time()
    assert client.post("/stop").status_code == 200
    elapsed = time.time() - started

    state = client.get("/api/state").json()
    assert state["running"] is False
    assert state["phase"] == "stopped"
    assert elapsed < 10.0, f"stop took {elapsed:.1f}s"


def test_proxy_only_mode_counts_checks_without_port_scan(client):
    client.post("/api/demo/start")
    response = client.post(
        "/api/verify-open",
        json={
            "targets": ["127.0.0.1:12222"],
            "mode": "proxy_only",
            "proxy_concurrency": 2,
            "proxy_timeout": 1.0,
            "protocols": ["socks5"],
        },
    )
    assert response.status_code == 200
    state = wait_for_completion(client)
    assert state["phase"] == "completed"
    # The demo SSH banner makes the proxy check fail fast; that is a *checked*
    # result, so the round must be considered complete.
    assert state["proxy_checked"] == 1


def test_client_outbox_is_bounded():
    class SlowSocket:
        async def send_json(self, message):
            await asyncio.sleep(3600)

    async def scenario():
        socket = SlowSocket()
        hub = main.ClientHub(max_queue=4)
        client = main._Client(socket, hub.max_queue)
        results = [client.push({"type": "progress", "n": n}) for n in range(10)]
        assert len(client.messages) == 4
        assert results[:4] == [True] * 4
        assert all(result is False for result in results[4:])
        client.close()

    asyncio.run(scenario())
