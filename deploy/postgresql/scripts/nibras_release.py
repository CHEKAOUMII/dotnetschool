"""Executed by Publish-Nibras.ps1 on the production host via authenticated SSH."""
import hashlib
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import secrets
import shlex
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
import time

ROOT = Path("/opt/pencil2/production")
RELEASES = ROOT / "releases"
STATE = ROOT / ".nibras-releases"
ENV = ROOT / ".env"
SERVER = "pencil2-server"
DOMAIN = "nibras.flashhub.net"
RELEASE = r"nibras-arm64-\d{8}-\d{6}-[a-f0-9]{8}"
HEX = r"[a-f0-9]{64}"
PIN = r"[a-z0-9./:_-]+@sha256:" + HEX


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def info(message):
    try:
        print(message, file=sys.stderr, flush=True)
    except OSError:
        # A disconnected SSH progress channel must not interrupt a confirmed switch.
        pass


def run(*args, data=None, timeout=120, env=None):
    # Never echo command output on failure. It may include deployment settings.
    p = subprocess.run(args, input=data or b"", stdout=subprocess.PIPE,
                       stderr=subprocess.PIPE, timeout=timeout, env=env)
    require(p.returncode == 0, "Failed: " + " ".join(args[:2]) + " (exit %d)" % p.returncode)
    return p.stdout.decode().strip()


def digest(data):
    return hashlib.sha256(data).hexdigest()


def setting(raw, name):
    matches = re.findall(r"(?m)^[ \t]*(?:export[ \t]+)?" + name + r"[ \t]*=(.*)$",
                         raw.decode("utf-8-sig"))
    require(len(matches) == 1, "Expected one " + name + " in .env")
    words = shlex.split(matches[0], comments=True)
    require(len(words) == 1, "Invalid value for " + name)
    return words[0]


def replace_image(raw, image):
    require(re.fullmatch(r"[A-Za-z0-9./:@_-]+", image), "Invalid image reference")
    setting(raw, "PENCIL2_SERVER_IMAGE")
    text = raw.decode("utf-8")
    return re.sub(r"(?m)^(\ufeff?[ \t]*(?:export[ \t]+)?PENCIL2_SERVER_IMAGE[ \t]*=)[^\r\n]*",
                  lambda m: m[1] + image, text).encode()


def atomic_write(path, data, *, evidence=False):
    fd, tmp = tempfile.mkstemp(dir=path.parent)
    try:
        with os.fdopen(fd, "wb") as f:
            if path == ENV:
                metadata = ENV.stat()
                os.fchown(fd, metadata.st_uid, metadata.st_gid)
                os.fchmod(fd, stat.S_IMODE(metadata.st_mode))
            elif evidence:
                os.fchmod(fd, 0o640)
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, path)
    finally:
        Path(tmp).unlink(missing_ok=True)


def _unique_fields(pairs):
    fields = dict(pairs)
    require(len(fields) == len(pairs), "Duplicate release evidence field")
    return fields


def _prior_events(path, now):
    require(not path.is_symlink(), "Invalid release evidence")
    if not path.exists():
        return []
    require(path.is_file(), "Expected regular release evidence")
    with path.open("rb") as source:
        data = source.read(32769)
    require(len(data) <= 32768, "Release evidence too large")
    document = json.loads(data.decode("utf-8"), object_pairs_hook=_unique_fields)
    require(isinstance(document, dict) and set(document) == {"schema", "events"}
            and type(document["schema"]) is int and document["schema"] == 1
            and isinstance(document["events"], list) and len(document["events"]) <= 50,
            "Invalid release history")
    upper = now
    for event in document["events"]:
        require(isinstance(event, dict) and set(event) == {"atUtc", "action", "outcome", "fromImage", "toImage"}
                and event["action"] in ("activate", "rollback")
                and event["outcome"] in ("healthy", "restored", "recovery-required")
                and all(re.fullmatch("[0-9a-f]{12}", event[k]) for k in ("fromImage", "toImage"))
                and re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,6})?Z", event["atUtc"]),
                "Invalid release event")
        stamp = datetime.fromisoformat(event["atUtc"][:-1] + "+00:00")
        require(stamp < upper, "Invalid release order")
        upper = stamp
    return document["events"]


def record_release(plan, raw, outcome):
    """Optional public-to-monitor evidence. Called under the existing deployment lock."""
    try:
        if not re.search(rb"(?m)^[ \t]*(?:export[ \t]+)?PENCIL2_MONITORING_DIR[ \t]*=", raw):
            return
        folder = Path(setting(raw, "PENCIL2_MONITORING_DIR"))
        require(folder.is_absolute() and folder.is_dir() and not folder.is_symlink(),
                "Invalid release evidence directory")
        path = folder / "release-history.json"
        now = datetime.now(timezone.utc)
        events = _prior_events(path, now)
        require(all(re.fullmatch("sha256:" + HEX, plan[k]["id"]) for k in ("old", "new")),
                "Invalid image identity")
        event = dict(atUtc=now.isoformat(timespec="microseconds").replace("+00:00", "Z"),
                     action=plan["action"], outcome=outcome,
                     fromImage=plan["old"]["id"][7:19], toImage=plan["new"]["id"][7:19])
        data = json.dumps(dict(schema=1, events=[event] + events[:49]), separators=(",", ":"))
        atomic_write(path, data.encode(), evidence=True)
    except Exception:
        info("WARNING: release monitoring evidence could not be updated.")


def extract(archive, expected, work):
    # Copy before verifying so a replacement in the upload directory cannot
    # change what the privileged deployment process extracts.
    require(not archive.is_symlink() and archive.is_file(), "Missing release archive")
    require(0 < archive.stat().st_size < 300_000_000, "Unexpected archive size")
    source = work / "upload.tar.gz"
    shutil.copyfile(archive, source)
    require(digest(source.read_bytes()) == expected, "Remote SHA256 mismatch")
    seen = set()
    size = 0
    with tarfile.open(source, "r:gz") as tf:
        for entry in tf:
            name = entry.name
            if entry.isdir() and name in ("server", "migrator"):
                continue
            allowed = re.fullmatch(r"(server|migrator)/[\w.+-]+\.(dll|so|json)", name)
            require(entry.isfile() and name not in seen and
                    (allowed or name in ("Dockerfile.server-runtime", "academic-integrity-preflight.sql")),
                    "Unexpected or duplicate archive entry")
            size += entry.size
            require(size <= 800_000_000, "Archive expands beyond the release size limit")
            seen.add(name)
            path = work / name
            path.parent.mkdir(exist_ok=True)
            with tf.extractfile(entry) as src, path.open("xb") as dst:
                shutil.copyfileobj(src, dst)
            path.chmod(0o644)
    require({"server/Pencil2.Server.dll", "migrator/Pencil2.Migrator.dll",
             "Dockerfile.server-runtime", "academic-integrity-preflight.sql"} <= seen,
            "Incomplete archive")
    (work / "migrator").chmod(0o755)
    info("Remote archive SHA256 and contents verified.")


def inspect_id(ref):
    return run("docker", "image", "inspect", "-f", "{{.Id}}", ref)


def build(work, name):
    tag = SERVER + ":" + name
    info("Building Linux ARM64 image. The active server is unchanged.")
    metadata = work / "build.json"
    run("docker", "buildx", "build", "--load", "--platform=linux/arm64", "--provenance=false",
        "--metadata-file", str(metadata), "-t", tag,
        "-f", str(work / "Dockerfile.server-runtime"), str(work / "server"), timeout=1800)
    image = inspect_id(tag)
    refs = json.loads(run("docker", "image", "inspect", "-f", "{{json .RepoDigests}}", tag)) or []
    # Some local image stores resolve the manifest without listing it under RepoDigests.
    if not refs and metadata.is_file():
        manifest = json.loads(metadata.read_text()).get("containerimage.digest", "")
        if re.fullmatch("sha256:" + HEX, manifest):
            refs.append(SERVER + "@" + manifest)
    for ref in refs:
        if re.fullmatch(PIN, ref):
            try:
                if inspect_id(ref) == image:
                    return ref, image
            except RuntimeError:
                continue
    raise RuntimeError("Docker did not provide a locally resolvable name@sha256 digest. "
                       "A digest-capable image store is required. No tag-only activation.")


def history():
    ids = run("docker", "exec", "pencil2-postgres", "sh", "-ec",
              'export PGPASSWORD="$POSTGRES_PASSWORD" PGOPTIONS="-c default_transaction_read_only=on"; '
              'exec psql -XAt -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" '
              '-c \'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY 1\'')
    require(ids, "Empty migration history")
    return digest(ids.encode())


def migration_report(work, ref, db_container, operation):
    # Credentials flow only through a pipe between the two local containers.
    require(operation in ("account-preflight", "apply-schema --dry-run", "apply-schema"),
            "Invalid migration operation")
    options = ("-c lock_timeout=10s -c statement_timeout=120s" if operation == "apply-schema"
               else "-c default_transaction_read_only=on")
    command = r"""
set -euo pipefail
docker exec "$3" sh -ec 'printf "%s\n" "$POSTGRES_DB" "$POSTGRES_USER" "$POSTGRES_PASSWORD"' |
docker run --rm -i --pull never --read-only --tmpfs /tmp:rw,nosuid,nodev,size=32m \
  --network "container:$3" --log-driver none --user app -v "$1/migrator:/migration:ro" \
  --entrypoint /bin/bash "$2" -ec '
    IFS= read -r db
    IFS= read -r user
    IFS= read -r PGPASSWORD
    export PGPASSWORD
    export PENCIL2_TARGET_POSTGRES_CS="Host=127.0.0.1;Port=5432;Database=$db;Username=$user;Options=EXPECTED_OPTIONS"
    exec dotnet /migration/Pencil2.Migrator.dll "$@" --report-out /tmp/report.json
  ' check "EXPECTED_COMMAND"
"""
    command = command.replace('"EXPECTED_COMMAND"', operation).replace("EXPECTED_OPTIONS", options)
    return json.loads(run("bash", "-c", command, "check", str(work), ref, db_container, timeout=300))


def preflight(work, ref, db_container="pencil2-postgres", *, offer_upgrade=False):
    info("Checking account compatibility in read-only mode...")
    accounts = migration_report(work, ref, db_container, "account-preflight")
    require(accounts["passed"] is True, "Account preflight failed")
    info("Account preflight passed. Warnings: %d" % accounts["warningCount"])
    info("Checking schema and pending migrations in read-only mode...")
    schema = migration_report(work, ref, db_container, "apply-schema --dry-run")
    require(schema["succeeded"] is True and schema["wasDryRun"] is True, "Schema preflight failed")
    pending = schema["pendingMigrationIds"]
    if pending:
        require(isinstance(pending, list) and all(
            isinstance(m, str) and re.fullmatch(r"[A-Za-z0-9_]+", m) for m in pending),
            "Invalid migration identifiers")
        if offer_upgrade:
            require(len(set(pending)) == len(pending) and schema["expectedHeadMigrationId"] == pending[-1]
                    and schema["migrationsApplied"] == 0, "Invalid upgrade plan")
            return pending
        # PuTTY may truncate the final stderr diagnostic. Send a distinct
        # non-success response over the same channel as release tickets.
        print("NIBRAS_PENDING " + ",".join(pending), flush=True)
        raise RuntimeError("Pending migrations: " + ", ".join(pending) +
                           ". Rehearse recovery and perform the schema upgrade separately. No activation.")
    require(pending == [], "Invalid pending migration list")
    info("Database schema matches. No migrations needed.")
    return []


def current():
    data = json.loads(run("docker", "inspect", SERVER))[0]
    labels = data["Config"]["Labels"]
    require(labels["com.docker.compose.service"] == SERVER and
            Path(labels["com.docker.compose.project.working_dir"]).resolve() == ROOT,
            "Unexpected production Compose service or directory")
    args = ["docker", "compose", "--project-name", labels["com.docker.compose.project"]]
    files = labels["com.docker.compose.project.config_files"].split(",")
    # After the public HTTPS cutover only Caddy was recreated. The server
    # still records the former Caddy-only WireGuard override in its labels.
    if files == [str(ROOT / "docker-compose.yml"), str(ROOT / "docker-compose.wireguard.yml")]:
        proxy = json.loads(run("docker", "inspect", "pencil2-proxy"))[0]
        active = proxy["Config"]["Labels"]
        require(proxy["State"]["Running"] and active["com.docker.compose.service"] == "caddy"
                and active["com.docker.compose.project"] == labels["com.docker.compose.project"]
                and Path(active["com.docker.compose.project.working_dir"]).resolve() == ROOT
                and active["com.docker.compose.project.config_files"] == files[0],
                "Cannot confirm public HTTPS Compose configuration on the running proxy")
        files = files[:1]
    for name in files:
        path = Path(name).resolve()
        require(path.parent == ROOT and path.is_file(), "Unexpected Compose configuration")
        args.extend(["-f", str(path)])
    args.extend(["--profile", "app"])
    return data, args


def check_image(compose, ref, expected):
    require(inspect_id(ref) == expected, "Image identity changed or is no longer available")
    env = dict(os.environ, PENCIL2_SERVER_IMAGE=ref)
    result = json.loads(run(*compose, "config", "--format", "json", env=env))
    require(result["services"][SERVER]["image"] == ref, "Compose did not select the requested image")
    return env


def healthy(image):
    status = "{{.Image}} {{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}"
    actual = run("docker", "inspect", "-f", status, SERVER)
    if actual == image + " running":
        # Older Compose installations have no server healthcheck. Probe
        # the same endpoint inside the new container before checking Caddy.
        probe = r"""exec 3<>/dev/tcp/127.0.0.1/8080; printf 'GET /readyz HTTP/1.0\r\nHost: localhost\r\nConnection: close\r\n\r\n' >&3; IFS=' ' read -r protocol status reason <&3; [ "$status" = 200 ]"""
        deadline = time.monotonic() + 120
        while True:
            try:
                run("docker", "exec", SERVER, "/bin/bash", "-ec", probe, timeout=5)
                break
            except (RuntimeError, subprocess.TimeoutExpired):
                if time.monotonic() >= deadline:
                    raise RuntimeError("Internal server readiness timed out")
                time.sleep(2)
        require(run("docker", "inspect", "-f", status, SERVER) == actual,
                "Running image changed during readiness check")
    else:
        require(actual == image + " healthy", "Unexpected running image or failed container readiness")
    code = run("curl", "-sS", "--noproxy", "*", "--max-time", "10", "--resolve",
               DOMAIN + ":443:127.0.0.1", "-o", "/dev/null", "-w", "%{http_code}",
               "https://" + DOMAIN + "/readyz")
    require(code == "200", "HTTPS readiness failed")


def start(compose, ref, image):
    env = check_image(compose, ref, image)
    run(*compose, "up", "-d", "--no-deps", "--pull", "never", "--no-build",
        "--wait", "--wait-timeout", "120", SERVER, env=env, timeout=180)
    healthy(image)


def backup():
    info("Running the production encrypted backup service before switching images...")
    prefix = [] if os.geteuid() == 0 else ["sudo", "-n"]
    run(*prefix, "systemctl", "start", "pencil2-backup.service", timeout=21660)
    result = run(*prefix, "systemctl", "show", "pencil2-backup.service", "-p", "Result", "--value")
    require(result == "success", "Backup service did not confirm success")
    info("Backup service completed successfully.")


BACKUPS = Path("/var/backups/pencil2")
LIVE_DB = "pencil2-postgres"
HISTORY_SQL = 'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY 1'
COUNT_SQL = """SELECT (SELECT count(*) FROM users), (SELECT count(*) FROM students),
    (SELECT count(*) FROM teachers), (SELECT count(*) FROM grades),
    (SELECT count(*) FROM absences), (SELECT count(*) FROM absence_days),
    (SELECT count(*) FROM student_files), (SELECT count(*) FROM settings),
    (SELECT count(*) FROM users WHERE role='directeur' AND NOT disabled)"""


def sql(container, query):
    return run("docker", "exec", container, "sh", "-ec", """
        export PGPASSWORD="$POSTGRES_PASSWORD" PGOPTIONS="-c default_transaction_read_only=on"
        exec psql -XAtq -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -c "$1"
        """, "query", query)


def database_identity():
    meta = json.loads(run("docker", "inspect", LIVE_DB))[0]
    name = sql(LIVE_DB, "SELECT current_database()")
    require(re.fullmatch(r"[A-Za-z0-9_]+", name) and re.fullmatch(HEX, meta["Id"])
            and re.fullmatch("sha256:" + HEX, meta["Image"])
            and sql(LIVE_DB, "SHOW server_version_num").startswith("19"), "Unexpected school database")
    return dict(id=meta["Id"], image=meta["Image"], name=name)


def require_single_school(data, work):
    # The publisher upgrades only POSTGRES_DB. It cannot migrate a fleet of tenant databases.
    flags = {"multischool:enabled", "candidatemultischool:enabled"}
    for item in data["Config"].get("Env", []):
        key, _, value = item.partition("=")
        if key.lower().replace("__", ":") in flags:
            require(value.strip().lower() in ("false", "0"), "Multi-school requires a separate upgrade.")
    path = work / "server" / "appsettings.json"
    if path.is_file():
        for section, values in json.loads(path.read_text(encoding="utf-8-sig")).items():
            if (section.lower() + ":enabled") in flags and isinstance(values, dict):
                require(not any(k.lower() == "enabled" and str(v).lower() not in ("false", "0")
                                for k, v in values.items()), "Multi-school requires a separate upgrade.")


def verify_backup(filename, sha):
    require(re.fullmatch(r"pencil2_[a-zA-Z0-9_]+_\d{8}T\d{6}Z\.dump\.age", filename)
            and re.fullmatch(HEX, sha), "Invalid backup details")
    path = BACKUPS / filename
    require(path.is_file() and not path.is_symlink() and path.stat().st_size > 100,
            "Missing encrypted backup")
    with path.open("rb") as stream:
        require(stream.readline(64).strip() == b"age-encryption.org/v1", "Expected an age archive")
        stream.seek(0)
        hasher = hashlib.sha256()
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            hasher.update(block)
    require(hasher.hexdigest() == sha, "Encrypted backup SHA256 mismatch")


def fresh_backup(database):
    pattern = "pencil2_" + database["name"] + "_*.dump.age"
    before = set(BACKUPS.glob(pattern))
    backup()
    created = set(BACKUPS.glob(pattern)) - before
    require(len(created) == 1, "Expected one new encrypted school backup")
    path = created.pop()
    checksum = path.with_name(path.name + ".sha256")
    require(not checksum.is_symlink() and checksum.is_file() and checksum.stat().st_size < 512,
            "Missing backup checksum")
    line = checksum.read_text().strip()
    require(line[64:] == "  " + path.name, "Wrong backup checksum file")
    verify_backup(path.name, line[:64])
    info("Verified encrypted backup: " + path.name)
    return dict(filename=path.name, sha=line[:64])


def issue(plan, action):
    # A random nonce keeps re-issued authorizations distinct even within a second.
    payload = json.dumps(dict(plan, action=action, expires=int(time.time()) + 1800,
                              nonce=secrets.token_hex(16))).encode()
    ticket = digest(payload)
    atomic_write(STATE / ("request-" + ticket), payload)
    return ticket


def school_checks(work, container):
    checks = sql(container, (work / "academic-integrity-preflight.sql").read_text()).splitlines()
    require(len(checks) == 8 and all(re.fullmatch(r"[0-9]{4}_[a-z_]+\|0", line) for line in checks),
            "Academic integrity check failed")
    counts = sql(container, COUNT_SQL)
    require(re.fullmatch(r"(?:\d+\|){8}[1-9]\d*", counts), "Invalid school or no active director")
    return counts


def check_pending(plan, work, container):
    require(digest(sql(container, HISTORY_SQL).encode()) == plan["schema"], "School history changed")
    pending = preflight(work, plan["new"]["ref"], container, offer_upgrade=True)
    require(pending and pending == plan["pending"], "Pending migrations changed")


def apply_checked(plan, work, container, before_write=None):
    check_pending(plan, work, container)
    original = sql(container, HISTORY_SQL).splitlines()
    before = school_checks(work, container)
    ref = plan["new"]["ref"]
    if before_write:
        before_write()
    result = migration_report(work, ref, container, "apply-schema")
    require(result["succeeded"] is True and result["wasDryRun"] is False
            and result["appliedThisRunMigrationIds"] == plan["pending"]
            and result["migrationsApplied"] == len(plan["pending"])
            and result["pendingMigrationIds"] == [], "Unexpected schema upgrade result")
    require(sql(container, HISTORY_SQL).splitlines() == original + plan["pending"],
            "Unexpected history after upgrade")
    require(school_checks(work, container) == before, "School counts changed during upgrade")
    preflight(work, ref, container)


def rehearse(plan, work):
    # stdin is an authenticated SSH channel from age.exe, never a database connection.
    # The disposable cluster has no host port, no external network and no persistent volume.
    env = dict(os.environ, POSTGRES_PASSWORD=secrets.token_hex(32))
    cid = run("docker", "run", "--rm", "-d", "--pull", "never", "--network", "none",
              "--name", "nibras-check-" + secrets.token_hex(8), "--log-driver", "none", "--read-only",
              "--tmpfs", "/var/lib/postgresql:rw,nosuid,nodev,size=768m",
              "--tmpfs", "/var/run/postgresql:rw,nosuid,nodev,size=16m",
              "--tmpfs", "/tmp:rw,nosuid,nodev,size=32m", "-e", "POSTGRES_PASSWORD",
              "-e", "POSTGRES_USER=postgres", "-e", "POSTGRES_DB=nibras_check",
              "-e", "POSTGRES_INITDB_ARGS=--locale=C --encoding=UTF8 --auth-local=scram-sha-256 --auth-host=scram-sha-256",
              plan["database"]["image"], "-c", "listen_addresses=127.0.0.1",
              "-c", "shared_buffers=32MB", env=env)
    require(re.fullmatch(HEX, cid) and cid != plan["database"]["id"], "Unexpected temporary container")
    try:
        require(run("docker", "inspect", "-f", "{{.HostConfig.NetworkMode}}", cid) == "none",
                "Restore container not isolated")
        for _ in range(60):
            try:
                if sql(cid, "SHOW server_version_num").startswith("19"):
                    break
            except RuntimeError:
                pass
            time.sleep(1)
        else:
            raise RuntimeError("Isolated PostgreSQL did not start")
        info("Restoring the encrypted backup into the isolated database...")
        result = subprocess.run(["docker", "exec", "-i", cid, "sh", "-ec", """
            export PGPASSWORD="$POSTGRES_PASSWORD"
            exec pg_restore -h 127.0.0.1 -U postgres -d nibras_check --format=custom \
                --no-owner --no-privileges --exit-on-error --single-transaction
            """], stdin=sys.stdin.buffer, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=900)
        require(result.returncode == 0, "Isolated restore failed. Production unchanged.")
        apply_checked(plan, work, cid)
    finally:
        run("docker", "rm", "-f", cid)
    info("Restore + upgrade rehearsal passed. Temporary database removed.")


def verify_source(plan, compose):
    now, current_compose = current()
    require(digest(ENV.read_bytes()) == plan["config"] and now["Image"] == plan["old"]["id"]
            and now["Id"] == plan["container"] and compose == current_compose
            and database_identity() == plan["database"] and history() == plan["schema"],
            "Production changed. Start a new publication.")
    check_image(compose, plan["new"]["ref"], plan["new"]["id"])
    check_image(compose, plan["old"]["ref"], plan["old"]["id"])


def require_idle():
    busy = sql(LIVE_DB, """SELECT count(*) FROM pg_stat_activity WHERE datname=current_database()
        AND pid<>pg_backend_pid() AND backend_type='client backend' AND state IS DISTINCT FROM 'idle'""")
    require(busy == "0", "Database busy. Close office clients and retry in a maintenance window.")


def upgrade_and_activate(plan, raw, compose, work):
    verify_backup(**plan["backup"])
    verify_source(plan, compose)
    check_pending(plan, work, LIVE_DB)
    school_checks(work, LIVE_DB)
    require_idle()
    old = plan["old"]
    healthy(old["id"])
    marker = STATE / "schema-maintenance.json"
    require(not marker.exists(), "RECOVERY REQUIRED: inspect previous maintenance before retrying.")
    atomic_write(marker, json.dumps(plan).encode())
    info("Starting maintenance. Stopping only the application service...")
    writing = False

    def begin_write():
        nonlocal writing
        verify_source(plan, compose)
        require_idle()
        require(run("docker", "inspect", "-f", "{{.State.Running}}", plan["container"]) == "false",
                "Server must remain stopped during migration")
        writing = True
        info("Applying the rehearsed school migrations...")

    try:
        run("docker", "stop", "--time", "45", plan["container"], timeout=65)
        require_idle()
        final_backup = fresh_backup(plan["database"])
        verify_source(plan, compose)
        require_idle()
        atomic_write(marker, json.dumps(dict(plan, finalBackup=final_backup)).encode())
        apply_checked(plan, work, LIVE_DB, before_write=begin_write)
        # A binary-only rollback must never run an untested old executable against
        # the new schema. Keep the original image and pre-upgrade recovery evidence.
        activated = dict(plan, action="activate", schema=history(), schemaChanged=True)
        result = change(activated, raw, compose)
        marker.unlink()
        return result
    except BaseException as exc:
        if not writing:
            try:
                verify_source(plan, compose)
                run("docker", "start", plan["container"])
                healthy(old["id"])
                marker.unlink()
            except BaseException:
                raise RuntimeError("RECOVERY REQUIRED: verify service and schema-maintenance.json") from None
            raise RuntimeError("Upgrade cancelled before writing. Previous server verified.") from exc
        if isinstance(exc, RuntimeError):
            info(str(exc))
        raise RuntimeError("RECOVERY REQUIRED: schema may have changed. Check schema-maintenance.json. "
                           "No automatic database restore or image rollback.") from exc


def change(plan, raw, compose):
    old, new = plan["old"], plan["new"]
    updated = replace_image(raw, new["ref"])
    require(setting(updated, "PENCIL2_SERVER_IMAGE") == new["ref"], "Cannot update the image setting")
    if plan.get("schemaChanged"):
        fresh_backup(plan["database"])
        require(database_identity() == plan["database"], "PostgreSQL target changed after upgrade.")
    else:
        backup()
    now, current_compose = current()
    require(ENV.read_bytes() == raw and now["Image"] == old["id"] and now["Id"] == plan["container"]
            and compose == current_compose
            and history() == plan["schema"], "Production changed during backup. Run preflight again.")
    check_image(compose, old["ref"], old["id"])
    check_image(compose, new["ref"], new["id"])
    # Both images must remain available even if an operator cleans up dangling images.
    run("docker", "image", "tag", old["id"], SERVER + ":previous-" + old["id"][7:23])
    info("Switching the server only. Checking container health and HTTPS...")
    previous = STATE / "previous.json"
    try:
        start(compose, new["ref"], new["id"])
        require(ENV.read_bytes() == raw, "Configuration changed while switching images")
        atomic_write(ENV, updated)
        atomic_write(previous, json.dumps(dict(active=new, previous=old, schema=plan["schema"],
                                               schemaChanged=plan.get("schemaChanged", False))).encode())
    except BaseException:
        if plan.get("schemaChanged"):
            record_release(plan, raw, "recovery-required")
            raise RuntimeError("RECOVERY REQUIRED: cannot roll back the image across a schema upgrade.")
        info("Activation failed. Attempting to restore the previous server...")
        try:
            if ENV.read_bytes() == updated:
                atomic_write(ENV, raw)
            start(compose, old["ref"], old["id"])
        except BaseException:
            record_release(plan, raw, "recovery-required")
            raise RuntimeError("RECOVERY REQUIRED: could not confirm previous server " + old["ref"])
        record_release(plan, raw, "restored")
        raise RuntimeError("Activation failed. Previous server restored and verified.")
    record_release(plan, raw, "healthy")
    return "healthy"


def execute(action, args, expected_recipient):
    require(not (STATE / "schema-maintenance.json").exists(),
            "RECOVERY REQUIRED: previous schema maintenance incomplete. Check the database and service.")
    if action == "allocate":
        name, = args
        require(re.fullmatch(RELEASE, name), "Invalid release name")
        path = Path(tempfile.mkdtemp(dir=RELEASES, prefix=name + "."))
        if os.geteuid() == 0 and "SUDO_UID" in os.environ:
            os.chown(path, int(os.environ["SUDO_UID"]), int(os.environ["SUDO_GID"]))
        return path.name

    require(ENV.is_file() and not ENV.is_symlink(), "Expected a regular .env file")
    raw = ENV.read_bytes()
    require(not ENV.stat().st_mode & 0o077, "Production .env requires private permissions")
    require(setting(raw, "PENCIL2_DOMAIN") == DOMAIN, "Wrong production domain")
    require(digest(setting(raw, "AGE_RECIPIENT").encode()) == expected_recipient,
            "Backup recipient does not match the recovery key check")
    data, compose = current()
    old = dict(ref=setting(raw, "PENCIL2_SERVER_IMAGE"), id=data["Image"])
    check_image(compose, old["ref"], old["id"])
    schema = history()
    base = dict(old=old, schema=schema, config=digest(raw), container=data["Id"])
    info("Current server: " + old["ref"])

    if action in ("prepare", "review"):
        if action == "prepare":
            folder, sha = args
            require(re.fullmatch(RELEASE + r"\.[a-zA-Z0-9_-]{8}", folder)
                    and re.fullmatch(HEX, sha), "Invalid release arguments")
            name = folder.split(".")[0]
            parent = RELEASES / folder
            require(not parent.is_symlink() and parent.is_dir(), "Unexpected upload directory")
            with tempfile.TemporaryDirectory() as tmp:
                work = Path(tmp)
                extract(parent / (name + ".tar.gz"), sha, work)
                ref, image = build(work, name)
                pending = preflight(work, ref, offer_upgrade=True)
                new = dict(ref=ref, id=image)
                if pending:
                    require_single_school(data, work)
                    check_image(compose, ref, image)
                    plan = dict(base, new=new, folder=folder, sha=sha, pending=pending,
                                database=database_identity())
                    return "pending." + issue(plan, "snapshot") + "." + ".".join(pending)
        else:
            previous = STATE / "previous.json"
            require(previous.is_file(), "No previous release recorded yet")
            record = json.loads(previous.read_text())
            require(not record.get("schemaChanged"), "Image-only rollback cannot undo a schema upgrade.")
            require(record["active"] == old and record["schema"] == schema,
                    "Active server or database history changed since deployment. Review manually.")
            new = record["previous"]
        check_image(compose, new["ref"], new["id"])
        info("Proposed server: " + new["ref"])
        return issue(dict(base, new=new), "activate" if action == "prepare" else "rollback")

    require(action in ("activate", "rollback", "snapshot", "rehearse", "upgrade"), "Invalid release action")
    ticket, = args
    require(re.fullmatch(HEX, ticket), "Invalid confirmation")
    request = STATE / ("request-" + ticket)
    payload = request.read_bytes()
    plan = json.loads(payload)
    require(digest(payload) == ticket and plan["action"] == action and time.time() < plan["expires"]
            and all(plan[k] == v for k, v in base.items()), "Expired confirmation or production changed")
    request.unlink()
    if action in ("snapshot", "rehearse", "upgrade"):
        verify_source(plan, compose)
        folder = RELEASES / plan["folder"]
        require(not folder.is_symlink() and folder.is_dir(), "Release directory changed")
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            extract(folder / (plan["folder"].split(".")[0] + ".tar.gz"), plan["sha"], work)
            if action == "snapshot":
                check_pending(plan, work, LIVE_DB)
                plan["backup"] = fresh_backup(plan["database"])
                return ".".join((issue(plan, "rehearse"), plan["backup"]["sha"], plan["backup"]["filename"]))
            if action == "rehearse":
                verify_backup(**plan["backup"])
                rehearse(plan, work)
                verify_source(plan, compose)
                return issue(plan, "upgrade")
            return upgrade_and_activate(plan, raw, compose, work)
    return change(plan, raw, compose)


def main():
    import fcntl
    import signal

    os.umask(0o077)
    os.chdir(ROOT)
    require(RELEASES.is_dir() and not RELEASES.is_symlink(), "Missing release directory")
    STATE.mkdir(mode=0o700, exist_ok=True)
    require(not STATE.is_symlink() and STATE.stat().st_uid == os.geteuid()
            and not STATE.stat().st_mode & 0o077, "Untrusted release state directory")
    with (STATE / "publish.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        action, *args, recipient = sys.argv[1:]
        if action in ("activate", "rollback", "upgrade"):
            signal.signal(signal.SIGHUP, signal.SIG_IGN)
        result = execute(action, args, recipient)
        print("NIBRAS_RESULT " + result)


if __name__ == "__main__":
    try:
        main()
    except RuntimeError as exc:
        sys.exit(str(exc))
    except BlockingIOError:
        sys.exit("Another deployment is running.")
    except Exception as exc:
        sys.exit("Release stopped: " + type(exc).__name__ + ". Verify host configuration and release state.")
