"""Tests for the durable incident journal. The opener never contacts a network."""

import contextlib
import io
import json
import sys
import tempfile
import unittest
from unittest.mock import patch
import urllib.error
from datetime import datetime, timedelta, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from pencil2_monitor.check import main
from pencil2_monitor.journal import IncidentJournal, Occurrence, read_incidents

NOW = datetime(2026, 12, 12, 3, 0, tzinfo=timezone.utc)
ORIGIN = "https://nibras.example.invalid"
WEBHOOK = "https://alerts.example.invalid/pencil2"
FIELDS = {
    "incident", "stage", "reason", "severity", "openedAtUtc", "lastSeenAtUtc",
    "recoveredAtUtc", "ackedAtUtc", "delivery", "attempts", "lastAttemptAtUtc", "notice",
}


class _Body:
    def __init__(self, status, payload):
        self.status = status
        self._payload = payload

    def read(self, amount=-1):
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
        self.fail_posts = False

    def open(self, request, timeout=None):
        if request.get_method() == "POST":
            self.posts.append(request.data)
            if self.fail_posts:
                raise urllib.error.URLError("down")
            return _Body(204, b"")
        status, payload = self.responses[request.full_url]
        return _Body(status, payload)


class JournalTests(unittest.TestCase):
    def test_failure_repeat_ack_recovery_and_new_failure_are_two_occurrences(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            live = {"dryRun": False, "webhookUrl": WEBHOOK}
            self.invoke(root, opener, NOW, **live)
            self.invoke(root, opener, NOW + timedelta(minutes=30), **live)
            self.invoke(root, opener, NOW + timedelta(minutes=30), ack=True, **live)
            self.invoke(root, opener, NOW + timedelta(minutes=61), **live)
            opener.responses = self.healthy_opener().responses
            self.invoke(root, opener, NOW + timedelta(minutes=62), **live)
            opener.responses = self.down_opener().responses
            self.invoke(root, opener, NOW + timedelta(minutes=63), **live)
            rows = self.service_rows(root, NOW + timedelta(minutes=63))
        self.assertEqual(len(rows), 2)
        self.assertEqual(set(rows[0]), FIELDS)
        newest, oldest = rows
        self.assertEqual(newest["openedAtUtc"], self.iso(NOW + timedelta(minutes=63)))
        self.assertEqual(newest["attempts"], 1)
        self.assertEqual(newest["notice"], "failure")
        self.assertEqual(newest["delivery"], "accepted")
        self.assertIsNone(newest["recoveredAtUtc"])
        self.assertEqual(oldest["openedAtUtc"], self.iso(NOW))
        self.assertEqual(oldest["recoveredAtUtc"], self.iso(NOW + timedelta(minutes=62)))
        self.assertEqual(oldest["ackedAtUtc"], self.iso(NOW + timedelta(minutes=30)))
        self.assertEqual(oldest["attempts"], 3)
        self.assertEqual(oldest["notice"], "recovery")
        self.assertEqual(oldest["lastAttemptAtUtc"], self.iso(NOW + timedelta(minutes=62)))
        self.assertEqual(oldest["severity"], "failure")
        self.assertEqual(len(opener.posts), 4)

    def test_quiet_check_updates_last_seen_without_an_attempt(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            self.invoke(root, opener, NOW)
            self.invoke(root, opener, NOW + timedelta(minutes=5))
            rows = self.service_rows(root, NOW + timedelta(minutes=5), dry=True)
        self.assertEqual(len(rows), 1)
        self.assertEqual(rows[0]["lastSeenAtUtc"], self.iso(NOW + timedelta(minutes=5)))
        self.assertEqual(rows[0]["attempts"], 1)
        self.assertEqual(rows[0]["lastAttemptAtUtc"], self.iso(NOW))

    def test_both_endpoints_down_are_one_service_occurrence(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            body = json.dumps({"status": "unavailable"}).encode()
            opener.responses[f"{ORIGIN}/readyz"] = (503, body)
            self.invoke(root, opener, NOW)
            rows = self.service_rows(root, NOW, dry=True)
        self.assertEqual(len(rows), 1)
        self.assertEqual(rows[0]["stage"], "healthz,readyz")

    def test_failed_delivery_is_counted_and_retried_before_acceptance(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            opener.fail_posts = True
            live = {"dryRun": False, "webhookUrl": WEBHOOK}
            self.invoke(root, opener, NOW, **live)
            rows = self.service_rows(root, NOW)
            self.assertEqual(rows[0]["delivery"], "failed")
            self.assertEqual(rows[0]["attempts"], 1)
            self.assertIsNone(rows[0]["recoveredAtUtc"])
            opener.fail_posts = False
            self.invoke(root, opener, NOW + timedelta(minutes=5), **live)
            rows = self.service_rows(root, NOW + timedelta(minutes=5))
        self.assertEqual(rows[0]["delivery"], "accepted")
        self.assertEqual(rows[0]["attempts"], 2)
        self.assertEqual(rows[0]["openedAtUtc"], self.iso(NOW))
        self.assertEqual(len(opener.posts), 2)

    def test_recovery_time_is_first_healthy_check_even_when_its_notice_fails(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            live = {"dryRun": False, "webhookUrl": WEBHOOK}
            self.invoke(root, opener, NOW, **live)
            opener.responses = self.healthy_opener().responses
            opener.fail_posts = True
            code, _ = self.invoke(root, opener, NOW + timedelta(minutes=5), **live)
            self.assertEqual(code, 2)
            rows = self.service_rows(root, NOW + timedelta(minutes=5))
            self.assertEqual(rows[0]["recoveredAtUtc"], self.iso(NOW + timedelta(minutes=5)))
            self.assertEqual(rows[0]["delivery"], "failed")
            self.assertEqual(rows[0]["notice"], "recovery")
            self.assertEqual(rows[0]["attempts"], 2)
            opener.fail_posts = False
            self.invoke(root, opener, NOW + timedelta(minutes=10), **live)
            rows = self.service_rows(root, NOW + timedelta(minutes=10))
        self.assertEqual(rows[0]["recoveredAtUtc"], self.iso(NOW + timedelta(minutes=5)))
        self.assertEqual(rows[0]["delivery"], "accepted")
        self.assertEqual(rows[0]["attempts"], 3)
        self.assertEqual(len(opener.posts), 3)

    def test_never_announced_incident_closes_without_a_recovery_attempt(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            opener.fail_posts = True
            live = {"dryRun": False, "webhookUrl": WEBHOOK}
            self.invoke(root, opener, NOW, **live)
            opener.responses = self.healthy_opener().responses
            _, report = self.invoke(root, opener, NOW + timedelta(minutes=5), **live)
            rows = self.service_rows(root, NOW + timedelta(minutes=5))
        self.assertEqual(report["notifications"], [])
        self.assertEqual(len(opener.posts), 1)
        self.assertEqual(rows[0]["recoveredAtUtc"], self.iso(NOW + timedelta(minutes=5)))
        self.assertEqual(rows[0]["attempts"], 1)
        self.assertEqual(rows[0]["delivery"], "failed")
        self.assertEqual(rows[0]["notice"], "failure")

    def test_removing_evidence_source_does_not_close_or_recover(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.healthy_opener()
            _, files = self.healthy_files(NOW)
            files["external.json"] = {"status": "failed", "measuredAtUtc": self.iso(NOW - timedelta(minutes=20))}
            evidence = self.plant(root, files)
            self.invoke(root, opener, NOW, evidenceDir=str(evidence))
            self.invoke(root, opener, NOW + timedelta(minutes=5))
            rows = self.rows(root, NOW + timedelta(minutes=5), "backup-external", dry=True)
            self.assertEqual(len(rows), 1)
            self.assertIsNone(rows[0]["recoveredAtUtc"])
            self.plant(root, self.healthy_files(NOW + timedelta(minutes=10))[1])
            self.invoke(root, opener, NOW + timedelta(minutes=10), evidenceDir=str(evidence))
            rows = self.rows(root, NOW + timedelta(minutes=10), "backup-external", dry=True)
        self.assertEqual(rows[0]["recoveredAtUtc"], self.iso(NOW + timedelta(minutes=10)))
        self.assertEqual(rows[0]["notice"], "recovery")

    def test_changed_fingerprint_updates_reason_without_fabricating_recovery(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.healthy_opener()
            _, files = self.healthy_files(NOW)
            del files["external.json"]
            evidence = self.plant(root, files)
            self.invoke(root, opener, NOW, evidenceDir=str(evidence))
            self.write_json(evidence, "external.json", {"status": "failed", "measuredAtUtc": self.iso(NOW + timedelta(minutes=4))})
            later = NOW + timedelta(minutes=5)
            self.invoke(root, opener, later, evidenceDir=str(evidence))
            rows = self.rows(root, later, "backup-external", dry=True)
        self.assertEqual(len(rows), 1)
        self.assertEqual(rows[0]["reason"], "status-failed")
        self.assertEqual(rows[0]["openedAtUtc"], self.iso(NOW))
        self.assertIsNone(rows[0]["recoveredAtUtc"])
        self.assertEqual(rows[0]["attempts"], 2)

    def test_journal_write_failure_does_not_prevent_notification_or_publish_false_freshness(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(IncidentJournal, "save", side_effect=OSError):
            root = Path(tmp)
            opener = self.down_opener()
            live = {"dryRun": False, "webhookUrl": WEBHOOK}
            code, _ = self.invoke(root, opener, NOW, **live)
            self.assertEqual(code, 0)
            self.invoke(root, opener, NOW + timedelta(minutes=5), **live)
            self.assertEqual(len(opener.posts), 1)
            self.assertFalse((root / "state" / "external-incidents.json").exists())

    def test_new_outage_after_failed_recovery_delivery_is_announced_immediately(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            live = {"dryRun": False, "webhookUrl": WEBHOOK}
            opener = self.down_opener()
            self.invoke(root, opener, NOW, **live)
            opener.responses = self.healthy_opener().responses
            opener.fail_posts = True
            self.invoke(root, opener, NOW + timedelta(minutes=5), **live)
            opener.responses = self.down_opener().responses
            opener.fail_posts = False
            self.invoke(root, opener, NOW + timedelta(minutes=10), **live)
            rows = json.loads((root / "state" / "external-incidents.json").read_text())["incidents"]
            self.assertEqual(len(opener.posts), 3)
            self.assertEqual(len(rows), 2)
            self.assertIsNone(rows[0]["recoveredAtUtc"])
            self.assertEqual(rows[0]["delivery"], "accepted")
            self.assertEqual(rows[1]["delivery"], "failed")
            self.assertEqual(rows[1]["recoveredAtUtc"], self.iso(NOW + timedelta(minutes=5)))

    def test_ack_timestamp_is_recorded_once(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            self.invoke(root, opener, NOW)
            self.invoke(root, opener, NOW + timedelta(minutes=1), ack=True)
            self.invoke(root, opener, NOW + timedelta(minutes=2), ack=True)
            rows = self.service_rows(root, NOW + timedelta(minutes=2), dry=True)
        self.assertEqual(rows[0]["ackedAtUtc"], self.iso(NOW + timedelta(minutes=1)))
        self.assertEqual(rows[0]["attempts"], 1)

    def test_dry_run_journal_never_enters_the_live_projection(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            self.invoke(root, opener, NOW)
            self.assertEqual(read_incidents(root / "state", NOW), [])
            self.assertEqual(len(self.service_rows(root, NOW, dry=True)), 1)
            self.invoke(root, opener, NOW, dryRun=False, webhookUrl=WEBHOOK)
            rows = self.service_rows(root, NOW)
        self.assertEqual(len(rows), 1)
        self.assertEqual(rows[0]["attempts"], 1)
        self.assertEqual(len(opener.posts), 1)

    def test_closed_occurrence_leaves_the_window_but_open_one_stays(self):
        start = datetime(2026, 11, 1, 3, 0, tzinfo=timezone.utc)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            opener = self.down_opener()
            live = {"dryRun": False, "webhookUrl": WEBHOOK}
            self.invoke(root, opener, start, **live)
            opener.responses = self.healthy_opener().responses
            self.invoke(root, opener, start + timedelta(hours=1), **live)
            opener.responses = self.down_opener().responses
            self.invoke(root, opener, start + timedelta(days=30), **live)
            rows = read_incidents(root / "state", start + timedelta(days=31))
        self.assertEqual(len(rows), 1)
        self.assertEqual(rows[0]["openedAtUtc"], self.iso(start + timedelta(days=30)))
        self.assertIsNone(rows[0]["recoveredAtUtc"])

    def test_corrupt_journal_reads_empty_and_the_check_survives(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            state = root / "state"
            state.mkdir()
            (state / "incident-journal.json").write_text("not json", encoding="utf-8")
            (state / "incident-journal.dry-run.json").write_text("not json", encoding="utf-8")
            self.assertEqual(read_incidents(state, NOW), [])
            code, report = self.invoke(root, self.down_opener(), NOW)
            rows = self.service_rows(root, NOW, dry=True)
        self.assertEqual(code, 0)
        self.assertEqual(report["status"], "failed")
        self.assertEqual(len(rows), 1)

    def test_bound_drops_oldest_closed_first_and_marks_truncation(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            journal = IncidentJournal(directory, dry_run=False, max_occurrences=3)
            for seq in range(1, 6):
                opened = NOW - timedelta(hours=seq)
                journal.occurrences.append(Occurrence(
                    seq=seq, incident="service", fingerprint="service:unavailable",
                    stage="healthz", reason="unreachable", severity="failure",
                    opened_at=opened, last_seen_at=opened, recovered_at=opened,
                    acked_at=None, delivery="accepted", attempts=1,
                    last_attempt_at=opened, notice="recovery", closed=True,
                ))
            journal.save(NOW)
            reloaded = IncidentJournal(directory, dry_run=False, max_occurrences=3)
            rows = reloaded.project(NOW)
        self.assertTrue(reloaded.truncated)
        self.assertEqual(
            [row["openedAtUtc"] for row in rows],
            [self.iso(NOW - timedelta(hours=3)), self.iso(NOW - timedelta(hours=4)), self.iso(NOW - timedelta(hours=5))],
        )

    def test_missing_job_evidence_does_not_recover_overrun(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            _, files = self.healthy_files(NOW)
            files["job.json"]["status"] = "running"
            evidence = self.plant(root, files)
            options = {"evidenceDir": str(evidence), "maxRunningMinutes": 10}
            self.invoke(root, self.healthy_opener(), NOW, **options)
            (evidence / "job.json").unlink()
            later = NOW + timedelta(minutes=5)
            self.invoke(root, self.healthy_opener(), later, **options)
            rows = self.rows(root, later, "backup-overrun", dry=True)
            self.assertEqual(len(rows), 1)
            self.assertIsNone(rows[0]["recoveredAtUtc"])

    def test_probe_history_failure_keeps_incident_but_hides_coverage(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            options = {"dryRun": False, "webhookUrl": WEBHOOK}
            self.invoke(root, self.healthy_opener(), NOW, **options)
            with patch("pencil2_monitor.check.record_probe", side_effect=OSError):
                self.invoke(root, self.down_opener(), NOW + timedelta(minutes=5), **options)
            summary = json.loads((root / "state" / "external-incidents.json").read_text())
            self.assertFalse(summary["coverageAvailable"])
            self.assertEqual(summary["incidents"][0]["delivery"], "accepted")

    @patch("pencil2_monitor.check.publish_summary", side_effect=OSError)
    def test_live_check_completes_without_the_summary_publisher(self, publisher):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            code, report = self.invoke(
                root, self.healthy_opener(), NOW, dryRun=False, webhookUrl=WEBHOOK
            )
        self.assertEqual(code, 0)
        self.assertEqual(report["status"], "ok")
        publisher.assert_called_once()

    def invoke(self, root: Path, opener, moment, ack=False, **overrides):
        document = {"baseUrl": ORIGIN, "stateDir": str(root / "state")}
        document.update(overrides)
        path = root / "monitor.json"
        path.write_text(json.dumps(document), encoding="utf-8")
        args = ["ack", "--all"] if ack else ["check"]
        stdout, stderr = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            code = main([*args, "--now", self.iso(moment), "--config", str(path)], opener=opener)
        text = stdout.getvalue().strip()
        return code, (json.loads(text) if text else {})

    def rows(self, root: Path, moment: datetime, incident: str, dry: bool = False) -> list[dict]:
        if dry:
            projected = IncidentJournal(root / "state", dry_run=True).project(moment)
        else:
            projected = read_incidents(root / "state", moment)
        return [row for row in projected if row["incident"] == incident]

    def service_rows(self, root: Path, moment: datetime, dry: bool = False) -> list[dict]:
        return self.rows(root, moment, "service", dry=dry)

    def healthy_files(self, moment: datetime):
        stamp = self.iso(moment - timedelta(minutes=20))
        started = moment.replace(hour=2, minute=20, second=0, microsecond=0)
        return None, {
            "local.json": {"status": "ok", "measuredAtUtc": stamp},
            "external.json": {"status": "ok", "measuredAtUtc": stamp},
            "job.json": {"status": "ok", "startedAtUtc": self.iso(started), "measuredAtUtc": stamp},
            "last-external-success.json": {"status": "ok", "measuredAtUtc": stamp},
            "disk.json": {"storageUsedPercent": 55, "measuredAtUtc": stamp},
        }

    def plant(self, root: Path, files: dict) -> Path:
        evidence = root / "evidence"
        for name, document in files.items():
            self.write_json(evidence, name, document)
        return evidence

    def write_json(self, directory: Path, name: str, document: dict) -> None:
        directory.mkdir(parents=True, exist_ok=True)
        (directory / name).write_text(json.dumps(document), encoding="utf-8")

    def healthy_opener(self) -> RecordingOpener:
        opener = RecordingOpener()
        opener.responses[f"{ORIGIN}/healthz"] = (200, json.dumps({"status": "ok"}).encode())
        opener.responses[f"{ORIGIN}/readyz"] = (200, json.dumps({"status": "ok"}).encode())
        return opener

    def down_opener(self) -> RecordingOpener:
        opener = self.healthy_opener()
        opener.responses[f"{ORIGIN}/healthz"] = (503, json.dumps({"status": "unavailable"}).encode())
        return opener

    def iso(self, moment: datetime) -> str:
        return moment.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


if __name__ == "__main__":
    unittest.main()
