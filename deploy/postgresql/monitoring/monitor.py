"""External monitor entry point: existing probes plus the O10 integrity check.

Existing commands (`check`, `ack`) delegate unchanged to
``pencil2_monitor.check.main``. The `integrity` subcommand (multi-school
batch 11, O10) adds read-only verification of one tenant's backup
integrity evidence bundle. It never restores anything, never connects to
a school database, and its outputs contain only the tenant identifier,
a fixed reason code, an optional basename, and timestamps -- never file
contents, student data, connection strings, or secrets.

Bundle layout (synthetic or operator-produced, one fixed-version snapshot)::

    <bundle>/integrity.json          measurement evidence (required)
    <bundle>/files/<name>            permanent files listed in the evidence
    <bundle>/wal/<segment>           WAL segment files (24-hex names)
    <bundle>/wal/archive_status/<segment>.done   optional on-disk cross-check

``integrity.json`` fields: ``schema`` (1), ``tenantId``, ``measuredAtUtc``,
``files`` ([{name, size, sha256}]), ``wal`` ({firstSegment, lastSegment,
segments: [{name, size, sha256}], archiveStatus: [{name, status}],
lastRecoverableAtUtc}). Unknown top-level keys are ignored and never echoed.

Exit codes for `integrity`: 0 = verified, 1 = rejected (alarm recorded),
2 = the alarm state itself could not be written. A rejection removes any
prior `<tenant>.integrity-success.json` stamp in the state directory, so a
backup success cannot be declared again until a later run verifies cleanly.
On failure the newest alarm is recorded in ``<tenant>.integrity.json`` and
appended to ``integrity-alarms.jsonl``; with ``--evidence-dir`` a sanitized
``integrity.json`` status file is also published there for the dashboard.

The tenant-named incident (``backup-integrity-<tenantId>``) is emitted in
the same payload shape as the established monitor alerts. Routing it into
the durable journal/webhook inside ``pencil2_monitor`` requires adding the
incident family to that package's allowlists, which is outside this batch's
file ownership and is left to the coordinator's integration step.
"""

import argparse
import hashlib
import json
import os
import re
import sys
import tempfile
from datetime import datetime, timedelta
from pathlib import Path

ROOT = Path(__file__).resolve().parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from pencil2_monitor.check import main as _established_main  # noqa: E402
from pencil2_monitor.timeutil import FUTURE_SKEW, current_utc, format_utc, parse_utc  # noqa: E402

_MAX_EVIDENCE_BYTES = 65536
_TENANT_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$")
_SEGMENT_RE = re.compile(r"^[0-9A-Fa-f]{24}$")
_SHA256_RE = re.compile(r"^[0-9a-fA-F]{64}$")
# Proposed D03 lab target only (15 minutes); not an operational acceptance.
_DEFAULT_RPO_MINUTES = 15
_STAGE = "integrity"


class _Rejected(Exception):
    def __init__(self, reason: str, tenant: str | None = None, detail: str | None = None):
        super().__init__(reason)
        self.reason = reason
        self.tenant = tenant
        self.detail = detail


def _valid_tenant(value: object) -> str | None:
    if isinstance(value, str) and _TENANT_RE.fullmatch(value):
        return value
    return None


def _is_int(value: object) -> bool:
    return type(value) is int


def _sha256_of(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(65536), b""):
            digest.update(chunk)
    return digest.hexdigest()


def _segment_name(timeline: str, log: str, segno: int) -> str:
    return f"{timeline}{log}{segno:08X}"


def _expected_segments(first: str, last: str) -> list[str]:
    if first[:16] != last[:16]:
        raise _Rejected("wal-chain-gap", detail=last)
    start, end = int(first[16:24], 16), int(last[16:24], 16)
    if end < start:
        raise _Rejected("wal-chain-gap", detail=last)
    return [_segment_name(first[:8], first[8:16], segno) for segno in range(start, end + 1)]


def _load_evidence(bundle: Path) -> dict:
    if bundle.is_symlink():
        raise _Rejected("evidence-invalid")
    path = bundle / "integrity.json"
    if path.is_symlink():
        raise _Rejected("evidence-invalid")
    if not path.exists():
        raise _Rejected("evidence-missing")
    if not path.is_file():
        raise _Rejected("evidence-invalid")
    try:
        if path.stat().st_size > _MAX_EVIDENCE_BYTES:
            raise _Rejected("evidence-invalid")
        document = json.loads(path.read_text(encoding="utf-8"))
    except _Rejected:
        raise
    except (OSError, UnicodeError, ValueError, RecursionError):
        raise _Rejected("evidence-invalid") from None
    if not isinstance(document, dict):
        raise _Rejected("evidence-invalid")
    return document


def _entry_name(entry: object, tenant: str) -> tuple[str, int, str]:
    if not isinstance(entry, dict):
        raise _Rejected("evidence-invalid", tenant=tenant)
    name, size, fingerprint = entry.get("name"), entry.get("size"), entry.get("sha256")
    if (
        not isinstance(name, str)
        or not name
        or name.startswith(("/", "\\"))
        or "\\" in name
        or ".." in Path(name).parts
        or not _is_int(size)
        or size < 0
        or not isinstance(fingerprint, str)
        or not _SHA256_RE.fullmatch(fingerprint)
    ):
        raise _Rejected("evidence-invalid", tenant=tenant)
    return name, size, fingerprint.lower()


def _check_file(bundle: Path, subdir: str, name: str, size: int, fingerprint: str, tenant: str, missing_reason: str, corrupt_reason: str) -> None:
    root = bundle / subdir
    target = root / name
    try:
        resolved_root, resolved_target = root.resolve(), target.resolve()
    except OSError:
        raise _Rejected("evidence-invalid", tenant=tenant) from None
    if resolved_target != resolved_root and resolved_root not in resolved_target.parents:
        raise _Rejected("evidence-invalid", tenant=tenant)
    if target.is_symlink() or not target.is_file():
        raise _Rejected(missing_reason, tenant=tenant, detail=Path(name).name)
    if target.stat().st_size != size or _sha256_of(target) != fingerprint:
        raise _Rejected(corrupt_reason, tenant=tenant, detail=Path(name).name)


def _check_bundle(bundle: Path, tenant_hint: str | None, now: datetime, rpo_minutes: int) -> dict:
    """Return the verified summary, or raise _Rejected with a fixed reason code."""
    document = _load_evidence(bundle)
    if type(document.get("schema")) is not int or document.get("schema") != 1:
        raise _Rejected("evidence-invalid", tenant=tenant_hint)
    tenant = _valid_tenant(document.get("tenantId"))
    if tenant is None:
        raise _Rejected("evidence-invalid", tenant=tenant_hint)
    if tenant_hint is not None and tenant != tenant_hint:
        raise _Rejected("evidence-invalid", tenant=tenant)
    measured = parse_utc(document.get("measuredAtUtc"))
    if measured is None or measured > now + FUTURE_SKEW:
        raise _Rejected("evidence-invalid", tenant=tenant)

    files = document.get("files")
    if not isinstance(files, list):
        raise _Rejected("evidence-invalid", tenant=tenant)
    seen_files: set[str] = set()
    for entry in files:
        name, size, fingerprint = _entry_name(entry, tenant)
        if name in seen_files:
            raise _Rejected("evidence-invalid", tenant=tenant)
        seen_files.add(name)
        _check_file(bundle, "files", name, size, fingerprint, tenant,
                    "permanent-file-missing", "permanent-file-fingerprint-mismatch")

    wal = document.get("wal")
    if not isinstance(wal, dict):
        raise _Rejected("evidence-invalid", tenant=tenant)
    first = wal.get("firstSegment")
    last = wal.get("lastSegment")
    if not (isinstance(first, str) and _SEGMENT_RE.fullmatch(first) and isinstance(last, str) and _SEGMENT_RE.fullmatch(last)):
        raise _Rejected("evidence-invalid", tenant=tenant)
    first, last = first.upper(), last.upper()
    try:
        expected = _expected_segments(first, last)
    except _Rejected as rejected:
        rejected.tenant = tenant
        raise
    segments = wal.get("segments")
    if not isinstance(segments, list) or not segments:
        raise _Rejected("evidence-invalid", tenant=tenant)
    listed: dict[str, tuple[int, str]] = {}
    for entry in segments:
        name, size, fingerprint = _entry_name(entry, tenant)
        if not _SEGMENT_RE.fullmatch(name):
            raise _Rejected("evidence-invalid", tenant=tenant)
        if name.upper() in listed:
            raise _Rejected("wal-chain-gap", tenant=tenant, detail=name.upper())
        listed[name.upper()] = (size, fingerprint)
    for wanted in expected:
        if wanted not in listed:
            raise _Rejected("wal-chain-gap", tenant=tenant, detail=wanted)
    for name in listed:
        if name not in expected:
            raise _Rejected("wal-chain-gap", tenant=tenant, detail=name)

    statuses = wal.get("archiveStatus")
    if not isinstance(statuses, list):
        raise _Rejected("evidence-invalid", tenant=tenant)
    archived: dict[str, object] = {}
    for entry in statuses:
        if not isinstance(entry, dict):
            raise _Rejected("evidence-invalid", tenant=tenant)
        name, status = entry.get("name"), entry.get("status")
        if not isinstance(name, str) or not _SEGMENT_RE.fullmatch(name) or not isinstance(status, str):
            raise _Rejected("evidence-invalid", tenant=tenant)
        archived[name.upper()] = status
    for wanted in expected:
        if archived.get(wanted) != "done":
            raise _Rejected("wal-archive-gap", tenant=tenant, detail=wanted)
    for name in archived:
        if name not in expected:
            raise _Rejected("wal-archive-gap", tenant=tenant, detail=name)

    status_dir = bundle / "wal" / "archive_status"
    if status_dir.is_dir():
        for wanted in expected:
            if not (status_dir / f"{wanted}.done").is_file():
                raise _Rejected("wal-archive-gap", tenant=tenant, detail=wanted)

    for name, (size, fingerprint) in listed.items():
        _check_file(bundle, "wal", name, size, fingerprint, tenant,
                    "wal-segment-missing", "wal-segment-corrupt")

    last_recoverable = parse_utc(wal.get("lastRecoverableAtUtc"))
    if last_recoverable is None or last_recoverable > now + FUTURE_SKEW:
        raise _Rejected("evidence-invalid", tenant=tenant)
    if now - last_recoverable > timedelta(minutes=rpo_minutes):
        raise _Rejected("wal-recoverable-stale", tenant=tenant, detail=expected[-1])
    return {
        "tenant": tenant,
        "measured": measured,
        "last_recoverable": last_recoverable,
        "file_count": len(files),
        "segment_count": len(expected),
    }


def _write_atomic(path: Path, document: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    text = json.dumps(document, ensure_ascii=False, separators=(",", ":")) + "\n"
    with tempfile.NamedTemporaryFile("w", dir=path.parent, delete=False, encoding="utf-8", prefix=path.name + ".", suffix=".tmp") as output:
        temporary = Path(output.name)
        try:
            output.write(text)
            output.flush()
            try:
                os.fsync(output.fileno())
            except OSError:
                pass
        finally:
            output.close()
        try:
            os.replace(temporary, path)
        finally:
            temporary.unlink(missing_ok=True)


def _record(state_dir: Path, evidence_dir: Path | None, tenant: str, ok: bool, reason: str, detail: str | None, now: datetime, measured: datetime | None, last_recoverable: datetime | None) -> dict:
    record = {
        "schema": 1,
        "status": "ok" if ok else "failed",
        "incident": f"backup-integrity-{tenant}",
        "tenantId": tenant,
        "stage": _STAGE,
        "reason": reason,
        "measuredAtUtc": format_utc(measured) if measured is not None else format_utc(now),
        "checkedAtUtc": format_utc(now),
    }
    if detail:
        record["detail"] = detail
    if last_recoverable is not None:
        record["lastRecoverableAtUtc"] = format_utc(last_recoverable)
    _write_atomic(state_dir / f"{tenant}.integrity.json", record)
    success_path = state_dir / f"{tenant}.integrity-success.json"
    if ok:
        _write_atomic(success_path, record)
    else:
        success_path.unlink(missing_ok=True)
        with (state_dir / "integrity-alarms.jsonl").open("a", encoding="utf-8") as alarms:
            alarms.write(json.dumps(record, ensure_ascii=False, separators=(",", ":")) + "\n")
    if evidence_dir is not None:
        _write_atomic(evidence_dir / "integrity.json", record)
    return record


def _integrity_main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(prog="monitor.py integrity")
    parser.add_argument("--bundle", required=True, type=Path)
    parser.add_argument("--state-dir", required=True, type=Path)
    parser.add_argument("--tenant-id")
    parser.add_argument("--evidence-dir", type=Path)
    parser.add_argument("--rpo-minutes", type=int, default=_DEFAULT_RPO_MINUTES)
    parser.add_argument("--now")
    args = parser.parse_args(argv)
    if not 1 <= args.rpo_minutes <= 1440:
        parser.error("--rpo-minutes must be between 1 and 1440")
    if args.now is None:
        now = current_utc()
    else:
        now = parse_utc(args.now)
        if now is None:
            parser.error("--now must be ISO UTC")
    tenant_hint = _valid_tenant(args.tenant_id) if args.tenant_id else None
    if args.tenant_id and tenant_hint is None:
        parser.error("--tenant-id has an unsupported shape")

    measured = last_recoverable = None
    try:
        summary = _check_bundle(args.bundle, tenant_hint, now, args.rpo_minutes)
        measured, last_recoverable = summary["measured"], summary["last_recoverable"]
        tenant, reason, detail, ok = summary["tenant"], "ok", None, True
    except _Rejected as rejected:
        tenant = rejected.tenant or tenant_hint or "unknown"
        reason, detail, ok = rejected.reason, rejected.detail, False

    try:
        record = _record(args.state_dir, args.evidence_dir, tenant, ok, reason, detail, now, measured, last_recoverable)
    except (OSError, ValueError):
        print("integrity state unavailable", file=sys.stderr)
        return 2
    report = {
        "status": record["status"],
        "incident": record["incident"],
        "tenantId": tenant,
        "stage": _STAGE,
        "reason": reason,
        "measuredAtUtc": record["measuredAtUtc"],
        "checkedAtUtc": record["checkedAtUtc"],
    }
    if detail:
        report["detail"] = detail
    if last_recoverable is not None:
        report["lastRecoverableAtUtc"] = format_utc(last_recoverable)
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return 0 if ok else 1


def main(argv: list[str] | None = None) -> int:
    args = list(sys.argv[1:] if argv is None else argv)
    if args and args[0] == "integrity":
        return _integrity_main(args[1:])
    return _established_main(argv)


if __name__ == "__main__":
    raise SystemExit(main())
xit(main())
