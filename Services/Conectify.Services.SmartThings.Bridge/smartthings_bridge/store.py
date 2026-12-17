"""Durable list of configured appliances (id, ip, name), persisted as JSON.

This is the bridge's own config, managed at runtime through the HTTP API and
edited from the Conectify SmartThings service UI. Kept on a writable volume so
it survives restarts.
"""
from __future__ import annotations

import json
import os
import tempfile
import threading
import uuid
from dataclasses import asdict, dataclass


@dataclass
class Appliance:
    id: str
    ip: str
    name: str


class ApplianceStore:
    def __init__(self, path: str) -> None:
        self._path = path
        self._lock = threading.Lock()
        self._items: dict[str, Appliance] = {}
        self._load()

    def _load(self) -> None:
        try:
            with open(self._path, encoding="utf-8") as f:
                data = json.load(f)
        except (FileNotFoundError, ValueError, OSError):
            data = []
        for row in data if isinstance(data, list) else []:
            try:
                a = Appliance(id=str(row["id"]), ip=str(row["ip"]), name=str(row.get("name") or row["ip"]))
            except (KeyError, TypeError):
                continue
            self._items[a.id] = a

    def _save_locked(self) -> None:
        os.makedirs(os.path.dirname(self._path) or ".", exist_ok=True)
        # Atomic replace so a crash mid-write can't leave a truncated file.
        fd, tmp = tempfile.mkstemp(dir=os.path.dirname(self._path) or ".", suffix=".tmp")
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as f:
                json.dump([asdict(a) for a in self._items.values()], f, ensure_ascii=False, indent=2)
            os.replace(tmp, self._path)
        except BaseException:
            try:
                os.unlink(tmp)
            except OSError:
                pass
            raise

    def all(self) -> list[Appliance]:
        with self._lock:
            return list(self._items.values())

    def add(self, ip: str, name: str) -> Appliance:
        with self._lock:
            # One entry per IP: re-adding an IP updates its name rather than duplicating.
            existing = next((a for a in self._items.values() if a.ip == ip), None)
            if existing is not None:
                existing.name = name or existing.name
                self._save_locked()
                return existing
            a = Appliance(id=str(uuid.uuid4()), ip=ip, name=name or ip)
            self._items[a.id] = a
            self._save_locked()
            return a

    def remove(self, appliance_id: str) -> bool:
        with self._lock:
            if appliance_id in self._items:
                del self._items[appliance_id]
                self._save_locked()
                return True
            return False
