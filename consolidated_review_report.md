# Consolidated EGM Review Report (Round 2)

*   **Target Document**: [database-schema-integrity-and-hardening.md](file:///d:/Projects/dotnetschool/docs/designs/database-schema-integrity-and-hardening.md) (423 lines)
*   **Semantic Split**: `FeatureRange: 1..255`, `DetailedRange: 256..423`
*   **Consolidation Date**: 2026-11-16
*   **Consolidated Summary**: **4 🔴 Blockers**, **10 🟡 Majors**, **3 🟢 Nits** (17 deduplicated items consolidated from 44 raw findings across Stages 5–9)

---

## Reviewer Status

| Stage | Scope | Persona(s) | Status | Raw Findings | Report |
| :--- | :--- | :--- | :--- | :--- | :--- |
| Stage 5 | Full spec (`1..423`) | `egm-zoom-out`, `egm-inventive-catalyst` | Completed | 1 🔴 Blocker, 4 🟡 Major, 1 🟢 Nit (6) | [zoom_out_report.md](file:///d:/Projects/dotnetschool/zoom_out_report.md) |
| Stage 6 | Full spec (`1..423`, isolated) | `egm-comprehension` | Completed | 0 🔴 Blocker, 5 🟡 Major, 1 🟢 Nit (6) | [comprehension_report.md](file:///d:/Projects/dotnetschool/comprehension_report.md) |
| Stage 7 | `FeatureRange` (`1..255`) | `egm-design`, `egm-structural`, `egm-style` | Completed | 1 🔴 Blocker, 11 🟡 Major, 3 🟢 Nit (15) | [critic_report.md](file:///d:/Projects/dotnetschool/critic_report.md) |
| Stage 8 | Coherence (`1..255` vs `256..423`) | `egm-zoom-out` | Completed | 2 🔴 Blocker, 3 🟡 Major, 1 🟢 Nit (6) | [intermediate_zoom_out_report.md](file:///d:/Projects/dotnetschool/intermediate_zoom_out_report.md) |
| Stage 9 | `DetailedRange` (`256..423`) | `egm-codebase-details`, `egm-implementation-readiness`, `egm-style` | Completed | 3 🔴 Blocker, 5 🟡 Major, 3 🟢 Nit (11) | [implementation_readiness_report.md](file:///d:/Projects/dotnetschool/implementation_readiness_report.md) |

---

## Stage 6 Comprehension Paraphrase

*   **Intent Alignment**: Stage 6 accurately paraphrases the two-stage migration plan (`0025` drift/index fixes followed by `0026` composite annual FKs, `cycle_code` non-null enforcement, `CHECK` constraints, `Student.UpdatableFields` lock, and `SqliteImportTarget` hardening) and the existing 54-table SQLCipher SQLite + `SaveChanges` architecture.
*   **Full Verbatim Paraphrase**: See [comprehension_report.md](file:///d:/Projects/dotnetschool/comprehension_report.md#L10-L16).

---

## 🔴 Blockers (Must Fix Before Implementation)

### C-01 · `SqliteImportTarget.FindNaturalKeyConflictAsync` Filter-Blindness, `(id, school_year)` Alternate Keys, & Filtered Unique Index Proliferation
*   **Consolidated Sources**: `S5-01`, `S5-06`, `S6-03`, `S7-01`, `S7-12`, `S8-01`, `S9-01`
*   **Affected Scope**: `Goals` (`L55`), `CUJ 2` (`L82–L86`), `Technical Plan §2–3` (`L165–L167`, `L190`), `Alternatives Considered A–B` (`L202–L211`), `Target File #9` (`L304–L308`), `Target File #23` (`L375–L378`), `Target File #24` (`L386–L387`)
*   **Summary & Evidence**:
    *   In [SqliteImportTarget.cs](file:///d:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs#L447-L461) and [`FindNaturalKeyConflictAsync`](file:///d:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs#L844-L907), natural-key pre-probing skips an index only when one of its indexed `key.Columns` resolves to `null` (`if (hasNull) continue;`) and **never evaluates `key.Filter` against the incoming row**. Because the proposed 8 disjoint filtered unique indexes on `teacher_teaching_assignments` (`uniq_000`–`111`) and the `null_semester` partial unique indexes on `grades` omit `NULL`-filtered columns from their indexed column lists, incoming rows with non-null `level_code`/`section`/`subject_code` or `semester = 'S1'` will pass `hasNull == false`, probe narrower `NULL`-bucket indexes (`uniq_000`, `ix_grades_*_null_semester_active`), and trigger false-positive `duplicate natural key` rejections.
    *   Additionally, `ReadNaturalKeys` (`SqliteImportTarget.cs:1139-1147`) registers every non-PK `IKey` as a natural-key probe, which will pick up the new `(id, school_year)` alternate keys on `teachers` and `students`.
    *   Creating 8 filtered unique indexes and preparing 8 probe statements on `teacher_teaching_assignments` (and 4 on `grades`) solely to satisfy `FindNaturalKeyConflictAsync` is an unnecessary false compromise (`S5-06`, `S8-01`) once `SqliteImportTarget.cs` (already modified in Item 23) evaluates `Filter` / NULL-safe `IS` predicates or supports a single `IFNULL(col, char(0))` expression index.
*   **Required Resolution**:
    *   Update `SqliteImportTarget.ReadNaturalKeys` to exclude `(id, school_year)` alternate keys, and update `FindNaturalKeyConflictAsync` / probe selection to evaluate `NaturalKey.Filter` (or `IS`-based NULL-safe probing) against incoming rows—or replace the 8-index matrix on `teacher_teaching_assignments` with a single `IFNULL(col, char(0))` unique index + explicit NULL-safe probe registration.
    *   Explain `FindNaturalKeyConflictAsync`/`ReadTargetMetadataAsync` filter mechanics in `Technical Plan §2` (`S6-03`) and calibrate `L165`/`L167` (`S7-12`).

### C-02 · Contradictory `0025` vs `0026` Split: Duplicate Non-Transactional `grades` Rebuild, Unexplained `users` Rebuild, Missing `class_session_status` Dedupe, & `0025` Snapshot Boundary
*   **Consolidated Sources**: `S5-02`, `S6-02`, `S7-04`, `S8-02`, `S8-06`
*   **Affected Scope**: `Overview` (`L13`), `The Problem #2` (`L28`), `Goals` (`L55`), `Technical Plan` (`L96`, `L166`, `L194`), `Alternatives Considered C` (`L214–L218`), `Risks & Limits` (`L228`), `Target File #24` (`L380–L387`), `Target File #25` (`L389–L398`)
*   **Summary & Evidence**:
    *   `Alternative C` (`L214–L218`) justifies splitting `0025` from `0026` to isolate non-FK index/drift cleanup from `PRAGMA foreign_keys = 0` / `suppressTransaction: true` table rebuilds. Yet Item 24 (`0025`, `L384`) executes a `suppressTransaction: true` rebuild of `grades` just for `NOT NULL` timestamps, and Item 25 (`0026`, `L398`) rebuilds `grades` a second time for its new FKs.
    *   `0025` deduplicates `users.name` and creates `IX_users_name` (`COLLATE NOCASE`, `L387`), while `0026` rebuilds `users` (`L398`) even though `users` gains no AK or FK in `0026`—only `.UseCollation("NOCASE")` column DDL from Item 18 (`L353`).
    *   Item 24 (`L380`) omits `Pencil2DbContextModelSnapshot.cs (Modify)` at the `0025` boundary.
    *   Neither `0025` nor `0026` specifies deduplication for pre-existing `class_session_status` rows that previously had `cycle_code IS NULL` if `0026` backfill (`L395`) produces colliding `(section, session_date, slot, school_year, cycle_code)` keys (`S6-02`).
*   **Required Resolution**:
    *   Keep `0025` strictly transactional (timestamp `UPDATE` backfill, deduplication, and indexes without rebuilding `grades`) and fold `grades`'s `NOT NULL` timestamp DDL into `0026`'s single rebuild (or consolidate `0025`+`0026` into one pre-backed-up rebuild migration), align `users` rebuild vs `NOCASE` index placement and `ModelSnapshot` updates, and specify `class_session_status` pre-index deduplication after `cycle_code` backfill.

### C-03 · `teacher_teaching_assignments` Has No `updated_at` or `deleted_at` Column for `0025` Deduplication
*   **Consolidated Sources**: `S9-02`
*   **Affected Scope**: `Detailed Implementation Plan` Item #24 (`L386`)
*   **Summary & Evidence**:
    *   Item 24 (`L386`) instructs deduplicating `teacher_teaching_assignments` null-scope rows by "retaining latest `updated_at` then lowest `id`" and setting `deleted_at`. Per [LookupChildEntityConfigurations.cs](file:///d:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs#L181-L209), `TeacherTeachingAssignment` only has `decided_at` (`TEXT NULL`) and `is_active`; it has no `created_at`, `updated_at`, or `deleted_at` column. Raw deduplication SQL referencing `updated_at` will fail at runtime with `no such column: updated_at`.
*   **Required Resolution**:
    *   Specify the survivor rule on `teacher_teaching_assignments` using existing columns (e.g., `is_active DESC, decided_at DESC, id ASC`) and specify hard `DELETE` (with `audit_log` provenance) for evicted duplicate assignments, limiting `updated_at DESC, id ASC` and `deleted_at` soft-deletion to `grades`.

### C-04 · `0026` Hygiene SQL Prescribes Soft-Deletion on Non-Soft-Deletable Tables & Fails SQLite `NOT NULL` / FK Checks
*   **Consolidated Sources**: `S6-04`, `S8-03`, `S9-03`
*   **Affected Scope**: `CUJ 1` (`L80`), `Detailed Implementation Plan` Item #25 (`L395–L397`)
*   **Summary & Evidence**:
    *   Item 25 hygiene step 2 (`L395`) soft-deletes unresolvable `absences`/`absence_days`/`class_session_status` rows with `cycle_code IS NULL`/`''`, and step 4 (`L397`) soft-deletes conflicting rows across eight child tables including `teacher_teaching_assignments` and `teacher_cycle_affiliations`. Neither `teacher_teaching_assignments` nor `teacher_cycle_affiliations` has a `deleted_at` column (`LookupChildEntityConfigurations.cs:181-279`), nor do `login_attempts`, `grade_import_changes`, or `grade_import_batches` (`L396`, `"clean"`).
    *   SQLite enforces `NOT NULL`, `FOREIGN KEY`, and `PRAGMA foreign_key_check` across **all** rows regardless of `deleted_at`. Leaving soft-deleted rows with `cycle_code IS NULL` or mismatched `(student_id, school_year)` / `(teacher_id, school_year)` will crash the `0026` rebuilds. Also, `L397` leaves `"when unique"` undefined, and `absences`/`absence_days` (`L395`) does not explain resolving `owning student` when `student_id` is `long?` nullable/orphaned (`S6-04`).
*   **Required Resolution**:
    *   Change `0026` hygiene steps 2, 3 (`login_attempts`, `grade_import_changes`, `grade_import_batches`), and 4 to hard `DELETE` unresolvable/unreconcilable rows after logging pre-delete payloads to `audit_log` (deleting dependent `teacher_qualifications` / `teacher_service_history` rows before deleting any conflicting `teacher_profile_details` row).
    *   Define `"when unique"` explicitly in step 4 and explain how `absences`/`absence_days` resolve `cycle_code` when `student_id` is null or orphaned (`student_code` + `school_year` vs hard-delete).

---

## 🟡 Majors (Architectural, Semantic, & Implementation Gaps)

### C-05 · Unsafe `ImportTables.MapLegacyCycleCode` Usage, Spurious `correspondence` Check, `NullCoercions` Conflation, & `SqliteImportTarget` Ordering
*   **Consolidated Sources**: `S5-03`, `S7-03`, `S8-05`, `S9-04`, `S9-05`
*   **Affected Scope**: `The Problem` (`L51`), `Technical Plan §3` (`L190`), `Target File #23` (`L378`), `Target File #27` (`L410`)
*   **Summary & Evidence**:
    *   [`ImportTables.MapLegacyCycleCode`](file:///d:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Importer/ImportTables.cs#L146-L161) maps `null`/whitespace to `CycleCodes.Qualifiant` (`"secondary_qualifiant"`) and passes unrecognized non-empty values through unchanged. Applying it unconditionally coerces intentional `NULL`s on nullable `correspondence` and `compensation_tracking` to `"secondary_qualifiant"` and bypasses `LookupStudentCycleAsync` fallback on `absences`.
    *   `L190`/`L378` include `correspondence` in the `student_id`/`teacher_id`/`subject_code` orphan check even though `correspondence_letters` (`CorrespondenceLetterEntityConfiguration.cs:15-28`) has no `teacher_id` or `subject_code` and its `student_id` intentionally has no FK (`S8-05`).
    *   `L378` does not integrate orphan nullification into `ResolveValue` before `FindNaturalKeyConflictAsync` runs (`WriteBatchAsync:283-294`) or specify whether soft-deleted `students`/`teachers` satisfy existence checks (`S9-05`), and counting orphaned FK IDs in `NullCoercions` conflates blank formatting with referential data loss (`S8-05`).
*   **Required Resolution**:
    *   Apply `MapLegacyCycleCode` only to non-whitespace values (preserving `NULL` on `correspondence`/`compensation_tracking`, running after `LookupStudentCycleAsync` on `absences`, and defining unknown-code nullification vs rejection); remove `correspondence` from `student_id`/`teacher_id`/`subject_code` orphan checks; wire orphan checks into `ResolveValue` *before* `FindNaturalKeyConflictAsync`; specify soft-delete handling for parent existence checks; and track orphaned FK nullifications separately from blank `NullCoercions`.

### C-06 · Missing `IBackupService` Pre-Migration Invocation Architecture & Failure Mode
*   **Consolidated Sources**: `S6-01`, `S7-05`, `S7-14`
*   **Affected Scope**: `CUJ 1` (`L79`), `Technical Plan` (`L94–L199`), `Risks & Limits` (`L228`), `Non-Functional Requirements` (`L234`), `Target Files` (`L258–L411`)
*   **Summary & Evidence**:
    *   Because `0025`/`0026` table rebuilds run with `suppressTransaction: true`, the spec relies on encrypted pre-migration backups via `IBackupService` as its primary rollback defense (`L79`, `L228`, `L234`), yet `Technical Plan` and `Target Files` contain no startup hook, migration wrapper, or failure-mode behavior for `IBackupService`.
*   **Required Resolution**:
    *   Specify the component/startup call site (and Target File, or cite existing caller if already wired) that runs `IBackupService` prior to `MigrateAsync()`, define behavior when backup fails or migrations run via EF CLI, and calibrate `L79`/`L234`.

### C-07 · Plain `string` Status Columns Misclassified & Unnecessary Primitive `CHECK` Constraints Contradicting Project Policy
*   **Consolidated Sources**: `S7-02`, `S7-13`, `S8-04`
*   **Affected Scope**: `The Problem #4` (`L43`, `L49–L51`), `Non-Goals` (`L67`), `Technical Plan §4` (`L195–L198`), `Target Files #4, #19, #25, #27` (`L278`, `L358`, `L394`, `L410`)
*   **Summary & Evidence**:
    *   `L49–L50`, `L67`, and `L195` misclassify `calculation_issuances.status`, `unresolved_reference.status`, and `class_session_status.status` as converter-backed enums validated by EF value converters and `SqliteImportTarget.FindInvalidEnum`; all three are plain `string` columns (`FindInvalidEnum` skips non-`Enum` properties).
    *   Conversely, `school_years.state` already has the `SchoolYearState` enum (`SchoolYearCalendar.cs:10-16`), and `teacher_profile_details.reference_weekly_hours` already has `TeacherWorkloadReference.IsValid(int?)` (`TeacherProfileDetails.cs:77-96`), so adding SQLite `CHECK` constraints (`CK_school_years_state`, `CK_teacher_profile_details_reference_weekly_hours`) violates the no-enum-`CHECK` policy adopted in `Non-Goals` (`L67`).
*   **Required Resolution**:
    *   Use an EF Core `SchoolYearState` value converter on `SchoolYearRow.State` instead of `CK_school_years_state` (and keep `TeacherWorkloadReference.IsValid` instead of `CK_teacher_profile_details_reference_weekly_hours`), and accurately describe why plain `string` status columns (`calculation_issuances.status`, `unresolved_reference.status`, `class_session_status.status`) are included or excluded (`S7-02`, `S7-13`).

### C-08 · Speculative `ON DELETE RESTRICT` FKs and Hygiene Mutation on Immutable Snapshots (`calculation_issuances`) and Transient Imports (`support_sessions`)
*   **Consolidated Sources**: `S5-04`
*   **Affected Scope**: `Technical Plan §3` (`L184–L188`), `Target Files #17, #22, #25` (`L345–L348`, `L370–L373`, `L396`)
*   **Summary & Evidence**:
    *   `calculation_issuances` is an immutable calculation audit snapshot (`L153`), analogous to `rule_change_log` (which intentionally omits FKs so audit history survives draft deletions). Attaching `ON DELETE RESTRICT` FKs (`students`, `stage_rule_sets`) and mutating orphaned `student_id`/`rule_set_id` via `0026` hygiene SQL (`L396`) alters immutable historical snapshots and couples them to parent/draft lifecycles.
    *   [SupportSessionEntityConfiguration.cs](file:///d:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/SupportSessionEntityConfiguration.cs#L1-L6) marks `support_sessions` as a transient read-only legacy copy intentionally omitting strict DB constraints; rebuilding it for a composite `(teacher_id, school_year)` FK adds migration and import churn.
*   **Required Resolution**:
    *   Align `calculation_issuances` with the `rule_change_log` boundary (or remove snapshot mutation in `0026` hygiene) and confirm whether `support_sessions` warrants a schema rebuild given its read-only transient design.

### C-09 · `users.name` Column-Level `NOCASE` Collation Ambiguity, Deterministic Rename Rule, & Lockout Risk
*   **Consolidated Sources**: `S7-07`, `S9-06`
*   **Affected Scope**: `The Problem` (`L30`), `Goals` (`L55`), `CUJ 1` (`L80`), `Technical Plan §2` (`L168`), `Risks & Limits` (`L228`), `Target Files #18, #24, #25` (`L353`, `L385`, `L387`, `L398`)
*   **Summary & Evidence**:
    *   `SqliteImportTarget.FindNaturalKeyConflictAsync` queries `WHERE "name" = $k0` without an explicit `COLLATE NOCASE` clause, requiring column-level `.UseCollation("NOCASE")` on `UserAccount.Name` (not index-only collation) for case-insensitive behavior, alongside documenting ASCII-only folding and active-account lockout risk when deduplicating by lowest `id` (`S7-07`).
    *   Item 24 (`L385`) leaves `"disabling/renaming duplicate names"` open—an unfiltered `UNIQUE` index (`IX_users_name`) fails unless duplicate names are renamed (not merely `disabled = 1`)—and `0025` vs `0026` conflict on whether `IX_users_name` uses expression `COLLATE NOCASE` in `0025` before column rebuild in `0026` (`S9-06`).
*   **Required Resolution**:
    *   Specify column-level `NOCASE`, exact deterministic rename format (e.g., `name || '_dup_' || id` + `disabled = 1`), `0025`/`0026` DDL alignment (see `C-02`), and account-lockout mitigation in `Risks & Limits`.

### C-10 · Missing `audit_log` Column Contract & Redaction Rules for `0025`/`0026` Migration SQL
*   **Consolidated Sources**: `S9-07`
*   **Affected Scope**: `Target Files #24, #25` (`L385`, `L386`, `L394–L397`)
*   **Summary & Evidence**:
    *   Six raw SQL deduplication/hygiene steps insert into `audit_log` without specifying `action` (`AuditAction` enum strings `'Updated'`/`'Deleted'`/`'Purged'` per `AuditEntityConfiguration.cs:13-25`), `utc_at` (`strftime('%Y-%m-%dT%H:%M:%fZ', 'now')`), `entity_type`, `entity_id`, `actor_user_id = NULL`, `reason`, or `.IsAuditRedacted()` exclusions (`users.password_hash`, `student_profile_data.data_json`). Non-enum `action` strings will break EF Core reads of `AuditLog`.
*   **Required Resolution**:
    *   Define the shared `INSERT INTO audit_log` SQL column contract and explicitly exclude redacted columns from serialized row payloads.

### C-11 · Incomplete `0026` Normalization Fallbacks, `class_session_status`/`cycles` Seed Defaults, Cascade Order, & Rebuilt Table List
*   **Consolidated Sources**: `S9-08`
*   **Affected Scope**: `Target File #25` (`L394–L398`)
*   **Summary & Evidence**:
    *   Step 1 (`L394`) omits concrete fallback values for invalid `school_years.state`, `teacher_qualifications.kind`, and `reference_weekly_hours` (if retained per `C-07`).
    *   Step 2 (`L395`) omits `class_session_status` resolution when `sections` is missing/ambiguous, `cycles` seed column values (`label_ar`, `sort_order`, `is_active`, `created_at`, `updated_at`), and invalid `cycle_code` cleanup on `rule_cycle_policies`, `calculation_issuances`, and `grade_import_batches`.
    *   Step 3 (`L396`) omits explicit composite-pair validation (`(student_id, school_year)`, `(teacher_id, school_year)`, `(student_id, data_school_year)`) and FK teardown ordering (`grades.import_batch_id`/`import_batches.grade_batch_id`/`grade_import_changes` before deleting `grade_import_batches`).
    *   `L398` omits the explicit list of all tables rebuilt in `0026` and explicit index/`CHECK`/FK preservation.
*   **Required Resolution**:
    *   Specify exact fallback defaults, missing-table seed columns, complete `cycles`-FK cleanup coverage, composite FK pair checks, `grade_import_batches` deletion order, and the exact enumerated list of `0026` rebuilt tables.

### C-12 · Asymmetric Immutability & Nullability Guards (`Teacher.SchoolYear`, `ICycleScoped.CycleCode`)
*   **Consolidated Sources**: `S7-06`
*   **Affected Scope**: `Goals` (`L59`), `Technical Plan §1–3` (`L159–L161`, `L166`, `L175–L177`)
*   **Summary & Evidence**:
    *   `"school_year"` is removed from `Student.UpdatableFields` to protect `students(id, school_year)`, while `teachers` gains the same `(id, school_year)` alternate key without auditing/guarding `Teacher.SchoolYear` mutation paths; simultaneously, `absences`, `absence_days`, and `class_session_status` make `cycle_code` `NOT NULL` in SQLite while keeping `string? CycleCode` on `ICycleScoped`.
*   **Required Resolution**:
    *   Audit and document `Teacher.SchoolYear` write immutability and add save-time/repository validation (or document risk) for null `ICycleScoped.CycleCode` on those three entities.

### C-13 · Unlisted `cycle_code` / `school_year` Non-Goals & Legacy Cross-Year H23 Import Rejections
*   **Consolidated Sources**: `S7-08`
*   **Affected Scope**: `The Problem` (`L37`), `Non-Goals` (`L61–L68`), `Technical Plan §3` (`L172–L188`), `Risks & Limits` (`L226–L231`)
*   **Summary & Evidence**:
    *   Mapped tables carrying un-FK'd `cycle_code` (`student_files`, `student_movements`, `student_profile_data`, `timetable_data`) and `*.school_year` columns are omitted from `Non-Goals`, and `ImportTables.OrderedTables` child imports (`student_files`, `student_movements`, `teacher_aliases`, `teacher_cycle_affiliations`, `teacher_teaching_assignments`) with cross-year legacy parent IDs will now trigger per-row H23 rejections in `SqliteImportTarget`.
*   **Required Resolution**:
    *   Enumerate excluded `cycle_code`/`school_year` columns in `Non-Goals` and document H23 per-row rejections for cross-year legacy child imports in `Risks & Limits`.

### C-14 · Undefined `RulePolicyWriteGuard` & Solution Framing Embedded in `## The Problem`
*   **Consolidated Sources**: `S6-05`, `S7-09`
*   **Affected Scope**: `The Problem` (`L48–L51`), `Non-Goals` (`L68`), `Technical Plan` (`L101`, `L153`)
*   **Summary & Evidence**:
    *   `RulePolicyWriteGuard` (`L68`, `L101`, `L153`) is never defined alongside `ClosedYearBackstop`, `PublishedRuleRowGuard`, and `CalculationIssuanceGuard` (`S6-05`). Meanwhile, `**Counter-Argument and Trade-Off Analysis**:` (`L48–L51`) embeds proposed solution design inside `## The Problem` (`S7-09`).
*   **Required Resolution**:
    *   Define `RulePolicyWriteGuard` inline in `Domain & Guard Terms` (`L153`) and move the `Counter-Argument and Trade-Off Analysis` block into `Technical Plan` or `Alternatives Considered`.

---

## 🟢 Nits (Configuration Precision, Test Coverage, & Editorial Polish)

### C-15 · Explicit `.IsRequired()` on `SchoolYear` (`StudentFile` / `StudentMovement`) & Filtered Index Bit Ordering
*   **Consolidated Sources**: `S5-05`, `S9-09`
*   **Affected Scope**: `Target Files #6, #7, #9` (`L285–L293`, `L308`)
*   **Summary & Action**: Mark `SchoolYear` `.IsRequired()` in `StudentFileEntityConfiguration` and `StudentMovementEntityConfiguration` (`S5-05`), and state the 3-bit mapping across `(LevelCode, Section, SubjectCode)` (`000`–`111`, no `deleted_at IS NULL` filter) on `teacher_teaching_assignments` (`S9-09`).

### C-16 · `SchemaIntegrityConstraintTests` Coverage Additions
*   **Consolidated Sources**: `S9-10`
*   **Affected Scope**: `Target File #27` (`L405–L410`)
*   **Summary & Action**: Add integration tests for `Student.UpdatableFields` / `EfStudentRepository.UpdateFieldsAsync` ignoring `"school_year"`, cross-bucket `SqliteImportTarget` filtered-index probing (`grades` `semester = 'S1'` vs `NULL`, mixed `teacher_teaching_assignments`), null `cycle_code` preservation on `correspondence`/`compensation_tracking`, and `AuditLog` deserialization/redaction post-migration.

### C-17 · Inline Definitions, Cross-References, & Structural/Style Cleanup
*   **Consolidated Sources**: `S6-06`, `S7-10`, `S7-11`, `S7-15`, `S9-11`
*   **Affected Scope**: `L30`, `L42`, `L49`, `L59`, `L153`, `L165`, `L190`, `L205`, `L230`, `L235`, `L250`, `L308`, `L378`, `L384`, `L398`, `L410`
*   **Summary & Action**:
    *   Define/link `EfIdentityStores`, `FindInvalidEnum`, `GradeLookupConfiguration`, `NullCoercions`, `empty-is-NULL`, short vs canonical `cycle_code` examples, and `'2026-10-31T00:00:00.000Z'` origin (`S6-06`).
    *   Add `**Mitigation**:` to `L230` (`S7-10`) and replace `$2^3$` LaTeX on `L165` with plain text (`S7-11`).
    *   Split `L153`, drop duplicated `.IsAuditRedacted()` list across `L153`/`L235`, narrow actor-ID string phrasing on `L250` to `calculation_issuances.actor_user_id` (`S7-15`), remove `"explicitly named"` (`L308`), standardize `"filtered partial unique indexes"`, and bullet Items 23 & 27 (`S9-11`).

---

## Traceability Matrix (All 44 Raw Findings Mapped)

| Raw ID | Stage | Raw Severity | Persona(s) | Consolidated ID | Final Severity |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `S5-01` | Stage 5 | 🔴 Blocker | `egm-zoom-out` | `C-01` | 🔴 Blocker |
| `S5-02` | Stage 5 | 🟡 Major | `egm-zoom-out` | `C-02` | 🔴 Blocker |
| `S5-03` | Stage 5 | 🟡 Major | `egm-zoom-out` | `C-05` | 🟡 Major |
| `S5-04` | Stage 5 | 🟡 Major | `egm-zoom-out` | `C-08` | 🟡 Major |
| `S5-05` | Stage 5 | 🟢 Nit | `egm-zoom-out` | `C-15` | 🟢 Nit |
| `S5-06` | Stage 5 | 🟡 Major | `egm-inventive-catalyst` | `C-01` | 🔴 Blocker |
| `S6-01` | Stage 6 | 🟡 Major | `egm-comprehension` | `C-06` | 🟡 Major |
| `S6-02` | Stage 6 | 🟡 Major | `egm-comprehension` | `C-02` | 🔴 Blocker |
| `S6-03` | Stage 6 | 🟡 Major | `egm-comprehension` | `C-01` | 🔴 Blocker |
| `S6-04` | Stage 6 | 🟡 Major | `egm-comprehension` | `C-04` | 🔴 Blocker |
| `S6-05` | Stage 6 | 🟡 Major | `egm-comprehension` | `C-14` | 🟡 Major |
| `S6-06` | Stage 6 | 🟢 Nit | `egm-comprehension` | `C-17` | 🟢 Nit |
| `S7-01` | Stage 7 | 🔴 Blocker | `egm-design` | `C-01` | 🔴 Blocker |
| `S7-02` | Stage 7 | 🟡 Major | `egm-design` | `C-07` | 🟡 Major |
| `S7-03` | Stage 7 | 🟡 Major | `egm-design` | `C-05` | 🟡 Major |
| `S7-04` | Stage 7 | 🟡 Major | `egm-design` | `C-02` | 🔴 Blocker |
| `S7-05` | Stage 7 | 🟡 Major | `egm-design` | `C-06` | 🟡 Major |
| `S7-06` | Stage 7 | 🟡 Major | `egm-design` | `C-12` | 🟡 Major |
| `S7-07` | Stage 7 | 🟡 Major | `egm-design` | `C-09` | 🟡 Major |
| `S7-08` | Stage 7 | 🟡 Major | `egm-design` | `C-13` | 🟡 Major |
| `S7-09` | Stage 7 | 🟡 Major | `egm-structural` | `C-14` | 🟡 Major |
| `S7-10` | Stage 7 | 🟢 Nit | `egm-structural` | `C-17` | 🟢 Nit |
| `S7-11` | Stage 7 | 🟢 Nit | `egm-structural` | `C-17` | 🟢 Nit |
| `S7-12` | Stage 7 | 🟡 Major | `egm-style` | `C-01` | 🔴 Blocker |
| `S7-13` | Stage 7 | 🟡 Major | `egm-style` | `C-07` | 🟡 Major |
| `S7-14` | Stage 7 | 🟡 Major | `egm-style` | `C-06` | 🟡 Major |
| `S7-15` | Stage 7 | 🟢 Nit | `egm-style` | `C-17` | 🟢 Nit |
| `S8-01` | Stage 8 | 🔴 Blocker | `egm-zoom-out` | `C-01` | 🔴 Blocker |
| `S8-02` | Stage 8 | 🔴 Blocker | `egm-zoom-out` | `C-02` | 🔴 Blocker |
| `S8-03` | Stage 8 | 🟡 Major | `egm-zoom-out` | `C-04` | 🔴 Blocker |
| `S8-04` | Stage 8 | 🟡 Major | `egm-zoom-out` | `C-07` | 🟡 Major |
| `S8-05` | Stage 8 | 🟡 Major | `egm-zoom-out` | `C-05` | 🟡 Major |
| `S8-06` | Stage 8 | 🟢 Nit | `egm-zoom-out` | `C-02` | 🔴 Blocker |
| `S9-01` | Stage 9 | 🔴 Blocker | `egm-codebase-details` | `C-01` | 🔴 Blocker |
| `S9-02` | Stage 9 | 🔴 Blocker | `egm-codebase-details` | `C-03` | 🔴 Blocker |
| `S9-03` | Stage 9 | 🔴 Blocker | `egm-codebase-details` | `C-04` | 🔴 Blocker |
| `S9-04` | Stage 9 | 🟡 Major | `egm-codebase-details` | `C-05` | 🟡 Major |
| `S9-05` | Stage 9 | 🟡 Major | `egm-implementation-readiness` | `C-05` | 🟡 Major |
| `S9-06` | Stage 9 | 🟡 Major | `egm-implementation-readiness` | `C-09` | 🟡 Major |
| `S9-07` | Stage 9 | 🟡 Major | `egm-implementation-readiness` | `C-10` | 🟡 Major |
| `S9-08` | Stage 9 | 🟡 Major | `egm-implementation-readiness` | `C-11` | 🟡 Major |
| `S9-09` | Stage 9 | 🟢 Nit | `egm-implementation-readiness` | `C-15` | 🟢 Nit |
| `S9-10` | Stage 9 | 🟢 Nit | `egm-implementation-readiness` | `C-16` | 🟢 Nit |
| `S9-11` | Stage 9 | 🟢 Nit | `egm-style` | `C-17` | 🟢 Nit |
