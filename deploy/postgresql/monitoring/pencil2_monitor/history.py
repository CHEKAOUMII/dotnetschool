"""Local durable history of external probe results, kept on the monitor host.

Each check appends one aggregate record per run to a JSONL file inside the
monitor state directory. Records contain only the measurement instant and the
fixed reason codes of the two endpoint probes: no URLs, bodies, credentials,
or personal data. This is the external monitor's own view of availability,
kept separate from any server-side history, and a missing period stays a gap:
availability is computed only over completed probes.
"""

import json
import os
import tempfile
from datetime import datetime, timedelta
from pathlib import Path

from pencil2_monitor.probe import EndpointProbe
from pencil2_monitor.timeutil import format_utc, parse_utc

HISTORY_NAME = "probe-history.jsonl"
_DRY_RUN_HISTORY_NAME = "probe-history.dry-run.jsonl"
RETENTION = timedelta(days=30)
MAX_RECORDS = 20000
_ALLOWED_REASONS = {"unreachable", "not-ok", "http-status", "invalid-body", "unavailable"}


def history_path(directory: Path, dry_run: bool) -> Path:
    return directory / (_DRY_RUN_HISTORY_NAME if dry_run else HISTORY_NAME)


def build_record(now: datetime, probes: tuple[EndpointProbe, ...]) -> dict:
    if len(probes) != 2 or {p.name for p in probes} != {"healthz", "readyz"}:
        raise ValueError("Incomplete external probe pair")
    endpoints = {}
    complete = bool(probes)
    for probe in probes:
        reason = probe.reason if probe.reason in _ALLOWED_REASONS else (
            "unreachable" if probe.reason else None
        )
        endpoints[probe.name] = {"available": reason is None, "reason": reason}
        complete = complete and reason is None
    return {
        "source": "external-probe",
        "measuredAtUtc": format_utc(now),
        "serviceAvailable": complete,
        "endpoints": endpoints,
    }


def record_probe(
    directory: Path,
    dry_run: bool,
    now: datetime,
    probes: tuple[EndpointProbe, ...],
    retention: timedelta = RETENTION,
    max_records: int = MAX_RECORDS,
) -> None:
    path = history_path(directory, dry_run)
    records = load_history(path, now, retention)
    records.append(build_record(now, probes))
    records = records[-max(1, max_records):]
    _write_history(path, records)
    if not dry_run:
        latest = records[-1]
        _write_history(directory / "external-probes.json", [{
            "measuredAtUtc": latest["measuredAtUtc"],
            "completed": len(records),
            "healthSuccess": sum(r["endpoints"]["healthz"]["available"] for r in records),
            "readySuccess": sum(r["endpoints"]["readyz"]["available"] for r in records),
            "healthOk": latest["endpoints"]["healthz"]["available"],
            "readyOk": latest["endpoints"]["readyz"]["available"],
        }])


def load_history(path: Path, now: datetime, retention: timedelta = RETENTION) -> list[dict]:
    """Valid records inside the retention window, oldest first. Corrupt lines are skipped."""
    if not path.exists():
        return []
    cutoff = now - retention
    records = []
    for line in path.read_text(encoding="utf-8").splitlines():
        record = _parse_record(line)
        if record is None:
            continue
        moment = parse_utc(record["measuredAtUtc"])
        if moment is not None and cutoff <= moment <= now:
            records.append(record)
    records.sort(key=lambda record: record["measuredAtUtc"])
    return records


def summarize(records: list[dict]) -> dict:
    """Availability over completed probes only; gaps are never counted as success."""
    completed = len(records)
    available = sum(1 for record in records if record.get("serviceAvailable") is True)
    percent = round(100.0 * available / completed, 2) if completed else None
    return {
        "completed": completed,
        "available": available,
        "availabilityPercent": percent,
        "firstMeasuredAtUtc": records[0]["measuredAtUtc"] if records else None,
        "lastMeasuredAtUtc": records[-1]["measuredAtUtc"] if records else None,
    }


def _parse_record(line: str) -> dict | None:
    try:
        document = json.loads(line)
    except json.JSONDecodeError:
        return None
    if not isinstance(document, dict):
        return None
    if set(document) != {"source", "measuredAtUtc", "serviceAvailable", "endpoints"}:
        return None
    if document["source"] != "external-probe" or not isinstance(document["serviceAvailable"], bool):
        return None
    endpoints = document["endpoints"]
    if not isinstance(endpoints, dict) or set(endpoints) != {"healthz", "readyz"}:
        return None
    for entry in endpoints.values():
        if not isinstance(entry, dict) or set(entry) != {"available", "reason"}:
            return None
        reason = entry["reason"]
        if reason is not None and (not isinstance(reason, str) or reason not in _ALLOWED_REASONS):
            return None
        if entry["available"] is not (reason is None):
            return None
    if document["serviceAvailable"] != all(e["available"] for e in endpoints.values()):
        return None
    if parse_utc(document["measuredAtUtc"]) is None:
        return None
    return document


def _write_history(path: Path, records: list[dict]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    text = "".join(json.dumps(record, ensure_ascii=False, separators=(",", ":")) + "\n" for record in records)
    with tempfile.NamedTemporaryFile("w", dir=path.parent, delete=False, encoding="utf-8") as output:
        temporary = Path(output.name)
        try:
            output.write(text)
            output.close()
            os.replace(temporary, path)
        finally:
            temporary.unlink(missing_ok=True)
