# Conectify SmartThings local bridge

A sidecar that controls **Samsung air conditioners locally over CoAP-DTLS** and
exposes them over a small local **HTTP** API — **no SmartThings cloud, no paid
API**. The Conectify `SmartThings` service polls this bridge and posts commands
to it instead of calling `api.smartthings.com`.

The hard protocol work (DTLS 1.2 with the `max_fragment_length` extension that
.NET's `SslStream` can't do, CoAP, OCF/CBOR, secure-port discovery, the client
cert) comes from the MIT [`smartthings-local`](https://github.com/QuiteYellow/SmartThings-Local)
package. This bridge only adds the air-conditioner resource mapping (ported
from [`localthings`](https://github.com/mbillow/localthings), MIT — see
[`NOTICE`](NOTICE)) and the HTTP glue.

```
AC unit  ──CoAP/DTLS (LAN)──▶  this bridge (Python)  ──HTTP──▶  SmartThings service (C#)  ──▶ Conectify
```

## ⚠️ Before this can work

1. **Firmware/model gate.** Local control works on Samsung appliances roughly
   2022+ (Tizen RT 3.x / DAWIT 3.0+) using the AC14K_M certificate path. Newer
   *OCF-PKI* units reject the self-signed client cert, and pre-2016 units use a
   different interface. Confirm your units' model codes first. (Verified working
   against a `TP1X_DA-AC-RAC-01011` unit, model `AR60F09C1AWNEU`.)
2. **One-time client certificate.** Mint it with the upstream tool — do **not**
   reimplement it here:
   ```sh
   pip install smartthings-local
   python setup_cert.py                 # from the smartthings-local repo
   ```
   This produces `certs/client_fullchain.pem` + `certs/client.key`. The default
   (self-signed) path touches no appliance; see the upstream
   [`docs/certificates.md`](https://github.com/QuiteYellow/SmartThings-Local/blob/main/docs/certificates.md).
   Mount the two files into the container at `/config`. The unit must have
   authorized this cert's UUID (it is on first local pairing); an unauthorized
   cert gets a DTLS `unknown_ca`/handshake failure.

The secure DTLS port is **found automatically** — the bridge asks each unit's
OCF directory which port it advertises, and falls back to probing the
`49152-49160` band (plus the `5684` OCF default). You never set a port.

## Adding air conditioners

Appliances are **not** configured in `.env`. Add them at runtime, by IP, from
the SmartThings service web UI (served at the service's `ExternalAddress`), or
directly against the bridge:

```sh
curl -X POST http://smartthings-bridge:8080/appliances \
     -H 'Content-Type: application/json' \
     -d '{"ip":"192.168.0.142","name":"Living room AC"}'
```

The bridge assigns a stable id, starts a session to the unit immediately, reads
its OCF device id, and **persists the list** to `APPLIANCES_FILE`
(`/data/appliances.json` by default — keep it on a writable volume). The list is
reconciled on startup, so the units come back after a restart on their own.

## Configure & run

Copy `.env.example` to `.env` (most of it can stay default — it only holds cert
paths and poll/discovery tuning), then run as part of the Conectify
`docker-compose` (service `smartthings-bridge`). Standalone:

```sh
pip install -r requirements.txt
python -m smartthings_bridge        # reads the same env vars
```

## HTTP contract

Bind = `HTTP_HOST:HTTP_PORT` (default `0.0.0.0:8080`).

**Appliance management** — keyed by the bridge's own stable appliance `id`:

| Method / path | Returns / body |
|---------------|----------------|
| `GET /appliances` | `200 [ <appliance>, … ]` |
| `POST /appliances` | body `{"ip":"…","name":"…"?}` → `201 <appliance>` |
| `DELETE /appliances/<id>` | `204` or `404` |

`<appliance>` = `{id, ip, name, di, port, online, status}`, where `status` is one
of `starting` / `discovering` / `connecting` / `online` / `disconnected` /
`error: …`, and `di` / `port` fill in once the unit connects.

**Device data & control** — keyed by the OCF device id `di` (a uuid, stable
across restarts, so the C# service maps it straight onto a Conectify device id):

| Method / path | Returns / body |
|---------------|----------------|
| `GET /health` | `200 {"status":"ok"}` |
| `GET /devices` | `200 [ <state>, … ]` — every connected AC |
| `GET /devices/<di>` | `200 <state>` or `404` |
| `POST /devices/<di>/cmd/power` | body `on` / `off` → `202` |
| `POST /devices/<di>/cmd/hvac_mode` | body `off`/`cool`/`heat`/`auto`/`dry`/`fan_only` |
| `POST /devices/<di>/cmd/target_temperature` | body a number, e.g. `24` |
| `POST /devices/<di>/cmd/fan_mode` | body a label from `supported_fan_modes` |
| `POST /devices/<di>/cmd/swing_mode` | body `off`/`vertical`/`horizontal`/`both` |

Commands are accepted (`202`) and applied asynchronously on the device's
session; the next `GET` reflects the result.

### `state` payload

```json
{
  "di": "uuid…", "name": "Living room AC", "online": true,
  "power": "on",
  "hvac_mode": "cool", "supported_modes": ["off","auto","cool","dry","fan_only","heat"],
  "current_temperature": 27.5, "target_temperature": 24.0,
  "min_temperature": 18.0, "max_temperature": 30.0,
  "temperature_step": 0.5, "temperature_unit": "C",
  "humidity": 50.0,
  "fan_mode": "auto", "supported_fan_modes": ["low","mid","high","turbo","auto"],
  "swing_mode": "off", "supported_swing_modes": ["off","both"]
}
```

A field is `null` / absent when the board doesn't carry that resource.
