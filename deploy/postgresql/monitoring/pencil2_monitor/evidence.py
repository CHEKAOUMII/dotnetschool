"""Read the five privately transferred evidence files. Extra keys are ignored."""

import json
import math
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path

from pencil2_monitor.timeutil import FUTURE_SKEW, parse_utc

PRESENT = "present"
MISSING = "missing"
INVALID = "invalid"
_MAX_BYTES = 65536
_COPY_STATUS = frozenset({"ok", "failed"})
_JOB_STATUS = frozenset({"running", "ok", "failed"})


@dataclass(frozen=True)
class Measurement:
    kind: str
    status: str | None = None
    measured_at: datetime | None = None
    started_at: datetime | None = None
    percent: float | None = None


@dataclass(frozen=True)
class Evidence:
    directory_found: bool
    local: Measurement
    external: Measurement
    job: Measurement
    last_external_success: Measurement
    disk: Measurement


def load_evidence(directory: Path, now: datetime) -> Evidence:
    if not directory.is_dir():
        return _absent()
    return Evidence(
        directory_found=True,
        local=_status_file(directory / "local.json", now, _COPY_STATUS),
        external=_status_file(directory / "external.json", now, _COPY_STATUS),
        job=_job_file(directory / "job.json", now),
        last_external_success=_status_file(directory / "last-external-success.json", now, frozenset({"ok"})),
        disk=_disk_file(directory / "disk.json", now),
    )


def _absent() -> Evidence:
    missing = Measurement(MISSING)
    return Evidence(False, missing, missing, missing, missing, missing)


def _status_file(path: Path, now: datetime, allowed: frozenset[str]) -> Measurement:
    document = _document(path)
    if not isinstance(document, dict):
        return document
    measured = parse_utc(document.get("measuredAtUtc"))
    status = document.get("status")
    if not isinstance(status, str) or status not in allowed or measured is None:
        return Measurement(INVALID)
    if measured > now + FUTURE_SKEW:
        return Measurement(INVALID)
    return Measurement(PRESENT, status=status, measured_at=measured)


def _job_file(path: Path, now: datetime) -> Measurement:
    document = _document(path)
    if not isinstance(document, dict):
        return document
    started = parse_utc(document.get("startedAtUtc"))
    measured = parse_utc(document.get("measuredAtUtc"))
    status = document.get("status")
    if not isinstance(status, str) or status not in _JOB_STATUS:
        return Measurement(INVALID)
    if started is None or measured is None or started > measured:
        return Measurement(INVALID)
    if started > now + FUTURE_SKEW or measured > now + FUTURE_SKEW:
        return Measurement(INVALID)
    return Measurement(PRESENT, status=status, measured_at=measured, started_at=started)


def _disk_file(path: Path, now: datetime) -> Measurement:
    document = _document(path)
    if not isinstance(document, dict):
        return document
    measured = parse_utc(document.get("measuredAtUtc"))
    percent = document.get("storageUsedPercent")
    if measured is None or measured > now + FUTURE_SKEW or not _valid_percent(percent):
        return Measurement(INVALID)
    return Measurement(PRESENT, measured_at=measured, percent=float(percent))


def _document(path: Path) -> dict | Measurement:
    loaded = _read(path)
    if not isinstance(loaded, str):
        return loaded
    try:
        document = json.loads(loaded)
    except json.JSONDecodeError:
        return Measurement(INVALID)
    if not isinstance(document, dict):
        return Measurement(INVALID)
    return document


def _read(path: Path) -> str | Measurement:
    if path.is_symlink():
        return Measurement(INVALID)
    if not path.exists():
        return Measurement(MISSING)
    if not path.is_file():
        return Measurement(INVALID)
    try:
        if path.stat().st_size > _MAX_BYTES:
            return Measurement(INVALID)
        return path.read_text(encoding="utf-8")
    except (OSError, UnicodeError):
        return Measurement(INVALID)


def _valid_percent(raw: object) -> bool:
    if isinstance(raw, bool) or not isinstance(raw, (int, float)):
        return False
    if not math.isfinite(raw):
        return False
    return 0 <= raw <= 100
