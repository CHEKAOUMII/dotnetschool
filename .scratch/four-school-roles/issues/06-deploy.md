# Deployment and recovery

Status: ready-for-human
Blocked by: 02, 03, 04, 05

Follow [ADR 0003](../../../docs/adr/0003-postgresql-and-central-server.md) and the [PostgreSQL operations guide](../../../deploy/postgresql/README.md). Keep production records, backups and restores in Morocco.

## Before the maintenance window

1. Review the [test results](05-test-suite.md). Rehearse migration and recovery on isolated PostgreSQL 19. Use synthetic data on staging.
2. Prepare matching builds of `Pencil2.Migrator`, `Pencil2.Server` and the desktop. Rebuild `dotnet/src/Pencil2.App/Pencil2.App.csproj` and verify the canonical Debug shortcut. Stage the matching version for each workstation. Retain the previous release for recovery.
3. Run the schema dry run and account preflight separately. Check the expected migration ID, all role counts, ambiguous login identifiers, access changes from retired overrides and cycle restrictions, former internal guardians and all accounts becoming Directeur. Verify a usable active Directeur. Resolve unexpected results before proceeding.

## Cutover

1. Pause writes, close desktop sessions and stop old server instances. Recheck the account preflight. Create a timestamped encrypted backup, verify its checksum, independently restore it to an isolated destination and check integrity before changing production.
2. Run `Pencil2.Migrator apply-schema` using the migration owner. Verify migration history, account counts, disabled flags, session invalidation and preservation of history. Keep normal writes paused.
3. Deploy the matching `Pencil2.Server` to https://nibras.flashhub.net/ with `Server:MinClientVersion` set to the compatible release. Activate matching desktop builds. Verify an older client is rejected and a previous session cannot be reused.
4. Sign in as Directeur and verify the directory, role labels, disabled accounts and cycle selection. Confirm restricted navigation and API permissions with approved test accounts. Reopen access only after checks pass.

## Recovery

If verification fails, keep writes paused. Preserve failure evidence and inspect migration history. For a committed merge, restore the verified backup to a fresh destination and switch back to the matching previous server and desktop releases. Invalidate restored sessions before resuming. Verify identities, access and counts. If writes resumed, preserve and reconcile subsequent changes before switching databases. Record the outcome and recovery point.
