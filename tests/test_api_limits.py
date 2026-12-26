import pytest
from pydantic import ValidationError

from main import ScanStartRequest, VerifyOpenPortsRequest


def test_port_concurrency_accepts_api_maximum():
    req = ScanStartRequest(port_concurrency=256)
    assert req.port_concurrency == 256


def test_port_concurrency_rejects_above_api_maximum():
    with pytest.raises(ValidationError):
        ScanStartRequest(port_concurrency=257)


def test_port_concurrency_default_is_safe():
    assert ScanStartRequest().port_concurrency == 128


def test_proxy_concurrency_bounds():
    assert ScanStartRequest(proxy_concurrency=500).proxy_concurrency == 500
    with pytest.raises(ValidationError):
        ScanStartRequest(proxy_concurrency=501)


def test_only_known_modes_are_accepted():
    assert ScanStartRequest(mode="recurring").mode == "recurring"
    with pytest.raises(ValidationError):
        ScanStartRequest(mode="destroy-everything")


def test_protocols_are_validated_and_non_empty():
    assert ScanStartRequest(protocols=["socks5"]).protocols == ["socks5"]
    with pytest.raises(ValidationError):
        ScanStartRequest(protocols=[])
    with pytest.raises(ValidationError):
        ScanStartRequest(protocols=["gopher"])


def test_oversized_target_text_is_rejected():
    with pytest.raises(ValidationError):
        ScanStartRequest(targets="127.0.0.1\n" * 20000)


def test_rule_list_is_bounded():
    rules = [{"target": f"10.0.0.{i}"} for i in range(51)]
    with pytest.raises(ValidationError):
        ScanStartRequest(rules=rules)


def test_verify_open_requires_unique_targets_list():
    assert VerifyOpenPortsRequest(targets=["127.0.0.1:22"]).targets == ["127.0.0.1:22"]
    with pytest.raises(ValidationError):
        VerifyOpenPortsRequest(targets=[])
    with pytest.raises(ValidationError):
        VerifyOpenPortsRequest(targets=["127.0.0.1:22"], mode="port_only")
