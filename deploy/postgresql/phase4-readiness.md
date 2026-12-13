# Phase 4 readiness checklist

Executable gates for the [ADR-0003](../../docs/adr/0003-postgresql-and-central-server.md) cutover from local SQLCipher to PostgreSQL. The runner is `scripts/phase4-readiness.sh`. It does not run `Pencil2.Migrator migrate`, does not start `docker-compose.yml`, and does not load a school file into the synthetic `pencil2staging` project.

Run it from `deploy/postgresql` on Ubuntu or Git Bash, with the .NET 10 SDK on `PATH` for `preflight`, `schema`, and `dry-runs`.

## Version scope

On 2026-12-09, the owner approved switching production PostgreSQL from 17 to 19 in [ADR-0003](../../docs/adr/0003-postgresql-and-central-server.md).

| Surface | Major version | Meaning |
| :--- | :--- | :--- |
| `docker-compose.yml`, ADR-0003 | 19 (`postgres:19.0-alpine@sha256:5486…08baa`) | Approved production target (2026-12-09). Production volume is `pencil2_pg19_data` mounted at `/var/lib/postgresql`. Any earlier PostgreSQL 17 volume (`pencil2_pgdata`) remains separate if it exists and requires a separate approved upgrade/restore procedure. |
| `docker-compose.staging.yml`, `scripts/verify-staging.sh` | 19 (`postgres:19.0-alpine@sha256:5486…08baa`) | Synthetic staging only. Staging volume remains `pencil2_staging_pg19_data` mounted at `/var/lib/postgresql`. The staging script rejects any other major version. |
| Phase 4 cutover | 19 | `gate` requires the recorded major version of the server used for the isolated dry runs. |

## What every data mode refuses

`inventory`, `preflight`, `schema`, `dry-runs`, and `gate` exit 1 unless all of these hold:

- `PENCIL2_PHASE4_ISOLATED=1`
- `STAGING_SYNTHETIC_ONLY` is not `1`
- `COMPOSE_PROJECT_NAME` is not `pencil2staging`
- `PENCIL2_PHASE4_COPY_ROOT` is a directory outside this git checkout and outside `deploy/postgresql/.staging-work`
- that directory is not the live data directory (`%LOCALAPPDATA%\Pencil2`, `%APPDATA%\Pencil2`, `$XDG_DATA_HOME/Pencil2`, or `$HOME/.local/share/Pencil2`) and is not inside it
- the copy contains a regular file named `.pencil2-phase4-isolated-copy`

The script does not create the marker. Create it only after the directory is a copy. `schema` does not need the copy root; it still requires the isolated flag, rejects the staging shell, and requires a loopback PostgreSQL host.

`schema` and `dry-runs` accept only `Host` or `Server` values `127.0.0.1`, `localhost`, or `::1` in `PENCIL2_TARGET_POSTGRES_CS`. URI connection strings are refused. The script never prints that variable.

Symlinks named `*.db` or `keys.json`, and database sidecars that are symlinks, are refused.

## 1. Static check

```bash
bash scripts/phase4-readiness.sh
```

Exit 0 means the verified Compose image pins, read-only/capability policy,
volume mount paths, Caddy TLS/body-size settings, and migrator and
`Pencil2.StagingVerify` usage strings match this checklist. When `docker` is
on `PATH`, the script also renders both configurations using `docker compose
config --format json`. It checks the digest-pinned images, distinct volume
names and mount paths, unpublished PostgreSQL ports, internal database
network, container hardening, and staging Caddy loopback binding. When
`docker` is absent, the command prints a `BLOCKER` line and exits 0 after the
file checks.

`bash scripts/phase4-readiness.sh rollback-plan` prints section 7 and executes nothing.

## 2. Source inventory

Copy each candidate SQLCipher file, its `-wal`, `-shm`, and `-journal` sidecars, and `keys.json` ([`EncryptionOptions.KeyFileName`](../../dotnet/src/Pencil2.Infrastructure/Encryption/EncryptionOptions.cs)) onto the isolated machine. The live desktop file is `%LOCALAPPDATA%\Pencil2\pencil2.db` ([`AppHostFactory.DefaultDbPath`](../../dotnet/src/Pencil2.App/Services/AppHostFactory.cs)). Do not inventory that live directory.

```bash
export PENCIL2_PHASE4_ISOLATED=1
export PENCIL2_PHASE4_COPY_ROOT=/path/to/approved-copy
# create "$PENCIL2_PHASE4_COPY_ROOT/.pencil2-phase4-isolated-copy" yourself
bash scripts/phase4-readiness.sh inventory
```

The command lists files only. It does not open them and does not read `keys.json`.

| Result | `classification` | Exit |
| :--- | :--- | :--- |
| One `*.db` outside `backups/`, `backup/`, and `phase4-reports/` | `single` | 0 |
| Two or more such files | `multiple` | 3 |
| None | `none` | 1 |

`-wal`, `-shm`, and `-journal` sidecars are not extra databases. Files under a `backups` or `backup` directory are recorded as `backup_db` and are not sources. The report is `$PENCIL2_PHASE4_COPY_ROOT/phase4-reports/inventory.txt`.

`Pencil2.Migrator` takes one `--sqlite` path and has no merge command. `multiple` is a No-Go until you name one inventoried relative path and acknowledge the rest:

```bash
export PENCIL2_PHASE4_CHOSEN_SOURCE=workstation-a/pencil2.db
export PENCIL2_PHASE4_EXCLUDE_ACK=1
```

Excluded files stay in the rollback set. This checklist does not delete them. Later `preflight` and `dry-runs` must use that same relative path.

## 3. SQLCipher preflight

`Pencil2.Migrator` does not read `keys.json`. There is no in-repo command that unwraps the DPAPI, password, or recovery slots. On the isolated machine, put the already-unlocked 32-byte database key in an environment variable as Base64 and pass `--desktop-key-base64-env`. The other existing key switches are `--passphrase-env` and `--raw-hex-key-env`. Pass at most one. The script checks that the variable is non-empty and does not print it.

```bash
export PENCIL2_SQLCIPHER_KEY='<base64 of the 32-byte raw key>'
bash scripts/phase4-readiness.sh preflight \
  --sqlite "$PENCIL2_PHASE4_COPY_ROOT/pencil2.db" \
  --desktop-key-base64-env PENCIL2_SQLCIPHER_KEY
```

That runs:

```text
Pencil2.Migrator preflight --sqlite <path> --desktop-key-base64-env PENCIL2_SQLCIPHER_KEY --report-out <copy>/phase4-reports/preflight.json
```

Stdout is `phase4-reports/preflight.summary.json`. `gate` requires all of these in that summary:

- `"command": "preflight"`
- `"passed": true`
- `"isSqlCipherEncrypted": true`
- `"foreignKeyViolationCount": 0`
- `"errorCount": 0`

`passed` is true only when `PRAGMA integrity_check` is `ok`, the foreign-key count is 0, and there are no missing or extra domain tables (`SqliteSourceInspector.InspectOpenConnectionAsync`). A plaintext file fails the SQLCipher requirement even if the other checks pass.

The full JSON report stays in the copy. On a later dry-run mismatch it can include the first mismatch detail, which may contain primary-key values. Do not copy `phase4-reports/` into this repo, into `.staging-work`, or into a backup sync.

Do not run `Pencil2.StagingVerify create-fixture` against the copy. That command deletes the path given to `--sqlite` and its `-wal`, `-shm`, and `-journal` sidecars.

## 4. Isolated schema

Neither compose file publishes port `5432`. This checklist will not start a database server. Point `PENCIL2_TARGET_POSTGRES_CS` at an operator-provided PostgreSQL database that already exists on loopback. Use the migration-owner role. Create that database with `LC_COLLATE = 'C'` before this step. `Pencil2.Migrator apply-schema` does not create the database.

`apply-schema` uses the same PostgreSQL EF context and migrations assembly as `Pencil2.StagingVerify apply-schema`. It compares known, applied, and pending migration IDs. It refuses history newer than this build, a populated schema with no migration history, and a required table, column, index, constraint, collation, function, or trigger missing from an applied migration. It does not choose a version from how many tables exist. It then applies pending migrations and checks that history is at the expected head and that the objects those migrations create are present. stdout is migration IDs and aggregate counts only.

The command does not read a SQLite file, copy rows, truncate, reset sequences, or clear operational tables. `--dry-run` reports pending migration IDs and writes nothing. `0002_GradeRecordConcurrencyToken` changes EF concurrency metadata only. Every table from `0001_PostgreSqlBaseline` can already exist, and `apply-schema` still applies `0002`. A later index migration is applied the same way.

```text
Pencil2.Migrator apply-schema [--postgres-env <ENV>] [--dry-run] [--report-out <file>]
```

```bash
export PENCIL2_TARGET_POSTGRES_CS='Host=127.0.0.1;Port=5432;Database=pencil2;Username=pencil2_admin;Password=<isolated-admin-password>'
bash scripts/phase4-readiness.sh schema
```

`bash scripts/phase4-readiness.sh schema` still runs `Pencil2.StagingVerify apply-schema`. That helper applies EF migrations and does not perform the history gate above. Use `Pencil2.Migrator apply-schema` for an existing school database and for any upgrade after `0001_PostgreSqlBaseline`.

Observe the version on the same isolated PostgreSQL server that `PENCIL2_TARGET_POSTGRES_CS` points to. Set the major version before running both dry runs.

```bash
psql "host=127.0.0.1 port=5432 dbname=pencil2 user=pencil2_admin" -tAc "SHOW server_version;"
export PENCIL2_PHASE4_OBSERVED_PG_MAJOR=19
```

`dry-runs` requires `PENCIL2_PHASE4_OBSERVED_PG_MAJOR=19`. After both runs pass, the script records that observation in `phase4-reports/postgres-version.txt` for `gate` to read.

The isolated database should be schema-only before the dry runs. This checklist does not pass `--truncate-target` or `--apply-migrations`. The `dry-run` command stays no-write and does not apply pending migrations, even when `--apply-migrations` is also passed. `migrate --apply-migrations` does apply pending migrations before copying, including when every expected table already exists.

## 5. Two real-data dry runs

Run this only after preflight for the same file has passed.

```bash
bash scripts/phase4-readiness.sh dry-runs \
  --sqlite "$PENCIL2_PHASE4_COPY_ROOT/pencil2.db" \
  --desktop-key-base64-env PENCIL2_SQLCIPHER_KEY
```

The script runs `Pencil2.Migrator dry-run` twice, writes `phase4-reports/dry-run-1.json` and `dry-run-2.json`, and tees each stdout summary beside them. Each summary must contain:

- `"command": "dry-run"`
- `"succeeded": true`
- `"wasDryRun": true`
- `"reconciliation100PercentMatch": true`
- `"sequencesSynchronized": 0`
- `"errorCount": 0`
- `"totalRowsCopied"` of at least 1

The two summary files must be byte-identical (`cmp`). A zero-row result is not a real-data dry run.

On success, `SqliteToPostgresMigrator` rolls back the PostgreSQL transaction when `DryRun` is true, before it synchronizes sequences. Run preflight and both dry runs again if the approved SQLCipher source changes.

## 6. Gate and sign-off

```bash
bash scripts/phase4-readiness.sh gate
```

Automated failure (inventory, source path, preflight, either dry run, summary mismatch, or observed major version missing or not `19`) exits 1.

When those data gates pass and `phase4-reports/signoff.txt` is absent, the command exits 11. Cutover is not authorized.

Create `signoff.txt` by hand after reviewing the reports for the approved source and completing practical acceptance with both offices. The gate rejects a sign-off older than the dry-run version record.

```text
decision: go
name: <person>
rollback_window_ends: 2026-12-20T18:00:00Z
```

`decision` is `go` or `no-go`. `rollback_window_ends` is UTC `YYYY-MM-DDTHH:MM:SSZ` and must be in the future. `no-go`, a past window, or a missing name exits 1.

`decision: go` with passing data checks, a recorded PostgreSQL major version of `19`, and a valid future rollback window exits 0. The command reports the name and rollback window.

## 7. Rollback

```bash
bash scripts/phase4-readiness.sh rollback-plan
```

That printout is the rollback procedure. In short:

- A dry run that passed has already rolled back its PostgreSQL transaction and left `sequencesSynchronized` at 0.
- Do not run `Pencil2.Migrator migrate` from this checklist.
- `Pencil2.Migrator apply-schema` commits DDL. Replacing the executable does not undo a migration that already ran. Inspect `__EFMigrationsHistory` and the catalog before retrying. Do not truncate or copy rows to recover a schema upgrade.
- Keep the live `%LOCALAPPDATA%\Pencil2\pencil2.db` and `keys.json`. Keep excluded extra database files.
- Leave `ServerPilot:Enabled` false. That is the default in `ServerPilotOptions`, and local SQLCipher mode stays active while it is false.
- Do not restore school data into `pencil2staging`.

If a future `migrate` on the isolated listener committed and must be undone, use the verified pre-window backup and a fresh restore destination in the isolated environment. Follow the checksum, decryption, and restore steps in the [outage runbook](README.md#outage--emergency-cutover-to-school-lan-ubuntu-host). `scripts/verify-restore.sh` restores into a disposable database and drops it. Stop `pencil2-server` with `docker compose --profile app stop pencil2-server` only on the cutover host.

## Synthetic HTTPS is not a Phase 4 gate

Loopback Caddy acceptance stays on synthetic staging:

```bash
bash scripts/verify-staging.sh --https
bash scripts/verify-https.sh
```

`verify-https.sh` needs `pencil2-staging-server` already running. It binds Caddy to `127.0.0.1` only, uses `Caddyfile.staging` (`tls internal`), and calls `curl --resolve` so the staging hostname is not looked up in DNS. Details are in [README.md](README.md) section 8.
