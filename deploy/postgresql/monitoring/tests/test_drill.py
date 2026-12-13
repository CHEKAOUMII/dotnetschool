import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from pencil2_monitor import drill


class DrillTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.directory = Path(tmp.name)
        self.proof = self.directory / "restore.json"
        self.output = self.directory / "restore-drill.json"
        self.success = '{"status":"ok","measuredAtUtc":"2025-03-01T12:00:00+00:00"}'
        self.times = [f"2025-03-01T{h:02d}:00:00Z" for h in (1, 2, 9, 11)]
        self.proof.write_text(self.success)

    def test_only_timings_are_published(self):
        drill.publish(self.directory, *self.times)
        self.assertEqual(json.loads(self.output.read_bytes()), {
            "schema": 1, "measuredAtUtc": "2025-03-01T12:00:00Z",
            "snapshotAtUtc": self.times[0], "verifiedAtUtc": self.times[1],
            "outageAtUtc": self.times[2], "officesReadyAtUtc": self.times[3],
        })
        self.assertEqual(self.proof.read_text(), self.success)

    def test_no_success_inference_or_replacement_on_invalid_evidence(self):
        self.output.write_text("prior")
        self.proof.unlink()
        for evidence in (None, self.success.replace("ok", "failed"), self.success.replace("2025", "2999"),
                         '{"status":"ok","status":"ok","measuredAtUtc":"2025-03-01T12:00:00Z"}',
                         self.success + " " * 1024, "[]", "null", "{"):
            if evidence is not None:
                self.proof.write_text(evidence)
            with self.assertRaises(ValueError):
                drill.publish(self.directory, *self.times)
            self.assertEqual(self.output.read_text(), "prior")

    def test_each_chronology_boundary_is_checked(self):
        for i in range(4):
            times = self.times.copy()
            times[i] = "2025-03-01T13:00:00Z"
            with self.assertRaises(ValueError):
                drill.publish(self.directory, *times)
        with self.assertRaises(ValueError):
            drill.publish(self.directory, "2025-03-01T00:00:00+01:00", *self.times[1:])
        self.assertFalse(self.output.exists())

    def test_recheck_before_atomic_replacement(self):
        with patch.object(drill, "success_time", side_effect=[drill.success_time(self.directory), None]):
            with self.assertRaises(ValueError):
                drill.publish(self.directory, *self.times)
        self.assertEqual(list(self.directory.iterdir()), [self.proof])
