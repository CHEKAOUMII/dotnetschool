"""Published incident/coverage summary for the server dashboard.

The external monitor writes ``external-incidents.json`` into its state
directory after a real (non-dry-run) check. Operations separately transfer
only that file, atomically, into the server evidence directory. This module
never writes in dry-run mode because a trial run must not publish a fresh
measurement or pretend coverage was observed.
"""

import json
import os
import tempfile
from datetime import datetime, timedelta
from pathlib import Path

from pencil2_monitor.evaluate import KNOWN_INCIDENTS
from pencil2_monitor.history import RETENTION, history_path, load_history
from pencil2_monitor.journal import IncidentJournal
from pencil2_monitor.timeutil import format_utc, parse_utc

SUMMARY_NAME = "external-incidents.json"
SCHEMA = 1
MAX_INCIDENTS = 200
MAX_BYTES = 256 * 1024
COVERAGE_WINDOW = timedelta(hours=24)
# The example systemd timer runs a check five minutes after the previous run
# finishes, so 288 is an approximate expectation per 24 hours, not a promise.
EXPECTED_INTERVAL_SECONDS = 5 * 60

_SEVERITIES = {"failure", "warning"}
_DELIVERIES = {"pending", "accepted", "failed", "unknown"}
_NOTICES = {"failure", "repeat", "recovery"}
_INCIDENT_FIELDS = {
    "incident",
    "stage",
    "reason",
    "severity",
    "openedAtUtc",
    "lastSeenAtUtc",
    "recoveredAtUtc",
    "ackedAtUtc",
    "delivery",
    "attempts",
    "lastAttemptAtUtc",
    "notice",
}
_REQUIRED_TIMES = ("openedAtUtc", "lastSeenAtUtc")
_OPTIONAL_TIMES = ("recoveredAtUtc", "ackedAtUtc", "lastAttemptAtUtc")


def publish_summary(settings, now: datetime, incidents_reader=None, *, history_available=True) -> Path | None:
    """Publish only live runs. A failed read leaves the prior summary untouched."""
    if getattr(settings, "dry_run", True):
        return None
    state_dir = Path(settings.state_dir)
    journal = IncidentJournal(state_dir, False) if incidents_reader is None else None
    incidents = journal.project(now) if journal is not None else incidents_reader(state_dir, now)
    coverage = build_coverage(_history_records(state_dir, now) if history_available else [], now)
    document = build_summary(incidents, coverage, now)
    if journal is not None and journal.truncated:
        document["truncated"] = True
    _write_atomic(state_dir / SUMMARY_NAME, document)
    return state_dir / SUMMARY_NAME


def build_summary(incidents: list[dict], coverage: dict, now: datetime) -> dict:
    """Build the contract document, capping at 200 incidents / 256 KiB.

    Open incidents are preserved first (in journal newest-first order); the
    newest closed incidents fill any remaining room. ``truncated`` is true
    when anything was omitted to satisfy either cap.
    """
    cleaned = [row for row in (_clean_incident(row) for row in incidents) if row is not None]
    selected = _select_incidents(cleaned)
    truncated = len(selected) < len(incidents)
    document = {
        "schema": SCHEMA,
        "measuredAtUtc": format_utc(now),
        "completed": coverage["completed"],
        "expected": coverage["expected"],
        "longestGapSeconds": coverage["longestGapSeconds"],
        "coverageAvailable": coverage["coverageAvailable"],
        "truncated": truncated,
        "incidents": selected,
    }
    while len(_encode(document)) > MAX_BYTES and document["incidents"]:
        document["incidents"].pop()
        document["truncated"] = True
    return document


def build_coverage(records: list[dict], now: datetime) -> dict:
    """Coverage over completed probes in the last 24 hours against the timer cadence.

    Gaps are never filled or counted as success. When a record predates the
    window the monitor demonstrably existed at the window edge, so the head
    span counts as a gap and a full 24h expectation applies; for a fresh
    install the expectation starts at its first observed probe instead.
    """
    moments = _record_moments(records, now)
    window_start = now - COVERAGE_WINDOW
    in_window = [moment for moment in moments if moment > window_start]
    if not in_window:
        return {
            "completed": 0,
            "expected": None,
            "longestGapSeconds": None,
            "coverageAvailable": False,
        }
    existed_before = any(moment <= window_start for moment in moments)
    effective_start = window_start if existed_before else in_window[0]
    expected_seconds = (now - effective_start).total_seconds()
    expected = max(1, round(expected_seconds / EXPECTED_INTERVAL_SECONDS) + int(not existed_before))
    points = ([effective_start] if existed_before else []) + in_window + [now]
    gaps = [
        int((later - earlier).total_seconds())
        for earlier, later in zip(points, points[1:])
    ]
    return {
        "completed": len(in_window),
        "expected": expected,
        "longestGapSeconds": max(gaps, default=0),
        "coverageAvailable": True,
    }


def _history_records(state_dir: Path, now: datetime) -> list[dict]:
    try:
        return load_history(history_path(state_dir, False), now, RETENTION)
    except (OSError, UnicodeError):
        return []


def _record_moments(records: list[dict], now: datetime) -> list[datetime]:
    moments = []
    for record in records:
        if not isinstance(record, dict):
            continue
        moment = parse_utc(record.get("measuredAtUtc"))
        if moment is not None and moment <= now:
            moments.append(moment)
    moments.sort()
    return moments


def _select_incidents(cleaned: list[dict]) -> list[dict]:
    open_rows = [row for row in cleaned if row["recoveredAtUtc"] is None]
    closed_rows = [row for row in cleaned if row["recoveredAtUtc"] is not None]
    return (open_rows + closed_rows)[:MAX_INCIDENTS]


def _clean_incident(row: object) -> dict | None:
    # The journal is a local trusted source, but only contract fields may be
    # published; extra journal-internal keys are dropped, missing ones reject.
    if not isinstance(row, dict) or not _INCIDENT_FIELDS.issubset(row):
        return None
    if row["incident"] not in KNOWN_INCIDENTS:
        return None
    if row["severity"] not in _SEVERITIES or row["delivery"] not in _DELIVERIES:
        return None
    if row["notice"] not in _NOTICES:
        return None
    attempts = row["attempts"]
    if isinstance(attempts, bool) or not isinstance(attempts, int) or attempts < 0:
        return None
    if row["stage"] not in ("healthz", "readyz", "healthz,readyz", "local-copy", "external-copy",
                            "backup-job", "backup-schedule", "external-age", "disk"):
        return None
    if row["reason"] not in ("unreachable", "not-ok", "http-status", "invalid-body", "unavailable",
                             "evidence-missing", "evidence-invalid", "status-failed", "evidence-stale",
                             "overrun", "not-started", "too-old", "disk-high"):
        return None
    for field in _REQUIRED_TIMES:
        if parse_utc(row[field]) is None:
            return None
    for field in _OPTIONAL_TIMES:
        if row[field] is not None and parse_utc(row[field]) is None:
            return None
    if parse_utc(row["lastSeenAtUtc"]) < parse_utc(row["openedAtUtc"]):
        return None
    return {
        "incident": row["incident"],
        "stage": row["stage"],
        "reason": row["reason"],
        "severity": row["severity"],
        "openedAtUtc": row["openedAtUtc"],
        "lastSeenAtUtc": row["lastSeenAtUtc"],
        "recoveredAtUtc": row["recoveredAtUtc"],
        "ackedAtUtc": row["ackedAtUtc"],
        "delivery": row["delivery"],
        "attempts": attempts,
        "lastAttemptAtUtc": row["lastAttemptAtUtc"],
        "notice": row["notice"],
    }


def _encode(document: dict) -> bytes:
    return (json.dumps(document, ensure_ascii=False, separators=(",", ":")) + "\n").encode("utf-8")


def _write_atomic(path: Path, document: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    text = _encode(document).decode("utf-8")
    with tempfile.NamedTemporaryFile(
        "w", dir=path.parent, delete=False, encoding="utf-8",
        prefix=path.name + ".", suffix=".tmp",
    ) as output:
        temporary = Path(output.name)
        try:
            output.write(text)
            output.flush()
            os.fsync(output.fileno())
            output.close()
            os.replace(temporary, path)
        finally:
            temporary.unlink(missing_ok=True)
