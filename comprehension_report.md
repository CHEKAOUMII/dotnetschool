# Stage 6 — Comprehension Test Report (Round 2)

*   **Target**: [database-schema-integrity-and-hardening.md](file:///d:/Projects/dotnetschool/docs/designs/database-schema-integrity-and-hardening.md) (`FeatureRange: 1..255`, `DetailedRange: 256..423`)
*   **Persona**: `egm-comprehension`
*   **Status**: Completed (0 🔴 Blocker, 5 🟡 Major, 1 🟢 Nit)

---

## What this proposes

This specification proposes a two-stage EF Core database migration (`0025_SchemaDriftAndUniqueIndexes` followed by `0026_CompositeAnnualForeignKeys`), along with corresponding entity configuration, repository, and importer updates, for Pencil2's local SQLCipher-encrypted SQLite database. Stage 1 (`0025`) backfills and enforces `NOT NULL` on `grades` audit timestamps to resolve model-snapshot DDL drift, adds case-insensitive (`NOCASE`) uniqueness on `users.name`, and closes `NULL` uniqueness bypasses in `teacher_teaching_assignments` (via eight disjoint filtered partial unique indexes) and `grades` (via `semester IS NULL` and `semester IS NOT NULL` partial unique indexes). Stage 2 (`0026`) adds composite `(id, school_year)` alternate keys on `teachers` and `students`, enforces `ON DELETE RESTRICT` foreign keys across annual child tables, catalog references, and `int`-keyed operational tables (using `MATCH SIMPLE` where IDs are nullable), marks `cycle_code` `NOT NULL` on `absences`, `absence_days`, and `class_session_status`, and adds SQLite `CHECK` constraints on three unvalidated primitive columns. It also removes `"school_year"` from `Student.UpdatableFields` and updates `SqliteImportTarget` to coerce orphaned optional references to `NULL` and normalize legacy short `cycle_code` values so `gestionScholaire3` imports remain compatible.

## How the existing system works, per this document

Pencil2 manages 54 tables in a SQLCipher-encrypted SQLite database (configured via `SqlitePragmaInterceptor`) using `Pencil2DbContext` across migrations `0001_Baseline` through `0024_TeacherProfileDetails`, combining tables evolved from the legacy Electron app `gestionScholaire3` with newer lookup catalogs, stage rule sets, import ledgers, and calculation issuances. `teachers` and `students` store one row per data school year, and their annual child tables carry both a single-column foreign key (`teacher_id` or `student_id`) and a `school_year` column inspected by queries and `SaveChanges` write guards such as `ClosedYearBackstop`, which currently leaves SQLite unable to block cross-year parent-child references. Several existing unique indexes include nullable columns (`teacher_teaching_assignments`, `class_session_status`, `grades`), permitting duplicate rows when those columns are `NULL`, while `users.name` has a non-unique `BINARY` index despite `EfUserCredentialStore` authenticating with `COLLATE NOCASE`. Multiple operational and ledger foreign keys are missing, `grades.created_at` and `grades.updated_at` remain nullable in SQLite DDL despite being `NOT NULL` in `Pencil2DbContextModelSnapshot`, and `absences`, `absence_days`, and `correspondence` retain `long?` `student_id` links enforced at the repository boundary rather than by SQLite foreign keys.

---

## Comprehension Findings

### S6-01 · 🟡 Major — `IBackupService` and Pre-Migration Backup Workflow Unlinked, Undefined, and Omitted from Implementation Plan
*   **Affected Scope**: Lines 79, 228, 234, 258–411 (`CUJ 1`, `Risks & Limits`, `Non-Functional Requirements`, `Detailed Implementation Plan`)
*   **Discrepancy Description & Rationale**: `IBackupService` and the pre-migration backup workflow are unlinked, undefined, and omitted from the implementation plan. Because `0025` and `0026` execute table rebuilds with `suppressTransaction: true` (no automatic SQLite multi-table rollback on mid-migration failure), `Risks & Limits` relies on requiring "an encrypted pre-migration backup via `IBackupService` before running `0025`/`0026` on existing databases" (`L228`), and `CUJ 1` states "The application creates a pre-migration backup and applies `0025_SchemaDriftAndUniqueIndexes` followed by `0026_CompositeAnnualForeignKeys`" (`L79`). However, `Target Files to Create/Modify` (`L258–L411`) lists no startup or migration-runner changes and provides no link or explanation of whether `IBackupService` is already invoked automatically before `MigrateAsync()` or is an unimplemented/manual prerequisite.

### S6-02 · 🟡 Major — Clarity Gaps in `0025` vs. `0026` Split, `class_session_status` Deduplication, and `users` Rebuild
*   **Affected Scope**: Lines 28, 55, 166, 217–218, 380–399 (`The Problem` #2, `Goals`, `Technical Plan` §2, `Alternatives Considered` C, `Detailed Implementation Plan` #24–#25)
*   **Discrepancy Description & Rationale**:
    *   `class_session_status` is flagged in `The Problem` #2 and `Goals` as allowing `NULL` `cycle_code` to bypass its partial unique index `(section, session_date, slot, school_year, cycle_code) WHERE deleted_at IS NULL`. Unlike `users.name`, `teacher_teaching_assignments`, and `grades` (which all have explicit deduplication steps in `0025`), neither `0025` nor `0026` specifies how pre-existing `class_session_status` rows that previously had `cycle_code IS NULL` are deduplicated if backfilling `cycle_code` from their owning `section` in `0026` (`L395`) produces colliding keys prior to enforcing `NOT NULL` and recreating the unique index.
    *   Alternative C (`L217–L218`) justifies splitting `0025` and `0026` to isolate non-FK index/drift cleanup from `PRAGMA foreign_keys = 0` / `suppressTransaction: true` table rebuilds, yet `0025` itself performs a `suppressTransaction: true` table rebuild of `grades` (`L384`), and `grades` is then rebuilt a second time in `0026` for foreign keys. Additionally, `0026` rebuilds `users` (`L398`) even though `0025` already deduplicates `users.name` and creates its `NOCASE` unique index (`L385`, `L387`), without explaining why `users` requires a `0026` rebuild.

### S6-03 · 🟡 Major — `SqliteImportTarget` Natural-Key Probing Mechanics Referenced Without Explanation
*   **Affected Scope**: Lines 86, 165, 167, 205, 211 (`CUJ 2`, `Technical Plan` §2, `Alternatives Considered` A & B)
*   **Discrepancy Description & Rationale**: The `SqliteImportTarget` natural-key probing mechanism (`FindNaturalKeyConflictAsync`, `ReadTargetMetadataAsync`) is referenced as a critical design constraint without explaining how it works. Line `165` states that indexing only non-null columns in the eight `teacher_teaching_assignments` partial unique indexes allows "EF Core model metadata and `SqliteImportTarget` natural-key probing [to] inspect only non-null values", and line `167` states that omitting `semester` from the `NULL`-semester `grades` indexes "ensures `SqliteImportTarget` pre-probes them cleanly instead of skipping rows containing `NULL`." A fresh reader without prior knowledge of `SqliteImportTarget` cannot tell why including a `NULL`-filtered column in the index key list causes `FindNaturalKeyConflictAsync` to skip probing, or how `ReadTargetMetadataAsync` translates EF Core metadata into pre-probe queries.

### S6-04 · 🟡 Major — Underspecified `0026` Pre-Rebuild Hygiene SQL Semantics
*   **Affected Scope**: Lines 395–397 (`Detailed Implementation Plan` #25: `0026_CompositeAnnualForeignKeys`)
*   **Discrepancy Description & Rationale**:
    *   Line `395` specifies backfilling `NULL`/empty `cycle_code` on `absences`, `absence_days`, and `class_session_status` "from owning student/section (soft-deleting unresolvable rows with `audit_log` provenance)". It does not explain how `absences` and `absence_days` resolve an owning `student` when `student_id` is `long?` and potentially orphaned, or whether `absences`/`absence_days`/`class_session_status` all have soft-delete (`deleted_at`) columns.
    *   Line `396` says to "clean orphaned required FKs (`login_attempts`, `grade_import_changes`, `grade_import_batches`) with `audit_log` entries" without stating whether "clean" means hard deletion or soft-deletion.
    *   Line `397` reconciles cross-year child mismatches across eight annual child tables "by aligning child `school_year` to the parent row when unique or logging to `audit_log` and soft-deleting conflicting rows", leaving "when unique" (which uniqueness constraint/scope is checked) and whether all eight child tables support `deleted_at` soft-deletion unstated.

### S6-05 · 🟡 Major — `RulePolicyWriteGuard` Named Without Definition
*   **Affected Scope**: Lines 68, 101, 153 (`Non-Goals`, `Technical Plan` diagram and `Domain & Guard Terms`)
*   **Discrepancy Description & Rationale**: `RulePolicyWriteGuard` is never defined. Under `Domain & Guard Terms` (`L153`), `ClosedYearBackstop`, `PublishedRuleRowGuard`, and `CalculationIssuanceGuard` are each defined inline (`L22`, `L153`), whereas `RulePolicyWriteGuard` is named in `Non-Goals`, the architecture diagram, and `Domain & Guard Terms` with no explanation of what writes it guards or how it differs from `PublishedRuleRowGuard` (only a brief mention in `Future Improvements`, `L251`, hints that it performs `RuleCyclePolicy` year checks).

### S6-06 · 🟢 Nit — Unlinked or Undefined Project Symbols, Constants, and Forward References
*   **Affected Scope**: Lines 30, 42, 49, 59, 190, 205, 308, 378, 384 (`The Problem`, `Goals`, `Technical Plan` §3, `Alternatives Considered` A, `Detailed Implementation Plan` #9, #23, #24)
*   **Discrepancy Description & Rationale**: Several project-specific symbols, terms, and constants lack inline definitions or links on first use:
    *   `EfIdentityStores` (`L30`) and `FindInvalidEnum` (`L49`) are unlinked code identifiers.
    *   `GradeLookupConfiguration` (`L42`) is referenced long before its file (`LookupChildEntityConfigurations.cs`) is identified at line `304`.
    *   `Student.UpdatableFields` (`L59`) is referenced in `Goals` before its role as a repository field-update allowlist (`EfStudentRepository.ApplyField`) is explained at lines `161` and `268`.
    *   `NullCoercions` (`L190`, `L378`) is not defined (e.g., as a counter property on `SqliteImportTarget` or its import result/telemetry object).
    *   `ImportTables.MapLegacyCycleCode` (`L190`, `L378`) and "short `cycle_code` values" are unlinked with no example of the legacy vs. canonical values.
    *   The codebase's `empty-is-NULL` boundary (`L205`) is referenced without definition or link.
    *   `ix_teacher_teaching_assignments_uniq_000` through `ix_teacher_teaching_assignments_uniq_111` (`L308`) do not state the bit-position order across `(LevelCode, Section, SubjectCode)` or whether `1` represents `NOT NULL` or `NULL`.
    *   The hardcoded timestamp `'2026-10-31T00:00:00.000Z'` used to backfill `grades.created_at`/`updated_at` in `0025` (`L384`) has no brief explanation of its origin.
