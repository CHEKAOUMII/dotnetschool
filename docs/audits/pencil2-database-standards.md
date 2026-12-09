# Pencil2 database standards

## Academic data

Use the annual student or teacher identity when recording a school-year event. Link each scoped child to its actual owner. Check the original and destination years on changes of ownership. Allow a nullable relationship when an imported transfer can legitimately precede reconciliation. Use restrictive foreign keys for retained academic records. A soft delete updates a timestamp, so each service must decide how its active dependants and historical documents behave.

Store primary marks and calculated averages on a native 0–10 scale. Collegial and qualifying secondary marks use 0–20. Zero is a recorded mark. A justified absence carries a null mark. A blank carries neither a mark nor an absence. Validate these rules during entry, correction, import and undo. Preserve the data and scale recorded at issuance for reprints.

Use snake_case for new SQL identifiers. Give SQLite-generated identities an integer primary key and encode business uniqueness separately. Preserve scoped partial unique indexes for active records and permanent reservations for issued numbers. Specify the treatment of case, whitespace, nulls and deleted rows for each new business key.

## Connections and privacy

Open school databases through the SQLCipher connection factory. Use foreign keys on every application connection, WAL for file-backed writing, NORMAL synchronous mode, a busy timeout and in-memory temporary storage. Bind data as parameters. Redact student and staff identifiers in audit payloads and log aggregate counts for diagnostics. Keep the encrypted backup and its wrapped key together under the school's access controls.

## Schema changes and release verification

1. Record the expected EF migration and inspect the deployed schema. Count potential duplicates, invalid values, missing parents and unknown schema objects before tightening a constraint.
2. Create a timestamped encrypted backup. Verify its hash, unlock it independently and check its integrity. Rehearse using a separate copy.
3. Ship changes as ordered EF migrations with an Up path and rollback instructions. Copy columns explicitly, preserve primary keys and sequence high-water marks, and keep data changes and migration history in one transaction wherever SQLite supports it.
4. Compare retained data, including issued documents, before and after migration. Run `PRAGMA integrity_check` and `PRAGMA foreign_key_check`, test rejected writes and verify retry and rollback on the copy.
5. Record representative query plans, row counts and timings before changing an index. Exercise reads during writes on an encrypted file. Keep planner maintenance in an approved maintenance window.
6. Deploy a matching application build. If new records have been entered, assess them before restoring an older backup. A restore replaces the entire database state recorded after the backup.
