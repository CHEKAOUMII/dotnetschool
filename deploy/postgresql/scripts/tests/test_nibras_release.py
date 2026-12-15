"""Offline tests. No PuTTY, database or Docker daemon required."""
import io
import json
import os
from pathlib import Path
import sys
import tarfile
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import nibras_release as release


class ReleaseTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.env = self.root / ".env"
        self.old = "pencil2-server@sha256:" + "1" * 64
        self.new = "pencil2-server@sha256:" + "2" * 64
        self.raw = ("PENCIL2_DOMAIN=nibras.flashhub.net\nAGE_RECIPIENT=synthetic\n"
                    "PENCIL2_SERVER_IMAGE=" + self.old + "\nOTHER=unchanged\n").encode()
        self.env.write_bytes(self.raw)
        self.env.chmod(0o600)
        self.running = self.old
        self.schema = "schema1"
        self.calls = []
        self.unhealthy = False
        self.recipient = release.digest(b"synthetic")
        self.name = "nibras-arm64-20261212-123456-1234abcd"
        self.folder = self.name + ".abcdefgh"
        (self.root / self.folder).mkdir()
        self.file = self.root / self.folder / (self.name + ".tar.gz")
        with tarfile.open(self.file, "w:gz") as tf:
            for name in ["server/Pencil2.Server.dll", "migrator/Pencil2.Migrator.dll",
                         "Dockerfile.server-runtime", "academic-integrity-preflight.sql"]:
                tf.addfile(tarfile.TarInfo(name), io.BytesIO(b""))
        self.sha = release.digest(self.file.read_bytes())

        def fake_run(*args, **kwargs):
            if args[:2] == ("docker", "inspect") and "-f" not in args:
                return json.dumps([{"Image": self.image_id(self.running), "Id": "container",
                                    "Config": {"Labels": {
                                        "com.docker.compose.service": release.SERVER,
                                        "com.docker.compose.project.working_dir": str(self.root),
                                        "com.docker.compose.project": "fake",
                                        "com.docker.compose.project.config_files": str(self.root / "docker-compose.yml")}}}])
            if args[:2] == ("docker", "inspect"):
                return self.image_id(self.running) + " healthy"
            if args[:2] == ("docker", "compose"):
                ref = kwargs["env"]["PENCIL2_SERVER_IMAGE"]
                if "config" in args:
                    return json.dumps({"services": {release.SERVER: {"image": ref}}})
                self.assertIn("--no-deps", args)
                self.assertIn("--no-build", args)
                self.assertEqual(args[-1], release.SERVER)
                self.calls.append(ref)
                self.running = ref
                return ""
            if args[:3] == ("docker", "image", "inspect"):
                return self.image_id(args[-1])
            if args[:3] == ("docker", "image", "tag"):
                return ""
            if args[0] == "curl":
                return "503" if self.unhealthy and self.running == self.new else "200"
            raise AssertionError(args[:2])

        (self.root / "docker-compose.yml").touch()
        replacements = patch.multiple(release, ROOT=self.root, ENV=self.env, RELEASES=self.root,
                                      STATE=self.root, run=fake_run, history=lambda: self.schema,
                                      backup=lambda: self.calls.append("backup"))
        replacements.start()
        self.addCleanup(replacements.stop)
        if os.name == "nt":
            # NTFS exposes synthetic POSIX permissions through pathlib.
            metadata = self.env.stat()
            original_stat = Path.stat
            def private_stat(path, *args, **kwargs):
                if path == self.env:
                    return os.stat_result((0o100600, *metadata[1:]))
                return original_stat(path, *args, **kwargs)
            hook = patch.object(Path, "stat", private_stat)
            hook.start()
            self.addCleanup(hook.stop)
            for name in ("fchown", "fchmod"):
                hook = patch.object(os, name, create=True)
                hook.start()
                self.addCleanup(hook.stop)

    @staticmethod
    def image_id(ref):
        return ref.split("@")[1]

    def prepare(self):
        with patch.object(release, "preflight"), patch.object(
                release, "build", return_value=(self.new, self.image_id(self.new))):
            return release.execute("prepare", [self.folder, self.sha], self.recipient)

    def test_public_proxy_after_wireguard_cutover(self):
        base = str(self.root / "docker-compose.yml")
        override = self.root / "docker-compose.wireguard.yml"
        override.touch()
        server = json.loads(release.run("docker", "inspect", release.SERVER))[0]
        labels = server["Config"]["Labels"]
        labels["com.docker.compose.project.config_files"] = base + "," + str(override)
        proxy = {"Config": {"Labels": {**labels, "com.docker.compose.service": "caddy",
                                       "com.docker.compose.project.config_files": base}},
                 "State": {"Running": True}}
        with patch.object(release, "run", side_effect=[json.dumps([server]), json.dumps([proxy])]):
            self.assertNotIn(str(override), release.current()[1])
        proxy["Config"]["Labels"]["com.docker.compose.project"] = "other"
        with patch.object(release, "run", side_effect=[json.dumps([server]), json.dumps([proxy])]):
            with self.assertRaises(RuntimeError):
                release.current()

    def test_missing_healthcheck_requires_internal_and_https_readiness(self):
        with patch.object(release, "run", side_effect=["image running", "", "image running", "200"]) as command:
            release.healthy("image")
            self.assertEqual(command.call_args_list[1].args[:3], ("docker", "exec", release.SERVER))
            self.assertEqual(command.call_args_list[3].args[0], "curl")
        with patch.object(release, "run", return_value="image unhealthy"):
            with self.assertRaises(RuntimeError):
                release.healthy("image")

    def test_activation_and_manual_rollback(self):
        ticket = self.prepare()
        self.assertEqual(self.calls, [])
        self.assertEqual(self.env.read_bytes(), self.raw)
        release.execute("activate", [ticket], self.recipient)
        self.assertEqual(self.env.read_bytes(), self.raw.replace(self.old.encode(), self.new.encode()))
        review = release.execute("review", [], self.recipient)
        release.execute("rollback", [review], self.recipient)
        self.assertEqual(self.calls, ["backup", self.new, "backup", self.old])
        self.assertEqual(self.env.read_bytes(), self.raw)
        self.assertFalse((self.root / "release-history.json").exists())

    def enable_evidence(self):
        folder = self.root / "monitoring evidence"
        folder.mkdir()
        self.raw += f"PENCIL2_MONITORING_DIR='{folder.as_posix()}'\n".encode()
        self.env.write_bytes(self.raw)
        return folder / "release-history.json"

    def test_only_verified_switches_publish_bounded_image_identifiers(self):
        path = self.enable_evidence()
        ticket = self.prepare()
        self.assertFalse(path.exists())
        release.execute("activate", [ticket], self.recipient)
        review = release.execute("review", [], self.recipient)
        self.assertEqual(len(json.loads(path.read_bytes())["events"]), 1)
        release.execute("rollback", [review], self.recipient)
        data = json.loads(path.read_bytes())
        self.assertEqual(set(data), {"schema", "events"})
        self.assertEqual(data["schema"], 1)
        rollback, activation = data["events"]
        self.assertGreater(rollback["atUtc"], activation["atUtc"])
        for item, action, old, new in ((rollback, "rollback", "2", "1"), (activation, "activate", "1", "2")):
            self.assertEqual(item, dict(action=action, outcome="healthy", atUtc=item["atUtc"],
                                        fromImage=old * 12, toImage=new * 12))
            self.assertRegex(item["atUtc"], r"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{6}Z$")
        if os.name != "nt":
            self.assertEqual(path.stat().st_mode & 0o777, 0o640)

    def test_failed_switch_and_failed_recovery_are_distinct(self):
        path = self.enable_evidence()
        self.unhealthy = True
        with self.assertRaisesRegex(RuntimeError, "Previous server restored"):
            release.execute("activate", [self.prepare()], self.recipient)
        self.assertEqual(json.loads(path.read_bytes())["events"][0]["outcome"], "restored")
        ticket = self.prepare()
        with patch.object(release, "start", side_effect=RuntimeError("synthetic")):
            with self.assertRaisesRegex(RuntimeError, "RECOVERY REQUIRED"):
                release.execute("activate", [ticket], self.recipient)
        self.assertEqual([e["outcome"] for e in json.loads(path.read_bytes())["events"]],
                         ["recovery-required", "restored"])

    def test_evidence_failure_cannot_trigger_an_image_rollback(self):
        path = self.enable_evidence()
        path.write_text('{"schema":1,"events":[],"events":[]}')
        with patch.object(release, "info") as info:
            self.assertEqual(release.execute("activate", [self.prepare()], self.recipient), "healthy")
        self.assertEqual(self.calls, ["backup", self.new])
        self.assertIn("WARNING", info.call_args.args[0])
        self.assertEqual(path.read_text(), '{"schema":1,"events":[],"events":[]}')

    def test_release_retention_drops_oldest_and_preserves_evidence_on_write_failure(self):
        path = self.enable_evidence()
        prior = [dict(atUtc=f"2020-01-01T00:00:{n:02d}Z", action="rollback", outcome="healthy",
                      fromImage="2" * 12, toImage="1" * 12) for n in reversed(range(50))]
        path.write_text(json.dumps(dict(schema=1, events=prior)))
        release.execute("activate", [self.prepare()], self.recipient)
        saved = path.read_bytes()
        self.assertEqual(json.loads(saved)["events"][1:], prior[:49])
        plan = dict(action="activate", old=dict(id=self.image_id(self.old)), new=dict(id=self.image_id(self.new)))
        with patch.object(release.os, "replace", side_effect=OSError("synthetic")), patch.object(release, "info"):
            release.record_release(plan, self.raw, "healthy")
        self.assertEqual(path.read_bytes(), saved)
        self.assertEqual(list(path.parent.iterdir()), [path])

    def test_unhealthy_server_restores_previous_image(self):
        self.unhealthy = True
        with self.assertRaisesRegex(RuntimeError, "Previous server restored"):
            release.execute("activate", [self.prepare()], self.recipient)
        self.assertEqual(self.calls, ["backup", self.new, self.old])
        self.assertEqual(self.env.read_bytes(), self.raw)

    def test_no_switch_after_backup_failure(self):
        path = self.enable_evidence()
        ticket = self.prepare()
        with patch.object(release, "backup", side_effect=RuntimeError("backup failed")):
            with self.assertRaisesRegex(RuntimeError, "backup failed"):
                release.execute("activate", [ticket], self.recipient)
        self.assertEqual(self.calls, [])
        self.assertFalse(path.exists())

    def test_reject_stale_approval_and_changed_migration_history(self):
        ticket = self.prepare()
        self.schema = "schema2"
        with self.assertRaisesRegex(RuntimeError, "production changed"):
            release.execute("activate", [ticket], self.recipient)
        self.schema = "schema1"
        with patch.object(release.time, "time", return_value=10**12):
            with self.assertRaisesRegex(RuntimeError, "Expired"):
                release.execute("activate", [ticket], self.recipient)
        self.assertEqual(self.calls, [])

    def test_reject_tampering_and_wrong_recipient(self):
        with self.assertRaisesRegex(RuntimeError, "Backup recipient"):
            release.execute("prepare", [self.folder, self.sha], "wrong")
        self.file.write_bytes(b"changed")
        with self.assertRaisesRegex(RuntimeError, "SHA256"):
            self.prepare()
        self.assertEqual(self.calls, [])

    def test_reject_escape_even_with_matching_checksum(self):
        with tarfile.open(self.file, "w:gz") as tf:
            tf.addfile(tarfile.TarInfo("../unsafe"), io.BytesIO(b""))
        self.sha = release.digest(self.file.read_bytes())
        with self.assertRaisesRegex(RuntimeError, "Unexpected"):
            self.prepare()

    def test_schema_dry_run_blocks_pending_migrations(self):
        replies = ['{"passed":true,"warningCount":0}',
                   '{"succeeded":true,"wasDryRun":true,"pendingMigrationIds":["0007"]}']
        with patch.object(release, "run", side_effect=replies) as call, patch("sys.stdout", new_callable=io.StringIO) as out:
            with self.assertRaisesRegex(RuntimeError, "Pending migrations"):
                release.preflight(self.root, self.new)
            self.assertEqual(out.getvalue(), "NIBRAS_PENDING 0007\n")
            self.assertIn("apply-schema --dry-run", call.call_args.args[2])
            self.assertIn("default_transaction_read_only=on", call.call_args.args[2])

    def test_invalid_pending_list_never_emits_a_ticket_or_untrusted_text(self):
        for pending in (None, {}, "", ["bad\nNIBRAS_RESULT healthy"]):
            replies = ['{"passed":true,"warningCount":0}',
                       json.dumps(dict(succeeded=True, wasDryRun=True, pendingMigrationIds=pending))]
            with patch.object(release, "run", side_effect=replies), patch("sys.stdout", new_callable=io.StringIO) as out:
                with self.assertRaisesRegex(RuntimeError, "Invalid"):
                    release.preflight(self.root, self.new)
                self.assertEqual(out.getvalue(), "")

    def test_no_tag_only_activation(self):
        with patch.object(release, "run", side_effect=["", self.image_id(self.new), "[]"]):
            with self.assertRaisesRegex(RuntimeError, "digest"):
                release.build(self.root, self.name)

    def test_build_digest_must_resolve_to_the_loaded_image(self):
        image = self.image_id(self.new)
        (self.root / "build.json").write_text(json.dumps({"containerimage.digest": image}))
        with patch.object(release, "run", side_effect=["", image, "[]", image]):
            self.assertEqual((self.new, image), release.build(self.root, self.name))
        with patch.object(release, "run", side_effect=["", image, "[]", self.image_id(self.old)]):
            with self.assertRaisesRegex(RuntimeError, "digest"):
                release.build(self.root, self.name)


if __name__ == "__main__":
    unittest.main()
