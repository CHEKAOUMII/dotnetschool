"""Operator settings for one independent monitor host."""

import json
import math
from dataclasses import dataclass
from datetime import timedelta
from pathlib import Path
from urllib.parse import urlsplit

_REQUIRED = {"baseUrl", "stateDir"}
_OPTIONAL = {
    "evidenceDir",
    "webhookUrl",
    "dryRun",
    "repeatMinutes",
    "schedule",
    "externalMaxAgeHours",
    "maxRunningMinutes",
    "evidenceMaxAgeHours",
    "diskWarnPercent",
    "timeoutSeconds",
}
_SCHEDULE = {"hourUtc", "minuteUtc", "jitterMinutes", "graceMinutes"}


class ConfigError(ValueError):
    """The settings file cannot be used. The message names the field, not its value."""


@dataclass(frozen=True)
class Schedule:
    hour_utc: int
    minute_utc: int
    jitter: timedelta
    grace: timedelta


@dataclass(frozen=True)
class Settings:
    base_url: str
    state_dir: Path
    evidence_dir: Path | None
    webhook_url: str | None
    dry_run: bool
    repeat: timedelta
    schedule: Schedule
    external_max_age: timedelta
    max_running: timedelta
    evidence_max_age: timedelta
    disk_warn_percent: float
    timeout_seconds: float


def load_config(path: Path) -> Settings:
    document = _read_object(path)
    _reject_unknown(document, _REQUIRED | _OPTIONAL)
    missing = _REQUIRED - set(document)
    if missing:
        raise ConfigError("missing keys: " + ", ".join(sorted(missing)))
    return _settings(document, path.parent)


def _settings(document: dict, base: Path) -> Settings:
    dry_run = _optional_bool(document, "dryRun", True)
    webhook_url = _optional_webhook(document.get("webhookUrl", None))
    if not dry_run and webhook_url is None:
        raise ConfigError("webhookUrl is required when dryRun is false")
    repeat, external_age, running, evidence_age = _durations(document)
    return Settings(
        base_url=_https_origin(document["baseUrl"]),
        state_dir=_directory(document["stateDir"], base),
        evidence_dir=_optional_directory(document.get("evidenceDir", None), base),
        webhook_url=webhook_url,
        dry_run=dry_run,
        repeat=repeat,
        schedule=_schedule(document.get("schedule", _default_schedule())),
        external_max_age=external_age,
        max_running=running,
        evidence_max_age=evidence_age,
        disk_warn_percent=_number_field(document, "diskWarnPercent", (80, 1, 100)),
        timeout_seconds=_number_field(document, "timeoutSeconds", (10, 1, 60)),
    )


def _durations(document: dict) -> tuple[timedelta, timedelta, timedelta, timedelta]:
    return (
        timedelta(minutes=_int_field(document, "repeatMinutes", (30, 1, 1440))),
        timedelta(hours=_int_field(document, "externalMaxAgeHours", (24, 1, 168))),
        timedelta(minutes=_int_field(document, "maxRunningMinutes", (120, 1, 360))),
        timedelta(hours=_int_field(document, "evidenceMaxAgeHours", (26, 1, 168))),
    )


def _read_object(path: Path) -> dict:
    try:
        text = path.read_text(encoding="utf-8")
    except FileNotFoundError as error:
        raise ConfigError("file not found") from error
    except OSError as error:
        raise ConfigError("unreadable") from error
    try:
        document = json.loads(text)
    except json.JSONDecodeError as error:
        raise ConfigError("file is not valid JSON") from error
    if not isinstance(document, dict):
        raise ConfigError("file must contain a JSON object")
    return document


def _reject_unknown(document: dict, allowed: set[str]) -> None:
    extra = sorted(set(document) - allowed)
    if extra:
        raise ConfigError("unknown keys: " + ", ".join(extra))


def _default_schedule() -> dict:
    return {"hourUtc": 2, "minuteUtc": 15, "jitterMinutes": 20, "graceMinutes": 15}


def _schedule(raw: object) -> Schedule:
    if not isinstance(raw, dict):
        raise ConfigError("schedule must be an object")
    _reject_unknown(raw, _SCHEDULE)
    return Schedule(
        hour_utc=_req_int(raw, "hourUtc", (0, 23)),
        minute_utc=_req_int(raw, "minuteUtc", (0, 59)),
        jitter=timedelta(minutes=_req_int(raw, "jitterMinutes", (0, 180))),
        grace=timedelta(minutes=_req_int(raw, "graceMinutes", (0, 180))),
    )


def _https_origin(raw: object) -> str:
    parts = _https_parts(raw, "baseUrl")
    if parts.path not in ("", "/"):
        raise ConfigError("baseUrl must not include a path")
    return f"https://{parts.netloc}".rstrip("/")


def _optional_webhook(raw: object) -> str | None:
    if raw is None:
        return None
    parts = _https_parts(raw, "webhookUrl")
    if not parts.path:
        raise ConfigError("webhookUrl must include a path")
    return f"https://{parts.netloc}{parts.path}"


def _https_parts(raw: object, field: str):
    if not isinstance(raw, str):
        raise ConfigError(f"{field} must be a string")
    parts = urlsplit(raw)
    if parts.scheme != "https" or not parts.hostname:
        raise ConfigError(f"{field} must use https")
    if parts.username or parts.password or parts.query or parts.fragment:
        raise ConfigError(f"{field} must not include credentials, a query, or a fragment")
    return parts


def _optional_bool(document: dict, field: str, fallback: bool) -> bool:
    if field not in document:
        return fallback
    raw = document[field]
    if not isinstance(raw, bool):
        raise ConfigError(f"{field} must be a boolean")
    return raw


def _optional_directory(raw: object, base: Path) -> Path | None:
    if raw is None:
        return None
    if not isinstance(raw, str) or not raw:
        raise ConfigError("evidenceDir must be a path or null")
    return _directory(raw, base)


def _directory(raw: object, base: Path) -> Path:
    if not isinstance(raw, str) or not raw:
        raise ConfigError("stateDir must be a path")
    chosen = Path(raw)
    if not chosen.is_absolute():
        chosen = base / chosen
    return chosen


def _int_field(document: dict, field: str, bounds: tuple[int, int, int]) -> int:
    default, low, high = bounds
    if field not in document:
        return default
    return _req_int(document, field, (low, high))


def _req_int(document: dict, field: str, bounds: tuple[int, int]) -> int:
    low, high = bounds
    if field not in document:
        label = "schedule missing" if field in _SCHEDULE else "missing"
        raise ConfigError(f"{label} {field}")
    raw = document[field]
    if isinstance(raw, bool) or not isinstance(raw, int):
        raise ConfigError(f"{field} must be an integer")
    if not low <= raw <= high:
        raise ConfigError(f"{field} is out of range")
    return raw


def _number_field(document: dict, field: str, bounds: tuple[float, float, float]) -> float:
    default, low, high = bounds
    if field not in document:
        return default
    raw = document[field]
    if isinstance(raw, bool) or not isinstance(raw, (int, float)) or not math.isfinite(raw):
        raise ConfigError(f"{field} must be a finite number")
    if not low <= float(raw) <= high:
        raise ConfigError(f"{field} is out of range")
    return float(raw)
