"""Durable local incident journal kept on the monitor host.

One record per incident occurrence: the first failed check opens it, later
checks update ``lastSeenAtUtc``, and each webhook attempt is counted before
it is posted so a failed delivery is retried on the next check without
losing the attempt count. Observed recovery (``recoveredAtUtc``) is recorded
separately from delivery of the recovery notice: a failed recovery delivery
keeps the first healthy instant and is retried, while the occurrence only
closes once the recovery notice is accepted. Removing the evidence source
never closes an occurrence; occurrences close only on an accepted recovery
notice, on silent closure of a never-announced incident, or on relapse
after an observed recovery whose notice could not be delivered.

The journal lives beside the monitor state, never in the school database,
so it keeps recording while the server is down. The dry-run journal is a
separate file and never feeds the live summary. Writes are atomic rewrites
bounded by retention and record count, mirroring ``history.py``.
"""

import json
import os
import tempfile
import time
from dataclasses import dataclass
from datetime import datetime, timedelta
from pathlib import Path

from pencil2_monitor.evaluate import KNOWN_INCIDENTS
from pencil2_monitor.timeutil import format_utc, parse_utc

JOURNAL_NAME = "incident-journal.json"
_DRY_RUN_JOURNAL_NAME = "incident-journal.dry-run.json"
RETENTION = timedelta(days=30)
MAX_OCCURRENCES = 5000
_DELIVERIES = {"pending", "accepted", "failed", "unknown"}
_NOTICES = {"failure", "repeat", "recovery"}
_SEVERITIES = {"failure", "warning"}
_FIELDS = {
    "seq", "incident", "fingerprint", "stage", "reason", "severity",
    "openedAtUtc", "lastSeenAtUtc", "recoveredAtUtc", "ackedAtUtc",
    "delivery", "attempts", "lastAttemptAtUtc", "notice", "closed",
}


@dataclass
class Occurrence:
    seq: int
    incident: str
    fingerprint: str
    stage: str
    reason: str
    severity: str
    opened_at: datetime
    last_seen_at: datetime
    recovered_at: datetime | None
    acked_at: datetime | None
    delivery: str
    attempts: int
    last_attempt_at: datetime | None
    notice: str
    closed: bool


def journal_path(directory: Path, dry_run: bool) -> Path:
    return directory / (_DRY_RUN_JOURNAL_NAME if dry_run else JOURNAL_NAME)


def read_incidents(directory: Path, now: datetime) -> list[dict]:
    """All open occurrences plus those closed within retention, newest first."""
    journal = IncidentJournal(directory, dry_run=False)
    return journal.project(now)


class IncidentJournal:
    def __init__(
        self,
        directory: Path,
        dry_run: bool,
        retention: timedelta = RETENTION,
        max_occurrences: int = MAX_OCCURRENCES,
    ):
        self.directory = directory
        self.dry_run = dry_run
        self.retention = retention
        self.max_occurrences = max_occurrences
        self.occurrences, self.truncated = _load(journal_path(directory, dry_run))

    def reopen_relapses(self, findings, state) -> None:
        """An undelivered recovery must not mute a subsequent outage."""
        for finding in findings:
            current = self._open(finding.incident)
            if current is not None and current.recovered_at is not None:
                current.closed = True
                previous = state.incidents.get(finding.incident)
                if previous is not None and previous.opened_at <= current.recovered_at:
                    previous.active = False

    def observe(self, findings, snapshot, now: datetime) -> None:
        """Upsert one open occurrence per finding, seeding from saved state."""
        for finding in findings:
            current = self._open(finding.incident)
            if current is None:
                current = self._create(finding, snapshot.get(finding.incident), now)
            else:
                # A change of reason restarts notification, but does not prove recovery.
                if current.fingerprint != finding.fingerprint:
                    current.fingerprint = finding.fingerprint
                    current.acked_at = None
                current.stage = finding.stage
                current.severity = finding.severity
                current.reason = finding.reason
                current.last_seen_at = max(current.last_seen_at, now)

    def mark_recovered(self, incident: str, now: datetime) -> None:
        """Record the first healthy check without closing the occurrence."""
        current = self._open(incident)
        if current is None:
            return
        if current.recovered_at is None:
            current.recovered_at = now
        current.last_seen_at = max(current.last_seen_at, now)

    def close_unannounced(self, names, now: datetime) -> None:
        for name in names:
            current = self._open(name)
            if current is None:
                continue
            if current.recovered_at is None:
                current.recovered_at = now
            current.last_seen_at = max(current.last_seen_at, now)
            current.closed = True

    def begin_attempt(self, notice, now: datetime) -> None:
        current = self._open(notice.incident)
        if current is None:
            if notice.kind == "recovery":
                return
            current = self._create_from_notice(notice, now)
        current.attempts += 1
        current.last_attempt_at = now
        current.delivery = "pending"
        current.notice = notice.kind
        current.last_seen_at = max(current.last_seen_at, now)
        if notice.kind != "recovery":
            # A recovery notice carries severity "ok"/reason "recovered";
            # the occurrence keeps the failure identity from evaluate.py.
            current.fingerprint = notice.fingerprint
            current.stage = notice.stage
            current.severity = notice.severity
            current.reason = notice.reason

    def finish_attempt(self, notice, accepted: bool) -> None:
        current = self._open(notice.incident)
        if current is None:
            return
        current.delivery = "accepted" if accepted else "failed"
        if accepted and notice.kind == "recovery":
            current.closed = True

    def record_ack(self, names, now: datetime) -> None:
        for name in names:
            current = self._open(name)
            if current is not None and current.acked_at is None:
                current.acked_at = now

    def project(self, now: datetime) -> list[dict]:
        cutoff = now - self.retention
        rows = [row for row in self.occurrences if self._retained(row, cutoff)]
        rows.sort(key=lambda row: (row.opened_at, row.seq), reverse=True)
        return [_project(row) for row in rows]

    def save(self, now: datetime) -> None:
        self._prune(now)
        path = journal_path(self.directory, self.dry_run)
        path.parent.mkdir(parents=True, exist_ok=True)
        document = {
            "version": 1,
            "truncated": self.truncated,
            "incidents": [_dump(row) for row in self.occurrences],
        }
        text = json.dumps(document, ensure_ascii=False, indent=2) + "\n"
        with tempfile.NamedTemporaryFile(
            "w", dir=path.parent, delete=False, encoding="utf-8"
        ) as output:
            temporary = Path(output.name)
            try:
                output.write(text)
                output.close()
                _replace(temporary, path)
            finally:
                temporary.unlink(missing_ok=True)

    def _create(self, finding, saved, now: datetime) -> Occurrence:
        seeded = (
            saved is not None
            and saved.active
            and saved.fingerprint == finding.fingerprint
        )
        row = Occurrence(
            seq=self._next_seq(),
            incident=finding.incident,
            fingerprint=finding.fingerprint,
            stage=finding.stage,
            reason=finding.reason,
            severity=finding.severity,
            opened_at=saved.opened_at if seeded else now,
            last_seen_at=now,
            recovered_at=None,
            acked_at=saved.acked_at if seeded else None,
            delivery="accepted" if seeded and saved.last_sent_at else "pending",
            attempts=1 if seeded and saved.last_sent_at else 0,
            last_attempt_at=saved.last_sent_at if seeded else None,
            notice="failure",
            closed=False,
        )
        self.occurrences.append(row)
        return row

    def _create_from_notice(self, notice, now: datetime) -> Occurrence:
        row = Occurrence(
            seq=self._next_seq(),
            incident=notice.incident,
            fingerprint=notice.fingerprint,
            stage=notice.stage,
            reason=notice.reason,
            severity=notice.severity if notice.severity in _SEVERITIES else "failure",
            opened_at=notice.opened_at,
            last_seen_at=now,
            recovered_at=None,
            acked_at=None,
            delivery="pending",
            attempts=0,
            last_attempt_at=None,
            notice="failure",
            closed=False,
        )
        self.occurrences.append(row)
        return row

    def _open(self, incident: str) -> Occurrence | None:
        for row in self.occurrences:
            if row.incident == incident and not row.closed:
                return row
        return None

    def _next_seq(self) -> int:
        return max((row.seq for row in self.occurrences), default=0) + 1

    def _retained(self, row: Occurrence, cutoff: datetime) -> bool:
        if not row.closed:
            return True
        ended = row.recovered_at or row.opened_at
        return ended >= cutoff

    def _prune(self, now: datetime) -> None:
        cutoff = now - self.retention
        self.occurrences = [row for row in self.occurrences if self._retained(row, cutoff)]
        while len(self.occurrences) > max(1, self.max_occurrences):
            closed = [row for row in self.occurrences if row.closed]
            pool = closed or self.occurrences
            oldest = min(pool, key=lambda row: row.seq)
            self.occurrences.remove(oldest)
            self.truncated = True


def _project(row: Occurrence) -> dict:
    return {
        "incident": row.incident,
        "stage": row.stage,
        "reason": row.reason,
        "severity": row.severity,
        "openedAtUtc": format_utc(row.opened_at),
        "lastSeenAtUtc": format_utc(row.last_seen_at),
        "recoveredAtUtc": _stamp(row.recovered_at),
        "ackedAtUtc": _stamp(row.acked_at),
        "delivery": row.delivery,
        "attempts": row.attempts,
        "lastAttemptAtUtc": _stamp(row.last_attempt_at),
        "notice": row.notice,
    }


def _stamp(moment: datetime | None) -> str | None:
    return format_utc(moment) if moment is not None else None


def _dump(row: Occurrence) -> dict:
    document = _project(row)
    document["seq"] = row.seq
    document["fingerprint"] = row.fingerprint
    document["closed"] = row.closed
    return document


def _replace(temporary: Path, path: Path) -> None:
    # Windows may briefly deny replacing a just-written destination.
    for attempt in range(5):
        try:
            os.replace(temporary, path)
            return
        except PermissionError:
            if attempt == 4:
                raise
            time.sleep(0.05)


def _load(path: Path) -> tuple[list[Occurrence], bool]:
    """Valid occurrences oldest first. A corrupt journal reads as empty."""
    if not path.exists():
        return [], False
    try:
        document = json.loads(path.read_text(encoding="utf-8"))
    except (UnicodeError, ValueError, RecursionError):
        return [], True
    if not isinstance(document, dict) or document.get("version") != 1:
        return [], True
    raw = document.get("incidents")
    if not isinstance(raw, list):
        return [], True
    rows = []
    for item in raw:
        row = _parse(item)
        if row is not None:
            rows.append(row)
    rows.sort(key=lambda row: row.seq)
    return rows, len(rows) != len(raw) or document.get("truncated") is True


def _parse(item: object) -> Occurrence | None:
    if not isinstance(item, dict) or set(item) != _FIELDS:
        return None
    if item["incident"] not in KNOWN_INCIDENTS:
        return None
    if not all(isinstance(item[field], str) for field in ("severity", "delivery", "notice")):
        return None
    if item["severity"] not in _SEVERITIES or item["delivery"] not in _DELIVERIES:
        return None
    if item["notice"] not in _NOTICES or not isinstance(item["closed"], bool):
        return None
    if not isinstance(item["seq"], int) or isinstance(item["seq"], bool) or item["seq"] < 1:
        return None
    if not isinstance(item["attempts"], int) or isinstance(item["attempts"], bool):
        return None
    if item["attempts"] < 0:
        return None
    if not all(isinstance(item[field], str) for field in ("fingerprint", "stage", "reason")):
        return None
    opened = parse_utc(item["openedAtUtc"])
    seen = parse_utc(item["lastSeenAtUtc"])
    if opened is None or seen is None:
        return None
    recovered = _optional(item["recoveredAtUtc"])
    acked = _optional(item["ackedAtUtc"])
    attempted = _optional(item["lastAttemptAtUtc"])
    if recovered is _INVALID or acked is _INVALID or attempted is _INVALID:
        return None
    if recovered is not None and recovered < opened:
        return None
    return Occurrence(
        seq=item["seq"],
        incident=item["incident"],
        fingerprint=item["fingerprint"],
        stage=item["stage"],
        reason=item["reason"],
        severity=item["severity"],
        opened_at=opened,
        last_seen_at=seen,
        recovered_at=recovered,
        acked_at=acked,
        delivery=item["delivery"],
        attempts=item["attempts"],
        last_attempt_at=attempted,
        notice=item["notice"],
        closed=item["closed"],
    )


_INVALID = object()


def _optional(raw: object):
    if raw is None:
        return None
    parsed = parse_utc(raw)
    return parsed if parsed is not None else _INVALID
