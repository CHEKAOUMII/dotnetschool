"""O10 integrity tests (batch 11): missing/altered files and WAL-chain breaks.

Every case runs the real `monitor.py integrity` entry point against a
synthetic bundle in a temporary directory. No database, cluster, network, or
real backup is involved. Rejections must exit non-zero, record a
tenant-named alarm (tenant, reason, timestamp), and remove any prior
success stamp so backup success cannot be declared again until a clean
re-check. Outputs must never echo planted secret content.
"""

import hashlib
import json
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MONITOR = ROOT / "monitor.py"
WAL_SOURCE = ROOT.parent / "scripts" / "check-wal-chain.ps1"
TENANT = "synthetic-tenant-a"
SECRET = "synthetic-student-secret-must-not-leak"
MEASURED = "2026-12-14T03:00:00Z"
CHECKED = "2026-12-14T03:05:00Z"  # 10 minutes after lastRecoverableAtUtc
LAST_RECOVERABLE = "2026-12-14T02:55:00Z"
SEGMENTS = (
    "000000010000000000000001",
    "000000010000000000000002",
    "000000010000000000000003",
)
PERMANENT = {"identity.txt": b"synthetic-permanent-v1\n", "logo.bin": bytes(range(32))}


def _sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _entry(name: str, data: bytes) -> dict:
    return {"name": name, "size": len(data), "sha256": _sha(data)}


class IntegrityTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.root = Path(self._tmp.name)
        self.bundle = self.root / "bundle"
        self.state = self.root / "state"
        self.evidence = self.root / "evidence"
        self.build_bundle()

    def build_bundle(self) -> None:
        (self.bundle / "files").mkdir(parents=True, exist_ok=True)
        (self.bundle / "wal" / "archive_status").mkdir(parents=True, exist_ok=True)
        for name, data in PERMANENT.items():
            (self.bundle / "files" / name).write_bytes(data)
        wal_payloads = {}
        for index, segment in enumerate(SEGMENTS):
            data = f"synthetic-wal-{index}\n".encode() * 2
            wal_payloads[segment] = data
            (self.bundle / "wal" / segment).write_bytes(data)
            (self.bundle / "wal" / "archive_status" / f"{segment}.done").write_text("", encoding="ascii")
        document = {
            "schema": 1,
            "tenantId": TENANT,
            "measuredAtUtc": MEASURED,
            "note": SECRET,  # unknown key: must be ignored, never echoed
            "files": [_entry(name, data) for name, data in PERMANENT.items()],
            "wal": {
                "firstSegment": SEGMENTS[0],
                "lastSegment": SEGMENTS[-1],
                "segments": [_entry(name, wal_payloads[name]) for name in SEGMENTS],
                "archiveStatus": [{"name": name, "status": "done"} for name in SEGMENTS],
                "lastRecoverableAtUtc": LAST_RECOVERABLE,
            },
        }
        (self.bundle / "integrity.json").write_text(json.dumps(document), encoding="utf-8")

    def run_integrity(self, now: str = CHECKED, tenant: str = TENANT):
        command = [
            sys.executable, "-B", str(MONITOR), "integrity",
            "--bundle", str(self.bundle),
            "--state-dir", str(self.state),
            "--evidence-dir", str(self.evidence),
            "--tenant-id", tenant,
            "--now", now,
        ]
        completed = subprocess.run(command, capture_output=True, text=True, timeout=60, check=False)
        report = json.loads(completed.stdout) if completed.stdout.strip() else {}
        return completed.returncode, report, completed.stderr

    def latest(self) -> dict:
        return json.loads((self.state / f"{TENANT}.integrity.json").read_text(encoding="utf-8"))

    def assert_rejected(self, reason: str, now: str = CHECKED):
        # A prior success stamp must not survive a rejection.
        self.state.mkdir(parents=True, exist_ok=True)
        (self.state / f"{TENANT}.integrity-success.json").write_text("prior", encoding="ascii")
        code, report, stderr = self.run_integrity(now=now)
        self.assertEqual(code, 1, report)
        self.assertEqual(report["status"], "failed")
        self.assertEqual(report["reason"], reason)
        self.assertEqual(report["tenantId"], TENANT)
        self.assertEqual(report["incident"], f"backup-integrity-{TENANT}")
        record = self.latest()
        self.assertEqual(record["reason"], reason)
        self.assertEqual(record["tenantId"], TENANT)
        self.assertEqual(record["checkedAtUtc"], now.replace("+00:00", "Z"))
        alarms = (self.state / "integrity-alarms.jsonl").read_text(encoding="utf-8")
        self.assertIn(reason, alarms)
        self.assertIn(TENANT, alarms)
        self.assertFalse((self.state / f"{TENANT}.integrity-success.json").exists())
        self.assertNotIn(SECRET, completed_text(report, stderr, alarms))
        return report

    def test_intact_chain_succeeds_and_stamps_success(self):
        code, report, stderr = self.run_integrity()
        self.assertEqual(code, 0, report)
        self.assertEqual(report["status"], "ok")
        self.assertEqual(report["reason"], "ok")
        self.assertEqual(report["tenantId"], TENANT)
        self.assertTrue((self.state / f"{TENANT}.integrity-success.json").exists())
        self.assertEqual(self.latest()["status"], "ok")
        self.assertFalse((self.state / "integrity-alarms.jsonl").exists())
        self.assertNotIn(SECRET, json.dumps(report) + stderr)

    def test_missing_permanent_file_is_rejected_with_named_alarm(self):
        (self.bundle / "files" / "identity.txt").unlink()
        self.assert_rejected("permanent-file-missing")

    def test_one_byte_change_in_permanent_file_is_rejected(self):
        target = self.bundle / "files" / "logo.bin"
        data = bytearray(target.read_bytes())
        data[0] ^= 0x01
        target.write_bytes(bytes(data))
        self.assert_rejected("permanent-file-fingerprint-mismatch")

    def test_missing_intermediate_segment_in_manifest_is_rejected(self):
        document = json.loads((self.bundle / "integrity.json").read_text(encoding="utf-8"))
        document["wal"]["segments"] = [
            entry for entry in document["wal"]["segments"] if entry["name"] != SEGMENTS[1]
        ]
        document["wal"]["archiveStatus"] = [
            entry for entry in document["wal"]["archiveStatus"] if entry["name"] != SEGMENTS[1]
        ]
        (self.bundle / "integrity.json").write_text(json.dumps(document), encoding="utf-8")
        report = self.assert_rejected("wal-chain-gap")
        self.assertEqual(report["detail"], SEGMENTS[1])

    def test_deleted_segment_file_is_rejected(self):
        (self.bundle / "wal" / SEGMENTS[1]).unlink()
        self.assert_rejected("wal-segment-missing")

    def test_corrupt_segment_is_rejected(self):
        target = self.bundle / "wal" / SEGMENTS[2]
        data = bytearray(target.read_bytes())
        data[-1] ^= 0xFF
        target.write_bytes(bytes(data))
        self.assert_rejected("wal-segment-corrupt")

    def test_archive_status_gap_is_rejected(self):
        document = json.loads((self.bundle / "integrity.json").read_text(encoding="utf-8"))
        document["wal"]["archiveStatus"][1]["status"] = "ready"
        (self.bundle / "integrity.json").write_text(json.dumps(document), encoding="utf-8")
        (self.bundle / "wal" / "archive_status" / f"{SEGMENTS[1]}.done").unlink()
        self.assert_rejected("wal-archive-gap")

    def test_stale_recoverable_point_beyond_proposed_rpo_is_rejected(self):
        # 16 minutes after lastRecoverableAtUtc exceeds the proposed 15-minute D03 target.
        self.assert_rejected("wal-recoverable-stale", now="2026-12-14T03:11:00Z")

    def test_missing_measurement_evidence_is_rejected(self):
        (self.bundle / "integrity.json").unlink()
        code, report, _ = self.run_integrity()
        self.assertEqual(code, 1)
        self.assertEqual(report["reason"], "evidence-missing")
        self.assertEqual(report["tenantId"], TENANT)
        self.assertEqual(self.latest()["reason"], "evidence-missing")
        self.assertFalse((self.state / f"{TENANT}.integrity-success.json").exists())

    def test_missing_bundle_directory_is_rejected(self):
        shutil.rmtree(self.bundle)
        code, report, _ = self.run_integrity()
        self.assertEqual(code, 1)
        self.assertEqual(report["reason"], "evidence-missing")

    def test_clean_recheck_after_repair_clears_the_block(self):
        (self.bundle / "files" / "identity.txt").unlink()
        self.assert_rejected("permanent-file-missing")
        (self.bundle / "files" / "identity.txt").write_bytes(PERMANENT["identity.txt"])
        code, report, _ = self.run_integrity()
        self.assertEqual(code, 0, report)
        self.assertEqual(self.latest()["status"], "ok")
        self.assertTrue((self.state / f"{TENANT}.integrity-success.json").exists())

    def test_tenant_mismatch_is_rejected(self):
        code, report, _ = self.run_integrity(tenant="synthetic-tenant-b")
        self.assertEqual(code, 1)
        self.assertEqual(report["reason"], "evidence-invalid")
        self.assertEqual(report["tenantId"], TENANT)

    def test_powershell_wal_checker_mirrors_the_python_verdict(self):
        shell = shutil.which("pwsh") or shutil.which("powershell")
        if shell is None:
            self.skipTest("PowerShell is not available on this host")
        self.assertTrue(WAL_SOURCE.is_file())
        target = self.bundle / "wal" / SEGMENTS[1]
        data = bytearray(target.read_bytes())
        data[0] ^= 0x01
        target.write_bytes(bytes(data))
        command = [
            shell, "-NoProfile", "-NonInteractive", "-File", str(WAL_SOURCE),
            "-BundleDir", str(self.bundle), "-StateDir", str(self.state),
            "-TenantId", TENANT, "-NowUtc", CHECKED,
        ]
        completed = subprocess.run(command, capture_output=True, text=True, timeout=120, check=False)
        self.assertEqual(completed.returncode, 1, completed.stdout + completed.stderr)
        self.assertIn("wal-segment-corrupt", completed.stdout)
        self.assertIn(TENANT, completed.stdout)
        self.assertNotIn(SECRET, completed.stdout + completed.stderr)


def completed_text(report, stderr, alarms) -> str:
    return json.dumps(report, ensure_ascii=False) + stderr + alarms


if __name__ == "__main__":
    unittest.main()
