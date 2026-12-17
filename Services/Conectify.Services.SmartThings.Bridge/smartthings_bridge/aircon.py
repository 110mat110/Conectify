"""Samsung air-conditioner OCF resource mapping.

Pure functions that turn a snapshot of OCF resources (href -> representation,
as read over the local CoAP-DTLS session) into a flat state dict, and that turn
a command into the (path_segments, body) to POST back.

The resource layout, the field names and the write shapes were taken from the
`localthings` Home Assistant integration's air-conditioner support (MIT); see
NOTICE. Representative live reps (from that project's test fixtures) for a
WindFree/RAC unit:

    /power/vs/0        {"x.com.samsung.da.power": "On", ...}
    /mode/vs/0         {"x.com.samsung.da.modes": ["Cool"],
                        "x.com.samsung.da.supportedModes": ["Auto","Cool","Dry","Heat","Wind"], ...}
    /temperatures/vs/0 {"x.com.samsung.da.items": [{"x.com.samsung.da.id":"0",
                        "x.com.samsung.da.current":"27.5","x.com.samsung.da.desired":"27.0",
                        "x.com.samsung.da.minimum":"18","x.com.samsung.da.maximum":"30",
                        "x.com.samsung.da.increment":"0.5","x.com.samsung.da.unit":"Celsius"}]}
    /temperature/current/0   {"temperature": 25.0, "range": [18.0,30.0], "units": "C"}  (OCF pair, some boards)
    /temperature/desired/0   {"temperature": 26.0, "range": [18.0,30.0], "units": "C"}
    /humidity/vs/0     {"x.com.samsung.da.humidity": "50", ...}
    /wind/strength/vs/0 {"x.com.samsung.da.modes":"0",
                         "x.com.samsung.da.supportedModes":["1","2","3","4","0"],
                         "x.com.samsung.da.modesName":["Low","Mid","High","Turbo","Auto"], ...}
    /wind/direction/vs/0 {"x.com.samsung.da.modes":"Fix",
                          "x.com.samsung.da.supportedModes":["Left_And_Right","All"], ...}

Boards differ in which of these they carry, so every read falls back. None of
this can be confirmed without the physical unit; treat the mappings as the
starting point to calibrate against your own air conditioner.
"""
from __future__ import annotations

from typing import Any, Optional

# --- resource hrefs --------------------------------------------------------
HREF_POWER = "/power/vs/0"
HREF_POWER_OCF = "/power/0"
HREF_MODE = "/mode/vs/0"
HREF_TEMP_CURRENT_OCF = "/temperature/current/0"
HREF_TEMP_DESIRED_OCF = "/temperature/desired/0"
HREF_TEMPS_VS = "/temperatures/vs/0"
HREF_HUMIDITY = "/humidity/vs/0"
HREF_WIND_STRENGTH = "/wind/strength/vs/0"
HREF_WIND_DIRECTION = "/wind/direction/vs/0"

# Resources worth OBSERVE-ing / polling for a climate unit. Only vendor
# `/x/vs/0` resources push OBSERVE notifications; the OCF `/x/0` twins are
# read-only mirrors, so they stay on the poll list, not the observe list.
OBSERVE_HREFS = [
    HREF_POWER,
    HREF_MODE,
    HREF_TEMPS_VS,
    HREF_HUMIDITY,
    HREF_WIND_STRENGTH,
    HREF_WIND_DIRECTION,
]
# The OCF twins (/power/0, /temperature/{current,desired}/0) are NOT polled: on the TP1X_RAC
# family (confirmed on AR60F09C1AWNEU) they time out, and the vendor /x/vs/0 resources carry the
# same state on every family seen. flatten() still prefers an OCF reading if one is in the snapshot.
POLL_HREFS = list(OBSERVE_HREFS)

# --- device mode <-> normalized hvac mode ----------------------------------
# Normalized to the vocabulary Conectify / Home Assistant use: off, cool, heat,
# auto, dry, fan_only.
_DEVICE_TO_HVAC = {
    "CoolClean": "cool",
    "DryClean": "dry",
    "Cool": "cool",
    "Dry": "dry",
    "IndoorDehumidification": "dry",
    "Heat": "heat",
    "Auto": "auto",
    "AIComfort": "auto",
    "Fan": "fan_only",
    "Wind": "fan_only",
    "Purification": "fan_only",
    "Ventilation": "fan_only",
    "SmartVentilation": "fan_only",
}
# Reverse: pick the write-side device code for an hvac mode. The live scan in
# command_set_hvac_mode prefers a code the unit actually advertises; this is
# only the fallback for a unit that reports no supportedModes.
_HVAC_TO_DEVICE = {
    "cool": "Cool",
    "heat": "Heat",
    "auto": "Auto",
    "dry": "Dry",
    "fan_only": "Wind",
}

# --- swing direction <-> normalized swing ----------------------------------
_DEVICE_TO_SWING = {
    "Fix": "off",
    "All": "both",
    "Up_And_Low": "vertical",
    "Left_And_Right": "horizontal",
}
_SWING_TO_DEVICE = {v: k for k, v in _DEVICE_TO_SWING.items()}


def _num(v: Any) -> Optional[float]:
    try:
        return float(v)
    except (TypeError, ValueError):
        return None


def _first(v: Any) -> Any:
    if isinstance(v, (list, tuple)):
        return v[0] if v else None
    return v


def _dedup(items) -> list:
    """Order-preserving de-duplication (a device code can map onto a label that
    the list already carries, e.g. Fix -> 'off' beside the prepended 'off')."""
    seen, out = set(), []
    for x in items:
        if x not in seen:
            seen.add(x)
            out.append(x)
    return out


def _normalize_unit(raw: Any) -> str:
    s = str(raw or "").strip().lower()
    if s in ("f", "fahrenheit", "°f"):
        return "F"
    return "C"


def _temps_vs_item(rep: dict) -> dict:
    items = (rep or {}).get("x.com.samsung.da.items")
    if isinstance(items, (list, tuple)) and items and isinstance(items[0], dict):
        return items[0]
    return {}


# --- reads -----------------------------------------------------------------
def is_air_conditioner(resources: dict) -> bool:
    """A climate unit if it carries a mode resource and either a vendor or OCF
    temperature resource. Cheap gate so the bridge can refuse a non-Aom device
    with a clear message rather than publishing nonsense."""
    return HREF_MODE in resources and (
        HREF_TEMPS_VS in resources or HREF_TEMP_CURRENT_OCF in resources
    )


def _power_on(resources: dict) -> Optional[bool]:
    rep = resources.get(HREF_POWER) or {}
    power = rep.get("x.com.samsung.da.power")
    if power is not None:
        return str(power).lower() == "on"
    ocf = resources.get(HREF_POWER_OCF)
    if isinstance(ocf, dict) and "value" in ocf:
        return bool(ocf["value"])
    return None


def _ocf_temp_authoritative(resources: dict) -> bool:
    # When the OCF current/desired pair is present it is the authoritative
    # channel; boards without it use the vendor /temperatures/vs/0 only.
    return bool(resources.get(HREF_TEMP_CURRENT_OCF))


def _fan_name_maps(rep: dict):
    """(code -> label, label -> code) from the device's own parallel
    supportedModes / modesName arrays, lowercased."""
    codes = rep.get("x.com.samsung.da.supportedModes") or []
    names = rep.get("x.com.samsung.da.modesName") or []
    code_to_label, label_to_code = {}, {}
    for code, name in zip(codes, names):
        label = str(name).lower()
        code_to_label[str(code)] = label
        label_to_code[label] = str(code)
    return code_to_label, label_to_code


def flatten(resources: dict, *, di: str, name: str, online: bool) -> dict:
    """OCF resource snapshot -> flat state dict served over the HTTP API."""
    state: dict[str, Any] = {"di": di, "name": name, "online": online}

    on = _power_on(resources)
    state["power"] = None if on is None else ("on" if on else "off")

    mode_rep = resources.get(HREF_MODE) or {}
    device_mode = _first(mode_rep.get("x.com.samsung.da.modes"))
    supported_modes = mode_rep.get("x.com.samsung.da.supportedModes") or []
    if on is False:
        state["hvac_mode"] = "off"
    elif device_mode is not None:
        state["hvac_mode"] = _DEVICE_TO_HVAC.get(device_mode, "auto")
    else:
        state["hvac_mode"] = None
    ha_modes = {_DEVICE_TO_HVAC[m] for m in supported_modes if m in _DEVICE_TO_HVAC}
    state["supported_modes"] = ["off"] + sorted(ha_modes)

    # temperatures
    item = _temps_vs_item(resources.get(HREF_TEMPS_VS) or {})
    if _ocf_temp_authoritative(resources):
        cur = resources.get(HREF_TEMP_CURRENT_OCF) or {}
        des = resources.get(HREF_TEMP_DESIRED_OCF) or {}
        state["current_temperature"] = _num(cur.get("temperature"))
        state["target_temperature"] = _num(des.get("temperature"))
        rng = des.get("range") or cur.get("range")
        if isinstance(rng, (list, tuple)) and len(rng) == 2:
            state["min_temperature"], state["max_temperature"] = _num(rng[0]), _num(rng[1])
        state["temperature_unit"] = _normalize_unit(des.get("units") or cur.get("units"))
    else:
        state["current_temperature"] = _num(item.get("x.com.samsung.da.current"))
        state["target_temperature"] = _num(item.get("x.com.samsung.da.desired"))
        state["min_temperature"] = _num(item.get("x.com.samsung.da.minimum"))
        state["max_temperature"] = _num(item.get("x.com.samsung.da.maximum"))
        state["temperature_unit"] = _normalize_unit(item.get("x.com.samsung.da.unit"))
    step = item.get("x.com.samsung.da.increment")
    if step is None:
        step = (resources.get("/temperature/control/vs/0") or {}).get("x.com.samsung.da.increment")
    state["temperature_step"] = _num(step) or 1.0

    hum = _num((resources.get(HREF_HUMIDITY) or {}).get("x.com.samsung.da.humidity"))
    # Many RAC units (AR60F09C1AWNEU among them) carry the resource but no real sensor and report a
    # constant 0; treat 0 as "no reading" so a dead humidity sensor is not registered in Conectify.
    state["humidity"] = hum if (hum is not None and hum > 0) else None

    wind = resources.get(HREF_WIND_STRENGTH) or {}
    code_to_label, _ = _fan_name_maps(wind)
    cur_fan = _first(wind.get("x.com.samsung.da.modes"))
    if cur_fan is not None:
        state["fan_mode"] = code_to_label.get(str(cur_fan))
    state["supported_fan_modes"] = _dedup(
        code_to_label[str(c)]
        for c in (wind.get("x.com.samsung.da.supportedModes") or [])
        if str(c) in code_to_label
    )

    swing = resources.get(HREF_WIND_DIRECTION) or {}
    cur_swing = _first(swing.get("x.com.samsung.da.modes"))
    if cur_swing is not None:
        state["swing_mode"] = _DEVICE_TO_SWING.get(cur_swing, "off")
    state["supported_swing_modes"] = _dedup(
        ["off"] + [
            _DEVICE_TO_SWING[s]
            for s in (swing.get("x.com.samsung.da.supportedModes") or [])
            if s in _DEVICE_TO_SWING
        ]
    )
    return state


# --- writes ----------------------------------------------------------------
# Each handler returns (path_segments, body_dict) for a single POST, or None to
# reject the command. Handlers get a snapshot of the current resources so they
# can read the unit's own supported codes before choosing one.
def _quantize(value: float, step: float) -> float:
    if not step or step <= 0:
        return round(value)
    return round(value / step) * step


def command_power(payload: str, resources: dict):
    on = str(payload).strip().lower() in ("on", "1", "true", "heat", "cool", "auto", "dry", "fan_only")
    return HREF_POWER, {"x.com.samsung.da.power": "On" if on else "Off"}


def command_hvac_mode(payload: str, resources: dict):
    ha = str(payload).strip().lower()
    if ha == "off":
        return HREF_POWER, {"x.com.samsung.da.power": "Off"}
    mode_rep = resources.get(HREF_MODE) or {}
    supported = mode_rep.get("x.com.samsung.da.supportedModes") or []
    # Prefer a code the unit actually advertises for this hvac mode.
    device = next((c for c in supported if _DEVICE_TO_HVAC.get(c) == ha), None)
    if device is None:
        device = _HVAC_TO_DEVICE.get(ha)
    if device is None:
        return None
    return HREF_MODE, {"x.com.samsung.da.modes": [device]}


def command_target_temperature(payload: str, resources: dict):
    value = _num(payload)
    if value is None:
        return None
    item = _temps_vs_item(resources.get(HREF_TEMPS_VS) or {})
    step = _num(item.get("x.com.samsung.da.increment")) or 1.0
    q = _quantize(value, step)
    if _ocf_temp_authoritative(resources):
        return HREF_TEMP_DESIRED_OCF, {"temperature": q}
    return HREF_TEMPS_VS, {
        "x.com.samsung.da.items": [
            {"x.com.samsung.da.id": "0", "x.com.samsung.da.desired": _fmt_temp(q)}
        ]
    }


def _fmt_temp(q: float) -> str:
    # Vendor resource carries the setpoint as a string; integers without a
    # trailing .0 to match what the unit publishes ("27.0" vs "27").
    return str(int(q)) if float(q).is_integer() else str(q)


def command_fan_mode(payload: str, resources: dict):
    label = str(payload).strip().lower()
    wind = resources.get(HREF_WIND_STRENGTH) or {}
    _, label_to_code = _fan_name_maps(wind)
    code = label_to_code.get(label)
    if code is None:
        return None
    return HREF_WIND_STRENGTH, {"x.com.samsung.da.modes": code}


def command_swing_mode(payload: str, resources: dict):
    code = _SWING_TO_DEVICE.get(str(payload).strip().lower())
    if code is None:
        return None
    return HREF_WIND_DIRECTION, {"x.com.samsung.da.modes": code}


COMMAND_HANDLERS = {
    "power": command_power,
    "hvac_mode": command_hvac_mode,
    "target_temperature": command_target_temperature,
    "fan_mode": command_fan_mode,
    "swing_mode": command_swing_mode,
}
