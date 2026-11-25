# Database Schema Integrity and Hardening Specification

*   **Author:** muse
*   **Status:** Revised after implementation review. The [follow-up plan](../../.scratch/database-schema-integrity-hardening-followups/plan.md) records the 68 focused Release tests. The [migration README](../../dotnet/src/Pencil2.Infrastructure/Migrations/README.md#supported-upgrade-sources) defines the supported upgrade sources and recovery path for superseded migrations.
*   **Date:** 2026-11-16

--------------------------------------------------------------------------------

## Overview

Pencil2 persists school administration, academic grading, attendance, staff, and import provenance data in a local SQLCipher-encrypted SQLite database managed through Entity Framework Core (`Pencil2DbContext`, covering `54` mapped tables across pre-remediation migrations `0001_Baseline` through `0024_TeacherProfileDetails`, followed by `0025_SchemaDriftAndUniqueIndexes`, `0026_CompositeAnnualForeignKeys`, and `0027_ResultsManagementPages`). The schema evolved from the legacy Electron desktop application `gestionScholaire3` ([legacy schema](../dotnet-migration/schema.final.sql)), combining legacy-compatible tables with newer normalized lookup catalogs, stage rule sets (annual grading parameters such as coefficients, weights, and exam counts), import-attempt ledgers, calculation issuance records (immutable snapshots of issued student grade reports), and annual teacher personal-form aggregates.

This specification reviews the mapped EF Core schema and defines a two-stage remediation (`0025_SchemaDriftAndUniqueIndexes` followed by `0026_CompositeAnnualForeignKeys`, verified in the full upgrade chain through `0027_ResultsManagementPages`) to close referential integrity gaps, prevent duplicate rows caused by nullable columns in SQLite unique indexes, align migration DDL with the EF Core runtime model snapshot, and harden import sanitization without breaking legacy `gestionScholaire3` imports via `ElectronDbImporter` and its ADO.NET target `SqliteImportTarget` ([SqliteImportTarget.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs)). Under this split, `0025` executes transactionally (preflight refusal checks, data backfill, deduplication, and unique indexes), while `0026` transactionally runs preflight checks, repairs data, preserves `sqlite_sequence` high-water marks, and rebuilds tables. Its connection-level foreign key toggles run outside the rebuild transaction, and [SqliteMigrationRunner](../../dotnet/src/Pencil2.Infrastructure/Data/SqliteMigrationRunner.cs) restores and verifies `PRAGMA foreign_keys = 1` on the same physical connection after forward migrations complete or fail.

## The Problem

A structural audit of [Pencil2DbContext.cs](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs), its entity configurations ([Data/README.md](../../dotnet/src/Pencil2.Infrastructure/Data/README.md)), and migrations `0001` through `0024` ([Migrations/README.md](../../dotnet/src/Pencil2.Infrastructure/Migrations/README.md)) identified five schema and import-boundary weaknesses:

1.  **Cross-Year Foreign Key Mismatches on Annual Entities**:
    *   In Pencil2, academic records are scoped to a [data school year](../../GLOSSARY.md#L31-L33) (the school year to which a record belongs, distinct from the calendar-determined [current school year](../../GLOSSARY.md#L27-L29)) and an education cycle (`cycle_code`, e.g., primary, collegial, or qualifiant secondary).
    *   `teachers` (`id`, `school_year`) and `students` (`id`, `code`, `school_year`, `cycle_code`) store one row per data school year.
    *   Annual child tables (`teacher_profile_details`, `teacher_aliases`, `teacher_cycle_affiliations`, `teacher_teaching_assignments`, `student_files`, `student_movements`, `student_profile_data`, and `student_risk_snapshot`) carry both a parent surrogate foreign key (`teacher_id` or `student_id`) and their own `school_year` column so queries and [ClosedYearBackstop](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs) (a `SaveChanges` guard that blocks unauthorized writes to closed or non-current data school years) can inspect `school_year` directly.
    *   Because existing foreign keys target only single-column `teachers(id)` or `students(id)`, SQLite does not prevent a child row for one data school year from referencing a parent row belonging to a different data school year.

2.  **Nullable Columns Inside SQLite `UNIQUE` Indexes (Silent Uniqueness Bypass)**:
    *   SQLite treats `NULL` values as distinct in standard multi-column `UNIQUE` indexes unless columns are constrained `NOT NULL`, normalized via an expression index, or split into disjoint filtered partial unique indexes.
    *   `teacher_teaching_assignments` defines a unique index on `(teacher_id, school_year, cycle_code, level_code, section, subject_code)`, where `level_code`, `section`, and `subject_code` are nullable (`TEXT NULL`). Any assignment containing a `NULL` in those three columns bypasses uniqueness.
    *   `class_session_status` defines a partial unique index on `(section, session_date, slot, school_year, cycle_code) WHERE deleted_at IS NULL`, where `cycle_code` is nullable (`TEXT NULL`).
    *   `grades` stores both newer assessment-keyed rows (using normalized `subject_code` and `assessment`) and legacy subject-string rows (using `grades.subject` with `subject_code IS NULL`). Its partial unique indexes (`ix_grades_identity_active` and `ix_grades_legacy_active`) include `semester` (`TEXT NULL`), so rows where `semester IS NULL` bypass uniqueness.
    *   `users` defines a unique index on `email` (nullable) but only a non-unique `BINARY` index on `name` (the required login username), whereas `EfUserCredentialStore` ([EfIdentityStores.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfIdentityStores.cs)) looks up login names using `COLLATE NOCASE`.

3.  **Unconstrained Foreign References on Catalog, Operational, and Audit Tables**:
    *   `grades` carries `student_id` (`int?`), `teacher_id` (`int?`), and `subject_code` (`TEXT NULL`) without foreign keys to `students`, `teachers`, or `education_subjects(subject_code)` (only legacy `grades.subject` references `education_subjects`).
    *   `grade_import_changes.grade_id` has an index but no foreign key to `grades(id)`, and `grade_import_batches` carries `cycle_code` and `subject_code` without foreign keys to `cycles(code)` and `education_subjects(subject_code)`.
    *   `import_batches` carries `cycle_code` and `grade_batch_id` without foreign keys to `cycles(code)` or `grade_import_batches(id)`.
    *   `staff_attendance` and `compensation_tracking` carry `teacher_id` (`int?`) without foreign keys to `teachers(id)`.
    *   `absences`, `absence_days`, `class_session_status`, `correspondence`, `compensation_tracking`, and `rule_cycle_policies` carry `cycle_code` without foreign keys to `cycles(code)`.
    *   `login_attempts.user_id` (`long`) is a primary key without a foreign key to `users(id)`.

4.  **Migration DDL vs. Model Snapshot Drift and Missing Validation**:
    *   Migration `0017_GradesAuditAndLegacyUniqueness` added `grades.created_at` and `grades.updated_at` as nullable (`TEXT NULL`) with a one-time backfill `UPDATE` using baseline sentinel `'2026-10-31T00:00:00.000Z'`, whereas `GradeLookupConfiguration` ([LookupChildEntityConfigurations.cs](../../dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs)) and `Pencil2DbContextModelSnapshot` declare both columns `NOT NULL`. Databases upgraded incrementally through `0017` lack `NOT NULL` enforcement in SQLite DDL.
    *   Migration `0024_TeacherProfileDetails` created `teacher_qualifications.kind` (`'academic'` | `'professional'`) without a SQLite `CHECK` constraint, and `school_years.state` is mapped as a raw `string` on `SchoolYearRow` rather than using the existing `SchoolYearState` enum (`preparing`, `active`, `closed`, `reopened`) via an EF Core value converter.

5.  **Inconsistent Actor User Identifier Types Across Audit and Batch Tables**:
    *   While `users.id`, `login_attempts.user_id`, `user_cycle_access.user_id`, `school_years.reopened_by_user_id`, `audit_log.actor_user_id`, `import_batches.actor_user_id`, and `grade_import_batches.actor_user_id` use `long`/`long?`, `teacher_teaching_assignments.decided_by_user_id` uses `int?` and `calculation_issuances.actor_user_id` uses `string`, preventing uniform foreign keys to `users(id)`.

## Goals

*   Eliminate silent duplicate insertions in SQLite `UNIQUE` indexes across `teacher_teaching_assignments` (via a single `IFNULL` expression unique index), `class_session_status`, `grades` (including `semester IS NULL` rows), and `users.name` (case-insensitive `NOCASE` uniqueness).
*   Prevent cross-year parent-child mismatches via composite `(id, school_year)` alternate keys on `teachers` and `students`, enforced across all annual child tables and `int`-keyed operational tables using `ON DELETE RESTRICT` (and `MATCH SIMPLE` where the ID is nullable).
*   Enforce foreign key constraints (`ON DELETE RESTRICT`) on unguarded catalog and entity references (`cycle_code -> cycles.code`, `grades.subject_code` and `grade_import_batches.subject_code -> education_subjects.subject_code`, `grade_import_changes.grade_id -> grades.id`, `login_attempts.user_id -> users.id`, `import_batches.grade_batch_id -> grade_import_batches.id`) while updating `SqliteImportTarget` to preserve legacy `gestionScholaire3` imports.
*   Reconcile `grades.created_at` and `grades.updated_at` `NOT NULL` DDL drift with `Pencil2DbContextModelSnapshot`, convert `SchoolYearRow.State` to a lowercase `SchoolYearState` EF Core value converter, and add a SQLite `CHECK` constraint on `teacher_qualifications.kind`.
*   Keep `Student.UpdatableFields` (the repository allowlist controlling updatable fields in `EfStudentRepository.ApplyField`) consistent with immutable key columns by removing `"school_year"`.

## Non-Goals

*   Adding raw import source columns or XML/Excel payload blobs to `students` or other domain tables (prohibited by [ADR-0001](../adr/0001-import-boundary-and-raw-row-provenance.md)).
*   Implementing policy-gated raw import row retention (`ImportBatchRow.RawRow`) before institutional retention policy resolution completes (deferred per [ADR-0002](../adr/0002-import-attempt-lifecycle-and-raw-retention.md)).
*   Merging `grade_import_batches` into `import_batches` (explicitly rejected in [ADR-0002](../adr/0002-import-attempt-lifecycle-and-raw-retention.md) to preserve grade undo identity).
*   Narrowing `absences.student_id`, `absence_days.student_id`, or `correspondence.student_id` from `long?` to `int?` (kept application-enforced per [database-lookups-analysis.md](../database-lookups-analysis.md)).
*   Attaching foreign keys or migration hygiene mutations to `calculation_issuances` (an immutable audit snapshot analogous to `rule_change_log`) or transient read-only legacy copies (`support_sessions`, deliberately kept unconstrained per [SupportSessionEntityConfiguration.cs](../../dotnet/src/Pencil2.Infrastructure/Data/SupportSessionEntityConfiguration.cs)).
*   Attaching `cycles(code)` FKs to `student_files.cycle_code`, `student_movements.cycle_code`, `student_profile_data.cycle_code`, or `timetable_data.cycle_code`, or attaching `*.school_year -> school_years(school_year)` FKs across annual tables.
*   Adding SQLite `CHECK` constraints on EF converter-backed `Enum` columns validated by `SqliteImportTarget.FindInvalidEnum` (`absences.absence_type`, `absence_days.absence_type`, `staff_attendance.type`, `staff_attendance.absence_period`, `import_batches.status`), domain-validated policy constants (`teacher_profile_details.reference_weekly_hours`, validated by `TeacherWorkloadReference.IsValid`), or app-managed `const string` status vocabularies (`calculation_issuances.status`, `unresolved_reference.status`, `class_session_status.status`).
*   Modifying `SaveChanges` write-guard behavior (`RulePolicyWriteGuard`, `PublishedRuleRowGuard`, `CalculationIssuanceGuard`), rewriting `EfTeacherProfileDetailsRepository` child saving, or adding speculative concurrency tokens and unbenchmarked query indexes.

## Open Questions

*   None.

## Critical User Journeys (CUJs)

### CUJ 1: Two-Stage Database Upgrade Preserves Valid Data and Enforces Constraints

*   **Given**: An existing encrypted Pencil2 SQLite database at migration `0024_TeacherProfileDetails` containing imported legacy `gestionScholaire3` data and academic records across multiple data school years.
*   **When**: [StartupCoordinator.MigrateAsync](../../dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs) invokes `EnsurePreMigrationBackupAsync` (`IBackupService.CreateBackupAsync(BackupReason.PreMigration)`) and delegates to [SqliteMigrationRunner.MigrateAsync](../../dotnet/src/Pencil2.Infrastructure/Data/SqliteMigrationRunner.cs) to apply transactional `0025_SchemaDriftAndUniqueIndexes`, `0026_CompositeAnnualForeignKeys`, and `0027_ResultsManagementPages`.
*   **Then**: Preflight checks refuse unresolved `education_subjects` references (at both `0025` and `0026` boundaries) and unexpected custom indexes or triggers before mutating data. Deterministic SQL backfills missing timestamps, preserves usable credentialed administrator accounts during `users.name` deduplication, recovers same-year attendance owners and cycles, hard-deletes unresolvable/unreconcilable rows (soft-deleting only `grades` and `class_session_status` duplicates where applicable) with redacted partial `audit_log` provenance (the encrypted pre-migration backup retains full records), preserves `sqlite_sequence` high-water marks across parent-then-child table rebuilds, restores `PRAGMA foreign_keys = 1` on the migration connection, and passes `ModelMigrationParityTests`, `PRAGMA foreign_key_check`, and raw DDL assertions.

### CUJ 2: Duplicate Teaching Assignment or Grade Row with Nullable Scope Is Rejected

*   **Given**: A teacher has an existing `teacher_teaching_assignments` row for data school year `2026/2027` and cycle `secondary_collegial` where `level_code` or `section` is `NULL`, or a student has an active `grades` row where `semester` is `NULL`.
*   **When**: A duplicate import (`SqliteImportTarget`) or manual write attempts to insert an identical row with the same `NULL` columns.
*   **Then**: `SqliteImportTarget.FindNaturalKeyConflictAsync` catches the duplicate during natural-key pre-probing (emitting an `ImportReject` rather than an unhandled SQLite abort) and SQLite's expression / filtered partial unique indexes reject direct duplicate writes.

### CUJ 3: Cross-Year Child or Operational Record Attachment Is Blocked at the Database Boundary

*   **Given**: A `teachers` row with `id = 42` belongs to data school year `2025/2026`.
*   **When**: A repository caller attempts to insert or update a `teacher_profile_details`, `teacher_teaching_assignments`, or `staff_attendance` row with `teacher_id = 42` and `school_year = '2026/2027'`.
*   **Then**: The composite foreign key constraint `(teacher_id, school_year) -> teachers(id, school_year)` rejects the mismatched data school year before commit.

## Technical Plan (Architecture)

The remediation separates transactional index and data-hygiene fixes (`0025_SchemaDriftAndUniqueIndexes`) from composite foreign key enforcement and transactional table rebuilds (`0026_CompositeAnnualForeignKeys`, followed by `0027_ResultsManagementPages`), coordinated with `SqliteImportTarget` hardening, `Student` key-immutability alignment, [SqliteMigrationRunner](../../dotnet/src/Pencil2.Infrastructure/Data/SqliteMigrationRunner.cs) connection-scoped FK restoration, and the existing [StartupCoordinator](../../dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs) pre-migration backup gate (`EnsurePreMigrationBackupAsync`, calling `IBackupService.CreateBackupAsync(BackupReason.PreMigration)` before `SqliteMigrationRunner.MigrateAsync`).

### Design Boundaries

Strict `NOT NULL` foreign keys on operational tables imported from `gestionScholaire3` (`grades`, `absences`, `absence_days`, `correspondence`, `staff_attendance`, `compensation_tracking`) would cause `ElectronDbImporter` / `SqliteImportTarget` to reject valid historical rows holding orphaned integer IDs or blank optional cycles. Meanwhile, [database-lookups-analysis.md](../database-lookups-analysis.md) establishes that: (a) `absences`, `absence_days`, and `correspondence` retain application-enforced `long?` `student_id` links rather than FK narrowing against `students(id)` (`int`); (b) EF converter-backed `Enum` columns already validated by `SqliteImportTarget.FindInvalidEnum` (plus domain-validated workload numbers and app-managed `const string` status vocabularies) avoid brittle SQLite `CHECK` rebuilds. Accordingly:
*   **Canonical database invariants**: Composite `(id, school_year)` foreign keys on annual child tables and `int`-keyed operational tables (using SQLite `MATCH SIMPLE`, which skips FK checks when the nullable ID column is `NULL`), `cycles(code)` and catalog foreign keys, NULL-safe uniqueness (`IFNULL` expression index + filtered partial indexes), column-level `NOCASE` on `users.name`, and `CK_teacher_qualifications_kind`.
*   **Import-boundary sanitization and immutable/transient exemptions**: `SqliteImportTarget` nullifies orphaned optional FKs inside `ResolveValue`, maps non-blank legacy short cycles (`"coll"` -> `"secondary_collegial"`, `"qual"` -> `"secondary_qualifiant"`), and excludes immutable snapshots (`calculation_issuances`, `rule_change_log`) and transient read-only legacy copies (`support_sessions`) from strict FK coupling.

```text
+-----------------------------------------------------------------------------+
|     StartupCoordinator.MigrateAsync -> EnsurePreMigrationBackupAsync        |
|     (IBackupService pre-migration backup; fails PRE_MIGRATION_BACKUP_FAILED)|
|        -> SqliteMigrationRunner.MigrateAsync (single connection; restores   |
|           & verifies PRAGMA foreign_keys = 1 or discards connection)        |
+--------------------------------------+--------------------------------------+
                                       |
                                       v
+-----------------------------------------------------------------------------+
|                         Pencil2DbContext (EF Core)                          |
|  SaveChanges Guards: ClosedYearBackstop | RulePolicyWriteGuard              |
|                      PublishedRuleRowGuard | CalculationIssuanceGuard       |
|                      ValidateRequiredCycleCodes                             |
+--------------------------------------+--------------------------------------+
                                       |
           +---------------------------+---------------------------+
           |                                                       |
           v                                                       v
+--------------------------------------+   +----------------------------------+
|      Annual Master Aggregates        |   |     Catalog & System Masters     |
|                                      |   |                                  |
|  students                            |   |  cycles (PK: code)               |
|    PK: (id)                          |   |  education_levels (level_code,   |
|    AK: (id, school_year)             |   |    cycle_code)                   |
|    UQ: (code, school_year)           |   |  education_subjects              |
|                                      |   |    (PK: subject_code)            |
|  teachers                            |   |  sections (section_code,         |
|    PK: (id)                          |   |    cycle_code, school_year)      |
|    AK: (id, school_year)             |   |  users (PK: id, UQ NOCASE: name, |
|    UQ: (ppr, school_year)            |   |    UQ: email)                    |
+------------------+-------------------+   |  school_years (EF SchoolYearState)|
                   |                       +-----------------+----------------+
                   | Composite FK                            |
                   | (id, school_year)                       | FK (Restrict)
                   v                                         v
+--------------------------------------+   +----------------------------------+
|  Annual Children & Operational Rows  |   |  Catalog-Bound & Batch Ledgers   |
|                                      |   |                                  |
|  Required (id, school_year) FK:      |   |  grade_import_batches -> cycles, |
|    teacher_profile_details           |   |    education_subjects            |
|      -> teacher_qualifications       |   |  grade_import_changes -> grades  |
|      -> teacher_service_history      |   |  import_batches -> cycles,       |
|    teacher_aliases                   |   |    grade_import_batches          |
|    teacher_cycle_affiliations        |   |  login_attempts -> users         |
|    teacher_teaching_assignments      |   |  rule_cycle_policies -> cycles   |
|    student_files                     |   |  absences -> cycles              |
|    student_movements                 |   |  absence_days -> cycles          |
|    student_profile_data              |   |  class_session_status -> cycles  |
|    student_risk_snapshot             |   |  correspondence -> cycles (opt)  |
|                                      |   +----------------------------------+
|  Nullable MATCH SIMPLE (id, year):   |
|    grades -> students, teachers,     |   App-Enforced Legacy Keys (long?):
|      education_subjects              |     absences.student_id
|    staff_attendance -> teachers      |     absence_days.student_id
|    compensation_tracking -> teachers |     correspondence.student_id
|      cycles (opt)                    |
|                                      |   Snapshots & Transient Copies:
|                                      |     calculation_issuances,
|                                      |     support_sessions,
|                                      |     rule_change_log, audit_log
+--------------------------------------+--------------------------------------+
```

*   **Domain & Guard Terms**:
    *   `PPR`: ministry personnel number (`teachers.ppr`).
    *   `ClosedYearBackstop`: blocks unconfirmed writes to closed or non-current data school years in `Pencil2DbContext.SaveChanges`.
    *   [RulePolicyWriteGuard](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RulePolicyWriteGuard.cs): blocks unconfirmed `RuleCyclePolicy` writes targeting non-current or closed rule sets.
    *   `PublishedRuleRowGuard` / `CalculationIssuanceGuard`: freeze published stage rule sets and submitted/terminal calculation snapshots, respectively.
    *   `ValidateRequiredCycleCodes`: rejects null/whitespace `CycleCode` writes at `Pencil2DbContext.SaveChanges` for `Absence`, `AbsenceDay`, and `ClassSessionStatus`.
    *   `rule_change_log` & `calculation_issuances`: immutable append-only / frozen audit snapshots intentionally omitting foreign keys so historical records survive draft/parent lifecycle changes.
    *   `.IsAuditRedacted()`: [AuditRedaction](../../dotnet/src/Pencil2.Infrastructure/Audit/) marker excluding sensitive fields from `audit_log` serialization.

### 1. Composite Alternate Keys for Same-Year Parent-Child Integrity

Annual child tables retain their `school_year` column for direct year-filtered queries and `ClosedYearBackstop` inspection, while single-key `(id, school_year)` alternate keys on `teachers` and `students` prevent cross-year mismatches:

*   **`teachers` Alternate Key**: Expose `(id, school_year)` as an alternate key on `teachers` (`Teacher` has no `UpdatableFields` surface and its `SchoolYear` is never mutated after creation). Rebind `teacher_profile_details`, `teacher_aliases`, `teacher_cycle_affiliations`, and `teacher_teaching_assignments` foreign keys to `(teacher_id, school_year) -> teachers(id, school_year)` with `ON DELETE RESTRICT`.
*   **`students` Alternate Key**: Expose a single `(id, school_year)` alternate key on `students` (using one year-scoped alternate key avoids maintaining duplicate `id`-prefixed unique indexes on `students`, since `Student.CycleCode` is immutable). Rebind `student_files`, `student_movements`, `student_profile_data`, and `student_risk_snapshot` foreign keys to `(student_id, school_year) -> students(id, school_year)` with `ON DELETE RESTRICT`.
*   **Student Key Immutability**: Remove `"school_year"` from `Student.UpdatableFields` so tracked entity field updates cannot mutate a principal-key column.

### 2. Eliminating SQLite `NULL` Uniqueness Bypasses and Filter-Aware Probing

*   **`SqliteImportTarget` Probing Mechanics**: During batch preparation (`ReadTargetMetadataAsync` / `ReadNaturalKeys` in `SqliteImportTarget.cs`), EF Core metadata translates unique keys and indexes into SQL `SELECT ... WHERE ... LIMIT 1` conflict probes executed by `FindNaturalKeyConflictAsync` before inserts. Currently, `FindNaturalKeyConflictAsync` skips a probe only when an indexed column in `key.Columns` resolves to `NULL` (`if (hasNull) continue;`) without evaluating `NaturalKey.Filter` against the incoming row, and `ReadNaturalKeys` treats every non-PK `IKey` as a natural key. To support `(id, school_year)` alternate keys and filtered unique indexes cleanly, `SqliteImportTarget` is updated to: (1) exclude `(id, school_year)` alternate keys in `ReadNaturalKeys`, (2) evaluate `NaturalKey.Filter` predicates (`IS NULL` / `IS NOT NULL` on `semester`, `subject_code`, `assessment`, `deleted_at`) against the incoming row before executing any filtered probe, and (3) support expression-based NULL-safe (`IS`) natural-key probes.
*   **`teacher_teaching_assignments`**: Replace the single nullable unique index on `(teacher_id, school_year, cycle_code, level_code, section, subject_code)` with one raw-SQL SQLite expression unique index (`ix_teacher_teaching_assignments_unique_scope`) over `(teacher_id, school_year, cycle_code, IFNULL(level_code, char(0)), IFNULL(section, char(0)), IFNULL(subject_code, char(0)))`, paired with explicit NULL-safe (`IS`) natural-key probing in `SqliteImportTarget`. This enforces NULL uniqueness in a single B-tree index while keeping nullable columns genuinely `NULL`.
*   **`class_session_status`**: Mark `cycle_code` `.IsRequired()` in `ClassSessionStatusEntityConfiguration` (preserving `string? CycleCode` on the shared `ICycleScoped` interface while enforcing non-null/non-whitespace values via `ValidateRequiredCycleCodes` at `SaveChanges`) so `(section, session_date, slot, school_year, cycle_code) WHERE deleted_at IS NULL` cannot be bypassed by `NULL`.
*   **`grades`**: Update `ix_grades_identity_active` (`WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL`) and `ix_grades_legacy_active` (`WHERE subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL`) to exclude `semester IS NULL`. Add two disjoint partial unique indexes covering `semester IS NULL`: `ix_grades_identity_null_semester_active` on `(school_year, student_code, subject_code, assessment)` (`WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL`) and `ix_grades_legacy_null_semester_active` on `(school_year, student_code, subject)` (`WHERE subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL`). Combined with filter evaluation in `FindNaturalKeyConflictAsync`, incoming rows probe only their matching `semester IS NULL` vs `semester IS NOT NULL` bucket.
*   **`users`**: Enforce case-insensitive uniqueness on `users.name` via `CREATE UNIQUE INDEX IX_users_name ON users (name COLLATE NOCASE)` in `0025` followed by column-level `.UseCollation("NOCASE")` on `UserAccount.Name` (`name TEXT NOT NULL COLLATE NOCASE`) in `0026`, matching `EfUserCredentialStore` authentication lookups and making `SqliteImportTarget` equality probes (`WHERE "name" = $k0`) case-insensitive across ASCII `A–Z`. During `0025` deduplication, rank each `NOCASE` group to prefer enabled accounts with a populated password hash, then the `admin` role, then the lowest `id` (if none has a populated hash, prefer an enabled account, then lowest `id`), preserving survivor IDs, roles, credentials, emails, and cycle access while deterministically renaming and disabling other group members (aborting the `0025` transaction if generated-name allocation fails).

### 3. Foreign Key Enforcement and `SqliteImportTarget` Sanitization

*   **Required Catalog and Entity Foreign Keys (`ON DELETE RESTRICT`)**:
    *   `rule_cycle_policies.cycle_code -> cycles(code)`
    *   `absences.cycle_code -> cycles(code)` (`cycle_code` marked `.IsRequired()` in persistence, validated by `ValidateRequiredCycleCodes`)
    *   `absence_days.cycle_code -> cycles(code)` (`cycle_code` marked `.IsRequired()` in persistence, validated by `ValidateRequiredCycleCodes`)
    *   `class_session_status.cycle_code -> cycles(code)` (`cycle_code` marked `.IsRequired()` in persistence, validated by `ValidateRequiredCycleCodes`; omits a `sections` FK because `EfAbsenceRepository.SaveSessionStatusesAsync` does not auto-provision missing `sections` rows)
    *   `grade_import_batches.cycle_code -> cycles(code)` and `grade_import_batches.subject_code -> education_subjects(subject_code)`
    *   `grade_import_changes.grade_id -> grades(id)`
    *   `login_attempts.user_id -> users(id)`
*   **Optional Same-Year Composite (`MATCH SIMPLE`) and Catalog Foreign Keys (`ON DELETE RESTRICT`)**:
    *   `grades.(student_id, school_year) -> students(id, school_year)`, `grades.(teacher_id, school_year) -> teachers(id, school_year)`, and `grades.subject_code -> education_subjects(subject_code)`
    *   `staff_attendance.(teacher_id, school_year) -> teachers(id, school_year)`
    *   `compensation_tracking.(teacher_id, school_year) -> teachers(id, school_year)` and `compensation_tracking.cycle_code -> cycles(code)`
    *   `correspondence.cycle_code -> cycles(code)` (`student_id` remains `long?` app-enforced)
    *   `import_batches.cycle_code -> cycles(code)` and `import_batches.grade_batch_id -> grade_import_batches(id)`
*   **Import Sanitization in `SqliteImportTarget`**:
    *   Integrate orphan parent verification into `ResolveValue` (so sanitized `NULL` values participate in `FindNaturalKeyConflictAsync` before probing and increment counters exactly once under `countCoercion: true`). For operational tables with optional FKs (`grades`, `staff_attendance`, `compensation_tracking`), verify incoming non-null `student_id`/`teacher_id` against all `students`/`teachers` rows (including soft-deleted rows, since SQLite FKs still reference soft-deleted parents) for the row's `school_year` and verify `subject_code` against `education_subjects`. Record orphaned FK nullifications in `SqliteImportTarget.OrphanedFkCoercions` (summed into the `ImportRun` `audit_log` summary JSON as `"orphanedFkCoercions"` alongside `"nullCoercions"`), distinct from `NullCoercions` (which counts both neutral fills for `NOT NULL` target columns when the source value is `NULL` and blank-to-`NULL` normalization on nullable FK columns under `empty-is-NULL`) and separate from the exported `ImportReport` summary (`import-report.json` / `import-report.md`, which reports per-table counts and `Rejects`).
    *   Normalize non-whitespace legacy short `cycle_code` strings (e.g., `"coll"` -> `"secondary_collegial"`, `"qual"` -> `"secondary_qualifiant"`) via `ImportTables.MapLegacyCycleCode` ([ImportTables.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/ImportTables.cs)): on `absences` only after `LookupStudentCycleAsync` fallback when non-empty (preserving missing-cycle rejection), and on nullable `correspondence`/`compensation_tracking` only when non-empty (preserving `NULL` blanks and nullifying unrecognized unknown strings).

### 4. DDL Drift Remediation, Value Converters, and Primitive `CHECK` Constraints

*   **`grades` Timestamp Nullability**: Rebuilding `grades` once in `0026` defines `created_at TEXT NOT NULL` and `updated_at TEXT NOT NULL` in SQLite DDL, reconciling migration `0017_GradesAuditAndLegacyUniqueness` with `Pencil2DbContextModelSnapshot`.
*   **`SchoolYearRow.State` Value Converter**: Align `SchoolYearRow.State` with the existing `SchoolYearState` enum via a lowercase string EF Core value converter in `SchoolYearEntityConfiguration`, matching the repository's enum-converter convention instead of a brittle SQLite `CHECK` constraint.
*   **Primitive `CHECK` Constraint**: Add `CK_teacher_qualifications_kind` (`kind IN ('academic', 'professional')`) on the unvalidated string column `teacher_qualifications.kind` (while keeping `teacher_profile_details.reference_weekly_hours` validated in domain code by `TeacherWorkloadReference.IsValid`).

### 5. Follow-Up Hardening Controls

Post-implementation review against baseline `04e52747` plus local migrations `0025`–`0027` established follow-up hardening invariants that replace unsafe cleanup paths and tighten failure/recovery guarantees:

*   **Subject-Catalog Refusal at Both Migration Boundaries**: Before hygiene in `0025` (protecting databases starting at `0024`) and again at the start of the `0026` rebuild transaction (protecting databases already at `0025` and retries), verify every `grade_import_batches.subject_code` and non-null `grades.subject_code` against `education_subjects` (including soft-deleted catalog rows, matching SQLite FK enforcement). Fail before mutating data when any referenced subject code is missing (covering both empty catalogs with existing references and partially seeded catalogs missing a code; fresh databases with no references still migrate before `LookupSeeder`), naming the affected table(s) (`grade_import_batches`, `grades`, or both) without row counts, source filenames, or student details (`Migrations/README.md` provides read-only count queries). This replaces subject-driven hard deletion of `grade_import_batches` and grade `subject_code` nullification/soft-deletion while retaining independent invalid-cycle and orphan cleanup rules.
*   **Custom Index and Trigger Refusal**: Inspect `sqlite_schema` before index replacement in `0025` (`Up` and `Down`) and before rebuild hygiene/swaps in `0026` (`Up` and `Down`, allowing known post-rebuild objects on `0026` retry), ignoring implicit SQLite autoindexes and verifying the owning table for every explicitly named index dropped. Refuse the migration when an unexpected custom index or trigger is attached to an affected table, identifying the unexpected object kind (`index` or `trigger`) and table (plus index name on misowned dropped-index checks) without mutating rows or migration history. Preservation of custom dependent views remains outside the guarantee (a view that blocks the rebuild rolls back the transaction).
*   **`AUTOINCREMENT` Sequence High-Water Preservation**: Capture each rebuilt `AUTOINCREMENT` table's `sqlite_sequence` entry before `0026` hygiene and swaps, then restore `sqlite_sequence` to at least `max(captured_seq, max_copied_id)` inside the same transaction before commit (using explicit update and insert-if-missing, handling empty surviving tables and tables without prior sequence entries). This prevents newly inserted rows from reusing deleted IDs that appear in `audit_log`. Apply the same invariant in `0026.Down`.
*   **Connection-Scoped FK Restoration (`SqliteMigrationRunner`)**: [SqliteMigrationRunner.MigrateAsync](../../dotnet/src/Pencil2.Infrastructure/Data/SqliteMigrationRunner.cs) rejects active outer transactions (`CurrentTransaction is not null`), runs pending EF migrations on one open physical connection, and restores and verifies `PRAGMA foreign_keys = 1` in cleanup using `CancellationToken.None` (independent of caller cancellation). If enforcement cannot be restored, it clears the pool and closes/discards the connection while preserving the original migration exception (attaching the cleanup failure under `ForeignKeyCleanupFailureDataKey`). [StartupCoordinator.MigrateAsync](../../dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs) invokes `SqliteMigrationRunner.MigrateAsync` after `EnsurePreMigrationBackupAsync`, preserving `PRE_MIGRATION_BACKUP_FAILED` and calendar refresh order. Manual/design-time `dotnet ef` invocations bypass `SqliteMigrationRunner` and must run against a backed-up copy and discard the connection after any failure.
*   **Atomic Schema-Only Downgrade and Backup Recovery**: Consolidate `0026.Down` into one transaction covering custom-object preflight, staging, explicit-column copies (replacing `SELECT *`), table swaps, index recreation, `sqlite_sequence` restoration, and `PRAGMA foreign_key_check`, with FK toggles outside the transaction. `0026.Down` reverts the schema to `0025` DDL (including nullable grade timestamps and index-level `IX_users_name` `COLLATE NOCASE`) while retaining post-hygiene data. Recovering original accounts, evicted grades/attendance, original audit-related values, or the four results-management tables dropped by `0027.Down` (`class_council_decisions`, `exam_paper_receipts`, `exam_paper_receipt_events`, `student_orientation`) uses the encrypted pre-migration backup via [GatedBackupService](../../dotnet/src/Pencil2.App/Services/GatedBackupService.cs).

## Alternatives Considered

### Alternative A: Eight Disjoint Filtered Partial Unique Indexes or `''` Defaults for `teacher_teaching_assignments`

*   **Pros**: Avoids raw-SQL expression indexes (`IFNULL(...)`) by either substituting `''` defaults in table rows or enumerating all 8 `NULL`/`NOT NULL` combinations of `(level_code, section, subject_code)` as EF Core `HasIndex().HasFilter(...)` definitions.
*   **Cons**: Storing `''` defaults violates the codebase's `empty-is-NULL` convention (where blank optional text fields are stored as `NULL` rather than empty strings) and breaks optional composite FKs to `education_levels`, `sections`, and `education_subjects`. Conversely, 8 filtered partial unique indexes bloat schema DDL and runtime prepared probes, and fail against `SqliteImportTarget.FindNaturalKeyConflictAsync` because it does not evaluate `key.Filter` against incoming rows anyway (causing non-null rows to falsely collide on `uniq_000`). Since `SqliteImportTarget.cs` already requires updates for `grades` filter matching and `(id, school_year)` alternate keys, adding explicit NULL-safe (`IS`) probe support for a single `IFNULL(col, char(0))` expression index requires no `''` column sentinels and no 8-index explosion.
*   **Reason for Rejection**: Rejected: A single `IFNULL(col, char(0))` expression unique index paired with NULL-safe `SqliteImportTarget` probing enforces uniqueness without `''` sentinels or 8-way index bloat.

### Alternative B: SQLite `BEFORE INSERT` / `BEFORE UPDATE` Triggers Instead of Composite Alternate-Key Foreign Keys

*   **Pros**: Enforces cross-year consistency without rebuilding `teachers` and `students` to add composite `(id, school_year)` alternate keys.
*   **Cons**: Custom SQL triggers are invisible to EF Core's model snapshot, `ModelMigrationParityTests`, and `SqliteImportTarget` metadata inspection (`ReadTargetMetadataAsync`), and require hand-maintained `RAISE(ABORT, ...)` SQL across every annual child table.
*   **Reason for Rejection**: Rejected: Composite alternate-key foreign keys stay visible to EF Core metadata, `PRAGMA foreign_key_check`, and `SqliteImportTarget`.

### Alternative C: Single Monolithic Rebuild Migration (`0025`) Instead of Two-Stage Migration

*   **Pros**: Executes all schema edits in one migration step.
*   **Cons**: Bundles transactional index, data backfill, and deduplication steps (`users.name`, null-scope uniqueness, `grades` timestamp backfill) with table rebuilds that temporarily suspend foreign key enforcement.
*   **Reason for Rejection**: Rejected: Keeping `0025_SchemaDriftAndUniqueIndexes` strictly transactional and consolidating every `PRAGMA foreign_keys = 0` table rebuild (`grades` timestamps + FKs in one pass, parent/child tables, and `users` column collation) into `0026_CompositeAnnualForeignKeys` isolates index enforcement from table rebuilds while ensuring no table is rebuilt twice.

### Alternative D: Dropping `school_year` from Annual Child Tables or Requiring `NOT NULL` on Legacy Operational IDs

*   **Pros**: Eliminates redundant `school_year` columns on child tables or guarantees non-null `student_id`/`teacher_id` on every operational row.
*   **Cons**: Breaks `ClosedYearBackstop` direct `SchoolYear` inspection on child entries, breaks `ElectronDbImporter` column mappings, and causes legacy `gestionScholaire3` databases with unmapped IDs to fail import.
*   **Reason for Rejection**: Rejected: Preserving `school_year` on child tables and nullable `MATCH SIMPLE` FKs on operational tables retains `ClosedYearBackstop` and `ElectronDbImporter` compatibility.

## Risks & Limits

*   **Table Rebuilds and Connection-Scoped FK Enforcement**: SQLite ignores `PRAGMA foreign_keys = 0` inside an active transaction. Migration `0026` toggles enforcement outside the rebuild transaction and runs `PRAGMA foreign_key_check` before commit. Cleanup, swaps, `sqlite_sequence` restoration, indexes, and audit entries roll back together on failure. **Mitigation**: `StartupCoordinator.MigrateAsync` (`EnsurePreMigrationBackupAsync`) takes an encrypted `IBackupService` backup and aborts (`PRE_MIGRATION_BACKUP_FAILED`) before any pending migration runs, then delegates to `SqliteMigrationRunner.MigrateAsync` to restore and verify `PRAGMA foreign_keys = 1` on the same physical connection (or close/discard the connection on restoration failure). Manual CLI/design-time `dotnet ef` runs bypass `StartupCoordinator` and `SqliteMigrationRunner`; run them against a backed-up copy and discard the connection after any failure.
*   **Case-Insensitive Username Deduplication Lockout (`users.name`)**: SQLite `NOCASE` collation folds ASCII `A–Z` only, and deduplicating pre-existing case-variant `users.name` rows renames and disables (`disabled = 1`) non-surviving accounts. **Mitigation**: Rank survivors to prefer enabled accounts with a populated password hash, then the `admin` role, then the lowest `id` (falling back to enabled, then lowest `id`), verify sign-in via `LoginService`, and record redacted partial provenance in `audit_log` (excluding `password_hash`; full pre-upgrade records remain in the encrypted pre-migration backup).
*   **Legacy Electron Cross-Year Child Rejections**: Legacy child tables with required composite `(id, school_year)` FKs (`student_files`, `student_movements`, `teacher_aliases`, `teacher_cycle_affiliations`, `teacher_teaching_assignments`) can no longer import cross-year parent IDs. **Mitigation**: `SqliteImportTarget` rejects offending rows individually as a classified per-row `ImportReject` (via `DbFailureClassifier`) with SQLite error detail (`sqlite=<SqliteErrorCode>`, per H23) rather than aborting the batch.
*   **Empty or Partial Catalogs on Unseeded Migrations**: `cycles` and `education_subjects` are populated at application startup by `LookupSeeder`, not in `0001_Baseline`. **Mitigation**: Pre-rebuild hygiene in `0026` seeds missing referenced `cycles` rows from `CycleCodes` when academic rows exist prior to seeding, whereas missing `education_subjects` references in `grade_import_batches` or `grades` refuse migration before hygiene at both the `0025` and `0026` boundaries until reconciled against the authoritative catalog (fresh databases with no references still migrate before `LookupSeeder`).
*   **App-Enforced Legacy Keys (`absences`, `absence_days`, `correspondence`)**: Because `student_id` remains `long?` on those three tables, cross-year `student_id` mismatches on them remain checked in `EfAbsenceRepository` and `EfCorrespondenceRepository` rather than SQLite FKs. **Mitigation**: Maintain repository ownership validation and integration test coverage across write paths.
*   **Raw DDL Verification Limit (`EnsureCreated` vs `MigrateAsync`)**: `ModelMigrationParityTests` (`HasPendingModelChanges() == false`) and `EnsureCreated` only exercise EF Core model metadata and do not create or validate raw-SQL DDL such as `ix_teacher_teaching_assignments_unique_scope` (`IFNULL(col, char(0))`). **Mitigation**: Use `MigrateAsync` (or `SqliteMigrationRunner.MigrateAsync`) for integration fixtures asserting raw SQL constraints and inspect actual SQLite DDL (`sqlite_schema` / runtime enforcement); reserve `EnsureCreated` for tests limited to EF model behavior.

## Non-Functional Requirements

*   **Migration Safety and Foreign Key Verification**: `0025` executes transactionally. In `0026` (both `Up` and schema-only `Down`), only the foreign key PRAGMA toggles use `suppressTransaction: true`; EF runs preflight checks, data repair, rebuilds, `sqlite_sequence` high-water restoration, and `PRAGMA foreign_key_check` in one transaction. The app host runs `StartupCoordinator.EnsurePreMigrationBackupAsync` before `SqliteMigrationRunner.MigrateAsync`, which rejects active outer transactions and restores and verifies `PRAGMA foreign_keys = 1` on the same physical connection. Staged-upgrade tests (`0024 -> 0025 -> 0026` and `0026 -> 0027` via `ResultsManagementMigrationUpgradeTests`), `SchemaMigrationRecoveryTests`, and `ModelMigrationParityTests` verify zero pending model changes, empty `PRAGMA foreign_key_check`, and raw DDL enforcement.
*   **Encryption and Audit Redaction**: All schema changes execute over the SQLCipher connection configured by `SqlitePragmaInterceptor`. Redacted columns (`users.password_hash`, `student_profile_data.data_json`, `calculation_issuances.grading_snapshot_json`) retain `.IsAuditRedacted()` and must never be written into raw migration `audit_log` JSON payloads. Hard-delete migration `audit_log` entries record redacted partial provenance; the encrypted pre-migration backup (`GatedBackupService`) is the source of full pre-upgrade records.
*   **Scale Baseline**: Schema indexes and pre-migration hygiene SQL target the repository's synthetic desktop benchmark (`2,000` students / `100` teachers).

## Additional Resources

*   [Domain Glossary](../../GLOSSARY.md)
*   [Import Boundary ADR-0001](../adr/0001-import-boundary-and-raw-row-provenance.md)
*   [Import Attempt Lifecycle ADR-0002](../adr/0002-import-attempt-lifecycle-and-raw-retention.md)
*   [Database Lookups Analysis](../database-lookups-analysis.md)
*   [Legacy Reconstructed Schema](../dotnet-migration/schema.final.sql)
*   [Infrastructure Data Overview](../../dotnet/src/Pencil2.Infrastructure/Data/README.md)
*   [Infrastructure Migrations Overview](../../dotnet/src/Pencil2.Infrastructure/Migrations/README.md)

## Future Improvements

*   **Actor User Identifier Type Unification**: Align `teacher_teaching_assignments.decided_by_user_id` (`int?`) and `calculation_issuances.actor_user_id` (`string`, containing historical string-formatted actor IDs) to `long` / `long?` matching `users.id`, and add `ON DELETE RESTRICT` foreign keys from `import_batches.actor_user_id` and `grade_import_batches.actor_user_id` to `users(id)` once legacy data is reconciled.
*   **RulePolicyWriteGuard Consolidation**: Consolidate `RuleCyclePolicy` year checks into `ClosedYearBackstop.IsRuleRow` so rule-row write protection lives in one place.
*   **Benchmarked Query Indexing**: Run `LookupBenchmarks` before adding new composite read indexes on `support_sessions` or `grades`.

--------------------------------------------------------------------------------

## Detailed Implementation Plan

### Target Files to Create/Modify

#### 1. `dotnet/src/Pencil2.Domain/Students/Student.cs` (Modify)

*   **Type / Scope**: Domain Entity (`Pencil2.Domain.Students`)
*   **Proposed Changes**: Remove `"school_year"` from `Student.UpdatableFields` so tracked `Student` updates cannot mutate a column participating in the composite `(id, school_year)` alternate key.

#### 2. `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs` (Modify)

*   **Type / Scope**: EF Core Repository (`Pencil2.Infrastructure.Repositories`)
*   **Proposed Changes**: Remove the `"school_year"` mutation branch from `ApplyField` to match `Student.UpdatableFields`.

#### 3. `dotnet/src/Pencil2.Infrastructure/Data/TeacherEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Register composite alternate key `(Id, SchoolYear)` on `Teacher` (`teachers`); `Teacher` exposes no `UpdatableFields` surface and its `SchoolYear` stays immutable after creation.

#### 4. `dotnet/src/Pencil2.Infrastructure/Data/TeacherProfileDetailsEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Update `TeacherProfileDetails` foreign key to reference `Teacher` via `(TeacherId, SchoolYear) -> (Id, SchoolYear)` with `DeleteBehavior.Restrict`, and add table check constraint `CK_teacher_qualifications_kind` (`kind IN ('academic', 'professional')`) in `TeacherQualificationEntityConfiguration` (`reference_weekly_hours` stays validated in domain logic by `TeacherWorkloadReference.IsValid`).

#### 5. `dotnet/src/Pencil2.Infrastructure/Data/StudentEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Register single composite alternate key `(Id, SchoolYear)` on `Student` (`students`) (`SchoolYear` and `CycleCode` are already `NOT NULL` in the model snapshot).

#### 6. `dotnet/src/Pencil2.Infrastructure/Data/StudentFileEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `SchoolYear` explicitly as `.IsRequired()` and update the `Student` foreign key to target `(StudentId, SchoolYear) -> (Id, SchoolYear)` with `DeleteBehavior.Restrict`.

#### 7. `dotnet/src/Pencil2.Infrastructure/Data/StudentMovementEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `SchoolYear` explicitly as `.IsRequired()` and update the `Student` foreign key to target `(StudentId, SchoolYear) -> (Id, SchoolYear)` with `DeleteBehavior.Restrict`.

#### 8. `dotnet/src/Pencil2.Infrastructure/Data/StudentProfileDataConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Update `StudentProfileData` and `StudentRiskSnapshot` foreign keys to target `(StudentId, SchoolYear) -> (Id, SchoolYear)` with `DeleteBehavior.Restrict` (`StudentId` is already `NOT NULL` on both entities).

#### 9. `dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**:
    *   In `GradeLookupConfiguration`: update `ix_grades_identity_active` (`WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL`) and `ix_grades_legacy_active` (`WHERE subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL`); add `ix_grades_identity_null_semester_active` on `(SchoolYear, StudentCode, SubjectCode, Assessment)` (`WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL`) and `ix_grades_legacy_null_semester_active` on `(SchoolYear, StudentCode, Subject)` (`WHERE subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL`); and add optional foreign keys (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `SubjectCode` to `EducationSubject(SubjectCode)` and `(StudentId, SchoolYear)` to `Student(Id, SchoolYear)`.
    *   In `GradeImportBatchConfiguration`: add required foreign keys (`DeleteBehavior.Restrict`) from `CycleCode` to `Cycle(Code)` and `SubjectCode` to `EducationSubject(SubjectCode)`.
    *   In `GradeImportChangeConfiguration`: add required foreign key (`DeleteBehavior.Restrict`) from `GradeId` to `GradeRecord(Id)`.
    *   In `TeacherAffiliationLookupConfiguration` and `TeacherAliasLookupConfiguration`: update `Teacher` foreign keys to target `(TeacherId, SchoolYear) -> (Id, SchoolYear)` with `DeleteBehavior.Restrict`.
    *   In `TeacherAssignmentLookupConfiguration`: update `Teacher` foreign key to target `(TeacherId, SchoolYear) -> (Id, SchoolYear)` with `DeleteBehavior.Restrict`, and drop the old nullable unique index on `(TeacherId, SchoolYear, CycleCode, LevelCode, Section, SubjectCode)` (replaced in SQLite DDL by `ix_teacher_teaching_assignments_unique_scope` using `IFNULL(col, char(0))`).

#### 10. `dotnet/src/Pencil2.Infrastructure/Data/GradeTeacherIdentityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Add optional composite foreign key (`IsRequired(false)`, `DeleteBehavior.Restrict`) on `GradeRecord` from `(TeacherId, SchoolYear)` to `Teacher(Id, SchoolYear)`, co-located with `GradeRecord.TeacherId` mapping.

#### 11. `dotnet/src/Pencil2.Infrastructure/Data/AbsenceEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `CycleCode` as `.IsRequired()` in EF configuration (keeping `string? CycleCode` on `Absence` to preserve `ICycleScoped`), and add required foreign key (`DeleteBehavior.Restrict`) from `CycleCode` to `Cycle(Code)`. `StudentId` (`long?`) remains application-enforced.

#### 12. `dotnet/src/Pencil2.Infrastructure/Data/AbsenceDayEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `CycleCode` as `.IsRequired()` in EF configuration (keeping `string? CycleCode` on `AbsenceDay` to preserve `ICycleScoped`), and add required foreign key (`DeleteBehavior.Restrict`) from `CycleCode` to `Cycle(Code)`. `StudentId` (`long?`) remains application-enforced.

#### 13. `dotnet/src/Pencil2.Infrastructure/Data/ClassSessionStatusEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `CycleCode` as `.IsRequired()` in EF configuration (keeping `string? CycleCode` on `ClassSessionStatus` to preserve `ICycleScoped`), and add required foreign key (`DeleteBehavior.Restrict`) from `CycleCode` to `Cycle(Code)`. Omit `sections` foreign key so `EfAbsenceRepository.SaveSessionStatusesAsync` remains compatible.

#### 14. `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs` (Modify)

*   **Type / Scope**: EF Core DbContext Save Validation (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Add `ValidateRequiredCycleCodes()` before `base.SaveChanges` and `base.SaveChangesAsync` to reject null or whitespace `CycleCode` on added/modified `Absence`, `AbsenceDay`, and `ClassSessionStatus` entries fail-closed (`BusinessRuleException`) rather than hitting raw SQLite `NOT NULL` failures.

#### 15. `dotnet/src/Pencil2.Infrastructure/Data/CorrespondenceLetterEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Add optional foreign key (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `CycleCode` to `Cycle(Code)`. `StudentId` (`long?`) remains application-enforced.

#### 16. `dotnet/src/Pencil2.Infrastructure/Data/StaffAttendanceRecordEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Add optional composite foreign key (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `(TeacherId, SchoolYear)` to `Teacher(Id, SchoolYear)`.

#### 17. `dotnet/src/Pencil2.Infrastructure/Data/CompensationSessionEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Add optional foreign keys (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `(TeacherId, SchoolYear)` to `Teacher(Id, SchoolYear)` and from `CycleCode` to `Cycle(Code)`.

#### 18. `dotnet/src/Pencil2.Infrastructure/Data/IdentityEntityConfigurations.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Configure `Name` in `UserAccountConfiguration` with `.UseCollation("NOCASE")` and change `HasIndex(e => e.Name)` to `.IsUnique()`, and add required foreign key (`DeleteBehavior.Restrict`) from `LoginAttemptRow.UserId` to `UserAccount(Id)` in `LoginAttemptConfiguration`.

#### 19. `dotnet/src/Pencil2.Domain/Calendar/SchoolYearRow.cs` (Modify), `dotnet/src/Pencil2.Infrastructure/Data/SchoolYearEntityConfiguration.cs` (Modify), and `dotnet/src/Pencil2.Infrastructure/Data/EfSchoolYearCalendarRepository.cs` (Modify)

*   **Type / Scope**: Domain Row, Entity Configuration, and Repository (`Pencil2.Domain.Calendar`, `Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Type `SchoolYearRow.State` as `SchoolYearState` with a lowercase string EF Core `ValueConverter` (`"preparing"`, `"active"`, `"closed"`, `"reopened"`) matching `EfSchoolYearCalendarRepository` instead of a SQLite `CHECK` constraint.

#### 20. `dotnet/src/Pencil2.Infrastructure/Data/ImportBatchEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Add optional foreign keys (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `CycleCode` to `Cycle(Code)` and from `GradeBatchId` to `GradeImportBatch(Id)`.

#### 21. `dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleCyclePolicy.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data.StageRules`, co-located `RuleCyclePolicyConfiguration`)
*   **Proposed Changes**: Add required foreign key (`DeleteBehavior.Restrict`) from `RuleCyclePolicy.CycleCode` to `Cycle(Code)`.

#### 22. `dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs` (Modify)

*   **Type / Scope**: Legacy Electron Importer Target (`Pencil2.Infrastructure.Importer`)
*   **Proposed Changes**:
    *   Exclude `(id, school_year)` alternate keys in `ReadNaturalKeys` so surrogate alternate keys are not probed as natural keys.
    *   Update `FindNaturalKeyConflictAsync` to evaluate `NaturalKey.Filter` predicates (`IS NULL` / `IS NOT NULL` on `semester`, `subject_code`, `assessment`, `deleted_at`) against incoming rows so `grades` probes hit only the matching filter bucket, and register explicit NULL-safe (`IS`) probing for `teacher_teaching_assignments` matching `ix_teacher_teaching_assignments_unique_scope`.
    *   Run optional-FK orphan checks inside `ResolveValue` before `FindNaturalKeyConflictAsync` (`countCoercion` honored once per column): for `grades`, `staff_attendance`, and `compensation_tracking`, verify non-null `student_id`/`teacher_id` against all `students`/`teachers` rows (including soft-deleted parents) for the row's `school_year`, verify `subject_code` against `education_subjects`, coerce orphaned references to `NULL`, and track them under `SqliteImportTarget.OrphanedFkCoercions` (summed into the `ImportRun` `audit_log` summary JSON as `"orphanedFkCoercions"`, separate from `NullCoercions` — which counts both neutral fills for `NOT NULL` target columns and blank-to-`NULL` normalization on nullable FKs — and distinct from the exported `ImportReport` summary).
    *   Invoke `ImportTables.MapLegacyCycleCode` only on non-whitespace `cycle_code` inputs (running after `LookupStudentCycleAsync` on `absences`, preserving `NULL` on `correspondence`/`compensation_tracking`, and coercing unrecognized non-empty values to `NULL` on optional `cycle_code` tables while letting `absences` reject).

#### 23. `dotnet/src/Pencil2.Infrastructure/Migrations/20261116223000_0025_SchemaDriftAndUniqueIndexes.cs` (Create/Update), `dotnet/src/Pencil2.Infrastructure/Migrations/20261116223000_0025_SchemaDriftAndUniqueIndexes.Designer.cs` (Create/Update), and `dotnet/src/Pencil2.Infrastructure/Migrations/Pencil2DbContextModelSnapshot.cs` (Modify)

*   **Type / Scope**: Transactional EF Core SQLite Migration and Model Snapshot (`Pencil2.Infrastructure.Migrations`)
*   **Proposed Changes**:
    *   Execute within a normal transaction (`suppressTransaction: false`) using the shared `audit_log` contract (`utc_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')`, `actor_user_id = NULL`, `action` in `'Updated' | 'Deleted' | 'Purged'`, non-null `entity_type`/`entity_id`, descriptive `reason`, redacted partial provenance excluding `.IsAuditRedacted()` fields such as `users.password_hash`):
    *   Preflight refusal checks before mutating data (shared in `SchemaIntegrityMigrationPreflight.cs`): (1) check every `grade_import_batches.subject_code` and non-null `grades.subject_code` against `education_subjects` (including soft-deleted catalog rows) and fail before hygiene naming the affected table(s) (`grade_import_batches`, `grades`, or both) without row counts, filenames, or student details if any code is missing; (2) inspect `sqlite_schema` (in both `Up` and `Down`) for unexpected custom indexes or triggers on affected tables (ignoring implicit autoindexes and verifying owning tables for dropped named indexes) and refuse the migration identifying the unexpected object kind (`index` or `trigger`) and table (plus index name on misowned dropped-index checks) if any exist.
    *   Backfill null `grades.created_at` and `grades.updated_at` to `'2026-10-31T00:00:00.000Z'` (`0017` baseline sentinel).
    *   Deduplicate `users.name` case-insensitively (`COLLATE NOCASE`): within each group, prefer enabled accounts with a populated password hash, then the `admin` role, then lowest `id` (fallback: enabled, then lowest `id`); preserve survivor IDs, roles, credentials, emails, and cycle access; rename non-survivors deterministically under the same collation (aborting `0025` if name allocation fails) AND set `disabled = 1`, logging old/new name, disabled state, and survivor ID (without `password_hash`) to `audit_log`.
    *   Deduplicate `teacher_teaching_assignments` null-scope rows (retaining survivor ordered by `is_active DESC, decided_at DESC, id ASC`, hard-deleting evicted rows with redacted partial `audit_log` entries) and `grades` `semester IS NULL` rows (retaining survivor ordered by `updated_at DESC, id ASC`, soft-deleting evicted rows and logging to `audit_log`; C-03 decision: each `grade_import_changes` row retains its original `grade_id`, so `GradeImportUndoService` reports an undo conflict when that grade was evicted).
    *   Create `CREATE UNIQUE INDEX IX_users_name ON users (name COLLATE NOCASE)`, `CREATE UNIQUE INDEX ix_teacher_teaching_assignments_unique_scope ON teacher_teaching_assignments (teacher_id, school_year, cycle_code, IFNULL(level_code, char(0)), IFNULL(section, char(0)), IFNULL(subject_code, char(0)))`, and the `grades` `semester IS NULL` / `semester IS NOT NULL` partial unique indexes; sync `Pencil2DbContextModelSnapshot.cs`.

#### 24. `dotnet/src/Pencil2.Infrastructure/Migrations/20261116223500_0026_CompositeAnnualForeignKeys.cs` (Create/Update), `dotnet/src/Pencil2.Infrastructure/Migrations/20261116223500_0026_CompositeAnnualForeignKeys.Designer.cs` (Create/Update), and `dotnet/src/Pencil2.Infrastructure/Migrations/Pencil2DbContextModelSnapshot.cs` (Modify)

*   **Type / Scope**: EF Core SQLite Rebuild Migration and Model Snapshot (`Pencil2.Infrastructure.Migrations`)
*   **Proposed Changes**:
    *   After disabling foreign key enforcement outside the transaction, execute preflight checks, auditable hygiene, `sqlite_sequence` capture/restoration, and rebuilds in one transaction. Record mutations and deletions in `audit_log` as redacted partial provenance using valid `AuditAction` literals (`'Updated'`, `'Deleted'`, `'Purged'`), UTC millisecond `utc_at`, and excluding `.IsAuditRedacted()` fields (`users.password_hash`, `student_profile_data.data_json`):
        0. Preflight refusal checks before hygiene: (a) verify every `grade_import_batches.subject_code` and non-null `grades.subject_code` against `education_subjects` (including soft-deleted rows) to protect upgrades starting at `0025` and retries, failing with affected table diagnostics on missing codes; (b) inspect `sqlite_schema` for unexpected custom indexes or triggers on affected tables (allowing known post-rebuild objects on retry and checking owning tables of dropped hygiene indexes) and refuse on unexpected DDL.
        1. Normalize `school_years.state` (`LOWER(TRIM(state))`, fallback `'preparing'`) and `teacher_qualifications.kind` (`LOWER(TRIM(kind))`, fallback `'academic'`).
        2. Backfill `NULL`/empty `cycle_code` on `absences`/`absence_days`: accept `student_id` only when it resolves to the same `school_year` and agrees with `student_code` (when present); otherwise resolve by `(student_code, school_year)`, preferring the unique non-soft-deleted student record and falling back to a soft-deleted record only when exactly one matches, updating `cycle_code` and any stale `student_id` together with a single audit entry. Backfill `class_session_status` `cycle_code` from non-soft-deleted `sections` for `(section, school_year)` first, falling back to soft-deleted `sections` only when they resolve to one distinct cycle; apply documented ambiguous/unresolved handling otherwise, and run duplicate ranking after valid final cycles are resolved (logging each row's final mutation once, including survivor ID). When rule policy aliases converge, prefer the canonical policy and soft-delete duplicates. Normalize/null invalid `cycle_code` on `correspondence`, `compensation_tracking`, and `import_batches`, hard-delete invalid-cycle `rule_cycle_policies` and `grade_import_batches` (first nullifying `grades.import_batch_id` / `import_batches.grade_batch_id` and hard-deleting referencing `grade_import_changes`), and seed missing referenced `cycles` rows (`code`, `label_ar`, `sort_order`, `is_active`, `created_at`, `updated_at`) when academic rows exist prior to startup seeding.
        3. Nullify orphaned optional FKs checked by full composite pair (`grades.(student_id, school_year)`, `grades.(teacher_id, school_year)`, `staff_attendance.(teacher_id, school_year)`, `compensation_tracking.(teacher_id, school_year)`, `import_batches.grade_batch_id`; missing `grades.subject_code` is handled by the preflight refusal in step 0) and hard-delete orphaned required FKs (`login_attempts`, `grade_import_changes`, and invalid-cycle `grade_import_batches` after clearing `grades.import_batch_id`/`import_batches.grade_batch_id`/`grade_import_changes`).
        4. Reconcile cross-year child mismatches on non-nullable composite FKs (`teacher_profile_details`, `teacher_aliases`, `teacher_cycle_affiliations`, `teacher_teaching_assignments`, `student_files`, `student_movements`, `student_profile_data`, `student_risk_snapshot`) by aligning child `school_year` to the parent row when the final key is unique, including when two profile or risk rows swap years; otherwise log redacted partial provenance to `audit_log` and hard-delete conflicting rows across all eight tables (first deleting dependent `teacher_qualifications`/`teacher_service_history` rows when evicting `teacher_profile_details`), since SQLite enforces FKs across soft-deleted rows and `teacher_teaching_assignments`/`teacher_cycle_affiliations` lack `deleted_at`.
    *   Capture `sqlite_sequence` high-water marks for rebuilt `AUTOINCREMENT` tables prior to hygiene/swaps, rebuild parent tables (`teachers`, `students`, `users`) before child and operational tables (`teacher_profile_details`, `teacher_qualifications`, `teacher_aliases`, `teacher_cycle_affiliations`, `teacher_teaching_assignments`, `student_files`, `student_movements`, `student_profile_data`, `student_risk_snapshot`, `grades`, `grade_import_batches`, `grade_import_changes`, `import_batches`, `absences`, `absence_days`, `class_session_status`, `correspondence`, `staff_attendance`, `compensation_tracking`, `login_attempts`, `rule_cycle_policies`), restore `sqlite_sequence` to at least `max(captured_seq, max_copied_id)` inside the transaction, run `PRAGMA foreign_key_check`, and update `Pencil2DbContextModelSnapshot.cs`.
    *   Make `0026.Down` atomic and schema-only in one transaction (custom-object refusal preflight, staging, explicit column lists instead of `SELECT *`, swaps, `0025` index recreation, `sqlite_sequence` high-water restoration, and `PRAGMA foreign_key_check`, with FK toggles outside the transaction).

#### 25. `dotnet/src/Pencil2.Infrastructure/Data/SqliteMigrationRunner.cs` (Create) and `dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs` (Modify)

*   **Type / Scope**: Forward Migration Runner & Startup Wiring (`Pencil2.Infrastructure.Data`, `Pencil2.App.Startup`)
*   **Proposed Changes**: Create `SqliteMigrationRunner.MigrateAsync(Pencil2DbContext db, CancellationToken ct)` to reject active outer transactions, execute pending EF migrations on one physical connection, restore and verify `PRAGMA foreign_keys = 1` in cleanup using `CancellationToken.None`, and clear the SQLite pool + close/discard the connection on restoration failure while preserving the original migration exception (`ForeignKeyCleanupFailureDataKey`). Wire `StartupCoordinator.MigrateAsync` to call `SqliteMigrationRunner.MigrateAsync` after `EnsurePreMigrationBackupAsync`, preserving `PRE_MIGRATION_BACKUP_FAILED` and calendar refresh order.

#### 26. `dotnet/src/Pencil2.Infrastructure/Data/README.md` (Modify) and `dotnet/src/Pencil2.Infrastructure/Migrations/README.md` (Modify)

*   **Type / Scope**: Package Documentation (`Pencil2.Infrastructure`)
*   **Proposed Changes**: Document `SqliteMigrationRunner`, migrations `0025_SchemaDriftAndUniqueIndexes`, `0026_CompositeAnnualForeignKeys`, and `0027_ResultsManagementPages`, single `(id, school_year)` annual alternate keys, `teacher_teaching_assignments` `IFNULL` expression unique index, `ValidateRequiredCycleCodes`, `SchoolYearState` value converter, `CK_teacher_qualifications_kind`, follow-up preflight/sequence/downgrade invariants, and the manual `dotnet ef` connection-discard/backup contract.

#### 27. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ModelMigrationParityTests.cs` (Modify), `dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchemaIntegrityConstraintTests.cs` (Create/Extend), `dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchemaMigrationRecoveryTests.cs` (Create), `dotnet/tests/Pencil2.App.Tests/Startup/PreMigrationBackupTests.cs` (Extend), plus `ResultsManagementMigrationUpgradeTests.cs`, `AbsenceCycleImportTests.cs`, and `LegacyEdgeCaseImportTests.cs`

*   **Type / Scope**: Integration & Startup Tests (`Pencil2.Infrastructure.Tests`, `Pencil2.App.Tests`)
*   **Proposed Changes**:
    *   Extend `ModelMigrationParityTests` to run `PRAGMA foreign_key_check` after `MigrateAsync()` and verify raw SQL DDL constraints (not just EF model snapshot parity).
    *   Target `0025` and `0026` explicitly in staged-upgrade fixtures in `SchemaIntegrityConstraintTests`, and exercise `0026 -> 0027` via `ResultsManagementMigrationUpgradeTests`. Use `MigrateAsync` / `SqliteMigrationRunner.MigrateAsync` for fixtures asserting raw SQL constraints; keep `EnsureCreated` only for tests limited to EF model behavior.
    *   Cover in `SchemaIntegrityConstraintTests` and `PreMigrationBackupTests`:
        *   `(a)` populated `0024 -> 0025 -> 0026` upgrade with dirty legacy data ending with clean `PRAGMA foreign_key_check`, split so invalid-subject rows exercise the subject-refusal contract at both `0025` and `0026` boundaries (empty catalog, partial catalog, collision-prone assessment grades, and clean retry after authoritative subject insertion);
        *   `(b)` rejection of cross-year child and operational rows;
        *   `(c)` rejection of duplicate null-scope `teacher_teaching_assignments`, `class_session_status`, `grades` (`semester IS NULL`), and case-variant `users.name`, plus `users.name` survivor ranking (older disabled user vs enabled admin, enabled non-admin vs enabled admin, equal candidates, generated-name collision, empty users table) and `LoginService` + `EfUserCredentialStore` sign-in verification;
        *   `(d)` `CK_teacher_qualifications_kind`, lowercase `SchoolYearState` EF value converter persistence, same-year attendance owner/cycle recovery (cross-year same-code student with stale `student_id`, soft-deleted section fallback, ambiguous historical section, valid-cycle duplicate), and `sqlite_sequence` high-water preservation (highest ID evicted, highest ID pre-deleted, empty surviving table, post-commit history replay);
        *   `(e)` `SqliteImportTarget` orphan nullification (`OrphanedFkCoercions` vs `NullCoercions`), short `cycle_code` normalization without row drops, `NULL` preservation on optional `correspondence`/`compensation_tracking` `cycle_code`, composite-child rejection (classified per-row `ImportReject` with `sqlite=<errorCode>`), and soft-deleted optional-parent cases (preserving existing `AbsenceCycleImportTests` / `LegacyEdgeCaseImportTests` coverage);
        *   `(f)` `Student.UpdatableFields` / `EfStudentRepository.UpdateFieldsAsync` ignoring `"school_year"`;
        *   `(g)` cross-bucket `SqliteImportTarget` probes (`grades` `semester = 'S1'` alongside active `semester IS NULL`, and mixed null-scope `teacher_teaching_assignments`), `ValidateRequiredCycleCodes` fail-closed rejection, and custom index/trigger refusal on `0025` and `0026` (without mutating rows or migration history);
        *   `(h)` querying `Pencil2DbContext.AuditLog` post-migration to verify valid `AuditAction` enum parsing and absence of `.IsAuditRedacted()` fields (`password_hash`, `data_json`);
        *   `(i)` `SqliteMigrationRunner` FK restoration on injected pre-check failure (same open connection has `foreign_keys = 1`), connection close/discard on restoration failure, cancellation handling, post-commit migration-history replay without duplicate audit/cleanup, atomic `0026.Down` failure rollback and `0026 -> 0025 -> 0026` round-trip, and encrypted pre-migration backup + restore on a disposable data directory via `GatedBackupService`.

### Verification Plan (Verified)

*   **Focused Infrastructure Suite (`37/37` passed)**:
    `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --filter 'FullyQualifiedName~SchemaIntegrityConstraintTests|FullyQualifiedName~SchemaMigrationRecoveryTests|FullyQualifiedName~ModelMigrationParityTests|FullyQualifiedName~ResultsManagementMigrationUpgradeTests|FullyQualifiedName~AbsenceCycleImportTests|FullyQualifiedName~LegacyEdgeCaseImportTests'`
*   **Focused Startup / Backup Suite (`6/6` passed)**:
    `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --filter 'FullyQualifiedName~PreMigrationBackupTests'`
*   **Full Solution Suite**:
    `dotnet test dotnet/Pencil2.sln -c Release` (`Pencil2.Domain.Tests`: `254/254`; `Pencil2.Application.Tests`: `2,217/2,217`; `Pencil2.Infrastructure.Tests`: `1,252/1,252`; `Pencil2.App.Tests`: `1,622/1,623` — only `TimetableParentReviewTests.PressedLessonCapturesMouseUntilReleaseForFastDrags` fails Win32 `SetCapture` in a headless background runner without active foreground focus).
*   **Encrypted Startup & Restore Check (`SchemaHardeningBackupRestoresTheEncryptedDatabaseBeforeCleanup` passed)**: Verified on a disposable SQLCipher database across `0024_TeacherProfileDetails -> 0025_SchemaDriftAndUniqueIndexes -> 0026_CompositeAnnualForeignKeys -> 0027_ResultsManagementPages` that the pre-migration backup precedes `0025`, the surviving enabled administrator signs in, recoverable attendance stays in `secondary_qualifiant` with repaired `student_id`, `MATH` grade import history survives, `PRAGMA foreign_keys = 1` with zero `PRAGMA foreign_key_check` rows, and `RestoreBackupAsync` restores the `0024` schema, original accounts, and pre-upgrade attendance rows.
*   **Static Analysis & Linting**: Zero compiler or analyzer warnings (`TreatWarningsAsErrors` enabled in `dotnet/Directory.Build.props`).

--------------------------------------------------------------------------------

<!-- Provenance: Indicates initial structural drafting via EGM. -->

*Drafted with EGM*
