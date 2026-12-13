"""Durable alert state, one private webhook, and dry-run delivery."""

import json
import os
from http.client import HTTPException
import time
import urllib.request
from contextlib import contextmanager
from dataclasses import dataclass, replace
from datetime import datetime, timedelta
from pathlib import Path
from urllib.parse import urlsplit

from pencil2_monitor.evaluate import KNOWN_INCIDENTS, Finding
from pencil2_monitor.probe import RedirectRefused
from pencil2_monitor.timeutil import elapsed, format_utc, parse_utc

_STATE_NAME = "monitor-state.json"
_LOCK_NAME = ".lock"
_STALE_LOCK_SECONDS = 15 * 60
_INCIDENT_FIELDS = {
    "fingerprint",
    "stage",
    "severity",
    "reason",
    "openedAtUtc",
    "lastSentAtUtc",
    "ackedAtUtc",
    "active",
}
_NETWORK = (OSError, HTTPException, RedirectRefused)
RECOVERY_ACTION = "عاد هذا الفحص إلى الوضع السليم."


class StateError(ValueError):
    """The state file cannot be trusted. The message does not quote file contents."""


class LockError(Exception):
    """Another one-shot run still holds the state directory."""


class DeliveryError(Exception):
    """The webhook was not accepted. Dedup is left unchanged for that notice."""


@dataclass
class Incident:
    fingerprint: str
    stage: str
    severity: str
    reason: str
    opened_at: datetime
    last_sent_at: datetime | None
    acked_at: datetime | None
    active: bool


@dataclass
class MonitorState:
    incidents: dict[str, Incident]


@dataclass(frozen=True)
class Notice:
    kind: str
    incident: str
    fingerprint: str
    severity: str
    stage: str
    reason: str
    action: str
    opened_at: datetime
    last_good_external_at: str | None = None
    external_age_hours: float | None = None
    storage_used_percent: float | None = None


@dataclass(frozen=True)
class NoticePlan:
    deliveries: tuple[Notice, ...]
    quiet: tuple[Finding, ...]


def empty_state() -> MonitorState:
    return MonitorState(incidents={})


def state_path(directory: Path, dry_run: bool) -> Path:
    return directory / ("monitor-state.dry-run.json" if dry_run else _STATE_NAME)


def load_state(path: Path) -> MonitorState:
    if not path.exists():
        return empty_state()
    document = _read_state(path)
    raw = document["incidents"]
    if not isinstance(raw, dict):
        raise StateError("unreadable")
    return MonitorState({name: _incident(name, body) for name, body in raw.items()})


def save_state(path: Path, state: MonitorState) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    document = {"version": 1, "incidents": {name: _dump(body) for name, body in state.incidents.items()}}
    temporary = path.with_suffix(".json.tmp")
    temporary.write_text(json.dumps(document, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    os.replace(temporary, path)


def plan_notices(
    state: MonitorState,
    findings: tuple[Finding, ...],
    now: datetime,
    repeat: timedelta,
    unobserved: set[str],
) -> NoticePlan:
    deliveries: list[Notice] = []
    quiet: list[Finding] = []
    seen = set()
    for finding in findings:
        seen.add(finding.incident)
        notice = _notice_for(state.incidents.get(finding.incident), finding, now, repeat)
        if notice is None:
            quiet.append(finding)
        else:
            deliveries.append(notice)
    deliveries.extend(_recoveries(state, seen | unobserved))
    return NoticePlan(tuple(deliveries), tuple(quiet))


def remember(state: MonitorState, finding: Finding) -> None:
    current = state.incidents.get(finding.incident)
    if current is None or not current.active or current.fingerprint != finding.fingerprint:
        return
    current.stage = finding.stage
    current.severity = finding.severity
    current.reason = finding.reason


def close_unannounced(state: MonitorState, active_names: set[str]) -> list[str]:
    closed = []
    for name, current in state.incidents.items():
        if name in active_names or not current.active or current.last_sent_at is not None:
            continue
        current.active = False
        closed.append(name)
    return closed


def hold_open(state: MonitorState, notice: Notice) -> None:
    if notice.kind != "failure":
        return
    current = state.incidents.get(notice.incident)
    if current and current.active and current.fingerprint == notice.fingerprint:
        return
    state.incidents[notice.incident] = _held(notice)


def mark_sent(state: MonitorState, notice: Notice, now: datetime) -> None:
    current = state.incidents[notice.incident]
    current.last_sent_at = now
    current.stage = notice.stage
    if notice.kind == "recovery":
        current.active = False
        return
    current.fingerprint = notice.fingerprint
    current.severity = notice.severity
    current.reason = notice.reason
    current.active = True
    current.acked_at = None


def acknowledge_named(state: MonitorState, names: list[str], now: datetime) -> list[str]:
    for name in names:
        _require_active(state, name)
    for name in names:
        current = state.incidents[name]
        if current.acked_at is None:
            current.acked_at = now
    return list(names)


def acknowledge_all(state: MonitorState, now: datetime) -> list[str]:
    names = [name for name, current in state.incidents.items() if current.active and current.acked_at is None]
    return acknowledge_named(state, names, now)


def decorate(notice: Notice, stamp: str | None, hours: float | None) -> Notice:
    if stamp is None or notice.last_good_external_at is not None:
        return notice
    return replace(notice, last_good_external_at=stamp, external_age_hours=hours)


def build_payload(notice: Notice, measured_at: datetime) -> dict:
    payload = {
        "source": "pencil2-external-monitor",
        "kind": notice.kind,
        "incident": notice.incident,
        "severity": notice.severity,
        "stage": notice.stage,
        "reason": notice.reason,
        "measuredAtUtc": format_utc(measured_at),
        "openedAtUtc": format_utc(notice.opened_at),
        "action": notice.action,
    }
    _put_optional(payload, "lastGoodExternalAtUtc", notice.last_good_external_at)
    _put_optional(payload, "externalAgeHours", notice.external_age_hours)
    _put_optional(payload, "storageUsedPercent", notice.storage_used_percent)
    return payload


def post_webhook(url: str, payload: dict, timeout: float, opener) -> None:
    if urlsplit(url).scheme != "https":
        raise DeliveryError("webhook")
    request = urllib.request.Request(url, data=_body(payload), method="POST", headers=_post_headers())
    try:
        with opener.open(request, timeout=timeout) as response:
            code = response.status
            response.read(1024)
    except _NETWORK:
        raise DeliveryError("webhook") from None
    if code < 200 or code >= 300:
        raise DeliveryError("webhook")


@contextmanager
def exclusive_lock(directory: Path):
    directory.mkdir(parents=True, exist_ok=True)
    descriptor = _acquire(directory / _LOCK_NAME)
    try:
        os.write(descriptor, str(os.getpid()).encode("ascii"))
        yield
    finally:
        os.close(descriptor)
        _release(directory / _LOCK_NAME)


def _notice_for(current: Incident | None, finding: Finding, now: datetime, repeat: timedelta) -> Notice | None:
    if current is None or not current.active or current.fingerprint != finding.fingerprint:
        return _notice("failure", finding, now)
    if current.acked_at is not None:
        return None
    if current.last_sent_at is None or elapsed(current.last_sent_at, repeat, now):
        kind = "failure" if current.last_sent_at is None else "repeat"
        return _notice(kind, finding, current.opened_at)
    return None


def _notice(kind: str, finding: Finding, opened_at: datetime) -> Notice:
    return Notice(
        kind=kind,
        incident=finding.incident,
        fingerprint=finding.fingerprint,
        severity=finding.severity,
        stage=finding.stage,
        reason=finding.reason,
        action=finding.action,
        opened_at=opened_at,
        last_good_external_at=finding.last_good_external_at,
        external_age_hours=finding.external_age_hours,
        storage_used_percent=finding.storage_used_percent,
    )


def _recoveries(state: MonitorState, seen: set[str]) -> list[Notice]:
    notices = []
    for name, current in state.incidents.items():
        if name in seen or not current.active or current.last_sent_at is None:
            continue
        notices.append(_recovery(name, current))
    return notices


def _recovery(name: str, current: Incident) -> Notice:
    return Notice(
        kind="recovery",
        incident=name,
        fingerprint=current.fingerprint,
        severity="ok",
        stage=current.stage,
        reason="recovered",
        action=RECOVERY_ACTION,
        opened_at=current.opened_at,
    )


def _held(notice: Notice) -> Incident:
    return Incident(
        fingerprint=notice.fingerprint,
        stage=notice.stage,
        severity=notice.severity,
        reason=notice.reason,
        opened_at=notice.opened_at,
        last_sent_at=None,
        acked_at=None,
        active=True,
    )


def _require_active(state: MonitorState, name: str) -> None:
    if name not in KNOWN_INCIDENTS:
        raise StateError("unknown incident")
    current = state.incidents.get(name)
    if current is None or not current.active:
        raise StateError("incident not active")


def _read_state(path: Path) -> dict:
    try:
        document = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as error:
        raise StateError("unreadable") from error
    if not isinstance(document, dict) or set(document) != {"version", "incidents"} or document.get("version") != 1:
        raise StateError("unreadable")
    return document


def _incident(name: object, raw: object) -> Incident:
    if not isinstance(name, str) or name not in KNOWN_INCIDENTS or not isinstance(raw, dict):
        raise StateError("unreadable")
    if set(raw) != _INCIDENT_FIELDS:
        raise StateError("unreadable")
    opened = parse_utc(raw["openedAtUtc"])
    if opened is None or not isinstance(raw["active"], bool) or not _texts(raw):
        raise StateError("unreadable")
    return Incident(
        fingerprint=raw["fingerprint"],
        stage=raw["stage"],
        severity=raw["severity"],
        reason=raw["reason"],
        opened_at=opened,
        last_sent_at=_optional_time(raw["lastSentAtUtc"]),
        acked_at=_optional_time(raw["ackedAtUtc"]),
        active=raw["active"],
    )


def _texts(raw: dict) -> bool:
    return all(isinstance(raw[field], str) for field in ("fingerprint", "stage", "severity", "reason"))


def _optional_time(raw: object) -> datetime | None:
    if raw is None:
        return None
    parsed = parse_utc(raw)
    if parsed is None:
        raise StateError("unreadable")
    return parsed


def _dump(incident: Incident) -> dict:
    return {
        "fingerprint": incident.fingerprint,
        "stage": incident.stage,
        "severity": incident.severity,
        "reason": incident.reason,
        "openedAtUtc": format_utc(incident.opened_at),
        "lastSentAtUtc": _dump_time(incident.last_sent_at),
        "ackedAtUtc": _dump_time(incident.acked_at),
        "active": incident.active,
    }


def _dump_time(moment: datetime | None) -> str | None:
    if moment is None:
        return None
    return format_utc(moment)


def _put_optional(payload: dict, key: str, item: object) -> None:
    if item is not None:
        payload[key] = item


def _body(payload: dict) -> bytes:
    return json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode("utf-8")


def _post_headers() -> dict[str, str]:
    return {
        "Content-Type": "application/json; charset=utf-8",
        "Accept": "application/json",
        "User-Agent": "pencil2-external-monitor",
    }


def _acquire(path: Path) -> int:
    for _ in range(3):
        try:
            return os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
        except FileExistsError:
            if not _stale(path):
                raise LockError()
            try:
                path.unlink()
            except FileNotFoundError:
                continue
    raise LockError()


def _stale(path: Path) -> bool:
    try:
        age = time.time() - path.stat().st_mtime
    except OSError:
        return False
    return age > _STALE_LOCK_SECONDS


def _release(path: Path) -> None:
    try:
        path.unlink()
    except FileNotFoundError:
        return
