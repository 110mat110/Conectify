# Conectify SmartThings service

Controls **Samsung air conditioners locally**, over CoAP-DTLS on the home network. It does not use
the SmartThings cloud and needs no paid API. Each unit shows up in Conectify with these capabilities:

| Capability | In Conectify |
|------------|--------------|
| `current_temperature` | sensor (°C / °F) |
| `hvac_mode` | sensor: `off` / `cool` / `heat` / `auto` / `dry` / `fan_only` |
| `humidity` | sensor (%), only on units that report it |
| `power` | sensor + Binary actuator (on / off) |
| `target_temperature` | sensor + Linear actuator, limited to the unit's own range |

Values reach Conectify as soon as the unit reports a change. Every unit is also re-read every
`PollIntervalSeconds`, and every value is sent again once a minute.

```
AC unit ──CoAP/DTLS (LAN)──▶ SmartThings service (C#) ──websocket──▶ Conectify server
```

## Before it can work

1. **Firmware.** Local control works on Samsung appliances from about 2022 on (Tizen RT 3.x /
   DAWIT 3.0+). Newer *OCF-PKI* units reject the self-signed client certificate, and units from
   before 2016 use a different interface. Tested with an `AR60F09C1AWNEU`
   (WindFree Comfort, `TP1X_DA-AC-RAC-01011`).
2. **A client certificate, minted once.** Use the upstream tool on any machine with Python:
   ```sh
   pip install smartthings-local
   python setup_cert.py            # from https://github.com/QuiteYellow/SmartThings-Local
   ```
   The tool writes `certs/client_fullchain.pem` and `certs/client.key`. Its default (self-signed)
   path does not contact any appliance; see the upstream
   [`docs/certificates.md`](https://github.com/QuiteYellow/SmartThings-Local/blob/main/docs/certificates.md).
   Put both files in `./smartthings-certs` next to `docker-compose.yml`, which mounts them read-only
   at `/config`. Keep a copy: the units authorise this certificate's UUID.

## Adding air conditioners

Open the service UI at its `ExternalAddress` and add each unit by its IPv4 address. Give each unit
a fixed address in the router. The service finds the unit's secure port on its own, reads its
device id and keeps a connection to it. The list is stored in `AppliancesFile`, so keep that file
on a writable volume. Removing a unit closes its connection. Its Conectify device is not removed.

## Configuration

Besides the usual Conectify keys (`DeviceId`, `ExternalAddress`, `ServerUrl`, `ConnectionStrings`):

| Key | Default | |
|-----|---------|-|
| `CertificatePath` | `/config/client_fullchain.pem` | client certificate chain (PEM) |
| `KeyPath` | `/config/client.key` | its private key (PEM, RSA or EC) |
| `AppliancesFile` | `/data/appliances.json` | the units added in the UI |
| `PollIntervalSeconds` | `30` | full re-read of every unit (5 s minimum) |

## How it talks to the units

The service implements the protocol in C#, in [`Local/`](Local/). It uses BouncyCastle for DTLS 1.2
because .NET has no DTLS. These details matter on the hardware:

- **Port.** The secure port is not fixed. The service sends one ClientHello to 5684 and to
  49152–49160, then uses the port the reply comes from.
- **Handshake.** The handshake requires `TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256` on P-256, plus the
  `max_fragment_length` extension (2^10). Without that extension, the larger handshake messages stall.
- **Large reads.** The unit kills the session when a response is larger than about 990 bytes. So
  before each read the service sends a NON GET with Block2 SZX 5. The unit then answers the real GET
  in 512-byte blocks.
- **Pacing.** Requests go out at least 200 ms apart.
- **Writes.** Each write is sent once, never repeated. The state is read back 2 s later, because
  reading it sooner can make the unit undo the write.
- **Updates.** The service registers OBSERVE on the six vendor resources. The unit pushes changes
  only while its cloud link is up, so polling remains the fallback.
- **Keep-alive.** A CoAP ping goes out every 20 s. It keeps the DTLS session open, and the NAT mapping
  too, so pushed changes can get through. After 65 s without any reply, the service reconnects.

## Troubleshooting

The UI shows each unit's status:

- `error: no answer on any secure port`: the unit is unplugged, has another address, or the
  replies are being dropped (see the next item).
- Stuck at `discovering` / `connecting` inside Docker: the host's NAT may be dropping the unit's
  DTLS replies. Run the service with `network_mode: host`; `docker-compose.example.yml` shows how.
- `error: Client certificate not found …`: mount the two certificate files at `/config`.
- `error: …handshake… / unknown_ca`: the unit does not accept this certificate. Check the firmware
  requirement above.
- `unsupported`: the device answered but has no air-conditioner resources.

## Credits

This service builds on [smartthings-local](https://github.com/QuiteYellow/SmartThings-Local) and
[localthings](https://github.com/mbillow/localthings) (both MIT). See [`NOTICE`](NOTICE).
