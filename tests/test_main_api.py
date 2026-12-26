"""API contract, authentication and limits."""

import pytest
from fastapi.testclient import TestClient

import main


@pytest.fixture()
def client():
    with TestClient(main.app) as test_client:
        yield test_client


def test_health_is_public(client):
    response = client.get("/api/health")
    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "ok"
    assert body["auth_required"] is False


def test_index_is_served(client):
    response = client.get("/")
    assert response.status_code == 200
    assert "NETworkManager" in response.text


def test_methods_roundtrip(client):
    methods = client.get("/api/methods").json()["methods"]
    assert methods and all("port_count" in m for m in methods)

    created = client.post(
        "/api/methods",
        json={"name": "Test method", "ports": "22 80"},
    )
    assert created.status_code == 200
    method = created.json()["method"]
    assert method["port_count"] == 2

    deleted = client.delete(f"/api/methods/{method['id']}")
    assert deleted.status_code == 200

    reset = client.post("/api/methods/reset")
    assert reset.status_code == 200


def test_invalid_port_spec_is_rejected(client):
    response = client.post("/api/methods", json={"name": "Broken", "ports": "99999"})
    assert response.status_code == 400


def test_start_requires_targets(client):
    response = client.post("/start", json={})
    assert response.status_code == 400


def test_start_rejects_concurrency_above_limit(client):
    response = client.post(
        "/start",
        json={"targets": "127.0.0.1", "port_concurrency": 257},
    )
    assert response.status_code == 422


def test_start_rejects_unknown_mode(client):
    response = client.post("/start", json={"targets": "127.0.0.1", "mode": "fuzz"})
    assert response.status_code == 422


def test_start_rejects_oversized_scan(client, monkeypatch):
    monkeypatch.setattr(main, "MAX_TARGETS", 5)
    response = client.post("/start", json={"targets": "10.0.0.0/24", "custom_ports": "1-10"})
    assert response.status_code == 400
    assert "exceeds the configured limit" in response.json()["detail"]


def test_stop_is_idempotent(client):
    assert client.post("/stop").status_code == 200
    assert client.post("/stop").status_code == 200
    assert client.get("/api/state").json()["running"] is False


def test_api_token_required_when_configured(client, monkeypatch):
    monkeypatch.setenv("NETWORKMANAGER_API_TOKEN", "s3cret")

    assert client.get("/api/state").status_code == 401
    assert client.get("/api/state", headers={"X-API-Token": "wrong"}).status_code == 401
    assert client.get("/api/state", headers={"X-API-Token": "s3cret"}).status_code == 200
    assert client.get("/api/state", params={"token": "s3cret"}).status_code == 200

    # Static page and health probe stay reachable so an operator can diagnose.
    assert client.get("/").status_code == 200
    assert client.get("/api/health").json()["auth_required"] is True


def test_remote_clients_are_rejected_without_token(monkeypatch):
    monkeypatch.delenv("NETWORKMANAGER_API_TOKEN", raising=False)
    with TestClient(main.app, client=("203.0.113.5", 51000)) as remote:
        assert remote.get("/api/state").status_code == 403
        assert remote.get("/api/health").status_code == 200


def test_websocket_requires_token(monkeypatch):
    monkeypatch.setenv("NETWORKMANAGER_API_TOKEN", "s3cret")
    with TestClient(main.app) as test_client:
        with pytest.raises(Exception):
            with test_client.websocket_connect("/ws") as socket:
                socket.receive_json()
        with test_client.websocket_connect("/ws?token=s3cret") as socket:
            assert socket.receive_json()["type"] == "init"


def test_every_dashboard_endpoint_exists():
    """Guards against frontend/backend drift (the UI calls apiFetch("/..."))."""
    import re
    from pathlib import Path

    index = (Path(__file__).resolve().parents[1] / "python-version" / "index.html").read_text(
        encoding="utf-8"
    )
    referenced = set(re.findall(r'apiFetch\(\s*[`"](/[^`"?]*)', index))
    assert referenced, "expected the dashboard to call the API"

    known = {getattr(route, "path", "") for route in main.app.routes}
    missing = {
        path
        for path in referenced
        if not any(path == known_path or (known_path.count("{") and path.startswith(known_path.split("{")[0])) for known_path in known)
    }
    assert not missing, f"dashboard calls unknown endpoints: {sorted(missing)}"
