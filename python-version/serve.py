#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Safe launcher for the NETworkManager Pro web dashboard.

The dashboard has no authentication of its own beyond the optional static API
token, so it must not be exposed to untrusted networks by accident. This
launcher therefore:

* binds to 127.0.0.1 by default;
* refuses to bind to a non-loopback address unless ``NETWORKMANAGER_API_TOKEN``
  is set;
* warns that the built-in server speaks plain HTTP, so a token alone is not
  enough for an untrusted network (put a TLS-terminating reverse proxy in
  front, or use an SSH tunnel).

Usage:
    python serve.py [--host 127.0.0.1] [--port 8000] [--reload]
"""

from __future__ import annotations

import argparse
import ipaddress
import os
import sys
from typing import Optional


def is_loopback(host: str) -> bool:
    if host in ("localhost", ""):
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def parse_args(argv: Optional[list] = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Run the NETworkManager Pro dashboard")
    parser.add_argument(
        "--host",
        default=os.environ.get("NETWORKMANAGER_HOST", "127.0.0.1"),
        help="Bind address (default: 127.0.0.1)",
    )
    parser.add_argument(
        "--port",
        type=int,
        default=int(os.environ.get("NETWORKMANAGER_PORT", "8000")),
        help="Bind port (default: 8000)",
    )
    parser.add_argument("--reload", action="store_true", help="Reload on source changes")
    return parser.parse_args(argv)


def main(argv: Optional[list] = None) -> int:
    args = parse_args(argv)
    token = os.environ.get("NETWORKMANAGER_API_TOKEN", "").strip()

    if not is_loopback(args.host):
        if not token:
            print(
                "Refusing to bind to a non-loopback address without authentication.\n"
                "Set NETWORKMANAGER_API_TOKEN and pass it as the X-API-Token header\n"
                "(or ?token= for the WebSocket), or keep the default 127.0.0.1 bind.",
                file=sys.stderr,
            )
            return 2
        print(
            "WARNING: binding to a non-loopback address over plain HTTP. Anyone who can\n"
            "sniff the connection can read the API token. Terminate TLS in a reverse\n"
            "proxy and restrict access to authorized networks only.",
            file=sys.stderr,
        )

    try:
        import uvicorn
    except ImportError:
        print(
            "uvicorn is not installed. Install the requirements first:\n"
            "    python -m pip install -r requirements.txt",
            file=sys.stderr,
        )
        return 1

    uvicorn.run("main:app", host=args.host, port=args.port, reload=args.reload)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
