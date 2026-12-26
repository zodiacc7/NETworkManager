#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Reproducible micro-benchmarks for the Python scan engine.

Two independent measurements:

1. ``targets``  — how fast (IP, port) combinations can be generated. This is
   pure CPU work and the O(1)-memory property of the lazy generator means the
   process RSS must not grow with the target count.
2. ``loopback`` — TCP connect throughput against a local listener, which
   isolates the async engine from network latency and packet loss.

No numbers are asserted here: record what your machine reports instead of
copying figures from someone else's run. Usage:

    python benchmarks/bench_target_stream.py --targets 200000
    python benchmarks/bench_target_stream.py --loopback-ports 500
"""

from __future__ import annotations

import argparse
import asyncio
import json
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "python-version"))

from desktop_scanner import (  # noqa: E402
    count_and_validate_targets,
    get_process_ram_mb,
    iter_target_combinations,
    raw_tcp_port_scan,
)


def bench_target_generation(targets: int) -> dict:
    # A /8-ish block with a small port set: the generator must stay lazy.
    rules = [{"target": "10.0.0.0/8", "custom_ports": "80", "label": "bench"}]
    methods: dict = {}
    total = count_and_validate_targets(rules, methods)

    rss_before = get_process_ram_mb()
    started = time.perf_counter()
    produced = 0
    for _ip, _port, _label in iter_target_combinations(rules, methods):
        produced += 1
        if produced >= targets:
            break
    elapsed = time.perf_counter() - started
    rss_after = get_process_ram_mb()

    return {
        "declared_count": total,
        "produced": produced,
        "seconds": round(elapsed, 4),
        "targets_per_second": round(produced / elapsed, 1) if elapsed else None,
        "rss_before_mb": rss_before,
        "rss_after_mb": rss_after,
        "rss_delta_mb": round(rss_after - rss_before, 2),
    }


async def bench_loopback(port_count: int, concurrency: int, timeout: float) -> dict:
    closed_port_holder: list = []

    async def sink(_reader, writer):
        writer.close()

    server = await asyncio.start_server(sink, "127.0.0.1", 0, backlog=1024)
    port = server.sockets[0].getsockname()[1]
    closed_port_holder.append(port)

    semaphore = asyncio.Semaphore(concurrency)
    checks = 0

    async def probe() -> bool:
        nonlocal checks
        async with semaphore:
            result = await raw_tcp_port_scan("127.0.0.1", port, timeout, "bench")
            checks += 1
            return result is not None

    started = time.perf_counter()
    results = await asyncio.gather(*(probe() for _ in range(port_count)))
    elapsed = time.perf_counter() - started
    server.close()
    await server.wait_closed()

    open_count = sum(1 for r in results if r)
    return {
        "probes": port_count,
        "concurrency": concurrency,
        "open": open_count,
        "seconds": round(elapsed, 4),
        "probes_per_second": round(port_count / elapsed, 1) if elapsed else None,
        "rss_mb": get_process_ram_mb(),
    }


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--targets", type=int, default=200_000)
    parser.add_argument("--loopback-ports", type=int, default=500)
    parser.add_argument("--concurrency", type=int, default=128)
    parser.add_argument("--timeout", type=float, default=1.0)
    parser.add_argument("--json", action="store_true", help="Machine-readable output")
    args = parser.parse_args()

    report = {
        "python": sys.version.split()[0],
        "platform": sys.platform,
        "targets": bench_target_generation(args.targets),
        "loopback": asyncio.run(
            bench_loopback(args.loopback_ports, args.concurrency, args.timeout)
        ),
    }

    if args.json:
        print(json.dumps(report, indent=2))
    else:
        print("target generation:", json.dumps(report["targets"], indent=2))
        print("loopback tcp scan:", json.dumps(report["loopback"], indent=2))
        print(
            "\nRecord these values together with your CPU model, OS and Python "
            "version in the pull request description."
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
