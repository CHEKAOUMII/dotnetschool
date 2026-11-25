# Database Schema Integrity and Hardening Specification

*   **Author:** muse
*   **Status:** Draft
*   **Date:** 2026-11-16

--------------------------------------------------------------------------------

## Overview

Pencil2 persists school administration, academic grading, attendance, staff, and import provenance data in a local SQLCipher-encrypted SQLite database managed through Entity Framework Core (`Pencil2DbContext` and migrations `0001_Baseline` through `0024_TeacherProfileDetails`). The schema evolved through a multi-stage migration from the legacy Electron database (`schema.final.sql`), combining legacy-compatible tables with newer normalized lookup catalogs, stage rule sets, import-attempt ledgers, calculation issuance records, and annual teacher personal-form aggregates.

This specification reviews the 39 mapped EF Core tables and defines the schema remediation boundaries needed to close referential integrity gaps, prevent duplicate rows caused by nullable columns in SQLite unique indexes, align migration DDL with the EF Core runtime model snapshot, and standardize concurrency and check constraints without breaking legacy Electron database imports.

## The Problem

A structural audit of `Pencil2DbContext`, its entity configurations under `dotnet/src/Pencil2.Infrastructure/Data/`, and migrations `0001` through `0024` identified six schema weaknesses that allow invalid or inconsistent academic data to be persisted:

1.  **Cross-Year and Cross-Cycle Foreign Key Mismatches on Annual Entities**:
    *   `teachers` (`id`, `school_year`) and `students` (`id`, `code`, `school_year`, `cycle_code`) store one row per data school year.
    *   Child tables including `teacher_profile_details`, `teacher_aliases`, `teacher_cycle_affiliations`, `teacher_teaching_assignments`, `student_files`, `student_movements`, `student_profile_data`, and `student_risk_snapshot` store both a surrogate foreign key (`teacher_id` or `student_id`) and their own `school_year` (and in several tables `cycle_code` or `student_code`).
    *   Because the foreign keys target only the surrogate primary key `teachers(id)` or `students(id)` rather than a composite key including `school_year` (and `cycle_code`), SQLite does not prevent a child row for one data school year from referencing a parent `teachers` or `students` row belonging to a different data school year.
    *   In `student_profile_data` and `student_risk_snapshot`, `student_id` is nullable while uniqueness is enforced only on `(student_code, [tab_key,] school_year)`, allowing `student_id` and `student_code` to drift or `student_id` to remain `NULL`.

2.  **Nullable Columns Inside SQLite `UNIQUE` Indexes (Silent Uniqueness Bypass)**:
    *   SQLite treats `NULL` values as distinct in `UNIQUE` indexes unless columns are constrained `NOT NULL` or coalesced in an expression index.
    *   `teacher_teaching_assignments` defines a unique index on `(teacher_id, school_year, cycle_code, level_code, section, subject_code)`, where `level_code`, `section`, and `subject_code` are nullable (`TEXT NULL`). Any assignment with a `NULL` in any of those three columns bypasses uniqueness enforcement.
    *   `class_session_status` defines a partial unique index on `(section, session_date, slot, school_year, cycle_code) WHERE deleted_at IS NULL`, where `cycle_code` is nullable.
    *   `grades` defines partial unique indexes `ix_grades_identity_active` and `ix_grades_legacy_active` that include `semester`, while `semester` is nullable (`INTEGER NULL`).
    *   `absences` defines a partial unique index on `(student_code, month, school_year, absence_type) WHERE deleted_at IS NULL`, while `student_code`, `month`, and `school_year` are nullable in `AbsenceEntityConfiguration`.
    *   `users` defines a unique index on `email` (nullable) but only a non-unique index on `name` (the required login username).

3.  **Unconstrained Foreign References on Academic and Operational Tables**:
    *   `grades` carries `student_id`, `student_code`, `teacher_id`, and `subject_code` without foreign keys to `students`, `teachers`, or `education_subjects(subject_code)` (only legacy `grades.subject` has a foreign key to `education_subjects`).
    *   `grade_import_changes.grade_id` has an index but no foreign key to `grades(id)`.
    *   `import_batches` carries `actor_user_id`, `cycle_code`, and `grade_batch_id` without foreign keys to `users(id)`, `cycles(code)`, or `grade_import_batches(id)`.
    *   `staff_attendance`, `compensation_tracking`, and `support_sessions` carry `teacher_id` without foreign keys to `teachers(id)`.
    *   `absences`, `absence_days`, `class_session_status`, `correspondence`, `rule_cycle_policies`, and `calculation_issuances` carry `cycle_code` without foreign keys to `cycles(code)`.
    *   `login_attempts.user_id` is a primary key without a foreign key to `users(id)`.

4.  **Migration DDL vs. Model Snapshot Drift and Missing `CHECK` Constraints**:
    *   Migration `0017_GradesAuditAndLegacyUniqueness` added `grades.created_at` and `grades.updated_at` as nullable (`TEXT NULL`) with a one-time backfill `UPDATE`, whereas `GradeLookupConfiguration` and `Pencil2DbContextModelSnapshot` declare both columns `.IsRequired()` (`NOT NULL`). Databases migrated incrementally through `0017` do not enforce `NOT NULL` at the SQLite table level.
    *   Migration `0024_TeacherProfileDetails` created `teacher_qualifications` and `teacher_service_history` without a `CHECK (kind IN ('academic', 'professional'))` constraint on `teacher_qualifications.kind` or a `CHECK (reference_weekly_hours IS NULL OR reference_weekly_hours IN (21, 24))` constraint on `teacher_profile_details.reference_weekly_hours`. Furthermore, `EfTeacherProfileDetailsRepository.SaveAsync` deletes and re-inserts all child qualification and service-history rows on every save, churning `AUTOINCREMENT` primary keys.
    *   Bounded state and enum columns on `school_years.state`, `import_batches.status`, `import_batches.raw_coverage`, `calculation_issuances.status`, `unresolved_reference.status`, `absences.absence_type`, `absence_days.absence_type`, and `staff_attendance.type` / `absence_period` rely on C# conversions without SQLite `CHECK` constraints.

5.  **Inconsistent Key Types and Optimistic Concurrency Coverage**:
    *   User actor references use three different SQLite/CLR representations across the schema: `int` (`users.id`, `login_attempts.user_id`, `user_cycle_access.user_id`, `school_years.reopened_by_user_id`, `teacher_teaching_assignments.decided_by_user_id`), `long` (`audit_log.actor_user_id`, `import_batches.actor_user_id`), and `string` (`grade_import_batches.actor_user_id`, `calculation_issuances.actor_user_id`).
    *   Student identifiers mix `int` (`students.id`, `student_files.student_id`, `student_movements.student_id`, `grades.student_id`, `absence_days.student_id`) and `long` (`absences.id`, `absences.student_id`, `correspondence.id`, `correspondence.student_id`).
    *   `UpdatedAt` concurrency tokens protect `students`, `teachers`, `teacher_profile_details`, and `student_profile_data`, but are absent on mutable tables such as `student_files`, `student_movements`, `student_risk_snapshot`, `staff_attendance`, `compensation_tracking`, `inspectors`, `school_years`, `school_holidays`, and `stage_rule_sets`.
    *   In `RulePolicyWriteGuard`, writes to `rule_cycle_policies` for a non-current data school year fail even when `snapshotAccessor` is `null` (unlike `ClosedYearBackstop`, which skips enforcement when no snapshot accessor is installed in test or seeding contexts).

6.  **Missing Composite Indexes on Query Paths**:
    *   `support_sessions` has no index on `school_year` or `(school_year, teacher_id)` despite per-year queries in the staff performance module.
    *   `student_movements` lacks a `(student_id, school_year)` index for per-student annual movement queries.
    *   `grades` lacks a `(school_year, cycle_code, section)` index for section grade-sheet reads and a `(student_id, school_year)` index for student-id joins.

**Counter-Argument and Trade-Off Analysis**:
The strongest counter-argument against strict database-level foreign keys and `NOT NULL` constraints on tables like `absences`, `correspondence`, `grades`, `staff_attendance`, and `support_sessions` is legacy Electron import compatibility (`ElectronDbImporter`). Legacy SQLite databases from `gestionScholaire3` contain orphaned `student_id` or `teacher_id` values, blank cycle codes, and unmapped teacher names. Adding strict non-nullable foreign keys blindly would cause `ElectronDbImporter` to reject historical school databases during migration. Therefore, schema hardening must distinguish between:
*   **Canonical domain invariants** (such as `cycles(code)`, composite year consistency where parent IDs are present, `NOT NULL` on required natural-key columns or coalesced unique indexes, and `CHECK` constraints on bounded states), and
*   **Nullable legacy provenance links** (where `student_id` or `teacher_id` on imported operational records may legitimately be `NULL` when unresolvable, but must reference a valid row in the same data school year whenever non-null).

## Goals

*   Eliminate silent duplicate insertions in SQLite `UNIQUE` indexes where participating columns (`semester`, `cycle_code`, `level_code`, `section`, `subject_code`, `student_code`, `month`, `school_year`) can be `NULL`, and enforce uniqueness on `users.name`.
*   Prevent cross-year and cross-cycle parent-child mismatches between annual `students` / `teachers` rows and their child tables (`teacher_profile_details`, `teacher_aliases`, `teacher_cycle_affiliations`, `teacher_teaching_assignments`, `student_files`, `student_movements`, `student_profile_data`, `student_risk_snapshot`).
*   Enforce foreign key constraints (`ON DELETE RESTRICT`) on unguarded catalog and entity references (`cycle_code -> cycles.code`, `grades.subject_code -> education_subjects.subject_code`, `grade_import_changes.grade_id -> grades.id`, `login_attempts.user_id -> users.id`, and nullable `teacher_id` / `student_id` references where target types match) while preserving `ElectronDbImporter` compatibility for unresolved nullable legacy fields.
*   Reconcile migration DDL drift (`grades.created_at` and `grades.updated_at` nullability) with `Pencil2DbContextModelSnapshot` and add missing SQLite `CHECK` constraints on bounded status/kind columns (`teacher_qualifications.kind`, `teacher_profile_details.reference_weekly_hours`, `school_years.state`, `import_batches.status`, `calculation_issuances.status`).
*   Add missing composite indexes on `support_sessions`, `student_movements`, and `grades` for annual and section-scoped read queries.

## Non-Goals

*   Adding raw import source columns or XML/Excel payload blobs to `students` or other domain tables (prohibited by [ADR-0001](docs/adr/0001-import-boundary-and-raw-row-provenance.md)).
*   Implementing policy-gated raw import row retention (`ImportBatchRow.RawRow`) before policy resolution in ticket 05 (deferred per [ADR-0002](docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md)).
*   Merging `grade_import_batches` into `import_batches` (explicitly rejected in [ADR-0002](docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md) to preserve grade undo identity).
*   Replacing SQLite / SQLCipher with an external client-server RDBMS.

## Open Questions

*   None. Architectural trade-offs for composite annual foreign keys, nullable-scope uniqueness, and legacy foreign key nullability are resolved in the Technical Plan and documented alongside rejected options in Alternatives Considered.

## Critical User Journeys (CUJs)

### CUJ 1: Incremental Database Upgrade Preserves Valid Data and Enforces Constraints

*   **Given**: An existing encrypted Pencil2 SQLite database at migration `0024_TeacherProfileDetails` containing imported legacy Electron data and current-year academic records.
*   **When**: The application starts and applies the schema hardening migration (`0025_SchemaIntegrityHardening`).
*   **Then**: Pre-rebuild hygiene SQL normalizes null timestamps, clears orphaned optional foreign key references, and deduplicates any null-scope rows; the migration completes without data loss; `db.Database.HasPendingModelChanges()` returns `false`; and `PRAGMA foreign_key_check` reports zero violations.

### CUJ 2: Duplicate Teaching Assignment or Grade Row with Nullable Scope Is Rejected

*   **Given**: A teacher has an existing `teacher_teaching_assignments` row for data school year `2026/2027` and cycle `secondary_collegial` where `level_code` or `section` is `NULL`.
*   **When**: A duplicate import or manual write attempts to insert an identical `(teacher_id, school_year, cycle_code, level_code, section, subject_code)` row with the same `NULL` columns.
*   **Then**: SQLite rejects the duplicate write via the coalesced unique index rather than permitting multiple identical rows with `NULL` components.

### CUJ 3: Cross-Year Child Record Attachment Is Blocked at the Database Boundary

*   **Given**: A `teachers` row with `id = 42` belongs to data school year `2025/2026`.
*   **When**: A repository caller attempts to insert or update a `teacher_profile_details` or `teacher_teaching_assignments` row with `teacher_id = 42` and `school_year = '2026/2027'`.
*   **Then**: The composite foreign key constraint `(teacher_id, school_year) -> teachers(id, school_year)` rejects the mismatched data school year before commit.

## Technical Plan (Architecture)

The remediation introduces a single additive and table-rebuild EF Core migration (`0025_SchemaIntegrityHardening`) coordinated with updates to entity configurations in `Pencil2.Infrastructure.Data`, guard alignment in `RulePolicyWriteGuard`, and child-collection diffing in `EfTeacherProfileDetailsRepository`.

```text
+-------------------------------------------------------------------------+
|                        Pencil2DbContext (EF Core)                       |
|  SaveChanges Guards: ClosedYearBackstop | RulePolicyWriteGuard          |
|                      PublishedRuleRowGuard | CalculationIssuanceGuard   |
+------------------------------------+------------------------------------+
                                     |
         +---------------------------+---------------------------+
         |                                                       |
         v                                                       v
+----------------------------------+   +----------------------------------+
|     Annual Master Aggregates     |   |     Catalog & System Masters     |
|                                  |   |                                  |
|  students                        |   |  cycles (PK: code)               |
|    PK: (id)                      |   |  education_levels (level, cycle) |
|    AK: (id, school_year)         |   |  education_subjects (subject)    |
|    AK: (id, school_year, cycle)  |   |  sections (code, cycle, year)    |
|    UQ: (code, school_year)       |   |  stage_rule_sets (id)            |
|                                  |   |  users (id, UQ: name, UQ: email) |
|  teachers                        |   +-----------------+----------------+
|    PK: (id)                      |                     |
|    AK: (id, school_year)         |                     | FK (Restrict)
|    UQ: (ppr, school_year)        |                     v
+----------------+-----------------+   +----------------------------------+
                 |                     |  Catalog-Bound & Operational     |
                 | Composite FK        |                                  |
                 | (id, school_year)   |  rule_cycle_policies -> cycles   |
                 v                     |  calculation_issuances -> cycles |
+----------------------------------+   |  absences / absence_days         |
|       Annual Child Tables        |   |  class_session_status            |
|                                  |   |  correspondence                  |
|  teacher_profile_details         |   |  grades -> education_subjects    |
|    -> teacher_qualifications     |   |  grade_import_changes -> grades  |
|    -> teacher_service_history    |   |  login_attempts -> users         |
|  teacher_aliases                 |   |  import_batches -> cycles,       |
|  teacher_cycle_affiliations      |   |    grade_import_batches          |
|  teacher_teaching_assignments    |   |  staff_attendance / support /    |
|  student_files                   |   |    compensation -> teachers      |
|  student_movements               |   +----------------------------------+
|  student_profile_data            |
|  student_risk_snapshot           |
+----------------------------------+
```

### 1. Composite Alternate Keys for Same-Year Parent-Child Integrity

Annual child tables keep their `school_year` column so year-filtered queries and `ClosedYearBackstop` inspection work without extra joins, while composite foreign keys prevent cross-year attachment:

*   **`Teacher` (`teachers`)**:
    *   Add alternate key `builder.HasAlternateKey(e => new { e.Id, e.SchoolYear })` in `TeacherEntityConfiguration`.
    *   Update `TeacherProfileDetailsEntityConfiguration`, `TeacherAliasLookupConfiguration`, `TeacherAffiliationLookupConfiguration`, and `TeacherAssignmentLookupConfiguration` so their foreign keys reference `Teacher` via `(TeacherId, SchoolYear) -> (Id, SchoolYear)` with `DeleteBehavior.Restrict`.
*   **`Student` (`students`)**:
    *   Mark `SchoolYear` and `CycleCode` as `.IsRequired()` in `StudentEntityConfiguration` and add alternate keys `HasAlternateKey(e => new { e.Id, e.SchoolYear })` and `HasAlternateKey(e => new { e.Id, e.SchoolYear, e.CycleCode })`.
    *   Update `StudentFileEntityConfiguration`, `StudentMovementEntityConfiguration`, and `StudentProfileDataConfiguration` (`StudentProfileData`) to require `StudentId`, `SchoolYear`, and `CycleCode`, and reference `students(id, school_year, cycle_code)` with `DeleteBehavior.Restrict`.
    *   Update `StudentRiskSnapshotConfiguration` (`student_risk_snapshot`) to require `StudentId` and `SchoolYear`, and reference `students(id, school_year)` with `DeleteBehavior.Restrict`.

### 2. Eliminating SQLite `NULL` Uniqueness Bypasses

*   **`teacher_teaching_assignments`**:
    *   Because SQLite treats `NULL` values as distinct in standard multi-column `UNIQUE` indexes, replace the nullable-column unique index with a unique index backed by non-null empty-string defaults or a coalesced unique index on `(teacher_id, school_year, cycle_code, COALESCE(level_code, ''), COALESCE(section, ''), COALESCE(subject_code, ''))` (or enforce partial uniqueness across null/non-null combinations) while retaining nullable foreign keys to `education_levels`, `sections`, and `education_subjects`.
*   **`class_session_status` and `absences`**:
    *   Configure `ClassSessionStatus.CycleCode` as `.IsRequired()` (`NOT NULL`) in `ClassSessionStatusEntityConfiguration` so the partial unique index `(section, session_date, slot, school_year, cycle_code) WHERE deleted_at IS NULL` cannot be bypassed by `NULL` cycle codes.
    *   Configure `Absence.StudentCode`, `Absence.Month`, `Absence.SchoolYear`, and `Absence.CycleCode` as `.IsRequired()` (`NOT NULL`) in `AbsenceEntityConfiguration`, matching `SqliteImportTarget`'s existing rejection of unresolved absence cycles.
*   **`grades`**:
    *   Add partial unique indexes covering rows where `semester IS NULL` (`WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL` and `WHERE subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL`) alongside `ix_grades_identity_active` and `ix_grades_legacy_active` (which filter `semester IS NOT NULL`), ensuring at most one active grade row exists whether `semester` is populated or `NULL`.
*   **`users`**:
    *   Change `builder.HasIndex(e => e.Name)` in `UserAccountConfiguration` to `.IsUnique()` so duplicate login usernames cannot be created.

### 3. Foreign Key Enforcement Across Catalog and Operational Tables

*   **Required Catalog Foreign Keys (`ON DELETE RESTRICT`)**:
    *   `rule_cycle_policies.cycle_code -> cycles(code)`
    *   `calculation_issuances.cycle_code -> cycles(code)`
    *   `absences.cycle_code -> cycles(code)`
    *   `absence_days.cycle_code -> cycles(code)` (with `CycleCode` marked `.IsRequired()`)
    *   `class_session_status.cycle_code -> cycles(code)` and `(section, cycle_code, school_year) -> sections(section_code, cycle_code, school_year)`
    *   `correspondence.cycle_code -> cycles(code)` (nullable FK for legacy rows without cycle)
    *   `grade_import_batches.cycle_code -> cycles(code)` and `grade_import_batches.subject_code -> education_subjects(subject_code)`
*   **Required Entity Foreign Keys (`ON DELETE RESTRICT`)**:
    *   `grade_import_changes.grade_id -> grades(id)`
    *   `login_attempts.user_id -> users(id)`
*   **Optional Legacy-Compatible Foreign Keys (`IsRequired(false)`, `ON DELETE RESTRICT`)**:
    *   `grades.subject_code -> education_subjects(subject_code)`
    *   `grades.student_id -> students(id)` and `grades.teacher_id -> teachers(id)`
    *   `absence_days.student_id -> students(id)`
    *   `staff_attendance.teacher_id -> teachers(id)`
    *   `compensation_tracking.teacher_id -> teachers(id)` and `compensation_tracking.cycle_code -> cycles(code)`
    *   `support_sessions.teacher_id -> teachers(id)`
    *   `import_batches.cycle_code -> cycles(code)` and `import_batches.grade_batch_id -> grade_import_batches(id)`
    *   `calculation_issuances.student_id -> students(id)` and `calculation_issuances.rule_set_id -> stage_rule_sets(id)`
    *   `rule_change_log` remains intentionally without foreign keys so audit history survives catalog or draft cleanup.
    *   `absences.student_id` and `correspondence.student_id` are narrowed from `long?` to `int?` to match `Student.Id` (`int`) and bound with optional (`IsRequired(false)`) foreign keys to `students(id)`.

### 4. DDL Drift Remediation, SQLite `CHECK` Constraints, and Child Diffing

*   **`grades` Timestamp Nullability**:
    *   Rebuilding `grades` in migration `0025_SchemaIntegrityHardening` defines `created_at TEXT NOT NULL` and `updated_at TEXT NOT NULL` in SQLite DDL, eliminating the drift between `0017_GradesAuditAndLegacyUniqueness` and `Pencil2DbContextModelSnapshot`.
*   **Database-Level `CHECK` Constraints**:
    *   `teacher_qualifications`: `CK_teacher_qualifications_kind` (`kind IN ('academic', 'professional')`).
    *   `teacher_profile_details`: `CK_teacher_profile_details_reference_weekly_hours` (`reference_weekly_hours IS NULL OR reference_weekly_hours IN (21, 24)`).
    *   `school_years`: `CK_school_years_state` (`state IN ('preparing', 'open', 'closed')`).
    *   `absences` and `absence_days`: `CK_absences_absence_type` and `CK_absence_days_absence_type` (`absence_type IN ('unjustified', 'justified')`).
    *   `staff_attendance`: `CK_staff_attendance_type` (`type IN ('absence', 'late')`) and `CK_staff_attendance_period` (`absence_period IN ('full_day', 'morning', 'afternoon')`).
    *   `calculation_issuances`: `CK_calculation_issuances_status` (`status IN ('prepared', 'submitted', 'cancelled', 'failed')`).
*   **In-Place Child Collection Diffing in `EfTeacherProfileDetailsRepository`**:
    *   Update `EfTeacherProfileDetailsRepository.SaveAsync` to match existing `Qualifications` and `ServiceHistory` child entities by position/ID, updating modified rows in place, adding only new rows beyond the existing count, and removing only excess rows. This prevents `AUTOINCREMENT` key churn on every personal-form save.

### 5. Concurrency Tokens, Write-Guard Consistency, and Composite Query Indexes

*   **Optimistic Concurrency Tokens**:
    *   Add `.IsConcurrencyToken()` on `UpdatedAt` in `StudentFileEntityConfiguration`, `StudentMovementEntityConfiguration`, `StudentRiskSnapshotConfiguration`, `StaffAttendanceRecordEntityConfiguration`, `CompensationSessionEntityConfiguration`, `InspectorEntityConfiguration`, `SchoolYearEntityConfiguration`, `SchoolHolidayConfiguration`, and `RuleSetEntityConfiguration`.
*   **`RulePolicyWriteGuard` Null-Snapshot Alignment**:
    *   Add `if (snapshotAccessor is null) { return; }` at the top of `RulePolicyWriteGuard.ThrowIfBlocked` to match `ClosedYearBackstop.ThrowIfBlocked`, allowing seeding and unit-test contexts constructed without a calendar snapshot accessor to persist `RuleCyclePolicy` rows across years.
*   **Composite Indexes**:
    *   `support_sessions`: add `HasIndex(e => new { e.SchoolYear, e.TeacherId })`.
    *   `student_movements`: add `HasIndex(e => new { e.StudentId, e.SchoolYear })`.
    *   `grades`: add `HasIndex(e => new { e.SchoolYear, e.CycleCode, e.Section })` and `HasIndex(e => new { e.StudentId, e.SchoolYear })`.

## Alternatives Considered

### Alternative A: Drop `school_year` from Annual Child Tables Instead of Using Composite Foreign Keys

*   **Pros**: Removes duplicated `school_year` columns across `teacher_profile_details`, `teacher_aliases`, `teacher_cycle_affiliations`, `teacher_teaching_assignments`, `student_files`, `student_movements`, `student_profile_data`, and `student_risk_snapshot`, making cross-year drift impossible without composite alternate keys.
*   **Cons**: Forces every annual query on child tables to join through `teachers` or `students`, prevents `ClosedYearBackstop` from inspecting `SchoolYear` directly on tracked child `EntityEntry` instances, and breaks `ElectronDbImporter`'s direct column mapping for legacy tables.
*   **Reason for Rejection**: Rejected by author: Dropping `school_year` from child tables breaks `ClosedYearBackstop` direct property inspection, adds join overhead to annual queries, and diverges from `ElectronDbImporter` table mappings.

### Alternative B: Enforce Non-Nullable `student_id` and `teacher_id` Foreign Keys on All Operational Tables

*   **Pros**: Guarantees that every row in `grades`, `absences`, `absence_days`, `correspondence`, `staff_attendance`, `compensation_tracking`, and `support_sessions` references a live `students` or `teachers` row.
*   **Cons**: Legacy `gestionScholaire3` databases imported through `ElectronDbImporter` contain historical rows where `student_id` or `teacher_id` is `NULL` or unmapped and only `student_code` or `teacher_name` is preserved. Requiring `NOT NULL` foreign keys on those columns would reject valid historical records during import.
*   **Reason for Rejection**: Rejected by author: Requiring `NOT NULL` on `student_id` and `teacher_id` in operational tables would cause `ElectronDbImporter` to reject valid legacy records that only carry `student_code` or `teacher_name`.

### Alternative C: Replace `NULL` Scope Columns in `teacher_teaching_assignments` with `'*'` Sentinel Values

*   **Pros**: Allows a plain multi-column SQLite `UNIQUE` index on `(teacher_id, school_year, cycle_code, level_code, section, subject_code)` without expression coalescing or partial unique indexes.
*   **Cons**: Violates the sentinel-hygiene boundary enforced by `CK_teacher_teaching_assignments_level_no_wildcard` (`level_code <> '*'`), which restricts wildcard `'*'` rows strictly to stage rule tables (`subject_coefficients` and `exam_count_rules`), and would require filtering out `'*'` in every assignment and roster query.
*   **Reason for Rejection**: Rejected by author: Storing `'*'` in non-rule assignment tables violates the sentinel-hygiene invariant enforced by `CK_teacher_teaching_assignments_level_no_wildcard` and pollutes assignment queries.

### Alternative D: Merge `grade_import_batches` into `import_batches`

*   **Pros**: Consolidates import batch metadata into a single table rather than maintaining both `import_batches` and `grade_import_batches`.
*   **Cons**: `grade_import_batches` stores grade-specific fields (`subject_code`, `semester`, `inserted`, `updated`, `undone_at`) and is the parent key for `grade_import_changes` undo operations.
*   **Reason for Rejection**: Rejected by author: Merging `grade_import_batches` into `import_batches` breaks grade undo identity and contradicts [ADR-0002](docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md).

--------------------------------------------------------------------------------

## Non-Functional Requirements

*   **Migration Safety and Foreign Key Verification**: SQLite table rebuilds (`ef_temp_*`) must run with `PRAGMA foreign_keys = 0` outside the rebuild transaction following EF Core SQLite migration conventions, after pre-rebuild hygiene SQL resolves any orphaned nullable references or null timestamps. Post-migration verification (`ModelMigrationParityTests`) must assert zero pending model changes and clean `PRAGMA foreign_key_check` execution.
*   **Encryption and Audit Redaction**: All schema changes execute transparently over the SQLCipher connection configured by `SqlitePragmaInterceptor`. Redacted columns (`users.password_hash`, `student_profile_data.data_json`, `calculation_issuances.grading_snapshot_json`) retain `.IsAuditRedacted()`.
*   **Query Latency**: New composite indexes target bounded single-school desktop workloads (up to 5,000 students and 50,000 grade records per data school year) with negligible storage overhead (< 2 MB index growth).

--------------------------------------------------------------------------------

### Additional Resources

*   [Domain Glossary](GLOSSARY.md)
*   [Import Boundary ADR-0001](docs/adr/0001-import-boundary-and-raw-row-provenance.md)
*   [Import Attempt Lifecycle ADR-0002](docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md)
*   [Database Lookups Analysis](docs/database-lookups-analysis.md)
*   [Legacy Reconstructed Schema](docs/dotnet-migration/schema.final.sql)
*   [Infrastructure Data Overview](dotnet/src/Pencil2.Infrastructure/Data/README.md)
*   [Infrastructure Migrations Overview](dotnet/src/Pencil2.Infrastructure/Migrations/README.md)

### Future Improvements

*   **Actor User Identifier Type Unification**: Align `audit_log.actor_user_id` (`long?`), `import_batches.actor_user_id` (`long`), `grade_import_batches.actor_user_id` (`string?`), and `calculation_issuances.actor_user_id` (`string`) to a single `int?` / `int` foreign key referencing `users(id)` once historical string-formatted actor identifiers are migrated.

--------------------------------------------------------------------------------

## Detailed Implementation Plan

### Target Files to Create/Modify

#### 1. `dotnet/src/Pencil2.Domain/Absences/Absence.cs` (Modify)

*   **Type / Scope**: Domain Entity (`Pencil2.Domain.Absences`)
*   **Proposed Changes**: Narrow `StudentId` property type from `long?` to `int?` and mark `CycleCode` as non-nullable `string` (`string.Empty` default) so `Absence` aligns with `Student.Id` (`int`) and participates in optional `students(id)` and required `cycles(code)` foreign keys.

#### 2. `dotnet/src/Pencil2.Domain/Absences/AbsenceDay.cs` (Modify)

*   **Type / Scope**: Domain Entity (`Pencil2.Domain.Absences`)
*   **Proposed Changes**: Narrow `StudentId` property type from `long?` to `int?` and mark `CycleCode` as non-nullable `string` (`string.Empty` default) to match `Student.Id` (`int`) and enforce required `cycles(code)` foreign key integrity.

#### 3. `dotnet/src/Pencil2.Domain/Absences/ClassSessionStatus.cs` (Modify)

*   **Type / Scope**: Domain Entity (`Pencil2.Domain.Absences`)
*   **Proposed Changes**: Change `CycleCode` from `string?` to non-nullable `string` (`string.Empty` default) so the partial unique index on `(section, session_date, slot, school_year, cycle_code)` cannot be bypassed by `NULL` values.

#### 4. `dotnet/src/Pencil2.Domain/Absences/CorrespondenceLetter.cs` (Modify)

*   **Type / Scope**: Domain Entity (`Pencil2.Domain.Absences`)
*   **Proposed Changes**: Narrow `StudentId` property type from `long?` to `int?` so `correspondence.student_id` matches `Student.Id` (`int`) and supports an optional `ON DELETE RESTRICT` foreign key to `students(id)`.

#### 5. `dotnet/src/Pencil2.Infrastructure/Data/TeacherEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Register composite alternate key `HasAlternateKey(e => new { e.Id, e.SchoolYear })` on `Teacher` (`teachers`) to serve as the principal key for same-year child foreign keys.

#### 6. `dotnet/src/Pencil2.Infrastructure/Data/TeacherProfileDetailsEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Update `TeacherProfileDetails` foreign key to reference `Teacher` via `(TeacherId, SchoolYear) -> (Id, SchoolYear)` with `DeleteBehavior.Restrict`; add table check constraint `CK_teacher_profile_details_reference_weekly_hours` (`reference_weekly_hours IS NULL OR reference_weekly_hours IN (21, 24)`); and add table check constraint `CK_teacher_qualifications_kind` (`kind IN ('academic', 'professional')`) in `TeacherQualificationEntityConfiguration`.

#### 7. `dotnet/src/Pencil2.Infrastructure/Data/StudentEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `SchoolYear` and `CycleCode` as `.IsRequired()` and register composite alternate keys `HasAlternateKey(e => new { e.Id, e.SchoolYear })` and `HasAlternateKey(e => new { e.Id, e.SchoolYear, e.CycleCode })` so student child tables can enforce same-year and same-cycle referential integrity.

#### 8. `dotnet/src/Pencil2.Infrastructure/Data/StudentFileEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `SchoolYear` and `CycleCode` as `.IsRequired()`, configure `UpdatedAt` with `.IsConcurrencyToken()`, and update the `Student` foreign key to target `(StudentId, SchoolYear, CycleCode) -> (Id, SchoolYear, CycleCode)` with `DeleteBehavior.Restrict`.

#### 9. `dotnet/src/Pencil2.Infrastructure/Data/StudentMovementEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `SchoolYear` and `CycleCode` as `.IsRequired()`, configure `UpdatedAt` with `.IsConcurrencyToken()`, add composite index `HasIndex(e => new { e.StudentId, e.SchoolYear })`, and update the `Student` foreign key to target `(StudentId, SchoolYear, CycleCode) -> (Id, SchoolYear, CycleCode)` with `DeleteBehavior.Restrict`.

#### 10. `dotnet/src/Pencil2.Infrastructure/Data/StudentProfileDataConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `StudentId` as `.IsRequired()` on both `StudentProfileData` and `StudentRiskSnapshot`; configure `UpdatedAt` as `.IsConcurrencyToken()` on `StudentRiskSnapshot`; rebind `StudentProfileData`'s foreign key to `students(id, school_year, cycle_code)`; and rebind `StudentRiskSnapshot`'s foreign key to `students(id, school_year)`.

#### 11. `dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**:
    *   In `GradeLookupConfiguration`: add partial unique indexes covering `semester IS NULL` active grade rows; add optional foreign keys (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `SubjectCode` to `EducationSubject(SubjectCode)`, from `StudentId` to `Student(Id)`, and from `TeacherId` to `Teacher(Id)`; and add composite indexes `(SchoolYear, CycleCode, Section)` and `(StudentId, SchoolYear)`.
    *   In `GradeImportBatchConfiguration`: add required foreign keys (`DeleteBehavior.Restrict`) from `CycleCode` to `Cycle(Code)` and from `SubjectCode` to `EducationSubject(SubjectCode)`.
    *   In `GradeImportChangeConfiguration`: add required foreign key (`DeleteBehavior.Restrict`) from `GradeId` to `GradeRecord(Id)`.
    *   In `TeacherAssignmentLookupConfiguration`, `TeacherAffiliationLookupConfiguration`, and `TeacherAliasLookupConfiguration`: update `Teacher` foreign keys to target `(TeacherId, SchoolYear) -> (Id, SchoolYear)` and enforce null-safe uniqueness across `(TeacherId, SchoolYear, CycleCode, LevelCode, Section, SubjectCode)` on `teacher_teaching_assignments`.

#### 12. `dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupEntityConfigurations.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data.Lookups`)
*   **Proposed Changes**: Configure `UpdatedAt` as `.IsConcurrencyToken()` in `RuleSetEntityConfiguration` to prevent concurrent lost updates on stage rule set headers.

#### 13. `dotnet/src/Pencil2.Infrastructure/Data/AbsenceEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `StudentCode`, `Month`, `SchoolYear`, and `CycleCode` as `.IsRequired()`; add `CK_absences_absence_type` (`absence_type IN ('unjustified', 'justified')`); add required foreign key from `CycleCode` to `Cycle(Code)`; and add optional foreign key (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `StudentId` (`int?`) to `Student(Id)`.

#### 14. `dotnet/src/Pencil2.Infrastructure/Data/AbsenceDayEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `CycleCode` as `.IsRequired()`; add `CK_absence_days_absence_type` (`absence_type IN ('unjustified', 'justified')`); add required foreign key from `CycleCode` to `Cycle(Code)`; and add optional foreign key (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `StudentId` (`int?`) to `Student(Id)`.

#### 15. `dotnet/src/Pencil2.Infrastructure/Data/ClassSessionStatusEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Mark `CycleCode` as `.IsRequired()`; add `CK_class_session_status_status` (`status IN ('not_held', 'no_absence')`); and add required foreign keys (`DeleteBehavior.Restrict`) from `CycleCode` to `Cycle(Code)` and from `(Section, CycleCode, SchoolYear)` to `Section(SectionCode, CycleCode, SchoolYear)`.

#### 16. `dotnet/src/Pencil2.Infrastructure/Data/CorrespondenceLetterEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Add optional foreign keys (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `StudentId` (`int?`) to `Student(Id)` and from `CycleCode` to `Cycle(Code)`.

#### 17. `dotnet/src/Pencil2.Infrastructure/Data/StaffAttendanceRecordEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Configure `UpdatedAt` as `.IsConcurrencyToken()`; add `CK_staff_attendance_type` (`type IN ('absence', 'late')`) and `CK_staff_attendance_period` (`absence_period IN ('full_day', 'morning', 'afternoon')`); and add optional foreign key (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `TeacherId` to `Teacher(Id)`.

#### 18. `dotnet/src/Pencil2.Infrastructure/Data/CompensationSessionEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Configure `UpdatedAt` as `.IsConcurrencyToken()` and add optional foreign keys (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `TeacherId` to `Teacher(Id)` and from `CycleCode` to `Cycle(Code)`.

#### 19. `dotnet/src/Pencil2.Infrastructure/Data/SupportSessionEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Add optional foreign key (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `TeacherId` to `Teacher(Id)` and add composite index `HasIndex(e => new { e.SchoolYear, e.TeacherId })` to eliminate full-table scans on the staff performance page.

#### 20. `dotnet/src/Pencil2.Infrastructure/Data/InspectorEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Configure `UpdatedAt` as `.IsConcurrencyToken()` so concurrent edits to inspector records are detected.

#### 21. `dotnet/src/Pencil2.Infrastructure/Data/IdentityEntityConfigurations.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Change `HasIndex(e => e.Name)` in `UserAccountConfiguration` to `.IsUnique()` to prevent duplicate usernames, and add a required foreign key (`DeleteBehavior.Restrict`) from `LoginAttemptRow.UserId` to `UserAccount(Id)` in `LoginAttemptConfiguration`.

#### 22. `dotnet/src/Pencil2.Infrastructure/Data/SchoolYearEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Configure `UpdatedAt` as `.IsConcurrencyToken()` and add `CK_school_years_state` (`state IN ('preparing', 'open', 'closed')`).

#### 23. `dotnet/src/Pencil2.Infrastructure/Data/SchoolHolidayConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Configure `UpdatedAt` as `.IsConcurrencyToken()`.

#### 24. `dotnet/src/Pencil2.Infrastructure/Data/ImportBatchEntityConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data`)
*   **Proposed Changes**: Add optional foreign keys (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `CycleCode` to `Cycle(Code)` and from `GradeBatchId` to `GradeImportBatch(Id)`.

#### 25. `dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleCyclePolicy.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data.StageRules`)
*   **Proposed Changes**: Add required foreign key (`DeleteBehavior.Restrict`) from `RuleCyclePolicy.CycleCode` to `Cycle(Code)` in `RuleCyclePolicyConfiguration`.

#### 26. `dotnet/src/Pencil2.Infrastructure/Data/Issuance/CalculationIssuanceConfiguration.cs` (Modify)

*   **Type / Scope**: EF Core Entity Configuration (`Pencil2.Infrastructure.Data.Issuance`)
*   **Proposed Changes**: Add `CK_calculation_issuances_status` (`status IN ('prepared', 'submitted', 'cancelled', 'failed')`), required foreign key from `CycleCode` to `Cycle(Code)`, and optional foreign keys (`IsRequired(false)`, `DeleteBehavior.Restrict`) from `StudentId` to `Student(Id)` and from `RuleSetId` to `RuleSet(Id)`.

#### 27. `dotnet/src/Pencil2.Infrastructure/Data/StageRules/RulePolicyWriteGuard.cs` (Modify)

*   **Type / Scope**: SaveChanges Write Guard (`Pencil2.Infrastructure.Data.StageRules`)
*   **Proposed Changes**: Return early at the start of `ThrowIfBlocked` when `snapshotAccessor is null` so `RulePolicyWriteGuard` matches `ClosedYearBackstop.ThrowIfBlocked` in unguarded test and seeding contexts.

#### 28. `dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherProfileDetailsRepository.cs` (Modify)

*   **Type / Scope**: EF Core Repository (`Pencil2.Infrastructure.Repositories`)
*   **Proposed Changes**: Update `SaveAsync` and `Apply` to diff existing `Qualifications` and `ServiceHistory` child collections in place by index/ID (updating retained rows, adding new rows, and removing only excess rows) rather than calling `RemoveRange` on every save.

#### 29. `dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs` and `dotnet/src/Pencil2.Infrastructure/Repositories/EfCorrespondenceRepository.cs` (Modify)

*   **Type / Scope**: EF Core Repositories (`Pencil2.Infrastructure.Repositories`)
*   **Proposed Changes**: Update `StudentId` handling to use `int?` directly and update XML documentation comments to reflect the optional `students(id)` foreign key.

#### 30. `dotnet/src/Pencil2.Infrastructure/Migrations/20261116210000_0025_SchemaIntegrityHardening.cs`, `dotnet/src/Pencil2.Infrastructure/Migrations/20261116210000_0025_SchemaIntegrityHardening.Designer.cs`, and `dotnet/src/Pencil2.Infrastructure/Migrations/Pencil2DbContextModelSnapshot.cs` (Create / Modify)

*   **Type / Scope**: EF Core SQLite Migration and Model Snapshot (`Pencil2.Infrastructure.Migrations`)
*   **Proposed Changes**: Run pre-rebuild hygiene SQL (backfilling null `grades.created_at`/`updated_at`, clearing orphaned optional `student_id`/`teacher_id` values, and deduplicating null-scope rows), execute table rebuilds and index/constraint creation for all modified configurations, and update the compiled EF Core model snapshot.

#### 31. `dotnet/src/Pencil2.Infrastructure/Data/README.md` and `dotnet/src/Pencil2.Infrastructure/Migrations/README.md` (Modify)

*   **Type / Scope**: Package Documentation (`Pencil2.Infrastructure`)
*   **Proposed Changes**: Document migration `0025_SchemaIntegrityHardening`, composite annual alternate keys, and expanded `CHECK` / foreign-key invariants in `./README.md` and `../Migrations/README.md`.

#### 32. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/ModelMigrationParityTests.cs` and `dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchemaIntegrityConstraintTests.cs` (Modify / Create)

*   **Type / Scope**: Integration Tests (`Pencil2.Infrastructure.Tests`)
*   **Proposed Changes**: Extend `ModelMigrationParityTests` to run `PRAGMA foreign_key_check` after `MigrateAsync()`, and create `SchemaIntegrityConstraintTests` verifying rejection of cross-year child records, duplicate null-scope teaching assignments and grades, invalid `teacher_qualifications.kind` values, duplicate `users.name` entries, and in-place `TeacherQualification` / `TeacherPostingRecord` ID preservation across updates.

### Verification Plan

*   **Compilation/Build**: `dotnet build dotnet/Pencil2.sln -c Release`
*   **Unit Tests**: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj` and `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
*   **Static Analysis & Linting**: Zero compiler or analyzer warnings (`TreatWarningsAsErrors` enabled in `dotnet/Directory.Build.props`)
*   **Test Coverage Requirement**: 100% coverage of new foreign-key, `CHECK`, uniqueness, and migration parity assertions in `SchemaIntegrityConstraintTests` and `ModelMigrationParityTests`
*   **E2E/Integration**: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj` and `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`

--------------------------------------------------------------------------------

<!-- Provenance: Indicates initial structural drafting via EGM. -->

*Drafted with EGM*
