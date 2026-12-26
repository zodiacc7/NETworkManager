"""Monitoring semantics: never infer "offline" for targets that were not tested."""

from monitor import FLAPPING, STABLE, ProxyMonitor


def entry(key="127.0.0.1:8080", proto="http", exit_ip="203.0.113.7", avg=42.0):
    ip, port = key.split(":")
    return {
        "proxy": key,
        "ip": ip,
        "port": int(port),
        "type": proto,
        "exit_ip": exit_ip,
        "avg": avg,
        "tcp_ms": 3.0,
        "method": "test",
    }


def new_monitor(max_tracked=10):
    monitor = ProxyMonitor(max_tracked=max_tracked)
    monitor.begin_round(1)
    return monitor


def test_first_success_does_not_invent_earlier_failures():
    monitor = new_monitor()
    monitor.begin_round(7)
    record, is_new = monitor.record_up("127.0.0.1:8080", entry())

    assert is_new is True
    assert record["online"] is True
    assert record["checks_total"] == 1  # no phantom "missed rounds"
    assert record["checks_down"] == 0
    assert record["flaps"] == 0
    assert record["uptime_pct"] == 100.0
    assert record["stability"] == STABLE
    assert record["history"] == [True]


def test_failed_check_marks_offline_exactly_once():
    monitor = new_monitor()
    monitor.record_up("127.0.0.1:8080", entry())
    monitor.begin_round(2)

    down = monitor.record_down("127.0.0.1:8080")
    assert down["online"] is False
    assert down["checks_total"] == 2
    assert down["checks_down"] == 1
    assert down["flaps"] == 1
    assert down["uptime_pct"] == 50.0
    assert down["stability"] == FLAPPING

    # Finishing the same round must not count the failure a second time.
    monitor.finish_round(round_complete=True)
    assert monitor.records["127.0.0.1:8080"]["checks_total"] == 2
    assert monitor.records["127.0.0.1:8080"]["checks_down"] == 1


def test_incomplete_round_never_marks_targets_offline():
    monitor = new_monitor()
    monitor.record_up("127.0.0.1:8080", entry())

    monitor.begin_round(2)  # round aborted before the target was reached
    changed = monitor.finish_round(round_complete=False)

    record = monitor.records["127.0.0.1:8080"]
    assert record["online"] is True
    assert record["checks_total"] == 1
    assert record["checked"] is False
    assert [c["proxy"] for c in changed] == ["127.0.0.1:8080"]


def test_unscanned_target_keeps_previous_state_in_complete_round():
    monitor = new_monitor()
    monitor.record_up("127.0.0.1:8080", entry())

    monitor.begin_round(2)
    monitor.finish_round(round_complete=True)  # target was not part of this round

    record = monitor.records["127.0.0.1:8080"]
    assert record["online"] is True
    assert record["checks_total"] == 1
    assert record["checked"] is False


def test_scanned_but_closed_target_is_marked_down():
    monitor = new_monitor()
    monitor.record_up("127.0.0.1:8080", entry())

    monitor.begin_round(2)
    monitor.note_scanned("127.0.0.1:8080")
    monitor.finish_round(round_complete=True)

    record = monitor.records["127.0.0.1:8080"]
    assert record["online"] is False
    assert record["checks_total"] == 2
    assert record["checks_down"] == 1
    assert record["checked"] is True


def test_unknown_keys_are_ignored_and_never_created():
    monitor = new_monitor()
    assert monitor.record_down("10.0.0.9:1080") is None
    monitor.note_scanned("10.0.0.9:1080")
    monitor.finish_round(round_complete=True)
    assert monitor.records == {}


def test_tracking_capacity_is_bounded():
    monitor = new_monitor(max_tracked=2)
    monitor.record_up("127.0.0.1:1", entry("127.0.0.1:1"))
    monitor.record_up("127.0.0.1:2", entry("127.0.0.1:2"))
    record, is_new = monitor.record_up("127.0.0.1:3", entry("127.0.0.1:3"))

    assert record is None
    assert is_new is False
    assert len(monitor.records) == 2
    assert monitor.capacity_reached is True


def test_recovery_increments_flaps_and_keeps_history_bounded():
    monitor = ProxyMonitor(history_len=3)
    monitor.begin_round(1)
    monitor.record_up("127.0.0.1:8080", entry())
    monitor.begin_round(2)
    monitor.record_down("127.0.0.1:8080")
    monitor.begin_round(3)
    record, _ = monitor.record_up("127.0.0.1:8080", entry(avg=20.0))

    assert record["online"] is True
    assert record["flaps"] == 2
    assert record["checks_total"] == 3
    assert record["history"] == [True, False, True]
    assert record["avg"] == 20.0


def test_stats_and_snapshot_are_copies():
    monitor = new_monitor()
    monitor.record_up("127.0.0.1:8080", entry())
    stats = monitor.stats()
    assert stats == {"tracked": 1, "online": 1, "flapping": 0}

    snapshot = monitor.snapshot()
    snapshot[0]["online"] = False
    assert monitor.records["127.0.0.1:8080"]["online"] is True
    assert monitor.snapshot(limit=0) == []
