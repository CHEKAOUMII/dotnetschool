"""Decide which independent checks are unhealthy. This module does not send alerts."""

from dataclasses import dataclass, replace
from datetime import datetime, timedelta

from pencil2_monitor.config import Schedule, Settings
from pencil2_monitor.evidence import MISSING, PRESENT, Evidence, Measurement
from pencil2_monitor.probe import EndpointProbe
from pencil2_monitor.timeutil import age_hours, exceeded, format_utc

KNOWN_INCIDENTS = (
    "service",
    "backup-schedule",
    "backup-job",
    "backup-overrun",
    "backup-local",
    "backup-external",
    "backup-age",
    "disk",
)

_ACTIONS = {
    "service": "تحقق من تشغيل Pencil2.Server ومن فحص الجاهزية. هذا التنبيه لا يتضمن بيانات مدرسية.",
    "backup-local": "راجع فشل النسخ المحلي على الخادم. هذا التنبيه لا يثبت حالة النسخة الخارجية.",
    "backup-external": "راجع فشل النقل أو التحقق الخارجي. لا تعلن سلامة النسخة الخارجية من نجاح النسخ المحلي.",
    "backup-job": "راجع مهمة النسخ على الخادم. لا تفترض نجاح النسخ من غياب تفصيل إضافي.",
    "backup-schedule": "لم تبدأ مهمة النسخ بعد نافذة الجدولة المتوقعة. راجع المؤقت على الخادم.",
    "backup-age": "تجاوز عمر آخر نسخة خارجية سليمة الهدف. لا تعلن السلامة من النسخ المحلي.",
    "backup-overrun": "تجاوزت مهمة النسخ المدة المعتادة وما زالت قيد التشغيل.",
    "disk": "تجاوز استعمال القرص حد التحذير. راجع السعة والاحتفاظ دون فتح محتوى النسخ.",
    "evidence-missing": "الدليل غير موجود لدى المراقب المستقل. يلزم تسليمه بمزامنة آمنة منفصلة. لا تفترض النجاح.",
    "evidence-stale": "قياس الدليل أقدم من الحد المقبول. لا تعامل القياس القديم كنجاح حالي.",
    "evidence-invalid": "ملف الدليل لا يطابق العقد. لا تفترض النجاح.",
}


@dataclass(frozen=True)
class Finding:
    incident: str
    severity: str
    stage: str
    reason: str
    action: str
    fingerprint: str
    last_good_external_at: str | None = None
    external_age_hours: float | None = None
    storage_used_percent: float | None = None


@dataclass(frozen=True)
class Assessment:
    findings: tuple[Finding, ...]
    last_good_external_at: str | None
    external_age_hours: float | None


def evaluate(
    now: datetime,
    probes: tuple[EndpointProbe, ...],
    evidence: Evidence | None,
    settings: Settings,
) -> Assessment:
    findings = list(_service(probes))
    success = None
    if evidence is not None:
        findings.extend(_backup(evidence, now, settings))
        success = _success(evidence.last_external_success, now)
    stamp, hours = success if success is not None else (None, None)
    ordered = tuple(_ordered(_attach(findings, success)))
    return Assessment(ordered, stamp, hours)


def required_window_open(now: datetime, schedule: Schedule) -> datetime:
    """Today's run is required only after jitter and grace. Until then, yesterday's open still counts."""
    today = now.replace(
        hour=schedule.hour_utc,
        minute=schedule.minute_utc,
        second=0,
        microsecond=0,
    )
    if now >= today + schedule.jitter + schedule.grace:
        return today
    return today - timedelta(days=1)


def _service(probes: tuple[EndpointProbe, ...]) -> list[Finding]:
    failed = [probe for probe in probes if probe.reason]
    if not failed:
        return []
    reasons = {probe.reason for probe in failed}
    reason = failed[0].reason if len(reasons) == 1 else "unavailable"
    stage = ",".join(probe.name for probe in failed)
    return [_finding("service", "failure", stage, reason or "unavailable")]


def _backup(evidence: Evidence, now: datetime, settings: Settings) -> list[Finding]:
    findings = []
    findings.extend(_named_copy(evidence.local, now, settings.evidence_max_age, ("backup-local", "local-copy")))
    findings.extend(_named_copy(evidence.external, now, settings.evidence_max_age, ("backup-external", "external-copy")))
    findings.extend(_job(evidence.job, now, settings))
    findings.extend(_age(evidence.last_external_success, now, settings.external_max_age))
    findings.extend(_disk(evidence.disk, now, settings))
    return findings


def _named_copy(measurement: Measurement, now: datetime, max_age: timedelta, identity: tuple[str, str]) -> list[Finding]:
    reason = _copy_reason(measurement, now, max_age)
    if reason is None:
        return []
    incident, stage = identity
    return [_finding(incident, "failure", stage, reason)]


def _copy_reason(measurement: Measurement, now: datetime, max_age: timedelta) -> str | None:
    if measurement.kind == MISSING:
        return "evidence-missing"
    if measurement.kind != PRESENT or measurement.measured_at is None:
        return "evidence-invalid"
    if measurement.status == "failed":
        return "status-failed"
    if exceeded(measurement.measured_at, max_age, now):
        return "evidence-stale"
    return None


def _job(measurement: Measurement, now: datetime, settings: Settings) -> list[Finding]:
    if measurement.kind == MISSING:
        return [_finding("backup-job", "failure", "backup-job", "evidence-missing")]
    if measurement.kind != PRESENT:
        return [_finding("backup-job", "failure", "backup-job", "evidence-invalid")]
    if measurement.status == "failed":
        return [_finding("backup-job", "failure", "backup-job", "status-failed")]
    if measurement.measured_at is None or measurement.started_at is None:
        return [_finding("backup-job", "failure", "backup-job", "evidence-invalid")]
    if exceeded(measurement.measured_at, settings.evidence_max_age, now):
        return [_finding("backup-job", "failure", "backup-job", "evidence-stale")]
    return _running_job(measurement.started_at, measurement.status or "", now, settings)


def _running_job(started: datetime, status: str, now: datetime, settings: Settings) -> list[Finding]:
    findings = []
    if status == "running" and exceeded(started, settings.max_running, now):
        findings.append(_finding("backup-overrun", "failure", "backup-job", "overrun"))
    if started < required_window_open(now, settings.schedule):
        findings.append(_finding("backup-schedule", "failure", "backup-schedule", "not-started"))
    return findings


def _age(measurement: Measurement, now: datetime, max_age: timedelta) -> list[Finding]:
    if measurement.kind == MISSING:
        return [_finding("backup-age", "failure", "external-age", "evidence-missing")]
    if measurement.kind != PRESENT or measurement.measured_at is None:
        return [_finding("backup-age", "failure", "external-age", "evidence-invalid")]
    if exceeded(measurement.measured_at, max_age, now):
        return [_finding("backup-age", "failure", "external-age", "too-old")]
    return []


def _disk(measurement: Measurement, now: datetime, settings: Settings) -> list[Finding]:
    if measurement.kind == MISSING:
        return [_finding("disk", "failure", "disk", "evidence-missing")]
    if measurement.kind != PRESENT or measurement.percent is None or measurement.measured_at is None:
        return [_finding("disk", "failure", "disk", "evidence-invalid")]
    if exceeded(measurement.measured_at, settings.evidence_max_age, now):
        return [_finding("disk", "failure", "disk", "evidence-stale")]
    if measurement.percent <= settings.disk_warn_percent:
        return []
    warning = _finding("disk", "warning", "disk", "disk-high")
    return [replace(warning, storage_used_percent=round(measurement.percent, 2))]


def _success(measurement: Measurement, now: datetime) -> tuple[str, float] | None:
    if measurement.kind != PRESENT or measurement.measured_at is None:
        return None
    return format_utc(measurement.measured_at), age_hours(measurement.measured_at, now)


def _attach(findings: list[Finding], success: tuple[str, float] | None) -> list[Finding]:
    if success is None:
        return findings
    stamp, hours = success
    attached = []
    for finding in findings:
        if finding.last_good_external_at is not None:
            attached.append(finding)
            continue
        attached.append(replace(finding, last_good_external_at=stamp, external_age_hours=hours))
    return attached


def _ordered(findings: list[Finding]) -> list[Finding]:
    rank = {name: index for index, name in enumerate(KNOWN_INCIDENTS)}
    return sorted(findings, key=lambda finding: rank[finding.incident])


def _finding(incident: str, severity: str, stage: str, reason: str) -> Finding:
    return Finding(
        incident=incident,
        severity=severity,
        stage=stage,
        reason=reason,
        action=_action(incident, reason),
        fingerprint=_fingerprint(incident, reason),
    )


def _action(incident: str, reason: str) -> str:
    if reason in ("evidence-missing", "evidence-stale", "evidence-invalid"):
        return _ACTIONS[reason]
    return _ACTIONS[incident]


def _fingerprint(incident: str, reason: str) -> str:
    if incident == "service":
        return "service:unavailable"
    return f"{incident}:{reason}"
