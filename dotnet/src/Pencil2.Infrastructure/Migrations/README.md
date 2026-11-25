# Migrations

## Overview

Entity Framework Core SQLite database migrations, schema snapshots, and design-time DbContext factory (`Pencil2.Infrastructure.Migrations`).

Per the plan, the baseline migration `0001_Baseline` was created after encryption design and core module entities landed, establishing the schema complete on the encrypted SQLite database.

### Creating migrations (design-time tooling)

```powershell
cd dotnet/src/Pencil2.Infrastructure
dotnet ef migrations add <MigrationName> --startup-project ../Pencil2.App
```

The design-time factory (`Pencil2DesignTimeDbContextFactory`) uses a plaintext dev database; encryption is a runtime connection concern, not a schema concern.

### Required Infrastructure packages

- `Microsoft.EntityFrameworkCore.Sqlite` (v10 line, matches net10.0)
- `Microsoft.EntityFrameworkCore.Design` (migrations tooling)
- `Microsoft.Data.Sqlite` (comes transitively; used directly by backup/encryption)
- `SQLitePCLRaw.bundle_e_sqlcipher` (SQLCipher encryption provider)
- `System.Security.Cryptography.ProtectedData` (DPAPI key slot, Windows-only)

### Resetting a development database (D1 — baseline replacement)

The baseline has been regenerated during development; current migration id is `20261021034657_0001_Baseline` followed by incremental migrations up to `_0027_ResultsManagementPages`. Databases created from obsolete dev baselines should be recreated:

1. Close Pencil2 (check Task Manager for leftover `Pencil2.App.exe`).
2. Optional but recommended: back up `%LocalAppData%\Pencil2`.
3. Delete the encrypted database and its key file:
   - `%LocalAppData%\Pencil2\pencil2.db`
   - `%LocalAppData%\Pencil2\pencil2.db-wal` (if present)
   - `%LocalAppData%\Pencil2\pencil2.db-shm` (if present)
   - `%LocalAppData%\Pencil2\keys.json` (and `keys.json.bak`, `keys.json.tmp`)
4. Start the app and complete first-run setup.

## Interface

- `[Pencil2DesignTimeDbContextFactory.cs:Pencil2DesignTimeDbContextFactory]` — `public sealed class Pencil2DesignTimeDbContextFactory : IDesignTimeDbContextFactory<Pencil2DbContext>` (`CreateDbContext(string[])`).
- `[Pencil2DbContextModelSnapshot.cs:Pencil2DbContextModelSnapshot]` — `partial class Pencil2DbContextModelSnapshot : ModelSnapshot` (auto-generated EF Core schema snapshot).
- `[20261021034657_0001_Baseline.cs:_0001_Baseline]` — Baseline migration creating core tables and indexes.
- `[20261021214653_SoftDeleteUniqueIndexes.cs:SoftDeleteUniqueIndexes]` — Partial unique index hardening on `deleted_at IS NULL`.
- `[20261025012000_0003_TeachersStaff.cs:_0003_TeachersStaff]` — Teacher and staff schema additions.
- `[20261025125223_0004_Inspectors.cs:_0004_Inspectors]` — Inspector entities and assignments.
- `[20261025130854_0005_StaffOperations.cs:_0005_StaffOperations]` — Attendance, compensation, and correspondence letters.
- `[20261025131018_0006_TimetableData.cs:_0006_TimetableData]` — Timetable periods and cells.
- `[20261025131159_0007_PerformanceInputs.cs:_0007_PerformanceInputs]` — Performance evaluation entries and observations.
- `[20261025204804_0008_AssignmentReview.cs:_0008_AssignmentReview]` — Assignment review status and comments.
- `[20261025205958_0009_GradeTeacherResolution.cs:_0009_GradeTeacherResolution]` — Grade teacher resolution bindings.
- `[20261025230951_0010_GradeAssessments.cs:_0010_GradeAssessments]` — Grade assessment columns and subject code natural keys.
- `[20261026235221_0011_TimetableDataCycle.cs:_0011_TimetableDataCycle]` — Timetable cycle column integration.
- `[20261027120000_0012_AbsenceDaysAndClassSessionStatus.cs:_0012_AbsenceDaysAndClassSessionStatus]` — Normalized daily absences and class session tracking, exposing `BackfillAbsenceDaysSql`.
- `[20261028000000_0013_SchoolYears.cs:_0013_SchoolYears]` — Academic school year calendar rows and states.
- `[20261030224635_0014_StudentProfile.cs:_0014_StudentProfile]` — Student profile, parents, and extended metadata.
- `[20261101000000_0015_ConcurrencyTokens.cs:_0015_ConcurrencyTokens]` — Concurrency token definitions across mutable entities.
- `[20261101010000_0016_AbsenceCycleBackfill.cs:_0016_AbsenceCycleBackfill]` — Absence record cycle backfills.
- `[20261101020000_0017_GradesAuditAndLegacyUniqueness.cs:_0017_GradesAuditAndLegacyUniqueness]` — Grade audit columns and legacy uniqueness constraints.
- `[20261101030000_0018_SchoolHolidays.cs:_0018_SchoolHolidays]` — School holiday definitions and calendars.
- `[20261102000000_0019_TimetableRevisionAndConcurrency.cs:_0019_TimetableRevisionAndConcurrency]` — Timetable revision versioning and concurrency controls.
- `[20261104090000_0020_ImportBatches.cs:_0020_ImportBatches]` — Import batch tracking and provenance history.
- `[20261104120000_0021_FetSectionMappings.cs:_0021_FetSectionMappings]` — FET section mapping persistent entities.
- `[20261105101510_0022_RuleCyclePolicies.cs:_0022_RuleCyclePolicies]` — Stage rule cycle policy tables.
- `[20261105120000_0023_CalculationIssuances.cs:_0023_CalculationIssuances]` — Durable academic calculation issuance audit tables.
- `[20261115174147_0024_TeacherProfileDetails.cs:_0024_TeacherProfileDetails]` — Annual teacher personal-form aggregate, ordered qualifications, and service-history tables.
- `[20261116223000_0025_SchemaDriftAndUniqueIndexes.cs:_0025_SchemaDriftAndUniqueIndexes]` — Transactional grade timestamp sentinel backfill, subject-catalog and custom index/trigger refusal preflights, account-preserving case-insensitive `users.name` deduplication (preferring enabled credentialed `admin` accounts), null-scope `teacher_teaching_assignments` and `semester IS NULL` `grades` deduplication (retaining `grade_import_changes.grade_id` so undo reports conflicts on evicted grades), and NULL-safe / `COLLATE NOCASE` unique indexes (`ix_teacher_teaching_assignments_unique_scope`, `IX_users_name`, `ix_grades_identity_null_semester_active`, `ix_grades_legacy_null_semester_active`).
- `[20261116223500_0026_CompositeAnnualForeignKeys.cs:_0026_CompositeAnnualForeignKeys]` — Transactional cleanup and parent-then-child rebuilds with subject-catalog and custom index/trigger refusal preflights, same-year attendance owner/cycle recovery, `sqlite_sequence` high-water preservation, single `(id, school_year)` annual composite foreign keys, catalog/operational foreign keys (`ON DELETE RESTRICT`), `NOT NULL` grade timestamps, `users.name` `COLLATE NOCASE`, `CK_teacher_qualifications_kind`, and an atomic schema-only `Down` using explicit column lists.
- `[20261120193854_0027_ResultsManagementPages.cs:_0027_ResultsManagementPages]` — Results management tables (`class_council_decisions`, `exam_paper_receipts`, `exam_paper_receipt_events`, `student_orientation`); downgrading through `0027` drops these four tables (use the encrypted pre-migration backup to recover their data).

## Supported upgrade sources

The revised `0025` and `0026` migrations have new IDs ending in `Revised`. The `0027` migration ID is unchanged. An earlier local verification build contains both superseded IDs below, and local backup manifests confirm that the earlier `0026` was applied. Deployment and database histories at schools remain unverified.

On a backup copy, check for either superseded ID before upgrading:

```sql
SELECT MigrationId FROM __EFMigrationsHistory
WHERE MigrationId IN (
    '20261116223000_0025_SchemaDriftAndUniqueIndexes',
    '20261116223500_0026_CompositeAnnualForeignKeys'
);
```

If the query returns a row, keep a copy of the affected database and preserve any entries made since the last pre-`0025` backup. Restore that backup to a separate destination and upgrade the restored copy, or use a database-specific forward repair validated against a copy. Updating migration history cannot recover renamed accounts, deleted records, or identifiers already reused by the earlier migrations.

## Invariants

- `[20261021034657_0001_Baseline.cs:_0001_Baseline.Up]` — Enforces database-level SQLite `CHECK` constraints across baseline lookup and rule tables (`is_active IN (0, 1)`, `source IN ('official','custom')`, `coefficient BETWEEN 1 AND 20`, `exam_count BETWEEN 1 AND 12`, `exam_weight_bps + activity_weight_bps = 10000`, `level_code <> '*'`, `stream_code <> '*'`, `status IN ('draft','active','closed')`).
- `[20261021214653_SoftDeleteUniqueIndexes.cs:SoftDeleteUniqueIndexes.Up]` — Enforces logical uniqueness for soft-deletable tables via partial unique indexes (`WHERE deleted_at IS NULL`).
- `[20261116223000_0025_SchemaDriftAndUniqueIndexes.cs:_0025_SchemaDriftAndUniqueIndexes.Up]` — Executes transactionally; refuses missing `education_subjects` references and unexpected custom indexes/triggers before mutating data; preserves usable credentialed accounts during `users.name` deduplication; logs redacted partial `audit_log` provenance without exposing `.IsAuditRedacted()` fields (full pre-upgrade records live in the encrypted pre-migration backup); enforces `IFNULL(col, char(0))` uniqueness on `teacher_teaching_assignments` via `ix_teacher_teaching_assignments_unique_scope` and disjoint `semester IS NULL` / `semester IS NOT NULL` uniqueness on `grades`.
- `[20261116223500_0026_CompositeAnnualForeignKeys.cs:_0026_CompositeAnnualForeignKeys.Up]` — Disables foreign key enforcement before the transaction. Runs subject-catalog and custom index/trigger refusal preflights (allowing post-rebuild objects on retry), recovers same-year attendance owners/cycles, cleans data, captures and restores `sqlite_sequence` high-water marks, rebuilds parents then children, restores indexes, and checks foreign keys in one transaction. Re-enables enforcement after commit. The rebuild can replay if commit succeeds before the history write and no EF migration lock remains.
- `[20261116223500_0026_CompositeAnnualForeignKeys.cs:_0026_CompositeAnnualForeignKeys.Down]` — Executes schema-only downgrade (custom-object refusal preflight, staging, explicit-column copies, swaps, `0025` index recreation, `sqlite_sequence` high-water restoration, and `PRAGMA foreign_key_check`) in one transaction with foreign-key toggles outside it; retains post-hygiene data (use the encrypted pre-migration backup for full data recovery).
- `[../Data/SqliteMigrationRunner.cs:SqliteMigrationRunner.MigrateAsync]` — Application startup stops promptly on an occupied or unreadable EF migration lock. `MigrateAsync` and explicit-target `MigrateToAsync` reject active outer transactions and verify `PRAGMA foreign_keys = 1` on the same connection during cleanup. A connection whose enforcement cannot be restored is discarded. Manual or design-time `dotnet ef` invocations bypass the runner and the startup backup. Run them on a backed-up copy and discard the connection after any failure.
- `[Pencil2DesignTimeDbContextFactory.cs:Pencil2DesignTimeDbContextFactory.CreateDbContext]` — Targets plaintext SQLite (`Data Source=pencil2-design-time.db`) using `TimeProvider.System` and `SystemCurrentUser.Instance` strictly for design-time schema generation.
- **Raw DDL verification boundary**: `ModelMigrationParityTests` (`HasPendingModelChanges() == false`) and `EnsureCreated` only verify EF model metadata; tests asserting raw SQL DDL (such as `ix_teacher_teaching_assignments_unique_scope`) must run `MigrateAsync` against SQLite.

## Side Effects

- `[20261021034657_0001_Baseline.cs:_0001_Baseline.Up]` through `[20261120193854_0027_ResultsManagementPages.cs:_0027_ResultsManagementPages.Up]` — Executes DDL (`CREATE TABLE`, `CREATE INDEX`, `ALTER TABLE`, `DROP TABLE`) and backfill/hygiene SQL scripts on the target SQLite database via `MigrationBuilder`.

## Diagnose a preflight failure

An occupied `__EFMigrationsLock` may belong to another migration or remain after an interruption. Stop competing app and migration processes, then inspect the lock on a backed-up copy. The lock row can be cleared on the copy after confirming no migration is working on it. Retry the upgrade there and verify the migration history before using the result.

Run these read-only queries on the backed-up database copy. The subject guard names the affected tables. This query returns the counts for those tables without student details, subject codes, or filenames.

```sql
SELECT 'grade_import_batches' AS table_name, COUNT(*) AS unresolved_rows
FROM grade_import_batches AS batch
WHERE NOT EXISTS (
    SELECT 1 FROM education_subjects AS subject WHERE subject.subject_code = batch.subject_code
)
UNION ALL
SELECT 'grades', COUNT(*)
FROM grades AS grade
WHERE grade.subject_code IS NOT NULL
  AND NOT EXISTS (
    SELECT 1 FROM education_subjects AS subject WHERE subject.subject_code = grade.subject_code
  );
```

For a schema-object refusal, use the table from the error in this query. Compare explicit indexes with the owning migration's allowlist. Every listed trigger needs review before retrying the affected migration.

```sql
SELECT tbl_name, type, name, sql
FROM main.sqlite_schema
WHERE tbl_name = '<table from the error>' COLLATE NOCASE
  AND type IN ('index', 'trigger')
  AND sql IS NOT NULL
ORDER BY type, name;
```

## Verification

The revised migrations passed 58 focused Infrastructure tests and 10 Startup tests in Release. The selection covers alias recovery, attendance invalid-cycle collision recovery, supported password hashes, custom index refusal, migration history, retries, deferral of backup rotation, and encrypted backup and restore.

- Focused infrastructure suite: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --filter 'FullyQualifiedName~SchemaIntegrityConstraintTests|FullyQualifiedName~SchemaMigrationRecoveryTests|FullyQualifiedName~ModelMigrationParityTests|FullyQualifiedName~ResultsManagementMigrationUpgradeTests|FullyQualifiedName~AbsenceCycleImportTests|FullyQualifiedName~LegacyEdgeCaseImportTests|FullyQualifiedName~ReviewRegressionTests|FullyQualifiedName~PreMigrationBackup|FullyQualifiedName~SqliteMigrationRuntimeRecoveryRegressionTests|FullyQualifiedName~BackupRetentionTests'`
- Focused startup suite: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --filter 'FullyQualifiedName~PreMigrationBackup|FullyQualifiedName~StartupMigrationLockRegressionTests'`
- Full solution suite: `dotnet test dotnet/Pencil2.sln -c Release`
