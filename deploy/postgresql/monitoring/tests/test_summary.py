"""Tests for the published external-incidents summary. No network is contacted."""

import json
import sys
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path
from types import SimpleNamespace

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from pencil2_monitor.history import build_record, history_path
from pencil2_monitor.probe import EndpointProbe
from pencil2_monitor.summary import (
    MAX_INCIDENTS,
    SUMMARY_NAME,
    build_coverage,
    build_summary,
    publish_summary,
)
from pencil2_monitor.timeutil import format_utc

NOW = datetime(2026, 12, 13, 15, 0, tzinfo=timezone.utc)


def _incident(opened, *, recovered=None, incident="service", attempts=1, **overrides):
    row = {
        "incident": incident,
        "stage": "healthz,readyz",
        "reason": "unreachable",
        "severity": "failure",
        "openedAtUtc": format_utc(opened),
        "lastSeenAtUtc": format_utc(opened + timedelta(minutes=5)),
        "recoveredAtUtc": format_utc(recovered) if recovered else None,
        "ackedAtUtc": None,
        "delivery": "accepted" if recovered is None else "failed",
        "attempts": attempts,
        "lastAttemptAtUtc": format_utc(opened),
        "notice": "recovery" if recovered else "failure",
    }
    row.update(overrides)
    return row


def _records(*moments):
    return [
        build_record(moment, (EndpointProbe("healthz", None), EndpointProbe("readyz", None)))
        for moment in moments
    ]


def _settings(directory, dry_run=False):
    return SimpleNamespace(state_dir=Path(directory), dry_run=dry_run)


class PublishSummaryTests(unittest.TestCase):
    def test_dry_run_writes_nothing(self):
        with tempfile.TemporaryDirectory() as tmp:
            called = []
            result = publish_summary(
                _settings(tmp, dry_run=True), NOW,
                incidents_reader=lambda directory, now: called.append(True) or [],
            )
            self.assertIsNone(result)
            self.assertEqual(called, [])
            self.assertFalse((Path(tmp) / SUMMARY_NAME).exists())

    def test_publishes_contract_document_for_real_run(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            opened = NOW - timedelta(hours=1)
            path = publish_summary(
                _settings(directory), NOW,
                incidents_reader=lambda _directory, _now: [_incident(opened)],
            )
            document = json.loads(path.read_text(encoding="utf-8"))
            self.assertEqual(path, directory / SUMMARY_NAME)
            self.assertEqual(
                list(document),
                ["schema", "measuredAtUtc", "completed", "expected",
                 "longestGapSeconds", "coverageAvailable", "truncated", "incidents"],
            )
            self.assertEqual(document["schema"], 1)
            self.assertEqual(document["measuredAtUtc"], "2026-12-13T15:00:00Z")
            self.assertEqual(document["completed"], 0)
            self.assertIsNone(document["expected"])
            self.assertIsNone(document["longestGapSeconds"])
            self.assertFalse(document["coverageAvailable"])
            self.assertFalse(document["truncated"])
            self.assertEqual(document["incidents"], [_incident(opened)])
            self.assertEqual([p for p in directory.iterdir() if p.name.endswith(".tmp")], [])

    def test_journal_failure_preserves_previous_file(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            path = publish_summary(_settings(directory), NOW, incidents_reader=lambda _d, _n: [])
            original = path.read_bytes()

            def broken(_directory, _now):
                raise RuntimeError("journal unreadable")

            with self.assertRaises(RuntimeError):
                publish_summary(_settings(directory), NOW + timedelta(minutes=5), incidents_reader=broken)
            self.assertEqual(path.read_bytes(), original)

    def test_invalid_incident_rows_are_not_published(self):
        good = _incident(NOW - timedelta(hours=1))
        invalid = [
            _incident(NOW - timedelta(hours=2), incident="not-an-incident"),
            _incident(NOW - timedelta(hours=2), reason="private message"),
            _incident(NOW - timedelta(hours=2), stage="private stage"),
            _incident(NOW - timedelta(hours=2), severity="ok"),
            _incident(NOW - timedelta(hours=2), delivery="sent"),
            _incident(NOW - timedelta(hours=2), attempts=-1),
            _incident(NOW - timedelta(hours=2), attempts=True),
            _incident(NOW - timedelta(hours=2), openedAtUtc="yesterday"),
            _incident(NOW - timedelta(hours=2), recoveredAtUtc="2026-12-13T14:00:00+01:00"),
            {"incident": "service"},
        ]
        document = build_summary(
            invalid + [good],
            {"completed": 0, "expected": None, "longestGapSeconds": None, "coverageAvailable": False},
            NOW,
        )
        self.assertEqual(document["incidents"], [good])

    def test_two_hundred_limit_preserves_open_incidents(self):
        rows = []
        for index in range(250):
            recovered = NOW - timedelta(hours=1) if index % 25 else None
            rows.append(_incident(
                NOW - timedelta(hours=2, minutes=index), recovered=recovered,
                attempts=index,
            ))
        document = build_summary(
            rows,
            {"completed": 0, "expected": None, "longestGapSeconds": None, "coverageAvailable": False},
            NOW,
        )
        self.assertEqual(len(document["incidents"]), MAX_INCIDENTS)
        self.assertTrue(document["truncated"])
        open_ids = {row["attempts"] for row in rows if row["recoveredAtUtc"] is None}
        kept_ids = {row["attempts"] for row in document["incidents"]}
        self.assertTrue(open_ids.issubset(kept_ids))

    def test_byte_limit_drops_oldest_closed_first(self):
        from unittest.mock import patch

        import pencil2_monitor.summary as summary_module

        rows = [
            _incident(NOW - timedelta(hours=1), attempts=index)
            for index in range(200)
        ]
        with patch.object(summary_module, "MAX_BYTES", 4096):
            document = build_summary(
                rows,
                {"completed": 0, "expected": None, "longestGapSeconds": None, "coverageAvailable": False},
                NOW,
            )
        encoded = json.dumps(
            document, ensure_ascii=False, separators=(",", ":")
        ).encode("utf-8")
        self.assertLessEqual(len(encoded), 4096)
        self.assertTrue(document["truncated"])
        self.assertLess(len(document["incidents"]), 200)
        # Newest-first input: the first rows survive, the tail is dropped.
        self.assertEqual(document["incidents"][0]["attempts"], 0)


class CoverageTests(unittest.TestCase):
    def test_full_day_with_regular_probes(self):
        records = _records(*[NOW - timedelta(hours=24, minutes=-5 * i) for i in range(289)])
        coverage = build_coverage(records, NOW)
        self.assertEqual(coverage["completed"], 288)
        self.assertEqual(coverage["expected"], 288)
        self.assertEqual(coverage["longestGapSeconds"], 300)
        self.assertTrue(coverage["coverageAvailable"])

    def test_gap_is_reported_not_filled(self):
        start = NOW - timedelta(hours=2)
        records = _records(start, start + timedelta(minutes=5), NOW)
        coverage = build_coverage(records, NOW)
        self.assertEqual(coverage["completed"], 3)
        self.assertEqual(coverage["longestGapSeconds"], int(timedelta(minutes=115).total_seconds()))
        self.assertTrue(coverage["coverageAvailable"])

    def test_head_gap_counts_when_monitor_existed_before_window(self):
        before = NOW - timedelta(hours=25)
        first = NOW - timedelta(hours=1)
        coverage = build_coverage(_records(before, first, NOW), NOW)
        self.assertEqual(coverage["completed"], 2)
        self.assertEqual(coverage["expected"], 288)
        self.assertEqual(coverage["longestGapSeconds"], int(timedelta(hours=23).total_seconds()))

    def test_fresh_install_expectation_starts_at_first_probe(self):
        first = NOW - timedelta(minutes=10)
        coverage = build_coverage(_records(first, NOW - timedelta(minutes=5), NOW), NOW)
        self.assertEqual(coverage["completed"], 3)
        self.assertEqual(coverage["expected"], 3)
        self.assertEqual(coverage["longestGapSeconds"], 300)

    def test_no_probes_in_window_is_unavailable_not_zero_coverage(self):
        coverage = build_coverage(_records(NOW - timedelta(days=2)), NOW)
        self.assertEqual(coverage, {
            "completed": 0,
            "expected": None,
            "longestGapSeconds": None,
            "coverageAvailable": False,
        })

    def test_coverage_uses_real_history_file_and_corrupt_lines_are_skipped(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            path = history_path(directory, False)
            lines = [json.dumps(record) for record in _records(NOW - timedelta(minutes=5), NOW)]
            path.write_text("\n".join(["not json", *lines]) + "\n", encoding="utf-8")
            published = publish_summary(
                _settings(directory), NOW, incidents_reader=lambda _d, _n: [],
            )
            document = json.loads(published.read_text(encoding="utf-8"))
            self.assertEqual(document["completed"], 2)
            self.assertTrue(document["coverageAvailable"])


if __name__ == "__main__":
    unittest.main()
