#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Recurring proxy monitoring state machine.

The rules implemented here are the ones documented in docs/ROADMAP.md and
docs/RELEASE_READINESS.md:

  * A target is only marked **offline** when it was actually tested in the
    current round (TCP scan reached it and the proxy check failed, or its port
    was closed during a fully completed round).
  * A target that was **not** tested in a round (aborted round, scan stopped,
    concurrency/tracking caps, or a port range that the scan has not reached) is
    reported as ``checked=False`` and keeps its previous state. It is never
    counted as a failure.
  * Every state change increments the counters at most once per round, so
    uptime percentages cannot be double-counted.

The class is deliberately dependency-free and synchronous so it can be unit
tested without sockets or an event loop.
"""

from __future__ import annotations

from typing import Dict, List, Optional, Tuple

STABLE = "stable"
FLAPPING = "flapping"

DEFAULT_MAX_TRACKED = 5000
DEFAULT_HISTORY_LEN = 12


class ProxyMonitor:
    """Tracks proxy stability across scan rounds."""

    def __init__(
        self,
        max_tracked: int = DEFAULT_MAX_TRACKED,
        history_len: int = DEFAULT_HISTORY_LEN,
    ) -> None:
        self.records: Dict[str, dict] = {}
        self.max_tracked = max(1, int(max_tracked))
        self.history_len = max(1, int(history_len))
        self.round_num = 0
        self.capacity_reached = False
        self._checked: set = set()
        self._scanned: set = set()

    # -- round lifecycle -----------------------------------------------------
    def begin_round(self, round_num: int) -> None:
        self.round_num = int(round_num)
        self._checked = set()
        self._scanned = set()

    def note_scanned(self, key: str) -> None:
        """Records that the TCP layer reached ``key`` in the current round."""
        if key in self.records:
            self._scanned.add(key)

    # -- queries -------------------------------------------------------------
    def is_tracked(self, key: str) -> bool:
        return key in self.records

    def preferred_proto(self, key: str) -> Optional[str]:
        rec = self.records.get(key)
        return rec["type"] if rec else None

    def stats(self) -> dict:
        online = sum(1 for r in self.records.values() if r["online"])
        flapping = sum(1 for r in self.records.values() if r["stability"] == FLAPPING)
        return {
            "tracked": len(self.records),
            "online": online,
            "flapping": flapping,
        }

    def snapshot(self, limit: Optional[int] = None) -> List[dict]:
        values = list(self.records.values())
        if limit is not None and limit >= 0:
            values = values[-limit:] if limit else []
        return [_public(r) for r in values]

    # -- state changes -------------------------------------------------------
    def record_up(self, key: str, entry: dict) -> Tuple[Optional[dict], bool]:
        """
        Records a successful proxy verification.

        Returns ``(public_record, is_new)``. ``public_record`` is ``None`` when
        the tracking cap is reached and the key is not already tracked.
        """
        self._checked.add(key)
        rec = self.records.get(key)

        if rec is None:
            if len(self.records) >= self.max_tracked:
                self.capacity_reached = True
                return None, False
            rec = {
                "proxy": entry.get("proxy", key),
                "ip": entry.get("ip", ""),
                "port": entry.get("port", 0),
                "type": entry.get("type", ""),
                "exit_ip": entry.get("exit_ip", ""),
                "avg": entry.get("avg", 0),
                "tcp_ms": entry.get("tcp_ms", 0),
                "method": entry.get("method", ""),
                "timestamp": entry.get("timestamp", ""),
                "online": True,
                "checked": True,
                "checks_total": 1,
                "checks_up": 1,
                "checks_down": 0,
                "flaps": 0,
                "uptime_pct": 100.0,
                "stability": STABLE,
                "history": [True],
                "first_seen_round": self.round_num,
                "last_checked_round": self.round_num,
            }
            self.records[key] = rec
            return _public(rec), True

        was_online = bool(rec["online"])
        rec.update(
            {
                "proxy": entry.get("proxy", rec["proxy"]),
                "ip": entry.get("ip", rec["ip"]),
                "port": entry.get("port", rec["port"]),
                "type": entry.get("type", rec["type"]),
                "exit_ip": entry.get("exit_ip", rec["exit_ip"]),
                "avg": entry.get("avg", rec["avg"]),
                "tcp_ms": entry.get("tcp_ms", rec.get("tcp_ms", 0)),
                "method": entry.get("method", rec.get("method", "")),
                "timestamp": entry.get("timestamp", rec.get("timestamp", "")),
                "online": True,
                "checked": True,
            }
        )
        rec["checks_total"] += 1
        rec["checks_up"] += 1
        if not was_online:
            rec["flaps"] += 1
        rec["last_checked_round"] = self.round_num
        rec["history"] = (rec["history"] + [True])[-self.history_len :]
        rec["uptime_pct"] = round(rec["checks_up"] / rec["checks_total"] * 100, 1)
        rec["stability"] = FLAPPING if rec["checks_down"] > 0 else STABLE
        return _public(rec), False

    def record_down(self, key: str) -> Optional[dict]:
        """Records a tested-and-failed proxy. Unknown keys are ignored."""
        rec = self.records.get(key)
        if rec is None:
            return None
        self._checked.add(key)

        was_online = bool(rec["online"])
        if was_online:
            rec["flaps"] += 1
        rec["checks_total"] += 1
        rec["checks_down"] += 1
        rec["online"] = False
        rec["checked"] = True
        rec["last_checked_round"] = self.round_num
        rec["history"] = (rec["history"] + [False])[-self.history_len :]
        rec["uptime_pct"] = round(rec["checks_up"] / rec["checks_total"] * 100, 1)
        rec["stability"] = FLAPPING
        return _public(rec)

    def finish_round(self, round_complete: bool) -> List[dict]:
        """
        Closes the current round.

        ``round_complete`` must be True only when every planned target of the
        round was actually scanned and no stop was requested. When it is False,
        no record is touched beyond clearing its ``checked`` flag.
        """
        changed: List[dict] = []
        for key, rec in self.records.items():
            if key in self._checked:
                rec["checked"] = True
                continue
            if round_complete and key in self._scanned:
                updated = self.record_down(key)
                if updated is not None:
                    changed.append(updated)
                continue
            # Not tested this round: keep the last known state, flag it as stale.
            rec["checked"] = False
            changed.append(_public(rec))
        return changed


def _public(rec: dict) -> dict:
    """Returns a copy that callers may serialise or mutate safely."""
    out = dict(rec)
    out["history"] = list(rec.get("history", []))
    return out


__all__ = ["ProxyMonitor", "STABLE", "FLAPPING"]
