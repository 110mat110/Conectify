"""Environment-driven configuration for the bridge.

Appliances are NOT configured here any more: they are managed at runtime through
the HTTP API (`POST`/`DELETE /appliances`), persisted to APPLIANCES_FILE, and
edited from the Conectify SmartThings service UI. This file holds only the
process-wide settings.
"""
from __future__ import annotations

import os
from dataclasses import dataclass


def _get(name: str, default: str = "") -> str:
    return os.environ.get(name, default).strip()


@dataclass(frozen=True)
class Config:
    http_host: str
    http_port: int
    cert_path: str
    key_path: str
    max_fragment_length: int
    poll_interval_s: float
    appliances_file: str


def load() -> Config:
    return Config(
        http_host=_get("HTTP_HOST", "0.0.0.0"),
        http_port=int(_get("HTTP_PORT", "8080") or "8080"),
        cert_path=_get("CERT_PATH", "/config/client_fullchain.pem"),
        key_path=_get("KEY_PATH", "/config/client.key"),
        max_fragment_length=int(_get("MAX_FRAGMENT_LENGTH", "1024") or "1024"),
        poll_interval_s=float(_get("POLL_INTERVAL_S", "30") or "30"),
        # Durable: keep it on a writable volume, separate from the read-only certs.
        appliances_file=_get("APPLIANCES_FILE", "/data/appliances.json"),
    )
