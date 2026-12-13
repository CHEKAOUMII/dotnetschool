"""Behavior tests for the external monitor. The opener never contacts a network."""

import contextlib
import io
import json
import os
import sys
import tempfile
import time
import unittest
import urllib.error
from datetime import datetime, timedelta, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from pencil2_monitor.check import main
from pencil2_monitor.probe import RedirectRefused, RejectRedirect, build_opener

NOW = datetime(2026, 12, 12, 3, 0, tzinfo=timezone.utc)
ORIGIN = "https://nibras.example.invalid"
WEBHOOK = "https://alerts.example.invalid/pencil2"
PROBE_SECRET = "SECRET_BODY_TOKEN"
RECORD_SECRET = "طالب-سري"
PAYLOAD_KEYS = {
    "source",
    "kind",
    "incident",
    "severity",
    "stage",
    "reason",
    "measuredAtUtc",
    "openedAtUtc",
    "action",
    "lastGoodExternalAtUtc",
    "externalAgeHours",
    "storageUsedPercent",
}


class _Body:
    def __init__(self, status: int, payload: bytes):
        self.status = status
        self._payload = payload

    def read(self, amount: int = -1) -> bytes:
        if amount < 0 or amount > len(self._payload):
            amount = len(self._payload)
        chunk = self._payload[:amount]
        self._payload = self._payload[amount:]
        return chunk

    def __enter__(self):
        return self

    def __exit__(self, *args):
        return False


class RecordingOpener:
    def __init__(self):
        self.responses = {}
        self.posts = []
        self.calls = []
        self.fail_posts = False

    def open(self, request, timeout=None):
        self.calls.append(request.full_url)
        if request.get_method() == "POST":
            self.posts.append(request.data)
            if self.fail_posts:
                raise urllib.error.URLError("down")
            return _Body(204, b"")
        status, payload = self.responses[request.full_url]
        return _Body(status, payload)


class MonitorTests(unittest.TestCase):
    def test_healthy_evidence_stays_quiet_when_dry_run_is_omitted(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.healthy_opener()
            evidence = self.plant(root, self.healthy_files(NOW))
            code, report, _, _ = self.invoke(
                root,
                opener,
                ["check", "--now", self.iso(NOW)],
                evidenceDir=str(evidence),
                webhookUrl=WEBHOOK,
            )
        self.assertEqual(code, 0)
        self.assertEqual(report["status"], "ok")
        self.assertTrue(report["dryRun"])
        self.assertEqual(report["evidence"], "checked")
        self.assertEqual(report["findings"], [])
        self.assertEqual(report["notifications"], [])
        self.assertEqual(report["lastGoodExternalAtUtc"], "2026-12-12T02:40:00Z")
        self.assertEqual(opener.posts, [])
        self.assertNotIn(RECORD_SECRET, json.dumps(report, ensure_ascii=False))

    def test_local_success_does_not_prove_the_external_copy(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            evidence = self.plant(root, {"local.json": {"status": "ok", "measuredAtUtc": "2026-12-12T02:40:00Z"}})
            code, report, _, _ = self.invoke(
                root,
                self.healthy_opener(),
                ["check", "--now", self.iso(NOW)],
                evidenceDir=str(evidence),
            )
        reasons = {finding["incident"]: finding["reason"] for finding in report["findings"]}
        self.assertEqual(code, 0)
        self.assertEqual(report["status"], "failed")
        self.assertNotIn("backup-local", reasons)
        self.assertEqual(reasons["backup-external"], "evidence-missing")
        self.assertEqual(reasons["backup-age"], "evidence-missing")

    def test_external_age_uses_only_the_last_success_file(self):
        cases = (
            ("exact target is still acceptable", timedelta(hours=24), None),
            ("past the target alerts", timedelta(hours=24, seconds=1), "too-old"),
        )
        for name, age, expected in cases:
            with self.subTest(name):
                moment = NOW
                files = self.healthy_files(moment)
                files["last-external-success.json"] = {
                    "status": "ok",
                    "measuredAtUtc": self.iso(moment - age),
                }
                report = self.check_files(files, moment)
                reasons = {finding["incident"]: finding["reason"] for finding in report["findings"]}
                self.assertEqual(reasons.get("backup-age"), expected)
                self.assertNotIn("backup-local", reasons)

    def test_external_failure_stands_beside_a_recent_success(self):
        files = self.healthy_files(NOW)
        files["external.json"] = {"status": "failed", "measuredAtUtc": "2026-12-12T02:50:00Z"}
        report = self.check_files(files, NOW)
        reasons = {finding["incident"]: finding["reason"] for finding in report["findings"]}
        self.assertEqual(reasons, {"backup-external": "status-failed"})
        self.assertIn("lastGoodExternalAtUtc", report["findings"][0])

    def test_schedule_miss_waits_until_the_window_closes(self):
        cases = (
            ("on the open", NOW, "2026-12-12T02:15:00Z", "2026-12-12T02:50:00Z", False),
            ("before the open", NOW, "2026-12-12T02:14:59Z", "2026-12-12T02:50:00Z", True),
            ("inside jitter", datetime(2026, 12, 12, 2, 30, tzinfo=timezone.utc), "2026-12-11T02:20:00Z", "2026-12-11T02:50:00Z", False),
            ("at the deadline", datetime(2026, 12, 12, 2, 50, tzinfo=timezone.utc), "2026-12-11T02:20:00Z", "2026-12-11T03:00:00Z", True),
            ("one second early", datetime(2026, 12, 12, 2, 49, 59, tzinfo=timezone.utc), "2026-12-11T02:20:00Z", "2026-12-11T03:00:00Z", False),
        )
        for name, moment, started, measured, missed in cases:
            with self.subTest(name):
                report = self.check_files(self.job_files(started, measured), moment)
                reasons = [finding["reason"] for finding in report["findings"] if finding["incident"] == "backup-schedule"]
                self.assertEqual(reasons, ["not-started"] if missed else [])

    def test_overrun_schedule_and_recorded_failure_stay_independent(self):
        long_run = self.job_files("2026-12-12T02:20:00Z", "2026-12-12T04:55:00Z", "running")
        finished = self.job_files("2026-12-12T02:20:00Z", "2026-12-12T04:55:00Z", "ok")
        failed = self.job_files("2026-12-11T02:20:00Z", "2026-12-12T02:55:00Z", "failed")
        late = self.job_files("2026-12-11T02:20:00Z", "2026-12-12T02:55:00Z", "running")
        five = datetime(2026, 12, 12, 5, 0, tzinfo=timezone.utc)
        self.assertEqual(self.incidents(long_run, five), {"backup-overrun"})
        self.assertEqual(self.incidents(finished, five), set())
        self.assertEqual(self.incidents(failed, NOW), {"backup-job"})
        self.assertEqual(self.incidents(late, NOW), {"backup-overrun", "backup-schedule"})

    def test_stale_success_is_not_current_and_a_recorded_failure_stays_failed(self):
        stale = self.healthy_files(NOW)
        stale["local.json"] = {"status": "ok", "measuredAtUtc": "2026-12-10T20:00:00Z"}
        failed = self.healthy_files(NOW)
        failed["local.json"] = {"status": "failed", "measuredAtUtc": "2026-12-10T20:00:00Z"}
        self.assertEqual(self.reason(stale, "backup-local"), "evidence-stale")
        self.assertEqual(self.reason(failed, "backup-local"), "status-failed")

    def test_disk_warning_starts_above_80_and_ignores_a_stale_reading(self):
        cases = (
            ("at the limit", 80, "2026-12-12T02:40:00Z", None),
            ("above the limit", 80.01, "2026-12-12T02:40:00Z", "disk-high"),
            ("old high reading", 95, "2026-12-10T20:00:00Z", "evidence-stale"),
        )
        for name, percent, measured, expected in cases:
            with self.subTest(name):
                files = self.healthy_files(NOW)
                files["disk.json"] = {"storageUsedPercent": percent, "measuredAtUtc": measured}
                report = self.check_files(files, NOW)
                finding = next((item for item in report["findings"] if item["incident"] == "disk"), None)
                if expected is None:
                    self.assertIsNone(finding)
                    continue
                self.assertEqual(finding["reason"], expected)
                if expected == "disk-high":
                    self.assertEqual(report["status"], "warning")
                    self.assertEqual(finding["storageUsedPercent"], 80.01)

    def test_missing_evidence_directory_is_not_healthy(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            code, report, _, _ = self.invoke(
                root,
                self.healthy_opener(),
                ["check", "--now", self.iso(NOW)],
                evidenceDir=str(root / "absent"),
            )
        self.assertEqual(code, 0)
        self.assertEqual(report["evidence"], "missing-directory")
        self.assertEqual(report["status"], "failed")
        self.assertIn("backup-age", self.incident_set(report))

    def test_malformed_evidence_is_not_success(self):
        cases = (
            "array",
            "offset",
            "directory",
            "oversize",
            "failed-success",
            "bool-percent",
        )
        for name in cases:
            with self.subTest(name):
                report = self.malformed(name)
                self.assertEqual(report["status"], "failed")
                self.assertNotIn(RECORD_SECRET, json.dumps(report, ensure_ascii=False))

    def test_service_outage_is_one_sanitized_alert(self):
        cases = (("healthz", 503, 200, "healthz"), ("both", 503, 503, "healthz,readyz"))
        for name, health, ready, stage in cases:
            with self.subTest(name):
                opener = self.healthy_opener()
                body = json.dumps({"status": "unavailable", "detail": PROBE_SECRET}).encode()
                opener.responses[f"{ORIGIN}/healthz"] = (503, body)
                opener.responses[f"{ORIGIN}/readyz"] = (ready, body if ready != 200 else self.ok_body())
                with tempfile.TemporaryDirectory() as tmp:
                    root = Path(tmp)
                    evidence = self.plant(root, self.healthy_files(NOW))
                    code, report, _, _ = self.invoke(
                        root,
                        opener,
                        ["check", "--now", self.iso(NOW)],
                        evidenceDir=str(evidence),
                        dryRun=False,
                        webhookUrl=WEBHOOK,
                    )
                self.assertEqual(code, 0)
                self.assertEqual(len(report["notifications"]), 1)
                payload = report["notifications"][0]["payload"]
                self.assertEqual(payload["stage"], stage)
                self.assertEqual(payload["incident"], "service")
                self.assertEqual(payload["lastGoodExternalAtUtc"], "2026-12-12T02:40:00Z")
                self.assertTrue(set(payload) <= PAYLOAD_KEYS)
                posted = b"".join(opener.posts).decode()
                self.assertNotIn(PROBE_SECRET, posted)
                self.assertNotIn(ORIGIN, posted)
                self.assertNotIn(RECORD_SECRET, posted)

    def test_outage_repeats_until_ack_and_then_sends_one_recovery(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            first = self.invoke(root, opener, ["check", "--now", self.iso(NOW)], webhookUrl=WEBHOOK)[1]
            early = NOW + timedelta(minutes=30) - timedelta(seconds=1)
            quiet = self.invoke(root, opener, ["check", "--now", self.iso(early)], webhookUrl=WEBHOOK)[1]
            due = NOW + timedelta(minutes=30)
            repeat = self.invoke(root, opener, ["check", "--now", self.iso(due)], webhookUrl=WEBHOOK)[1]
            self.invoke(root, opener, ["ack", "--all", "--now", self.iso(due)], webhookUrl=WEBHOOK)
            acked = self.invoke(root, opener, ["check", "--now", self.iso(due + timedelta(minutes=30))], webhookUrl=WEBHOOK)[1]
            opener.responses = self.healthy_opener().responses
            recovery = self.invoke(root, opener, ["check", "--now", self.iso(due + timedelta(minutes=31))], webhookUrl=WEBHOOK)[1]
            again = self.invoke(root, opener, ["check", "--now", self.iso(due + timedelta(minutes=32))], webhookUrl=WEBHOOK)[1]
        self.assertEqual(first["notifications"][0]["kind"], "failure")
        self.assertTrue(first["dryRun"])
        self.assertEqual(quiet["notifications"], [])
        self.assertEqual(repeat["notifications"][0]["kind"], "repeat")
        self.assertEqual(repeat["notifications"][0]["payload"]["openedAtUtc"], first["notifications"][0]["payload"]["openedAtUtc"])
        self.assertEqual(acked["notifications"], [])
        self.assertEqual(acked["findings"][0]["incident"], "service")
        self.assertEqual(recovery["notifications"][0]["kind"], "recovery")
        self.assertEqual(recovery["status"], "ok")
        self.assertEqual(again["notifications"], [])
        self.assertEqual(opener.posts, [])

    def test_ack_stops_only_the_named_incident(self):
        files = self.healthy_files(NOW)
        files["disk.json"] = {"storageUsedPercent": 91, "measuredAtUtc": "2026-12-12T02:40:00Z"}
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            evidence = self.plant(root, files)
            options = {"evidenceDir": str(evidence), "webhookUrl": WEBHOOK}
            first = self.invoke(root, opener, ["check", "--now", self.iso(NOW)], **options)[1]
            self.invoke(root, opener, ["ack", "--incident", "disk", "--now", self.iso(NOW)], **options)
            later = self.invoke(root, opener, ["check", "--now", self.iso(NOW + timedelta(minutes=30))], **options)[1]
        self.assertEqual({item["incident"] for item in first["notifications"]}, {"service", "disk"})
        self.assertEqual([item["incident"] for item in later["notifications"]], ["service"])

    def test_changed_evidence_is_not_hidden_by_the_previous_alert(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.healthy_opener()
            files = self.healthy_files(NOW)
            del files["external.json"]
            evidence = self.plant(root, files)
            options = {"evidenceDir": str(evidence)}
            first = self.invoke(root, opener, ["check", "--now", self.iso(NOW)], **options)[1]
            self.write_json(evidence, "external.json", {"status": "failed", "measuredAtUtc": "2026-12-12T02:55:00Z"})
            second = self.invoke(root, opener, ["check", "--now", self.iso(NOW)], **options)[1]
        self.assertEqual(self.reason_in(first, "backup-external"), "evidence-missing")
        self.assertEqual(second["notifications"][0]["payload"]["reason"], "status-failed")

    def test_recovered_outage_alerts_again_when_it_returns(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            self.invoke(root, opener, ["check", "--now", self.iso(NOW)])
            opener.responses = self.healthy_opener().responses
            recovery = self.invoke(root, opener, ["check", "--now", self.iso(NOW)])[1]
            opener.responses = self.down_opener().responses
            again = self.invoke(root, opener, ["check", "--now", self.iso(NOW)])[1]
        self.assertEqual(recovery["notifications"][0]["kind"], "recovery")
        self.assertEqual(again["notifications"][0]["kind"], "failure")

    def test_dry_run_ack_cannot_suppress_first_real_notice(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            args = ["check", "--now", self.iso(NOW)]
            self.invoke(root, opener, args)
            self.invoke(root, opener, ["ack", "--all", "--now", self.iso(NOW)])
            report = self.invoke(root, opener, args, dryRun=False, webhookUrl=WEBHOOK)[1]
            self.assertEqual(len(opener.posts), 1)
            self.assertEqual(report["notifications"][0]["kind"], "failure")

    def test_removing_evidence_source_is_not_recovery(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.healthy_opener()
            args = ["check", "--now", self.iso(NOW)]
            files = self.healthy_files(NOW)
            files["external.json"]["status"] = "failed"
            evidence = self.plant(root, files)
            self.invoke(root, opener, args, evidenceDir=str(evidence))
            self.assertEqual(self.invoke(root, opener, args)[1]["notifications"], [])
            self.plant(root, self.healthy_files(NOW))
            report = self.invoke(root, opener, args, evidenceDir=str(evidence))[1]
            self.assertEqual(report["notifications"][0]["kind"], "recovery")
            self.assertEqual(report["notifications"][0]["incident"], "backup-external")

    def test_redirected_webhook_is_a_delivery_failure(self):
        with tempfile.TemporaryDirectory() as tmp:
            opener = self.down_opener()
            original_open = opener.open

            def refuse_redirect(request, timeout):
                if request.get_method() == "POST":
                    raise RedirectRefused()
                return original_open(request, timeout)

            opener.open = refuse_redirect
            code, report, _, _ = self.invoke(Path(tmp), opener, ["check"], dryRun=False, webhookUrl=WEBHOOK)
            self.assertEqual(code, 2)
            self.assertTrue(report["deliveryFailed"])

    def test_failed_webhook_is_retried_before_dedup(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            opener.fail_posts = True
            options = {"dryRun": False, "webhookUrl": WEBHOOK}
            failed = self.invoke(root, opener, ["check", "--now", self.iso(NOW)], **options)
            opener.fail_posts = False
            sent = self.invoke(root, opener, ["check", "--now", self.iso(NOW)], **options)
            held = self.invoke(root, opener, ["check", "--now", self.iso(NOW)], **options)
        self.assertEqual(failed[0], 2)
        self.assertEqual(failed[1]["notifications"][0]["mode"], "failed")
        self.assertEqual(sent[0], 0)
        self.assertEqual(sent[1]["notifications"][0]["kind"], "failure")
        self.assertEqual(sent[1]["notifications"][0]["mode"], "webhook")
        self.assertEqual(
            sent[1]["notifications"][0]["payload"]["openedAtUtc"],
            failed[1]["notifications"][0]["payload"]["openedAtUtc"],
        )
        self.assertEqual(held[1]["notifications"], [])
        self.assertEqual(len(opener.posts), 2)
        self.assertNotIn(PROBE_SECRET, b"".join(opener.posts).decode())

    def test_rejected_settings_do_not_probe(self):
        cases = (
            {"baseUrl": "http://nibras.example.invalid"},
            {"dryRun": False, "webhookUrl": "https://user:secret-token@alerts.example.invalid/hook"},
            {"dryRun": False},
            {"dryRun": "yes"},
            {"unexpected": True},
        )
        for overrides in cases:
            with self.subTest(overrides):
                with tempfile.TemporaryDirectory() as tmp:
                    opener = RecordingOpener()
                    code, report, stderr, _ = self.invoke(Path(tmp), opener, ["check", "--now", self.iso(NOW)], **overrides)
                self.assertEqual(code, 2)
                self.assertEqual(report, {})
                self.assertEqual(opener.calls, [])
                self.assertNotIn("secret-token", stderr)

    def test_non_utc_clock_override_does_not_probe(self):
        with tempfile.TemporaryDirectory() as tmp:
            opener = RecordingOpener()
            code, report, _, _ = self.invoke(
                Path(tmp),
                opener,
                ["check", "--now", "2026-12-12T03:00:00+01:00"],
            )
        self.assertEqual(code, 2)
        self.assertEqual(report, {})
        self.assertEqual(opener.calls, [])

    def test_held_lock_skips_the_probe(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            state = root / "state"
            state.mkdir()
            (state / ".lock").write_text("held", encoding="ascii")
            opener = self.healthy_opener()
            code, _, stderr, _ = self.invoke(root, opener, ["check", "--now", self.iso(NOW)])
        self.assertEqual(code, 2)
        self.assertIn("lock held", stderr)
        self.assertEqual(opener.calls, [])

    def test_abandoned_lock_does_not_block_the_next_run(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            state = root / "state"
            state.mkdir()
            lock = state / ".lock"
            lock.write_text("old", encoding="ascii")
            old = time.time() - 16 * 60
            os.utime(lock, (old, old))
            code, report, _, _ = self.invoke(root, self.healthy_opener(), ["check", "--now", self.iso(NOW)])
        self.assertEqual(code, 0)
        self.assertEqual(report["status"], "ok")
        self.assertFalse(lock.exists())

    def test_opener_ignores_proxy_environment(self):
        previous = os.environ.get("HTTPS_PROXY")
        os.environ["HTTPS_PROXY"] = "http://proxy.example.invalid:8080"
        try:
            opener = build_opener()
        finally:
            if previous is None:
                os.environ.pop("HTTPS_PROXY", None)
            else:
                os.environ["HTTPS_PROXY"] = previous
        installed = [proxy for handler in opener.handlers for proxy in getattr(handler, "proxies", {}).values()]
        self.assertNotIn("http://proxy.example.invalid:8080", installed)

    def test_redirect_is_refused(self):
        with self.assertRaises(RedirectRefused):
            RejectRedirect().redirect_request(None, None, 302, "found", {}, "http://nibras.example.invalid/")

    def check_files(self, files: dict, moment: datetime) -> dict:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            evidence = self.plant(root, files)
            return self.invoke(
                root,
                self.healthy_opener(),
                ["check", "--now", self.iso(moment)],
                evidenceDir=str(evidence),
            )[1]

    def incidents(self, files: dict, moment: datetime) -> set[str]:
        return self.incident_set(self.check_files(files, moment))

    def reason(self, files: dict, incident: str) -> str:
        report = self.check_files(files, NOW)
        return self.reason_in(report, incident)

    def reason_in(self, report: dict, incident: str) -> str:
        return next(finding["reason"] for finding in report["findings"] if finding["incident"] == incident)

    def incident_set(self, report: dict) -> set[str]:
        return {finding["incident"] for finding in report["findings"]}

    def malformed(self, name: str) -> dict:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            evidence = self.plant(root, self.healthy_files(NOW))
            self.damage(evidence, name)
            _, report, _, _ = self.invoke(
                root,
                self.healthy_opener(),
                ["check", "--now", self.iso(NOW)],
                evidenceDir=str(evidence),
            )
        return report

    def damage(self, evidence: Path, name: str) -> None:
        if name == "array":
            (evidence / "local.json").write_text(f'["{RECORD_SECRET}"]', encoding="utf-8")
        elif name == "offset":
            self.write_json(evidence, "local.json", {"status": "ok", "measuredAtUtc": "2026-12-12T02:40:00+01:00"})
        elif name == "directory":
            (evidence / "local.json").unlink()
            (evidence / "local.json").mkdir()
        elif name == "oversize":
            (evidence / "local.json").write_text(RECORD_SECRET + ("x" * 70000), encoding="utf-8")
        elif name == "failed-success":
            self.write_json(
                evidence,
                "last-external-success.json",
                {"status": "failed", "measuredAtUtc": "2026-12-12T02:40:00Z", "note": RECORD_SECRET},
            )
        else:
            self.write_json(
                evidence,
                "disk.json",
                {"storageUsedPercent": True, "measuredAtUtc": "2026-12-12T02:40:00Z", "note": RECORD_SECRET},
            )

    def job_files(self, started: str, measured: str, status: str = "ok") -> dict:
        files = self.healthy_files(NOW)
        files["job.json"] = {"status": status, "startedAtUtc": started, "measuredAtUtc": measured}
        files["local.json"]["measuredAtUtc"] = measured
        files["external.json"]["measuredAtUtc"] = measured
        files["disk.json"]["measuredAtUtc"] = measured
        return files

    def healthy_files(self, moment: datetime) -> dict:
        stamp = "2026-12-12T02:40:00+00:00" if moment == NOW else self.iso(moment - timedelta(minutes=10))
        started = moment.replace(hour=2, minute=20, second=0, microsecond=0)
        return {
            "local.json": {"status": "ok", "measuredAtUtc": stamp, "studentName": RECORD_SECRET},
            "external.json": {"status": "ok", "measuredAtUtc": self.as_z(stamp)},
            "job.json": {"status": "ok", "startedAtUtc": self.iso(started), "measuredAtUtc": self.as_z(stamp)},
            "last-external-success.json": {"status": "ok", "measuredAtUtc": self.as_z(stamp)},
            "disk.json": {"storageUsedPercent": 55, "measuredAtUtc": self.as_z(stamp)},
        }

    def plant(self, root: Path, files: dict) -> Path:
        evidence = root / "evidence"
        for name, document in files.items():
            self.write_json(evidence, name, document)
        return evidence

    def write_json(self, directory: Path, name: str, document: dict) -> None:
        directory.mkdir(parents=True, exist_ok=True)
        (directory / name).write_text(json.dumps(document), encoding="utf-8")

    def invoke(self, root: Path, opener, args: list[str], **overrides):
        document = {"baseUrl": ORIGIN, "stateDir": str(root / "state")}
        document.update(overrides)
        path = root / "monitor.json"
        path.write_text(json.dumps(document), encoding="utf-8")
        stdout, stderr = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            code = main([*args, "--config", str(path)], opener=opener)
        text = stdout.getvalue().strip()
        report = json.loads(text) if text else {}
        return code, report, stderr.getvalue(), opener

    def healthy_opener(self) -> RecordingOpener:
        opener = RecordingOpener()
        opener.responses[f"{ORIGIN}/healthz"] = (200, self.ok_body())
        opener.responses[f"{ORIGIN}/readyz"] = (200, self.ok_body())
        return opener

    def down_opener(self) -> RecordingOpener:
        opener = self.healthy_opener()
        body = json.dumps({"status": "unavailable", "detail": PROBE_SECRET}).encode()
        opener.responses[f"{ORIGIN}/healthz"] = (503, body)
        return opener

    def ok_body(self) -> bytes:
        return json.dumps({"status": "ok", "provider": "", "note": RECORD_SECRET}).encode()

    def iso(self, moment: datetime) -> str:
        return moment.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

    def as_z(self, stamp: str) -> str:
        if stamp.endswith("+00:00"):
            return stamp[:-6] + "Z"
        return stamp


if __name__ == "__main__":
    unittest.main()
