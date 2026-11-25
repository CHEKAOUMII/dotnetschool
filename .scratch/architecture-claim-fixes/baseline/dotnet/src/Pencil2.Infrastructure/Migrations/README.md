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

The baseline has been regenerated during development; current migration id is `20261021034657_0001_Baseline` followed by incremental migrations up to `_0024_TeacherProfileDetails`. Databases created from obsolete dev baselines should be recreated:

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

## Invariants

- `[20261021034657_0001_Baseline.cs:_0001_Baseline.Up]` — Enforces database-level SQLite `CHECK` constraints across baseline lookup and rule tables (`is_active IN (0, 1)`, `source IN ('official','custom')`, `coefficient BETWEEN 1 AND 20`, `exam_count BETWEEN 1 AND 12`, `exam_weight_bps + activity_weight_bps = 10000`, `level_code <> '*'`, `stream_code <> '*'`, `status IN ('draft','active','closed')`).
- `[20261021214653_SoftDeleteUniqueIndexes.cs:SoftDeleteUniqueIndexes.Up]` — Enforces logical uniqueness for soft-deletable tables via partial unique indexes (`WHERE deleted_at IS NULL`).
- `[Pencil2DesignTimeDbContextFactory.cs:Pencil2DesignTimeDbContextFactory.CreateDbContext]` — Targets plaintext SQLite (`Data Source=pencil2-design-time.db`) using `TimeProvider.System` and `SystemCurrentUser.Instance` strictly for design-time schema generation.

## Side Effects

- `[20261021034657_0001_Baseline.cs:_0001_Baseline.Up]` / `[20261105120000_0023_CalculationIssuances.cs:_0023_CalculationIssuances.Up]` — Executes DDL (`CREATE TABLE`, `CREATE INDEX`, `ALTER TABLE`, `DROP TABLE`) and backfill SQL scripts on the target SQLite database via `MigrationBuilder`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
