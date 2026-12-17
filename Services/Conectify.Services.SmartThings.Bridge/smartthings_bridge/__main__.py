"""Entry point: a small local HTTP API in front of one ApplianceWorker per air
conditioner. The Conectify C# `SmartThings` service polls it and posts commands,
exactly where it used to call the Samsung cloud. The appliance list is managed
at runtime from the service UI and persisted by the bridge, so nothing about
the air conditioners lives in the container's environment.

HTTP contract (all JSON; bind = HTTP_HOST:HTTP_PORT):

  GET    /health                      -> 200 {"status":"ok"}

  Appliance management (UI; keyed by the bridge's own stable appliance id):
  GET    /appliances                  -> 200 [ <appliance>, ... ]
  POST   /appliances                  -> 201 <appliance>   body {"ip","name"?}
  DELETE /appliances/<id>             -> 204 | 404

  Device data & control (keyed by the OCF device id `di`, a uuid stable across
  restarts, so the C# service can map it straight onto a Conectify device id):
  GET    /devices                     -> 200 [ <state>, ... ]
  GET    /devices/<di>                -> 200 <state> | 404
  POST   /devices/<di>/cmd/<name>     -> 202 ; body is the raw command value
                                        <name> in: power | hvac_mode |
                                        target_temperature | fan_mode | swing_mode

<appliance> = {id, ip, name, di, port, online, status}. See README for <state>.
"""
from __future__ import annotations

import json
import logging
import os
import signal
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from . import config
from .appliance import ApplianceWorker
from .store import ApplianceStore

log = logging.getLogger("smartthings_bridge")


class DeviceStates:
    """Thread-safe latest device-state store, keyed by OCF di. The workers write
    it and the HTTP `/devices` handlers read it."""

    def __init__(self) -> None:
        self._lock = threading.Lock()
        self._states: dict[str, dict] = {}

    def set_state(self, di: str, state: dict) -> None:
        with self._lock:
            self._states[di] = state

    def set_online(self, di: str, online: bool) -> None:
        with self._lock:
            st = self._states.get(di)
            if st is not None:
                st["online"] = online
            elif not online:
                self._states[di] = {"di": di, "online": False}

    def drop(self, di: str) -> None:
        with self._lock:
            self._states.pop(di, None)

    def all_states(self) -> list[dict]:
        with self._lock:
            return [dict(s) for s in self._states.values()]

    def state(self, di: str) -> dict | None:
        with self._lock:
            s = self._states.get(di)
            return dict(s) if s is not None else None


class Supervisor:
    """Owns the durable appliance list and one worker per appliance, and keeps
    the two reconciled as the list is edited at runtime."""

    def __init__(self, cfg: config.Config) -> None:
        self._cfg = cfg
        self._store = ApplianceStore(cfg.appliances_file)
        self._states = DeviceStates()
        self._lock = threading.Lock()
        self._workers: dict[str, ApplianceWorker] = {}

    def start(self) -> None:
        for a in self._store.all():
            self._spawn(a)
        log.info("supervisor: %d appliance(s) loaded", len(self._workers))

    def _spawn(self, appliance) -> ApplianceWorker:
        w = ApplianceWorker(appliance, self._cfg, self._states.set_state, self._states.set_online)
        self._workers[appliance.id] = w
        w.start()
        return w

    # -- appliance list (UI) ------------------------------------------------
    def list_appliances(self) -> list[dict]:
        with self._lock:
            return [w.snapshot() for w in self._workers.values()]

    def add_appliance(self, ip: str, name: str) -> dict:
        appliance = self._store.add(ip, name)  # dedups by ip
        with self._lock:
            w = self._workers.get(appliance.id)
            if w is None:
                w = self._spawn(appliance)
            return w.snapshot()

    def remove_appliance(self, appliance_id: str) -> bool:
        removed = self._store.remove(appliance_id)
        with self._lock:
            w = self._workers.pop(appliance_id, None)
        if w is not None:
            di = w.di
            w.stop()
            w.join(timeout=5.0)
            if di:
                self._states.drop(di)
        return removed or w is not None

    # -- device data (C# service) ------------------------------------------
    def device_states(self) -> list[dict]:
        return self._states.all_states()

    def device_state(self, di: str) -> dict | None:
        return self._states.state(di)

    def worker_for_di(self, di: str) -> ApplianceWorker | None:
        with self._lock:
            return next((w for w in self._workers.values() if w.di == di), None)

    def stop(self) -> None:
        with self._lock:
            workers = list(self._workers.values())
            self._workers.clear()
        for w in workers:
            w.stop()
        for w in workers:
            w.join(timeout=5.0)


def _clean_ip(value) -> str | None:
    """Accept a bare host or IP for an appliance. Reject anything with a scheme,
    path, whitespace or control characters so it can't be anything but a host."""
    if not isinstance(value, str):
        return None
    ip = value.strip()
    if not ip or len(ip) > 255:
        return None
    if any(c.isspace() for c in ip) or "/" in ip or "://" in ip:
        return None
    return ip


def _make_handler(sup: Supervisor):
    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, fmt, *args):  # route access logs through logging
            log.debug("http: " + fmt, *args)

        def _send(self, code: int, body: dict | list | None = None) -> None:
            data = b"" if body is None else json.dumps(body, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            if data:
                self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            if data:
                self.wfile.write(data)

        def _read_json(self) -> dict | None:
            length = int(self.headers.get("Content-Length", "0") or "0")
            if length <= 0:
                return None
            raw = self.rfile.read(length)
            try:
                obj = json.loads(raw.decode("utf-8", "replace"))
            except ValueError:
                return None
            return obj if isinstance(obj, dict) else None

        def _parts(self) -> list[str]:
            return [p for p in self.path.split("?")[0].split("/") if p]

        def do_GET(self) -> None:
            parts = self._parts()
            if parts == ["health"]:
                return self._send(200, {"status": "ok"})
            if parts == ["appliances"]:
                return self._send(200, sup.list_appliances())
            if parts == ["devices"]:
                return self._send(200, sup.device_states())
            if len(parts) == 2 and parts[0] == "devices":
                st = sup.device_state(parts[1])
                return self._send(200, st) if st is not None else self._send(404, {"error": "unknown device"})
            self._send(404, {"error": "not found"})

        def do_POST(self) -> None:
            parts = self._parts()
            if parts == ["appliances"]:
                body = self._read_json() or {}
                ip = _clean_ip(body.get("ip"))
                if ip is None:
                    return self._send(400, {"error": "missing or invalid 'ip'"})
                name = body.get("name")
                name = name.strip() if isinstance(name, str) else ""
                return self._send(201, sup.add_appliance(ip, name))
            # /devices/<di>/cmd/<name>
            if len(parts) == 4 and parts[0] == "devices" and parts[2] == "cmd":
                di, name = parts[1], parts[3]
                worker = sup.worker_for_di(di)
                if worker is None:
                    return self._send(404, {"error": "unknown device"})
                length = int(self.headers.get("Content-Length", "0") or "0")
                payload = self.rfile.read(length).decode("utf-8", "replace").strip() if length else ""
                worker.enqueue_command(name, payload)
                return self._send(202, {"status": "accepted"})
            self._send(404, {"error": "not found"})

        def do_DELETE(self) -> None:
            parts = self._parts()
            if len(parts) == 2 and parts[0] == "appliances":
                return self._send(204) if sup.remove_appliance(parts[1]) else self._send(404, {"error": "unknown appliance"})
            self._send(404, {"error": "not found"})

    return Handler


class Bridge:
    def __init__(self, cfg: config.Config) -> None:
        self._cfg = cfg
        self._sup = Supervisor(cfg)
        self._httpd = ThreadingHTTPServer(
            (cfg.http_host, cfg.http_port), _make_handler(self._sup)
        )

    def run(self) -> None:
        self._sup.start()
        log.info("bridge up: HTTP on %s:%s", self._cfg.http_host, self._cfg.http_port)
        try:
            self._httpd.serve_forever(poll_interval=0.5)
        finally:
            self._sup.stop()

    def shutdown(self, *_a) -> None:
        log.info("shutting down")
        threading.Thread(target=self._httpd.shutdown, daemon=True).start()


def main() -> None:
    logging.basicConfig(
        level=os.environ.get("LOG_LEVEL", "INFO").upper(),
        format="%(asctime)s %(levelname)s %(name)s: %(message)s",
    )
    cfg = config.load()
    bridge = Bridge(cfg)
    signal.signal(signal.SIGTERM, bridge.shutdown)
    signal.signal(signal.SIGINT, bridge.shutdown)
    bridge.run()


if __name__ == "__main__":
    main()
