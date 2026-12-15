# Pencil2 PostgreSQL Deployment & Operations Runbook

Deployment scaffold for **Pencil2** targeting **Ubuntu Server in Oracle Cloud Infrastructure `af-casablanca-1` (Casablanca, Morocco)**, portable unchanged to an **on-premises school LAN Ubuntu host**.

> [!CAUTION]
> **Staging Data Policy:** Use **synthetic data only** in staging environments throughout Phases 0–3 until the Phase 4 production cutover. Never load real Massar student/teacher PII into non-production databases or unencrypted dumps.

---

## 1. Architecture Overview

See the [Arabic technical monitoring guide](monitoring.ar.md) for the separate operator login, read-only evidence, and independent outage monitor. Monitoring is optional for school operations.

| Component | Container | Network(s) | Purpose |
| :--- | :--- | :--- | :--- |
| PostgreSQL 19 (`postgres:19.0-alpine`) | `pencil2-postgres` | `pencil2_internal` (`internal: true`) | Primary database initialized with `--locale=C --encoding=UTF8` (`LC_COLLATE=C` for deterministic roster ordering) |
| Caddy 2 (`caddy:2-alpine`, digest-pinned) | `pencil2-proxy` | `pencil2_edge` | TLS termination (`{$PENCIL2_DOMAIN}`), security headers, 51 MiB for `POST /api/v1/imports/stage`, 30 MB elsewhere |
| Pencil2 Server (`profiles: ["app"]`) | `pencil2-server` | `pencil2_internal`, `pencil2_edge` | Phase 2+ ASP.NET Core backend (`ASPNETCORE_ENVIRONMENT=Production`) |

### PostgreSQL version scope

On 2026-12-09, the owner approved switching production PostgreSQL from 17 to 19 in [ADR-0003](../../docs/adr/0003-postgresql-and-central-server.md).

| Surface | Image | Volume and Mount | Scope |
| :--- | :--- | :--- | :--- |
| `docker-compose.yml` and [ADR-0003](../../docs/adr/0003-postgresql-and-central-server.md) | `postgres:19.0-alpine@sha256:5486…08baa` | `pencil2_pg19_data` -> `/var/lib/postgresql` | Production target (approved 2026-12-09). Any earlier PostgreSQL 17 volume (`pencil2_pgdata`) remains separate if it exists and requires a separate approved upgrade/restore procedure. |
| `docker-compose.staging.yml` and `scripts/verify-staging.sh` | `postgres:19.0-alpine@sha256:5486…08baa` | `pencil2_staging_pg19_data` -> `/var/lib/postgresql` | Synthetic staging only. The script rejects any other major version. |
| Phase 4 cutover | `postgres:19.0-alpine@sha256:5486…08baa` | — | Requires isolated dry runs on PostgreSQL 19 and explicit Go/No-Go sign-off after practical acceptance with both offices. |

The PostgreSQL, Caddy, ASP.NET, and staging .NET Runtime index digests in the
deployment files were checked directly against their registries on 2026-12-10.
Each external index includes verified Linux `amd64` and `arm64/v8` manifests;
the inspected PostgreSQL and Caddy entrypoints/default commands match these
Compose files. `PENCIL2_SERVER_IMAGE` is deliberately not prefilled because
the repository cannot provide a fabricated digest for a locally built
Pencil2 image. Production setup is blocked until the build pipeline supplies
a real reviewed `name@sha256:...` value.

The image stores PostgreSQL 19 data under `/var/lib/postgresql/19/docker` within the mounted volume. [Official PostgreSQL image documentation](https://hub.docker.com/_/postgres/#pgdata)

### Why Port `5432` Stays Unpublished

Docker publishes container `ports:` by inserting rules directly into `iptables` (`DOCKER` / `PREROUTING` chains), which **bypasses `ufw`**. Publishing `5432:5432` would expose PostgreSQL directly to the host's public network interface even when `ufw` denies `5432`.

Therefore, `docker-compose.yml` has **no `ports:` block** on `postgres` and attaches `postgres` exclusively to `pencil2_internal` (`internal: true`). Only containers attached to `pencil2_internal` (i.e., `pencil2-server` in Phase 2+) can reach `postgres:5432`.

---

## 2. Ubuntu Host Hardening (OCI `af-casablanca-1` & School LAN)

Apply before starting the stack:

1. **SSH Key-Only Access:**
   - In `/etc/ssh/sshd_config` (or `/etc/ssh/sshd_config.d/99-hardening.conf`):
     ```text
     PasswordAuthentication no
     PermitRootLogin no
     KbdInteractiveAuthentication no
     ```
   - Reload SSH (`sudo systemctl reload ssh`).
2. **Host Firewall (`ufw`) + OCI VCN Security Lists:**
   - Restrict SSH on TCP `22` to admin IPs or OCI Bastion.
   - For public HTTPS, allow TCP `443`. Allow TCP `80` if required for ACME HTTP-01 or HTTPS redirects.
   - For WireGuard, allow the tunnel's UDP listen port in the host firewall and the OCI security rules for this instance. Restrict the source to the office egress ranges when they are stable. Keep TCP `443` on the tunnel address and leave it closed on public ingress.
   - **Never** open port `5432` in OCI Security Lists, Network Security Groups, or `ufw`.
   ```bash
   sudo ufw default deny incoming
   sudo ufw default allow outgoing
   sudo ufw allow 22/tcp
   # Public HTTPS only:
   # sudo ufw allow 443/tcp
   # Optional for Let's Encrypt HTTP-01 challenge / HTTP->HTTPS redirect:
   # sudo ufw allow 80/tcp
   sudo ufw enable
   ```
3. **Install Dependencies:** Docker Engine + Compose plugin, `age`, and `oci` CLI (if syncing to OCI `af-casablanca-1` Object Storage) or `rsync` (if syncing to the school LAN mirror).
4. **Least-Privilege Application Role (Enforced Automatically on Init):**
   - On initial bootstrap, `initdb/01-create-app-role.sh` creates `POSTGRES_APP_USER` as a dedicated **non-superuser** (`NOSUPERUSER NOCREATEDB NOCREATEROLE`) granted only `CONNECT`, `USAGE`, and table/sequence DML on `POSTGRES_DB`.
   - `pencil2-server` connects exclusively as `POSTGRES_APP_USER` using structured `Database__*` environment variables (safe for passwords containing semicolons), keeping `POSTGRES_USER` strictly for bootstrap, schema migrations, backups, and restores.
5. **Apply Role Hardening to an Existing Volume:** Fresh volumes receive the role settings from `initdb/01-create-app-role.sh`. Existing volumes do not rerun `/docker-entrypoint-initdb.d`; run the idempotent procedure during a maintenance window:
   ```bash
   chmod 700 scripts/harden-postgresql.sh
   ./scripts/harden-postgresql.sh
   ```
   It revokes database/schema `PUBLIC` privileges, grants only the application DML set, caps application connections, and sets owner-specific default privileges for future migrations. Compose also enables connection/disconnection logging for both fresh and existing clusters.

---

## 3. Initial Bring-Up

```bash
cd deploy/postgresql
cp .env.example .env
chmod 600 .env
# Fill the production values described below before preflight.
chmod 700 scripts/verify-production-config.sh
./scripts/verify-production-config.sh

# Phase 0/1 (Database only):
docker compose up -d postgres

# Phase 2+ (Database + Caddy + Pencil2 Server):
docker compose --profile app up -d
```

`PENCIL2_SERVER_IMAGE` must be a real digest-pinned image produced by the
approved build pipeline. A tag-only image is a rollout blocker. The Compose
stack is read-only by default, drops all Linux capabilities, then restores
only those required by each verified entrypoint (`CHOWN/DAC_OVERRIDE/FOWNER/
SETGID/SETUID` for the PostgreSQL init entrypoint and `NET_BIND_SERVICE` for
Caddy). The PostgreSQL port remains unpublished and the Caddy-to-PostgreSQL
network boundary remains unchanged from ADR-0003.

Set `PENCIL2_TRUSTED_PROXY_NETWORKS` to the CIDR of the dedicated `pencil2_edge`
bridge. For an existing deployment, read it from `docker network inspect
pencil2_edge`. For a new deployment, create the Compose resources with `docker
compose --profile app create`, inspect the bridge, and complete `.env` before
starting the application. Recheck the CIDR if the bridge is recreated. Generate
`PENCIL2_CORRECTION_SIGNING_KEY` with `openssl rand -base64 32` and record it in
the mode-0600 `.env` so correction tokens keep a stable signing key after a restart.
The production preflight uses Python 3 to validate the CIDR format.

The server keeps staged uploads in `pencil2_staged_uploads`, with a separate
volume in staging. Finish or cancel in-flight imports before moving a running
deployment to the new volume. The proxy's 51 MiB staged-upload limit includes
1 MiB of multipart overhead above the application's 50 MiB file limit.

The desktop candidate version is `0.3.0` in `dotnet/Directory.Build.props`.
Daily `appsettings.json` stays single-school. Multi-school settings in Compose
are opt-in and default off; staging forces them off. Distribution and rollback
of the client, without deleting the multi-school storage volume, are described
in [client-candidate-0.3.0.ar.md](client-candidate-0.3.0.ar.md).
`scripts/verify-production-config.sh` keeps the single-school preflight and
calls `scripts/verify-multischool-release-config.py` only when
`MULTISCHOOL_ENABLED=true`. That check does not contact a database and does
not print secrets.

For a **public IP** without a DNS name, set `PENCIL2_DOMAIN` to the reserved IP with no scheme or port and set `PENCIL2_CADDY_TLS_MODE=public_ip`. Use `https://<public-ip>/` as the WPF server URL. Caddy requests and renews the IP certificate using the ACME `shortlived` profile. Preserve the Caddy data volume and allow TCP 443 from the clients and the certificate authority. Before switching clients, check the URL from outside the host with certificate verification enabled. If issuance fails, check Caddy's logs and the OCI ingress rules. [Let's Encrypt IP certificates](https://letsencrypt.org/2026/01/15/6day-and-ip-general-availability)

For **HTTPS over WireGuard**, set `PENCIL2_WIREGUARD_IP` in `.env` to the server's tunnel IPv4 address. Bring up the WireGuard interface before starting Compose with both files.

```bash
docker compose -f docker-compose.yml -f docker-compose.wireguard.yml --profile app up -d
```

The override publishes TCP 443 on the tunnel address and selects Caddy's internal certificate issuer. Export the public Caddy root certificate from `/data/caddy/pki/authorities/local/root.crt` in the Caddy container. Confirm its SHA-256 fingerprint through a trusted channel before installing it in the Windows trust store on each participating workstation. Set the WPF server URL to `https://<server-wireguard-ip>/` and verify HTTPS from both workstations before cutover. Keep the Caddy data volume. Caddy reuses its stored leaf key during certificate renewal so deployed SPKI pins stay valid. Distribute the next pin before rotating that key. [Caddy TLS settings](https://caddyserver.com/docs/caddyfile/directives/tls)

For an **on-premises school LAN Ubuntu host** without public DNS:
1. Set `PENCIL2_DOMAIN` in `.env` to the LAN hostname (e.g., `pencil2.school.lan`).
2. Set `PENCIL2_CADDY_TLS_MODE=private_ip` to select the internal issuer.

---

## 4. `age` Encryption Key Escrow (CRITICAL)

Backups are encrypted using [`age`](https://github.com/FiloSottile/age) with asymmetric public-key encryption:

- **On a trusted offline admin workstation**, generate the keypair once:
  ```bash
  age-keygen -o age.key
  ```
- Place **only the public key** (`age1...`) in `.env` as `AGE_RECIPIENT`.
- **NEVER store `age.key` (the private key) permanently on the production database server.**
- Keep `AGE_IDENTITY_FILE` out of the production `.env`. Supply it only as a
  caller-owned environment variable during an isolated restore drill.
- **Offline Escrow:** Losing `age.key` means **every encrypted backup is permanently unrecoverable**. Store copies of `age.key` in at least two independent offline locations (e.g., an encrypted hardware USB drive in the school director's safe and a sealed paper backup / institutional password vault).

---

## 5. Backups, Retention & Restore Verification

Make scripts executable on Linux:
```bash
chmod 700 scripts/backup.sh scripts/verify-restore.sh scripts/harden-postgresql.sh
```

- **Daily Backup (`scripts/backup.sh`):**
  - Streams `pg_dump -Fc` directly into `age -r "$AGE_RECIPIENT"` (`umask 077`, `mktemp` + `trap` cleanup — unencrypted dumps never touch disk).
  - Writes a `.sha256` manifest and verifies it.
  - Syncs encrypted archives via `MOROCCO_SYNC_MODE`:
    - `oci`: uploads to OCI Object Storage **strictly pinned to `--region af-casablanca-1`**.
    - `lan_mirror`: `rsync` over SSH/WireGuard to the school's on-premises LAN mirror.
    - **NEVER sync backups to cloud regions outside Morocco** (Law 09-08 / CNDP residency).
  - Production rejects `none`. It also re-downloads/re-copies both encrypted
    files from the selected target, compares the manifest, and verifies the
    SHA-256 before rotating old local copies. Any upload, readback, or checksum
    error makes the backup command fail.
- **Restore Verification (`scripts/verify-restore.sh`):**
  - Supply `AGE_IDENTITY_FILE` transiently during a scheduled verification drill (or run on an isolated verification host):
    ```bash
    AGE_IDENTITY_FILE=/path/to/escrowed/age.key ./scripts/verify-restore.sh
    ```
  - Requires the `.sha256` file, verifies the exact archive digest, decrypts
    the latest (or specified) `.dump.age` into a disposable database, runs
    `SELECT 1`, checks `MIN_TABLES`, and checks every
    `RESTORE_ROW_MINIMUMS=table:minimum,...` entry for table presence and row
    floor. It drops the disposable database on exit and exits `0` (`PASS`) or
    non-zero (`FAIL`). Review the row floors whenever the expected production
    inventory changes.

### Daily systemd templates (installation is an operator action)

`systemd/pencil2-backup.service` and `pencil2-backup.timer` provide a
fail-closed 02:15 UTC daily schedule with persistence and jitter. They assume
this checkout is installed at `/opt/pencil2/production` and the backup
directory is `/var/backups/pencil2`. Before enabling the timer, install the
production deployment files and backup directory under root ownership and remove
group and other write access. Keep `.env` at mode `0600` and `scripts/backup.sh`
executable. The service checks ownership, permissions, and symlinks on its input
paths before running the privileged backup. Provision the OCI identity or the
SSH key and verified mirror host key for the account running the service.

```bash
sudo install -o root -g root -m 0644 systemd/pencil2-backup.service /etc/systemd/system/
sudo install -o root -g root -m 0644 systemd/pencil2-backup.timer /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now pencil2-backup.timer
sudo systemctl start pencil2-backup.service
sudo journalctl -u pencil2-backup.service
```

Do not place `age.key` in production for the timer: backup uses the public
recipient only. Run `verify-restore.sh` on an isolated host with the private
key mounted transiently, and remove that host access/key material when the
drill completes.

For the recovery drill's local inventory, run this on the backup host from the
deployment directory as an operator with read access to the backup directory.

```bash
sudo bash scripts/check-backup.sh --database pencil2
```

Supply the deployed database name and use `--backup-dir` if it differs from
`/var/backups/pencil2`. The check reports timer state and next run, the service
result, and the newest local archive's age and SHA-256 match. The default local
age limit is 25 hours to allow for daily timer jitter. Set `--max-age-hours` to
override it. Exit codes are `0` for a local pass, `1` for a failed check, and `2`
for unavailable evidence or invalid usage. The check reads no deployment secrets.
A local pass cannot prove a recent offsite copy or a successful restore.

---

## 6. RPO Trade-offs: `pg_dump` (24h) vs. WAL Archiving (Minute-Level)

| Strategy | RPO | Complexity | When to Use |
| :--- | :--- | :--- | :--- |
| Daily `pg_dump -Fc` + `age` (`backup.sh`) | **About 24 hours** | Daily systemd timer and container | Phase 0–4 rollout and typical daily school administration |
| `pgBackRest` / `wal-g` continuous WAL archiving | **1–5 minutes** | Moderate (archive_command + stanza repo) | High-write exam/enrollment periods when <24h data loss is unacceptable |

When ready for minute-level RPO, add `pgBackRest` with `archive_mode=on` pushing encrypted WAL segments (`cipher-type=aes-256-cbc`) to the same OCI `af-casablanca-1` bucket or on-premises school LAN repository.

---

## 7. OCI Always Free Precautions & Outage Runbook

See the [Arabic office connectivity check and standby onboarding guide](standby-onboarding.ar.md)
for the planned second cloud host and school LAN host. Both are pending provisioning.
The [PowerShell 7 probe](Test-NibrasAvailability.ps1) reads the existing HTTPS
endpoints without changing routing. It cannot authorize a promotion.

Oracle Cloud Always Free resources carry operational risks (idle compute reclamation policies, unexpected host reboots, or tenancy suspension). Mitigations:

1. **Daily Encrypted School Mirror:** Configure `MOROCCO_SYNC_MODE=lan_mirror` (or run a daily `rsync` pull from the school LAN server) so an encrypted copy of every backup always exists physically on campus inside Morocco.
2. **Active Monitoring:** Poll the HTTPS endpoint externally and alert if `backup.sh` or `verify-restore.sh` fails or if local disk usage exceeds 80%.

### Outage / Emergency Cutover to School LAN Ubuntu Host

If the OCI `af-casablanca-1` instance becomes unavailable:

1. Provision/prepare the on-premises Ubuntu host (Docker + Compose + `age` + `ufw` allowing `22`/`443`).
2. Copy `deploy/postgresql/` to the LAN host and configure `.env` with the LAN `PENCIL2_DOMAIN` and `PENCIL2_CADDY_TLS_MODE=private_ip`.
3. Start PostgreSQL on the replacement host with a fresh data volume and wait for it to be healthy. Keep Pencil2 Server stopped during the restore.
   ```bash
   docker compose up -d --wait postgres
   ```
4. Retrieve the latest `.dump.age` (and `.sha256`) from the school mirror and retrieve `age.key` from offline escrow.
5. From `deploy/postgresql` on the replacement host, set the archive and key paths in the command below. Restore only into the freshly initialized database. `--clean --if-exists` replaces the objects in the archive, including the operational tables created during initialization. [PostgreSQL 19 `pg_restore` reference](https://www.postgresql.org/docs/19/app-pgrestore.html)
   ```bash
   (
     set -euo pipefail
     set -a
     source ./.env
     set +a
     RESTORE_ARCHIVE="/path/to/selected.dump.age"
     (
       cd "$(dirname "$RESTORE_ARCHIVE")"
       sha256sum -c "$(basename "$RESTORE_ARCHIVE").sha256"
     )
     export PGPASSWORD="$POSTGRES_PASSWORD"
     age -d -i /path/to/age.key "$RESTORE_ARCHIVE" \
       | docker compose exec -e PGPASSWORD -T postgres pg_restore -U "$POSTGRES_USER" -d "$POSTGRES_DB" \
           --format=custom --clean --if-exists --single-transaction --no-owner --no-privileges
   )
   ```
6. Remove the temporary `age.key` from the server when the restore ends. After a successful restore, run `bash scripts/harden-postgresql.sh` to reapply the application grants, then start the full application stack (`docker compose --profile app up -d`) and verify it before updating school LAN DNS. If restore or role hardening fails, keep the application stopped until the failure is resolved.

---

## 8. Synthetic Staging Verification

Phase 2 staging is synthetic data only. `docker-compose.staging.yml` keeps PostgreSQL 19 on the internal network (no published `5432`), publishes the API on loopback `127.0.0.1:18080`, and keeps Caddy behind the `edge` profile. The edge bind is `127.0.0.1:$PENCIL2_HTTPS_PORT` (default `18443`) and the mounted file is `Caddyfile.staging` (`tls internal`). Production `Caddyfile` and `docker-compose.yml` are not edited for this drill (both production and staging target `postgres:19.0-alpine`, using separate volumes `pencil2_pg19_data` and `pencil2_staging_pg19_data` mounted at `/var/lib/postgresql`).

From an Ubuntu host with Docker Engine, the Compose plugin, and the .NET 10 SDK:

```bash
cd deploy/postgresql
cp .env.staging.example .env.staging
chmod 600 .env.staging
bash scripts/verify-staging.sh
```

The script:

1. Starts `postgres:19.0-alpine` on the dedicated staging volume (`pencil2_staging_pg19_data` mounted at `/var/lib/postgresql`) and checks version 19, `LC_COLLATE=C`, an unpublished `5432`, and a non-superuser `POSTGRES_APP_USER`. This stays isolated from the production volume (`pencil2_pg19_data`) and any earlier PostgreSQL 17 volume (`pencil2_pgdata`).
2. Applies `0001_PostgreSqlBaseline` with `Pencil2.StagingVerify apply-schema`.
3. Builds a plaintext SQLite fixture containing one synthetic collegial cycle (no personal data).
4. Runs `Pencil2.Migrator dry-run` twice on that fixture and requires both summaries to match, with 100% reconciliation, zero synchronized sequences, and zero committed domain rows.
5. Uses `age`, `age-keygen`, and `sha256sum` to run `scripts/backup.sh` and `scripts/verify-restore.sh` with a staging key under `.staging-work/`, explicit row floors, and `MOROCCO_SYNC_MODE=none`. The only accepted local-only backup context is `STAGING_SYNTHETIC_ONLY=1`.
6. Publishes `Pencil2.Server` and checks `GET /healthz` and `GET /readyz` for `"status":"ok"` and provider `PostgreSql`.

`--fresh` recreates the staging volume. `--skip-api` and `--skip-backup` omit those drills. `--https` runs the Caddy check below after the API probe and cannot be combined with `--skip-api`. Reports land in `deploy/postgresql/.staging-work/reports/`. Stop the stack with `docker compose -p pencil2staging -f docker-compose.yml -f docker-compose.staging.yml --env-file .env.staging --profile '*' down`. Keep `.env.staging` dedicated to synthetic data.

### Synthetic HTTPS through Caddy

After `pencil2-staging-server` is running:

```bash
bash scripts/verify-https.sh
```

Or as part of the same drill: `bash scripts/verify-staging.sh --https`.

The script starts only the staging `edge` profile. It checks that `pencil2-staging-proxy` publishes `443/tcp` on `127.0.0.1` and no other host binding, that the container mounts `Caddyfile.staging`, and that the local CA file `/data/caddy/pki/authorities/local/root.crt` exists. `curl --resolve $PENCIL2_DOMAIN:$PENCIL2_HTTPS_PORT:127.0.0.1` requests `https://$PENCIL2_DOMAIN:$PENCIL2_HTTPS_PORT/healthz` with `--cacert` set to that CA. Success requires HTTP 200, `ssl_verify_result` 0, `"status":"ok"`, provider `PostgreSql`, and the `Strict-Transport-Security` and `X-Content-Type-Options: nosniff` headers from `Caddyfile.staging`. When `openssl` is on `PATH`, `openssl s_client` also verifies the certificate chain and checks that the certificate covers `PENCIL2_DOMAIN`.

The script does not edit the hosts file, DNS, or a firewall, and it stops the proxy if the publish is not loopback-only or if the Caddy log mentions `letsencrypt` or `acme-v02`. It does not start the production compose project. The report is `deploy/postgresql/.staging-work/reports/https-acceptance.txt`.

---

## 9. Phase 4 readiness

Cutover gates from ADR-0003 are an executable checklist, not a staging drill. Real school files stay out of `pencil2staging`.

```bash
bash scripts/phase4-readiness.sh
bash scripts/phase4-readiness.sh rollback-plan
```

`gate` requires a recorded PostgreSQL 19 version for the dry runs. It exits `11` when `signoff.txt` is absent, `1` on a failed check or No-Go, and `0` when the data checks pass with a valid Go sign-off. The operator procedure and evidence files are described in the [Phase 4 readiness checklist](phase4-readiness.md).

## 10. Defensive rollout items that remain operator-owned

Repository changes do not alter a live host. Before production enablement, the
operator must still complete and evidence:

- C1: verify/restrict Docker `DOCKER-USER` handling and OCI/host ingress; the
  Compose network is already internal-only for PostgreSQL.
- C2: review any human Docker-group membership and prefer a separate
  non-interactive deployment account or root-owned systemd path.
- M4: keep synthetic staging off the production host when feasible and remove
  unused acceptance/demo containers.
- Internal database TLS remains a pending design decision; the current
  protection is the internal same-host Docker network from ADR-0003.
- Fresh PostgreSQL volumes require SCRAM authentication, including on the local
  socket and loopback. Move existing volumes off `trust` in a maintenance window
  after confirming the configured roles, password hashes, and client access.
- OCI/rsync credentials, SSH host keys, the Caddy CA export, application
  signing/correction keys, forwarded-proxy trust, and the real server-image
  digest are rollout inputs, not generated deployment secrets.
