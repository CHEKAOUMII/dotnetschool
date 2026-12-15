"""Tests for the external monitor's local probe history. No network is contacted."""

import contextlib
import io
import json
import sys
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from pencil2_monitor.check import main
from pencil2_monitor.history import (
    history_path,
    load_history,
    record_probe,
    summarize,
)
from pencil2_monitor.probe import EndpointProbe

NOW = datetime(2026, 12, 12, 12, 0, tzinfo=timezone.utc)
ORIGIN = "https://nibras.example.invalid"
SECRET = "SECRET-TOKEN-طالب"


class _Body:
    def __init__(self, status: int, payload: bytes):
        self.status = status
        self._payload = payload

    def read(self, amount: int = -1) -> bytes:
        chunk = self._payload[:amount]
        self._payload = self._payload[amount:]
        return chunk

    def __enter__(self):
        return self

    def __exit__(self, *args):
        return False


class _Opener:
    """Healthy except an optional readyz failure carrying a secret body."""

    def __init__(self, ready_ok: bool = True):
        self.ready_ok = ready_ok

    def open(self, request, timeout=None):
        if request.full_url.endswith("/readyz") and not self.ready_ok:
            return _Body(503, json.dumps({"status": "unavailable", "detail": SECRET}).encode())
        return _Body(200, b'{"status":"ok"}')


def _probes(health_ok: bool = True, ready_reason: str | None = None):
    return (
        EndpointProbe("healthz", None if health_ok else "unreachable"),
        EndpointProbe("readyz", ready_reason),
    )


class HistoryTests(unittest.TestCase):
    def test_only_live_probes_publish_separate_availability_and_readiness_counts(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            summary = directory / "external-probes.json"
            record_probe(directory, True, NOW, _probes())
            self.assertFalse(summary.exists())
            record_probe(directory, False, NOW - timedelta(minutes=5), _probes())
            record_probe(directory, False, NOW, _probes(ready_reason="not-ok"))
            self.assertEqual(json.loads(summary.read_text(encoding="utf-8")), {
                "measuredAtUtc": "2026-12-12T12:00:00Z", "completed": 2,
                "healthSuccess": 2, "readySuccess": 1, "healthOk": True, "readyOk": False,
            })

    def test_rewrite_discards_untrusted_nested_fields(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            record_probe(directory, True, NOW, _probes())
            path = history_path(directory, True)
            bad = json.loads(path.read_text(encoding="utf-8"))
            bad["endpoints"]["healthz"]["reason"] = SECRET
            path.write_text(json.dumps(bad), encoding="utf-8")
            record_probe(directory, True, NOW, _probes())
            self.assertEqual(len(load_history(path, NOW)), 1)
            self.assertNotIn(SECRET, path.read_text(encoding="utf-8"))

    def test_records_aggregate_results_without_urls_bodies_or_secrets(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            record_probe(directory, True, NOW, _probes(ready_reason=SECRET))
            path = history_path(directory, True)
            text = path.read_text(encoding="utf-8")
            records = load_history(path, NOW)
        self.assertEqual(len(records), 1)
        record = records[0]
        self.assertEqual(set(record), {"source", "measuredAtUtc", "serviceAvailable", "endpoints"})
        self.assertEqual(record["source"], "external-probe")
        self.assertFalse(record["serviceAvailable"])
        self.assertTrue(record["endpoints"]["healthz"]["available"])
        self.assertIsNone(record["endpoints"]["healthz"]["reason"])
        self.assertFalse(record["endpoints"]["readyz"]["available"])
        self.assertEqual(record["endpoints"]["readyz"]["reason"], "unreachable")
        self.assertNotIn(SECRET, text)
        self.assertNotIn(ORIGIN, text)

    def test_retention_drops_records_older_than_thirty_days(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            record_probe(directory, True, NOW - timedelta(days=31), _probes())
            record_probe(directory, True, NOW - timedelta(days=30), _probes())
            record_probe(directory, True, NOW, _probes())
            records = load_history(history_path(directory, True), NOW)
        self.assertEqual(
            [record["measuredAtUtc"] for record in records],
            ["2026-11-12T12:00:00Z", "2026-12-12T12:00:00Z"],
        )

    def test_record_count_is_bounded(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            for index in range(5):
                record_probe(
                    directory, True, NOW - timedelta(minutes=5 - index), _probes(), max_records=3
                )
            records = load_history(history_path(directory, True), NOW)
        self.assertEqual(len(records), 3)
        self.assertEqual(records[0]["measuredAtUtc"], "2026-12-12T11:57:00Z")

    def test_corrupt_lines_are_skipped_and_recording_survives(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            path = history_path(directory, True)
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("not json\n" + json.dumps({"unexpected": True}) + "\n", encoding="utf-8")
            record_probe(directory, True, NOW, _probes())
            records = load_history(path, NOW)
        self.assertEqual(len(records), 1)
        self.assertTrue(records[0]["serviceAvailable"])

    def test_summary_counts_only_completed_probes(self):
        self.assertEqual(
            summarize([]),
            {
                "completed": 0,
                "available": 0,
                "availabilityPercent": None,
                "firstMeasuredAtUtc": None,
                "lastMeasuredAtUtc": None,
            },
        )
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            record_probe(directory, True, NOW - timedelta(minutes=2), _probes())
            record_probe(directory, True, NOW - timedelta(minutes=1), _probes(health_ok=False))
            record_probe(directory, True, NOW, _probes())
            summary = summarize(load_history(history_path(directory, True), NOW))
        self.assertEqual(summary["completed"], 3)
        self.assertEqual(summary["available"], 2)
        self.assertEqual(summary["availabilityPercent"], 66.67)
        self.assertEqual(summary["firstMeasuredAtUtc"], "2026-12-12T11:58:00Z")
        self.assertEqual(summary["lastMeasuredAtUtc"], "2026-12-12T12:00:00Z")

    def test_check_appends_one_history_record_per_run(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            config = root / "monitor.json"
            config.write_text(
                json.dumps({"baseUrl": ORIGIN, "stateDir": str(root / "state")}), encoding="utf-8"
            )
            stdout = io.StringIO()
            with contextlib.redirect_stdout(stdout):
                code = main(
                    ["check", "--config", str(config), "--now", "2026-12-12T12:00:00Z"],
                    opener=_Opener(),
                )
            records = load_history(history_path(root / "state", True), NOW)
        self.assertEqual(code, 0)
        self.assertEqual(len(records), 1)
        self.assertTrue(records[0]["serviceAvailable"])


if __name__ == "__main__":
    unittest.main()
