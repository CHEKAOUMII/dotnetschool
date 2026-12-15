"""One-shot check and acknowledgement commands."""

import argparse
import copy
import json
import sys
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path

from pencil2_monitor.config import ConfigError, Settings, load_config
from pencil2_monitor.evaluate import KNOWN_INCIDENTS, Assessment, Finding, evaluate
from pencil2_monitor.evidence import Evidence, load_evidence
from pencil2_monitor.notify import (
    DeliveryError,
    LockError,
    StateError,
    acknowledge_all,
    acknowledge_named,
    build_payload,
    close_unannounced,
    decorate,
    exclusive_lock,
    hold_open,
    MonitorState,
    load_state,
    mark_sent,
    plan_notices,
    post_webhook,
    remember,
    save_state,
    state_path,
)
from pencil2_monitor.history import record_probe
from pencil2_monitor.journal import IncidentJournal
from pencil2_monitor.summary import publish_summary
from pencil2_monitor.probe import build_opener, probe_pair
from pencil2_monitor.timeutil import current_utc, format_utc, parse_utc


@dataclass(frozen=True)
class _Attempt:
    settings: Settings
    state: MonitorState
    journal: IncidentJournal | None
    now: datetime
    opener: object


def main(argv: list[str] | None = None, opener=None) -> int:
    try:
        return _dispatch(parse_args(argv), opener)
    except ConfigError as error:
        print(f"config: {error}", file=sys.stderr)
        return 2
    except StateError as error:
        print(f"state: {error}", file=sys.stderr)
        return 2
    except LockError:
        print("lock held", file=sys.stderr)
        return 2


def parse_args(argv: list[str] | None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(prog="pencil2-external-monitor")
    commands = parser.add_subparsers(dest="command", required=True)
    _add_check(commands.add_parser("check"))
    _add_ack(commands.add_parser("ack"))
    return parser.parse_args(argv)


def check(settings: Settings, now, opener) -> int:
    with exclusive_lock(settings.state_dir):
        return _locked_check(settings, now, opener)


def _dispatch(args: argparse.Namespace, opener) -> int:
    settings = load_config(args.config)
    now = _clock(args.now)
    if args.command == "ack":
        return _ack(settings, args.incidents, now)
    return check(settings, now, opener or build_opener())


def _locked_check(settings: Settings, now, opener) -> int:
    path = state_path(settings.state_dir, settings.dry_run)
    state = load_state(path)
    evidence = _load_evidence(settings, now)
    probes = probe_pair(settings.base_url, settings.timeout_seconds, opener)
    assessment = evaluate(now, probes, evidence, settings)
    # Removing the evidence source says nothing about an open backup or disk incident.
    unobserved = set(KNOWN_INCIDENTS) - {"service"} if evidence is None else set()
    if any(f.incident == "backup-job" and f.reason.startswith("evidence-") for f in assessment.findings):
        # The schedule and overrun checks both depend on the missing job evidence.
        unobserved.update(("backup-schedule", "backup-overrun"))
    journal = _open_journal(settings)
    if journal is not None:
        journal.reopen_relapses(assessment.findings, state)
    plan = plan_notices(state, assessment.findings, now, settings.repeat, unobserved)
    snapshot = {name: copy.copy(body) for name, body in state.incidents.items()}
    closed_unannounced = _keep_quiet(
        state, plan.quiet, unobserved | {finding.incident for finding in assessment.findings}
    )
    if journal is not None:
        journal.observe(assessment.findings, snapshot, now)
        for notice in plan.deliveries:
            if notice.kind == "recovery":
                journal.mark_recovered(notice.incident, now)
        journal.close_unannounced(closed_unannounced, now)
    attempt = _Attempt(settings, state, journal, now, opener)
    notifications, failed = _deliver(attempt, _decorate(plan.deliveries, assessment))
    save_state(path, state)
    recorded = _record_history(settings, now, probes)
    if _save_journal(journal, now) and not settings.dry_run:
        try:
            publish_summary(settings, now, history_available=recorded)
        except (OSError, ValueError, TypeError):
            print("incident summary unavailable", file=sys.stderr)
    emit(_finish(_summary(assessment, evidence, attempt), notifications, failed))
    if failed:
        return 2
    return 0


def _ack(settings: Settings, names: list[str] | None, now) -> int:
    with exclusive_lock(settings.state_dir):
        path = state_path(settings.state_dir, settings.dry_run)
        state = load_state(path)
        acked = acknowledge_all(state, now) if names is None else acknowledge_named(state, names, now)
        save_state(path, state)
        journal = _open_journal(settings)
        if journal is not None:
            journal.record_ack(acked, now)
            _save_journal(journal, now)
    emit({"status": "ok", "acked": acked, "measuredAtUtc": format_utc(now)})
    return 0


def _record_history(settings: Settings, now, probes) -> bool:
    # History is best-effort: a local write failure must never block the check or its alerts.
    try:
        record_probe(settings.state_dir, settings.dry_run, now, probes)
        return True
    except Exception:
        print("probe history unavailable", file=sys.stderr)
        return False


def _open_journal(settings):
    try:
        return IncidentJournal(settings.state_dir, settings.dry_run)
    except (OSError, ValueError, TypeError):
        print("incident journal unavailable", file=sys.stderr)
        return None


def _save_journal(journal, now):
    if journal is None:
        return False
    try:
        journal.save(now)
        return True
    except (OSError, ValueError, TypeError):
        print("incident journal write failed", file=sys.stderr)
        return False


def _load_evidence(settings: Settings, now) -> Evidence | None:
    if settings.evidence_dir is None:
        return None
    return load_evidence(settings.evidence_dir, now)


def _keep_quiet(state, quiet, names: set[str]) -> list[str]:
    for finding in quiet:
        remember(state, finding)
    return close_unannounced(state, names)


def _decorate(notices, assessment: Assessment):
    stamp = assessment.last_good_external_at
    hours = assessment.external_age_hours
    return tuple(decorate(notice, stamp, hours) for notice in notices)


def _deliver(attempt: _Attempt, notices) -> tuple[list[dict], bool]:
    rows = []
    failed = False
    for notice in notices:
        row, sent = _send_one(attempt, notice)
        rows.append(row)
        failed = failed or not sent
    return rows, failed


def _send_one(attempt: _Attempt, notice) -> tuple[dict, bool]:
    if attempt.journal is not None:
        attempt.journal.begin_attempt(notice, attempt.now)
        _save_journal(attempt.journal, attempt.now)
    hold_open(attempt.state, notice)
    payload = build_payload(notice, attempt.now)
    try:
        mode = _mode(attempt, payload)
    except DeliveryError:
        if attempt.journal is not None:
            attempt.journal.finish_attempt(notice, False)
        return _row(notice, "failed", payload), False
    mark_sent(attempt.state, notice, attempt.now)
    if attempt.journal is not None:
        attempt.journal.finish_attempt(notice, True)
    return _row(notice, mode, payload), True


def _mode(attempt: _Attempt, payload: dict) -> str:
    if attempt.settings.dry_run:
        return "dry-run"
    if attempt.settings.webhook_url is None:
        raise ConfigError("webhookUrl is required when dryRun is false")
    post_webhook(attempt.settings.webhook_url, payload, attempt.settings.timeout_seconds, attempt.opener)
    return "webhook"


def _row(notice, mode: str, payload: dict) -> dict:
    return {"incident": notice.incident, "kind": notice.kind, "mode": mode, "payload": payload}


def _summary(assessment: Assessment, evidence: Evidence | None, attempt: _Attempt) -> dict:
    document = {
        "status": _health(assessment.findings),
        "evidence": _evidence_label(evidence),
        "measuredAtUtc": format_utc(attempt.now),
        "dryRun": attempt.settings.dry_run,
        "findings": [_public_finding(finding) for finding in assessment.findings],
    }
    if assessment.last_good_external_at is not None:
        document["lastGoodExternalAtUtc"] = assessment.last_good_external_at
        document["externalAgeHours"] = assessment.external_age_hours
    return document


def _finish(document: dict, notifications: list[dict], failed: bool) -> dict:
    document["deliveryFailed"] = failed
    document["notifications"] = notifications
    return document


def _health(findings: tuple[Finding, ...]) -> str:
    if any(finding.severity == "failure" for finding in findings):
        return "failed"
    if findings:
        return "warning"
    return "ok"


def _evidence_label(evidence: Evidence | None) -> str:
    if evidence is None:
        return "not-configured"
    if not evidence.directory_found:
        return "missing-directory"
    return "checked"


def _public_finding(finding: Finding) -> dict:
    document = {
        "incident": finding.incident,
        "severity": finding.severity,
        "stage": finding.stage,
        "reason": finding.reason,
        "action": finding.action,
    }
    _copy_present(document, "lastGoodExternalAtUtc", finding.last_good_external_at)
    _copy_present(document, "externalAgeHours", finding.external_age_hours)
    _copy_present(document, "storageUsedPercent", finding.storage_used_percent)
    return document


def _copy_present(document: dict, key: str, item) -> None:
    if item is not None:
        document[key] = item


def emit(document: dict) -> None:
    text = json.dumps(document, ensure_ascii=False, indent=2)
    try:
        print(text)
    except UnicodeEncodeError:
        print(json.dumps(document, ensure_ascii=True, indent=2))


def _clock(raw: str | None):
    if raw is None:
        return current_utc()
    parsed = parse_utc(raw)
    if parsed is None:
        raise ConfigError("--now must be ISO UTC")
    return parsed


def _add_check(parser: argparse.ArgumentParser) -> None:
    _add_common(parser)
    parser.set_defaults(incidents=None)


def _add_ack(parser: argparse.ArgumentParser) -> None:
    _add_common(parser)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--incident", action="append", dest="incidents")
    group.add_argument("--all", action="store_true")


def _add_common(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("--config", required=True, type=Path)
    parser.add_argument("--now")
