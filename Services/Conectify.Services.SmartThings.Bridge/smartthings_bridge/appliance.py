"""Per-appliance supervision: one persistent DTLS-CoAP session per air
conditioner, kept alive and reconnected. Device state is pushed out through the
`publish_state`/`publish_availability` callbacks (the HTTP layer's registry),
commands arrive via `enqueue_command`, and the worker's own connection status is
read back with `snapshot()` for the service UI.

Only the documented smartthings-local surface is used: DtlsCoapSession plus
FragmentingCertificateAuth (the fragmenting engine offers the
max_fragment_length extension some boards need to complete the handshake), and
the discovery helpers discover_ocf_secure_ports / probe_dtls_ports to find the
secure port rather than making the user read it off the device. A small
self-managed resource cache and a plain poll interval are used instead of the
library's internal StateCache/PollScheduler so this stays on the public API;
OBSERVE notifications refresh the cache opportunistically between polls.
"""
from __future__ import annotations

import logging
import queue
import threading
import time
from typing import Any, Callable, Optional

import cbor2
from smartthings_local.protocol.auth import FragmentingCertificateAuth
from smartthings_local.protocol.dtls_probe import probe_dtls_ports
from smartthings_local.protocol.dtls_session import DtlsCoapSession
from smartthings_local.protocol.ocf_discovery import discover_ocf_secure_ports

from . import aircon
from .store import Appliance

log = logging.getLogger(__name__)

_RECONNECT_MIN_S = 2.0
_RECONNECT_MAX_S = 30.0
_PING_INTERVAL_S = 20.0

# The SmartThings secure DTLS port is not fixed. These are the values seen in
# the wild (5684 is the OCF default; Samsung RACs land in the 49152-49160
# ephemeral band) and are only a fallback when the device's own OCF directory
# cannot be reached to advertise the real one.
_FALLBACK_PORTS: tuple[int, ...] = (5684, *range(49152, 49161))


def _segs(href: str) -> list[str]:
    return [p for p in href.split("/") if p]


def _ok(code: Any) -> bool:
    """True for a CoAP 2.xx success, whether `code` is a string ('2.05') or an
    encoded integer (class = code >> 5)."""
    s = str(code)
    if s.startswith("2."):
        return True
    try:
        return (int(code) >> 5) == 2
    except (TypeError, ValueError):
        return False


class ApplianceWorker:
    """Supervises one appliance on its own thread."""

    def __init__(
        self,
        appliance: Appliance,
        cfg,
        publish_state: Callable[[str, dict], None],
        publish_availability: Callable[[str, bool], None],
    ) -> None:
        self._app = appliance
        self._cfg = cfg
        self._publish_state = publish_state
        self._publish_availability = publish_availability

        self._stop = threading.Event()
        self._thread = threading.Thread(
            target=self._run, name=f"ac-{appliance.id[:8]}", daemon=True
        )
        self._commands: "queue.Queue[tuple[str, str]]" = queue.Queue()

        self._lock = threading.Lock()
        self._resources: dict[str, dict] = {}
        self._last_published: Optional[dict] = None
        self._di: Optional[str] = None
        self._name: str = appliance.name
        self._session: Optional[DtlsCoapSession] = None
        # Learned at runtime; cached so a reconnect re-dials the last good port
        # before re-running discovery.
        self._port: Optional[int] = None
        self._status: str = "starting"

    # -- identity -----------------------------------------------------------
    @property
    def id(self) -> str:
        return self._app.id

    @property
    def di(self) -> Optional[str]:
        return self._di

    def snapshot(self) -> dict:
        """UI-facing view of this worker: who it is and whether it is talking to
        the unit. Keyed by the user-facing appliance id, not the OCF di."""
        with self._lock:
            return {
                "id": self._app.id,
                "ip": self._app.ip,
                "name": self._name,
                "di": self._di,
                "port": self._port,
                "online": self._status == "online",
                "status": self._status,
            }

    def _set_status(self, status: str) -> None:
        with self._lock:
            self._status = status

    # -- lifecycle ----------------------------------------------------------
    def start(self) -> None:
        self._thread.start()

    def stop(self) -> None:
        self._stop.set()
        self._commands.put(("", ""))  # unblock the queue wait

    def join(self, timeout: Optional[float] = None) -> None:
        self._thread.join(timeout)

    def enqueue_command(self, suffix: str, payload: str) -> None:
        self._commands.put((suffix, payload))

    # -- run loop -----------------------------------------------------------
    def _run(self) -> None:
        backoff = _RECONNECT_MIN_S
        while not self._stop.is_set():
            try:
                self._serve_once()
                backoff = _RECONNECT_MIN_S
            except Exception as ex:  # noqa: BLE001 - supervision boundary
                log.warning("appliance %s (%s): session error: %s", self._app.id[:8], self._app.ip, ex)
                self._set_status(f"error: {ex}")
            finally:
                if self._di:
                    self._publish_availability(self._di, False)
            if self._stop.is_set():
                break
            if self._status == "online":
                self._set_status("disconnected")
            self._stop.wait(backoff)
            backoff = min(backoff * 2, _RECONNECT_MAX_S)
        self._set_status("stopped")

    def _discover_port(self) -> int:
        """Find the appliance's secure DTLS port. The device's own OCF directory
        is the source of truth; a concurrent liveness probe is the fallback when
        that directory does not answer (firewall, lost multicast). The last good
        port is tried first on a reconnect."""
        cached = self._port
        # 1. Ask the device which secure port(s) it advertises.
        try:
            res = discover_ocf_secure_ports(self._app.ip, timeout=4.0, retries=1)
            if res.found:
                advertised = res.ports[0]
                log.info("appliance %s: discovered secure port %d", self._app.id[:8], advertised)
                return advertised
        except Exception as ex:  # noqa: BLE001
            log.debug("appliance %s: secure-port discovery failed: %s", self._app.id[:8], ex)
        # 2. Directory silent: prove a live port by probing the known candidates.
        candidates = [p for p in (cached, *_FALLBACK_PORTS) if p]
        try:
            probe = probe_dtls_ports(self._app.ip, candidates, preferred_port=cached, timeout=2.0)
            if probe.selected_port:
                log.info("appliance %s: probe selected port %d", self._app.id[:8], probe.selected_port)
                return probe.selected_port
        except Exception as ex:  # noqa: BLE001
            log.debug("appliance %s: port probe failed: %s", self._app.id[:8], ex)
        # 3. Nothing conclusive: reuse the last good port, else the OCF default.
        return cached or _FALLBACK_PORTS[0]

    def _serve_once(self) -> None:
        self._set_status("discovering")
        port = self._discover_port()

        auth = FragmentingCertificateAuth.from_files(
            self._cfg.cert_path,
            self._cfg.key_path,
            max_fragment_length=self._cfg.max_fragment_length,
        )
        session = DtlsCoapSession(
            self._app.ip,
            port,
            auth=auth,
            on_notification=self._on_notification,
        )
        self._session = session
        self._set_status("connecting")
        log.info("appliance %s: connecting to %s:%s", self._app.id[:8], self._app.ip, port)
        session.connect(timeout=20.0)
        session.start_reader()
        # Handshake completed: remember the port that worked.
        self._port = port
        try:
            self._seed(session)
            for href in aircon.OBSERVE_HREFS:
                try:
                    session.subscribe(_segs(href))
                except Exception as ex:  # noqa: BLE001
                    log.debug("appliance %s: subscribe %s failed: %s", self._app.id[:8], href, ex)
            self._poll(session)
            self._set_status("online")
            self._publish()

            last_poll = time.monotonic()
            last_ping = last_poll
            while not self._stop.is_set():
                try:
                    suffix, payload = self._commands.get(timeout=1.0)
                    if suffix:
                        self._handle_command(session, suffix, payload)
                except queue.Empty:
                    pass

                now = time.monotonic()
                if now - last_poll >= self._cfg.poll_interval_s:
                    self._poll(session)
                    self._publish()
                    last_poll = now
                if now - last_ping >= _PING_INTERVAL_S:
                    session.ping()
                    last_ping = now
        finally:
            self._session = None
            try:
                session.close()
            except Exception:  # noqa: BLE001
                pass

    # -- device I/O ---------------------------------------------------------
    def _seed(self, session: DtlsCoapSession) -> None:
        if not self._di:
            code, payload = session.get(["oic", "d"])
            if _ok(code) and payload:
                rep = cbor2.loads(payload)
                self._di = str(rep.get("di") or "").strip() or None
                name = rep.get("n")
                # Prefer the device's own name when the user left the default
                # (the store seeds the name to the IP when none was given).
                if name and self._name == self._app.ip:
                    self._name = str(name)
        if not self._di:
            raise RuntimeError("could not read device id (di) from /oic/d")

    def _poll(self, session: DtlsCoapSession) -> None:
        for href in aircon.POLL_HREFS:
            try:
                code, payload = session.get(_segs(href))
            except Exception as ex:  # noqa: BLE001 - one resource must not stop the rest
                log.debug("appliance %s: GET %s failed: %s", self._app.id[:8], href, ex)
                continue
            if _ok(code) and payload:
                try:
                    self._store(href, cbor2.loads(payload))
                except Exception as ex:  # noqa: BLE001
                    log.debug("appliance %s: decode %s failed: %s", self._app.id[:8], href, ex)

    def _on_notification(self, href: str, payload_bytes: bytes) -> None:
        # Called from the session's reader thread when the unit pushes OBSERVE.
        if not payload_bytes:
            return
        try:
            rep = cbor2.loads(payload_bytes)
        except Exception:  # noqa: BLE001
            return
        self._store(href, rep)
        self._publish()

    def _store(self, href: str, rep: dict) -> None:
        if not isinstance(rep, dict):
            return
        with self._lock:
            self._resources[href] = rep

    def _handle_command(self, session: DtlsCoapSession, suffix: str, payload: str) -> None:
        handler = aircon.COMMAND_HANDLERS.get(suffix)
        if handler is None:
            log.warning("appliance %s: unknown command '%s'", self._app.id[:8], suffix)
            return
        with self._lock:
            snapshot = dict(self._resources)
        result = handler(payload, snapshot)
        if result is None:
            log.warning("appliance %s: command '%s' rejected payload '%s'", self._app.id[:8], suffix, payload)
            return
        href, body = result
        try:
            code, _ = session.post(_segs(href), cbor2.dumps(body))
        except Exception as ex:  # noqa: BLE001
            log.warning("appliance %s: POST %s failed: %s", self._app.id[:8], href, ex)
            return
        if not _ok(code):
            log.warning("appliance %s: %s refused %s (%s)", self._app.id[:8], href, body, code)
            return
        log.info("appliance %s: %s <- %s", self._app.id[:8], suffix, payload)
        # Re-read shortly; the unit can revert a write it does not accept, and a
        # too-soon read is itself what triggers that revert, so defer a little.
        time.sleep(1.0)
        try:
            code, resp = session.get(_segs(href))
            if _ok(code) and resp:
                self._store(href, cbor2.loads(resp))
        except Exception:  # noqa: BLE001
            pass
        self._publish()

    # -- publish ------------------------------------------------------------
    def _publish(self) -> None:
        if not self._di:
            return
        with self._lock:
            snapshot = dict(self._resources)
        if not aircon.is_air_conditioner(snapshot):
            return
        state = aircon.flatten(snapshot, di=self._di, name=self._name, online=True)
        if state == self._last_published:
            return
        self._last_published = state
        self._publish_availability(self._di, True)
        self._publish_state(self._di, state)
