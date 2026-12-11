# Pencil2 SQLite database audit

**Phase 1 · Read-only discovery · 6 December 2026**

The encrypted database passed SQLite’s integrity check and all 74 declared foreign keys passed validation. Grade and justified-absence validation is the first hardening priority while both grade tables are empty. The next priorities are scoped transfer links, soft-deletion rules, and the audit and closed-year controls on school-file records. Of 25 Massar transfers, 15 are legitimately pending a roster match. Their nullable movement link must be preserved.

## Scope and method

The target was the installed desktop application’s default database, `%LOCALAPPDATA%\Pencil2\pencil2.db` (5,951,488 bytes). The repository also contains development and test databases. All data counts below come from the installed database. The application supports a configured path override. [AppHostFactory.cs L32](../../dotnet/src/Pencil2.App/Services/AppHostFactory.cs#L32)

The audit used the application’s Windows-account unlock and SQLCipher provider. It held a read-only file handle that excluded writers, checked for journal sidecars, and opened an unpooled immutable connection. Discovery did not start the application, execute migrations, run maintenance pragmas, or change school records. The report contains schema metadata, source references, and aggregate counts. The scope of the source inventory is the current .NET application, its tools and tests, and relevant SQL outside the runtime.

## Live checks

| Check | Observed result |
|---|---|
| Database stack | SQLite 3.39.2, SQLCipher 4.5.2 community, EF Core SQLite 10.0.12, and direct Microsoft.Data.Sqlite commands |
| `PRAGMA integrity_check` | `ok` |
| `PRAGMA foreign_key_check` | 0 rows |
| `PRAGMA foreign_keys` | `1` on the audit connection. The production EF interceptor applies the key and enables FKs on synchronous and asynchronous opens. [Pencil2DbContextFactory.cs L29](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContextFactory.cs#L29) |
| `PRAGMA journal_mode` | `delete` on the immutable audit connection. The decrypted database header had read/write version bytes **2/2**, confirming persisted WAL format. Production connection setup also requests WAL. [SqliteConnectionFactory.cs L58](../../dotnet/src/Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs#L58) · [SQLite file format](https://www.sqlite.org/fileformat.html#file_format_version_numbers) |
| Migration state | `PRAGMA user_version = 0`. EF tracks 32 applied migrations in `__EFMigrationsHistory`, through `0032_SchoolFileCorrespondence`. The revised `0025` and `0026` entries are present. The EF lock table is empty. |
| Objects | 61 application tables, 2 EF tables, 1 SQLite sequence table, 821 columns, 148 explicit indexes, 14 automatic indexes, 0 persistent views, and 0 persistent triggers |
| Declared FK actions | All 74 constraints report `ON DELETE RESTRICT` and `ON UPDATE NO ACTION`. Composite keys count once per constraint. |
| Rows | 4,874 application rows, including 1,775 student records, 89 teachers, 47 sections, and 2,181 audit events. EF and SQLite internal tables add 67 rows. |

## Findings and proposed fixes

Severity indicates the impact if the stated condition occurs. Data counts are from the Phase 1 snapshot. Source findings identify what the current code permits. Phase 2 will measure prevalence.

| Severity | Finding | Evidence | Proposed fix or decision |
|---|---|---|---|
| High · first priority | Grade and justified-absence rules | Both `grades` and `grade_import_changes` are empty. `grades.grade` is nullable `REAL` without a range check. The sole production caller of `GradeEntryValidation.Validate` is the grade sheet UI. Ordinary `GradeService` and `EfGradeStore` writes do not call it. Correction and import paths have separate validation. [GradesViewModels.cs L623](../../dotnet/src/Pencil2.App/Grades/GradesViewModels.cs#L623) · [GradeStore.cs L323](../../dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L323) · [EfGradeStore.cs L536](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs#L536) | Define one shared rule for numeric range, `absence IS NULL OR absence = 'justified'`, and `grade IS NULL OR absence IS NULL`. Apply it to ordinary writes, imports, and database checks. Validate the old and new pairs in undo history independently. Preserve a missing prior value on inserts. |
| High | Transfer linked to the wrong movement, year, or cycle | 10 of 25 transfers have a link. All 10 agree on student, year, cycle, direction, and date. The other 15 lack a roster match in the same year and cycle. Phase 1 did not test whether movements are reused. [EfStudentTransferStore.cs L102](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentTransferStore.cs#L102) | Keep `MovementId` nullable. Propose `(MovementId, SchoolYear, CycleCode) → student_movements(id, school_year, cycle_code)` with a matching parent alternate key and `ON DELETE RESTRICT`. Continue validating student, date, and direction. Confirm one active transfer per movement; preflight duplicates before proposing `UNIQUE (MovementId) WHERE "MovementId" IS NOT NULL AND "DeletedAt" IS NULL`. |
| High · architectural | Soft-deleted parents can retain active children | All 74 FKs restrict physical deletion. EF converts ordinary deletion of an `ISoftDeletable` parent into a timestamp update. For example, `grades → students` has a real FK. The transfer-to-movement link is currently application-managed. [AuditSaveChangesInterceptor.cs L329](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L329) | Trace delete, restore, and import paths for students, teachers, movements, and sections. Count active children of deleted parents, including rows hidden by EF filters. Decide per relationship whether to block the operation, update dependents atomically, or retain a historical snapshot. |
| High | Transfer cycle and audit coverage | `student_massar_transfers.CycleCode` has no FK to `cycles.code`. `StudentTransfer` inherits soft deletion but implements neither `IAudited` nor `ICycleScoped`. Ordinary changes therefore skip the generic per-entity audit entry. [StudentTransfer.cs L6](../../dotnet/src/Pencil2.Domain/Students/StudentTransfer.cs#L6) · [AuditSaveChangesInterceptor.cs L343](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L343) | Preflight cycle values, then add a restrictive cycle FK. Provide cycle-scoped, redacted transfer auditing and verify create, link, update, and delete events. Include names and identifiers in the redaction policy before enabling generic auditing. |
| High | School-file letter audit scope and personal data | `SchoolFileLetter` implements `IAudited` without `ICycleScoped`. Ordinary generic audit events lack a cycle, and the mapping has no redaction annotations for `StudentName` or `StudentCode`. The interceptor serializes unredacted properties. [SchoolFileLetter.cs L6](../../dotnet/src/Pencil2.Domain/Students/SchoolFileLetter.cs#L6) · [AuditSaveChangesInterceptor.cs L359](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L359) · [AuditSaveChangesInterceptor.cs L517](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L517) | Resolve the audit cycle from the owning transfer and redact both student fields. Inspect existing audit coverage with counts only. Review retention separately before changing historical entries. |
| High | Closed-year checks on dependent rows | The ordinary EF backstop skips entities without `SchoolYear`, except designated grading-rule rows. School-file letters, teacher qualifications, and teacher service history depend on a parent for the year. The letter repository scopes operations through the transfer. [ClosedYearBackstop.cs L100](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L100) · [EfSchoolFileLetterStore.cs L55](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSchoolFileLetterStore.cs#L55) | Resolve original and new owner years in the backstop for inserts, updates, reparenting, and deletes. Test direct tracked child writes as well as the normal repository path, including confirmed historical corrections. |
| High | Transfer matching uses incompatible student-code comparisons | The active `(code, school_year)` unique index uses `BINARY`. The lookup filters codes in SQLite and then builds an `OrdinalIgnoreCase` dictionary. A differing case can miss a match, or two returned variants can collide when the dictionary is built. [EfStudentTransferStore.cs L151](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentTransferStore.cs#L151) · [StudentEntityConfiguration.cs L38](../../dotnet/src/Pencil2.Infrastructure/Data/StudentEntityConfiguration.cs#L38) | Choose one identifier normalization policy across import, lookup, and annual uniqueness. Report conflicting row IDs and obtain a resolution decision before any unique-index change. Retain the original imported spelling where needed. |
| Medium | A deleted school-file letter still reserves its batch/transfer pair | The unique `(BatchId, TransferId)` index has no `DeletedAt` predicate. Five letters were present at discovery. [SchoolFileLetterConfiguration.cs L12](../../dotnet/src/Pencil2.Infrastructure/Data/SchoolFileLetterConfiguration.cs#L12) | Confirm whether a batch permits reissue after soft deletion or requires permanent idempotency. If reissue is allowed, preflight active pairs, use a unique index filtered by `"DeletedAt" IS NULL`, and test retry and restore conflicts. |
| Medium | Email uniqueness and login lookup use different collations | Login compares email with `NOCASE`. The email unique index inherits `BINARY`. The username column explicitly uses `NOCASE`. [EfIdentityStores.cs L119](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfIdentityStores.cs#L119) · [IdentityEntityConfigurations.cs L18](../../dotnet/src/Pencil2.Infrastructure/Data/IdentityEntityConfigurations.cs#L18) | Preflight email collisions using the proposed login normalization, including overlaps with usernames. Align uniqueness, writes, and lookup after review. Preserve optional email and return a friendly conflict message. |
| Medium | Work certificates lack a scoped teacher FK and value checks | All four certificates match a teacher in the same year. Ordinary teacher deletion is soft. Certificates store issued employee details. The service bounds numbers and the mapping stores the language enum as text. [WorkCertificateConfiguration.cs L14](../../dotnet/src/Pencil2.Infrastructure/Data/WorkCertificateConfiguration.cs#L14) · [WorkCertificateService.cs L34](../../dotnet/src/Pencil2.Application/Staff/WorkCertificateService.cs#L34) | Add `(teacher_id, school_year) → teachers(id, school_year) ON DELETE RESTRICT` with a child index, following staff attendance and compensation. Check `language IN ('Arabic', 'French')` and `number BETWEEN 1 AND 999999999`. Verify historical reprints from the stored snapshot after a teacher is archived. |
| Medium · verify effective settings | SQLCipher connection defaults and temporary data | `StandardPragmas` omits `temp_store`, `trusted_schema`, and `secure_delete`. Temporary storage depends on native build options as well as connection settings. Phase 1 produced no evidence of plaintext spill. [SqliteConnectionFactory.cs L58](../../dotnet/src/Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs#L58) · [SQLCipher temporary files](https://www.zetetic.net/sqlcipher/design/) | Read the three effective values and `PRAGMA compile_options` on representative connections. Assess `temp_store=MEMORY`, `trusted_schema=OFF`, and the benefit and write cost of `secure_delete=ON`. Elevate the temporary-data finding to High if the build permits sensitive plaintext spills. |
| Medium | Copied student codes can disagree with the linked student ID | The grades FK validates `(student_id, school_year)`. The stored `student_code` is checked separately by business logic. Orientation, council decisions, and profile records also carry copied codes. See Appendix B. | Compare ID, year, cycle, and code on rows with an owner. Distinguish operational identifiers from the original identifiers on issued documents. Enforce agreement at write time where the application requires it. |
| Medium | Attendance quantities and calculated averages lack domain checks | Appendix B shows unconstrained hours/days in `absences` and `absence_days`, `correspondence.total_hours`, and averages in `calculation_issuances`, `class_council_decisions`, and `student_orientation`. | Count negative quantities and out-of-range averages by column and cycle. Propose nullable nonnegative and scale-aware checks where applicable. Respect the documented exemption for frozen issuances; changing their schema requires a separate design decision. |
| Medium | Actor identifiers use different storage types | For example, `audit_log.actor_user_id` is `INTEGER` and `calculation_issuances.actor_user_id` is `TEXT`. Other fields can represent system or historical actors. [hardening specification](../designs/database-schema-integrity-and-hardening.md#L55) | Map each producer and consumer. Preserve system identities and frozen attribution. Preflight conversions and lookup ambiguity before proposing a common representation for new operational records. |
| Medium · dependency review | Native database engine versions need a security review | The installed provider reported SQLite 3.39.2 and SQLCipher 4.5.2 community. Version numbers alone do not establish an applicable advisory. | Identify shipped native binaries and compile options, review vendor advisories for those builds, and assess a supported upgrade. Rehearse unlock, WAL, migration, encrypted backup, and restore on copies before rollout. |
| Low · documented design | Student ownership on absences and correspondence | `absences`, `absence_days`, and `correspondence` contain 1, 1, and 0 rows. Zero non-null IDs failed the scoped owner lookup. Keeping `long?` IDs and repository validation is an explicit Electron-import compatibility decision. [hardening specification](../designs/database-schema-integrity-and-hardening.md#L55) | Retain the existing ownership model and test repository and import validation. Reopen the FK question only if the compatibility decision changes. |
| Low · documented design | Calendar rows are created on demand | `school_years` contains zero rows while 1,775 student records cover one data school year. The calendar can create rows during save, close, or reopen. The design excludes blanket year FKs. [EfSchoolYearCalendarRepository.cs L95](../../dotnet/src/Pencil2.Infrastructure/Data/EfSchoolYearCalendarRepository.cs#L95) · [hardening specification](../designs/database-schema-integrity-and-hardening.md#L55) | Retain the lazy calendar. If input drift warrants a database check, profile canonical `YYYY/YYYY` values with consecutive years against the domain parser. [SchoolYearCalendar.cs L43](../../dotnet/src/Pencil2.Domain/Calendar/SchoolYearCalendar.cs#L43) |
| Low | Column naming in migrations 0031 and 0032 | Transfers and school-file letters use PascalCase columns. The reviewed production paths use EF mappings. Neither table appears in the Electron importer’s ordered table list. [StudentTransferConfiguration.cs L10](../../dotnet/src/Pencil2.Infrastructure/Data/StudentTransferConfiguration.cs#L10) · [ImportTables.cs L18](../../dotnet/src/Pencil2.Infrastructure/Importer/ImportTables.cs#L18) | Adopt explicit snake_case mappings for these tables only alongside an approved constraint rebuild of the same table. Update mappings, index filters, and compatibility tests together. |

**Grading decision before implementation.** Should primary-cycle marks be recorded on 0–10 or on the shared 0–20 scale? The current domain maximum is 20 and the rule-package reader requires a scale maximum of 20. A 0–10 decision requires coordinated changes to validation, calculation, reporting, and import/undo semantics. Undo rows have no cycle column; their context comes from the batch or grade. A SQLite row-level check there can enforce the common envelope and mark/absence exclusion; cycle-specific validation needs the owning context. [GradeValues.cs L13](../../dotnet/src/Pencil2.Domain/Grading/GradeValues.cs#L13) · [RulePackageReader.cs L279](../../dotnet/src/Pencil2.Application/StageRules/Packages/RulePackageReader.cs#L279)

## Entity relationships

Solid arrows are declared FKs from child to parent. The dashed arrow identifies the optional movement link maintained by the transfer workflow. Appendix B includes the remaining declared relationships inside each table definition and identifies implicit links separately.

```mermaid
flowchart LR
    S[students] -->|section, cycle, school year| SEC[sections]
    SEC -->|level, cycle| LV[education_levels]
    SEC -->|cycle| CY[cycles]
    G[grades] -->|student ID, school year| S
    G -->|teacher ID, school year| T[teachers]
    G -->|subject code| SUB[education_subjects]
    G -->|import batch ID| GB[grade_import_batches]
    A[teacher_teaching_assignments] -->|teacher ID, school year| T
    A -->|section, cycle, school year| SEC
    A -->|subject code| SUB
    M[student_movements] -->|student ID, school year| S
    F[school_file_letters] -->|transfer ID| TR[student_massar_transfers]
    TR -.->|optional movement ID| M
```

## Where the application accesses SQLite

| Area | Entry points |
|---|---|
| Connection setup and transactions | [SqliteConnectionFactory.cs](../../dotnet/src/Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs), [Pencil2DbContextFactory.cs](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContextFactory.cs), [EfUnitOfWork.cs](../../dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs) |
| EF model and queries | [Pencil2DbContext.cs](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs), [Pencil2DbContext.Modules.cs](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.Modules.cs), [entity configurations](../../dotnet/src/Pencil2.Infrastructure/Data/), [repositories](../../dotnet/src/Pencil2.Infrastructure/Repositories/) |
| Raw SQL and legacy imports | [ElectronDbImporter.cs L89](../../dotnet/src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs#L89), [SqliteImportTarget.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs), [SqliteLookupCatalogLoader.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/SqliteLookupCatalogLoader.cs) |
| Migrations, startup, backup and restore | [SqliteMigrationRunner.cs](../../dotnet/src/Pencil2.Infrastructure/Data/SqliteMigrationRunner.cs), [versioned migrations](../../dotnet/src/Pencil2.Infrastructure/Migrations/), [StartupCoordinator.cs](../../dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs), [EncryptedBackupService.cs](../../dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs) |

## Phase 2 read-only work plan

Phase 2 was completed on 6 December 2026. The [measured findings and implementation decisions](pencil2-sqlite-phase-2-2026-12-06.md) and [read-only SQL checks](pencil2-sqlite-phase-2-checks.sql) accompany this discovery baseline.

| Check | Evidence to return for approval |
|---|---|
| File size and data distribution | For the 5,951,488-byte database and 4,874 application rows, read `PRAGMA page_count`, `page_size`, `freelist_count`, and `auto_vacuum`. Use `dbstat` if available to attribute pages to tables and indexes. Compare aggregate byte lengths of audit payloads and timetable JSON without printing their contents. Separate allocated, used, and free space. |
| Representative query plans | Appendix A counts **31 empty and 30 populated application tables**. Capture parameterized roster, attendance, grade, and reporting plans on the live read-only snapshot and on a populated, schema-compatible SyntheticDb or NavPerf fixture. Record row distributions, engine/schema versions, scans, sorts, and index choices. Keep synthetic results labeled separately. |
| Overlapping indexes | Compare the grades `(school_year, cycle_code)` index with its four-column extension. For teaching assignments, compare the three cycle-leading indexes and the `(teacher_id, school_year)` index with the longer unique expression index. For grades and compensation, test both `(school_year, teacher_id)` and the reverse. Use actual filters, sort order, FK lookups, and `EXPLAIN QUERY PLAN` before proposing removal. |
| Identity and duplicates | Check active transfer movement reuse, batch/transfer letter pairs, annual student codes, email/login identifiers, and each candidate business key. Supply the exact detection SQL, counts, privacy-preserving row IDs, and a proposed resolution for every collision. Check soft-deleted rows for restore conflicts. Any uniqueness change requires review of those results. |
| Soft deletion and year ownership | For Student, Teacher, StudentMovement, and Section, trace delete and restore paths and count active dependents with archived parents. Review missing-owner and reparenting behavior for letters, qualifications, and service history. Record expected exceptions for issued snapshots. |
| Grades and legacy subjects | Profile grade/absence pairs, old/new undo values, calculated averages, and ID/code agreement. Trace reads and writes of both `grades.subject` and `grades.subject_code` through EfGradeStore, Electron import, and both legacy active indexes. Model a staged transition with backward reads and verified backfill before considering retirement of the legacy field. |
| Security and operations | Verify effective connection pragmas and native build options, provider advisories, DB and backup permissions, SQL parameterization, sensitive logs, and audit redaction. Review backup/restore paths and existing rehearsal evidence. Reserve restore execution for an isolated copy. |

**Implementation boundary.** Retain EF migration history as the schema-version authority, the annual student-record model, existing grade storage, and current table types. Phase 2 produces measurements and proposals. Implementation requires separate approval, a verified timestamped encrypted backup, and rehearsal on a copy of versioned, transactional, retry-safe migrations with rollback notes. Include import, correction, duplicate, FK, CHECK, restore, and query-plan tests in the implementation plan.

## Appendix A. Row counts

Counts include soft-deleted records. The final three entries are internal bookkeeping.

| Table | Rows |
|---|---:|
| `absence_days` | 1 |
| `absences` | 1 |
| `audit_log` | 2,181 |
| `calculation_issuances` | 0 |
| `class_council_decisions` | 0 |
| `class_session_status` | 0 |
| `compensation_tracking` | 8 |
| `correspondence` | 0 |
| `cycle_profile_assignments` | 0 |
| `cycle_profiles` | 0 |
| `cycles` | 3 |
| `education_levels` | 15 |
| `education_subjects` | 50 |
| `exam_count_rules` | 30 |
| `exam_paper_receipt_events` | 0 |
| `exam_paper_receipts` | 0 |
| `fet_section_mappings` | 0 |
| `grade_import_batches` | 0 |
| `grade_import_changes` | 0 |
| `grades` | 0 |
| `import_batches` | 7 |
| `inspectors` | 0 |
| `level_aliases` | 0 |
| `login_attempts` | 0 |
| `page_role_access` | 0 |
| `rule_change_log` | 2 |
| `rule_cycle_policies` | 0 |
| `school_file_letters` | 5 |
| `school_holidays` | 0 |
| `school_identity` | 20 |
| `school_years` | 0 |
| `section_aliases` | 0 |
| `sections` | 47 |
| `settings` | 0 |
| `staff_attendance` | 2 |
| `stage_rule_sets` | 2 |
| `stream_master` | 18 |
| `student_files` | 0 |
| `student_massar_transfers` | 25 |
| `student_movements` | 10 |
| `student_orientation` | 0 |
| `student_profile_data` | 0 |
| `student_risk_snapshot` | 0 |
| `students` | 1,775 |
| `subject_aliases` | 7 |
| `subject_coefficients` | 224 |
| `subject_weight_rules` | 58 |
| `support_sessions` | 0 |
| `system_tags` | 0 |
| `teacher_aliases` | 191 |
| `teacher_cycle_affiliations` | 86 |
| `teacher_profile_details` | 7 |
| `teacher_qualifications` | 0 |
| `teacher_service_history` | 0 |
| `teacher_teaching_assignments` | 0 |
| `teachers` | 89 |
| `timetable_data` | 2 |
| `unresolved_reference` | 0 |
| `user_cycle_access` | 3 |
| `users` | 1 |
| `work_certificates` | 4 |
| `__EFMigrationsHistory` | 32 |
| `__EFMigrationsLock` | 0 |
| `sqlite_sequence` | 35 |

## Appendix B. Live schema and implicit links

Each expandable entry contains the verbatim catalog DDL, explicit indexes, and automatic index metadata for one table. Implicit links include copied context, frozen snapshots, and references that the application resolves at lookup time. Each needs its own retention and scope decision before enforcement.

<details>
<summary><code>__EFMigrationsHistory</code></summary>

```sql
CREATE TABLE "__EFMigrationsHistory" (
    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
    "ProductVersion" TEXT NOT NULL
);
```

Automatic indexes

- `sqlite_autoindex___EFMigrationsHistory_1` on `MigrationId` (BINARY)

</details>

<details>
<summary><code>__EFMigrationsLock</code></summary>

```sql
CREATE TABLE "__EFMigrationsLock" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY,
    "Timestamp" TEXT NOT NULL
);
```

</details>

<details>
<summary><code>absence_days</code></summary>

```sql
CREATE TABLE "absence_days" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_absence_days" PRIMARY KEY AUTOINCREMENT,
    "absence_date" TEXT NOT NULL,
    "absence_type" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "hours" REAL NOT NULL,
    "is_full_day" INTEGER NOT NULL,
    "reason" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "slots" TEXT NOT NULL,
    "source" TEXT NOT NULL,
    "student_code" TEXT NOT NULL,
    "student_id" INTEGER NULL,
    CONSTRAINT "FK_absence_days_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT
);

CREATE INDEX "IX_absence_days_cycle_code" ON "absence_days" ("cycle_code");

CREATE INDEX "IX_absence_days_school_year_cycle_code_absence_date" ON "absence_days" ("school_year", "cycle_code", "absence_date");

CREATE UNIQUE INDEX "IX_absence_days_student_code_absence_date_school_year" ON "absence_days" ("student_code", "absence_date", "school_year") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| student_id, student_code | students.id / code + year and cycle | Optional owner and copied business code. No declared student FK. |

</details>

<details>
<summary><code>absences</code></summary>

```sql
CREATE TABLE "absences" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_absences" PRIMARY KEY AUTOINCREMENT,
    "absence_date" TEXT NULL,
    "absence_type" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "days" REAL NOT NULL,
    "deleted_at" TEXT NULL,
    "hours" REAL NOT NULL,
    "month" TEXT NOT NULL,
    "reason" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "student_code" TEXT NOT NULL,
    "student_id" INTEGER NULL,
    CONSTRAINT "FK_absences_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT
);

CREATE INDEX "IX_absences_cycle_code" ON "absences" ("cycle_code");

CREATE INDEX "IX_absences_school_year_cycle_code" ON "absences" ("school_year", "cycle_code");

CREATE INDEX "IX_absences_school_year_student_code" ON "absences" ("school_year", "student_code");

CREATE UNIQUE INDEX "IX_absences_student_code_month_school_year_absence_type" ON "absences" ("student_code", "month", "school_year", "absence_type") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| student_id, student_code | students.id / code + year and cycle | Optional owner and copied business code. No declared student FK. |

</details>

<details>
<summary><code>audit_log</code></summary>

```sql
CREATE TABLE "audit_log" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_audit_log" PRIMARY KEY AUTOINCREMENT,
    "utc_at" TEXT NOT NULL,
    "actor_user_id" INTEGER NULL,
    "action" TEXT NOT NULL,
    "entity_type" TEXT NOT NULL,
    "entity_id" TEXT NOT NULL,
    "cycle_code" TEXT NULL,
    "before_json" TEXT NULL,
    "after_json" TEXT NULL,
    "reason" TEXT NULL
);

CREATE INDEX "IX_audit_log_entity_type_entity_id" ON "audit_log" ("entity_type", "entity_id");

CREATE INDEX "IX_audit_log_utc_at" ON "audit_log" ("utc_at");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |
| actor_user_id | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| entity_type, entity_id | record indicated by entity_type | Polymorphic target. A single ordinary FK cannot describe this pair. |

</details>

<details>
<summary><code>calculation_issuances</code></summary>

```sql
CREATE TABLE "calculation_issuances" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_calculation_issuances" PRIMARY KEY AUTOINCREMENT,
    "issuance_key" TEXT NOT NULL,
    "document_school_year" TEXT NOT NULL,
    "data_school_year" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "student_code" TEXT NOT NULL,
    "student_id" INTEGER NULL,
    "student_name" TEXT NULL,
    "rule_set_id" INTEGER NULL,
    "rule_revision" INTEGER NULL,
    "algorithm" TEXT NULL,
    "reference_date" TEXT NULL,
    "reference_date_source" TEXT NULL,
    "reference_date_label" TEXT NULL,
    "status" TEXT NOT NULL,
    "is_blank" INTEGER NOT NULL,
    "is_legacy" INTEGER NOT NULL,
    "is_provisional" INTEGER NOT NULL,
    "general_average" REAL NULL,
    "term1_average" REAL NULL,
    "term2_average" REAL NULL,
    "passing_text" TEXT NULL,
    "mention" TEXT NULL,
    "grading_snapshot_json" TEXT NOT NULL,
    "grading_snapshot_hash" TEXT NOT NULL,
    "destination" TEXT NULL,
    "actor_user_id" TEXT NOT NULL,
    "actor_name" TEXT NULL,
    "prepared_at" TEXT NOT NULL,
    "submitted_at" TEXT NULL,
    "failure_reason" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL
);

CREATE UNIQUE INDEX "IX_calculation_issuances_issuance_key" ON "calculation_issuances" ("issuance_key") WHERE deleted_at IS NULL;

CREATE INDEX "IX_calculation_issuances_student_code_document_school_year" ON "calculation_issuances" ("student_code", "document_school_year") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| document_school_year, data_school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |
| actor_user_id | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| student_id, student_code | students.id / code + data school year | Frozen result and identity at issuance. |
| rule_set_id, rule_revision | stage_rule_sets.id / revision | Rule provenance recorded with a frozen result. |

</details>

<details>
<summary><code>class_council_decisions</code></summary>

```sql
CREATE TABLE "class_council_decisions" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_class_council_decisions" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "term_code" TEXT NOT NULL,
    "student_id" INTEGER NULL,
    "student_code" TEXT NOT NULL,
    "student_name" TEXT NOT NULL,
    "section_code" TEXT NOT NULL,
    "level_code" TEXT NULL,
    "revision" INTEGER NOT NULL,
    "supersedes_decision_id" INTEGER NULL,
    "is_current" INTEGER NOT NULL,
    "status" TEXT NOT NULL,
    "rule_set_id" INTEGER NULL,
    "rule_revision" INTEGER NULL,
    "algorithm" TEXT NULL,
    "reference_date" TEXT NULL,
    "reference_date_source" TEXT NULL,
    "reference_date_label" TEXT NULL,
    "term1_average" REAL NULL,
    "term2_average" REAL NULL,
    "general_average" REAL NULL,
    "class_rank" INTEGER NULL,
    "class_cohort_size" INTEGER NOT NULL,
    "is_class_tie" INTEGER NOT NULL,
    "level_rank" INTEGER NULL,
    "level_cohort_size" INTEGER NOT NULL,
    "is_level_tie" INTEGER NOT NULL,
    "mention" TEXT NULL,
    "comment" TEXT NULL,
    "passing_text" TEXT NULL,
    "is_provisional" INTEGER NOT NULL,
    "missing_data_summary" TEXT NULL,
    "suggested_decision_code" TEXT NULL,
    "suggested_decision_label" TEXT NULL,
    "decision_code" TEXT NULL,
    "decision_label" TEXT NOT NULL,
    "is_override" INTEGER NOT NULL,
    "override_reason" TEXT NULL,
    "council_note" TEXT NULL,
    "input_snapshot_hash" TEXT NOT NULL,
    "snapshot_json" TEXT NOT NULL,
    "snapshot_hash" TEXT NOT NULL,
    "reviewed_by_user_id" TEXT NULL,
    "reviewed_by_name" TEXT NULL,
    "reviewed_at" TEXT NULL,
    "approved_by_user_id" TEXT NULL,
    "approved_by_name" TEXT NULL,
    "approved_at" TEXT NULL,
    "revision_reason" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "ck_class_council_decisions_cycle_not_wildcard" CHECK (cycle_code <> '*'),
    CONSTRAINT "ck_class_council_decisions_revision" CHECK (revision >= 1),
    CONSTRAINT "ck_class_council_decisions_status" CHECK (status IN ('draft', 'approved', 'superseded')),
    CONSTRAINT "ck_class_council_decisions_term_code" CHECK (term_code IN ('1', '2')),
    CONSTRAINT "FK_class_council_decisions_class_council_decisions_supersedes_decision_id" FOREIGN KEY ("supersedes_decision_id") REFERENCES "class_council_decisions" ("id") ON DELETE RESTRICT,
    CONSTRAINT "FK_class_council_decisions_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_class_council_decisions_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT
);

CREATE INDEX "IX_class_council_decisions_cycle_code" ON "class_council_decisions" ("cycle_code");

CREATE INDEX "IX_class_council_decisions_student_id_school_year" ON "class_council_decisions" ("student_id", "school_year");

CREATE INDEX "IX_class_council_decisions_supersedes_decision_id" ON "class_council_decisions" ("supersedes_decision_id");

CREATE UNIQUE INDEX "ix_class_council_decisions_current_active" ON "class_council_decisions" ("school_year", "cycle_code", "term_code", "student_code") WHERE is_current = 1 AND deleted_at IS NULL;

CREATE UNIQUE INDEX "ix_class_council_decisions_revision_active" ON "class_council_decisions" ("school_year", "cycle_code", "term_code", "student_code", "revision") WHERE deleted_at IS NULL;

CREATE INDEX "ix_class_council_decisions_section_term" ON "class_council_decisions" ("school_year", "cycle_code", "term_code", "section_code") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| reviewed_by_user_id, approved_by_user_id | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| student_code | students.code + data school year | Copied business key. Where present, the separate FK on student_id and school_year does not establish agreement with this code or the child cycle. |
| rule_set_id, rule_revision | stage_rule_sets.id / revision | Rule provenance recorded with a frozen result. |
| section_code | sections.section_code + cycle + year | Frozen council placement. |
| level_code | education_levels.(level_code, cycle_code) | Level captured with the result or receipt. |
| supersedes_decision_id and decision scope | earlier decision for the same student, year and term | Self FK checks existence. Revision scope and acyclicity need separate rules. |

</details>

<details>
<summary><code>class_session_status</code></summary>

```sql
CREATE TABLE "class_session_status" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_class_session_status" PRIMARY KEY AUTOINCREMENT,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "section" TEXT NOT NULL,
    "session_date" TEXT NOT NULL,
    "slot" TEXT NOT NULL,
    "status" TEXT NOT NULL,
    CONSTRAINT "FK_class_session_status_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT
);

CREATE INDEX "IX_class_session_status_cycle_code" ON "class_session_status" ("cycle_code");

CREATE UNIQUE INDEX "IX_class_session_status_section_session_date_slot_school_year_cycle_code" ON "class_session_status" ("section", "session_date", "slot", "school_year", "cycle_code") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| section | sections.section_code + cycle + year | Section value. Some imports, historical records, and legacy sessions carry a label or lack full scope. |

</details>

<details>
<summary><code>compensation_tracking</code></summary>

```sql
CREATE TABLE "compensation_tracking" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_compensation_tracking" PRIMARY KEY AUTOINCREMENT,
    "absence_date" TEXT NOT NULL,
    "compensated" INTEGER NOT NULL DEFAULT 0,
    "compensated_date" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NULL,
    "deleted_at" TEXT NULL,
    "notes" TEXT NULL,
    "period_slot" TEXT NOT NULL,
    "period_time" TEXT NULL,
    "reason" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "section" TEXT NOT NULL,
    "subject" TEXT NULL,
    "teacher_id" INTEGER NULL,
    "teacher_name" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    CONSTRAINT "FK_compensation_tracking_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_compensation_tracking_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_compensation_tracking_absence_date_teacher_name_section_period_slot_school_year" ON "compensation_tracking" ("absence_date", "teacher_name", "section", "period_slot", "school_year") WHERE deleted_at IS NULL;

CREATE INDEX "IX_compensation_tracking_cycle_code" ON "compensation_tracking" ("cycle_code");

CREATE INDEX "IX_compensation_tracking_school_year_teacher_id" ON "compensation_tracking" ("school_year", "teacher_id");

CREATE INDEX "IX_compensation_tracking_teacher_id_school_year" ON "compensation_tracking" ("teacher_id", "school_year");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| section | sections.section_code + cycle + year | Section value. Some imports, historical records, and legacy sessions carry a label or lack full scope. |
| subject | education_subjects.subject_code or label | Historic operational text. Check resolution policy. |

</details>

<details>
<summary><code>correspondence</code></summary>

```sql
CREATE TABLE "correspondence" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_correspondence" PRIMARY KEY AUTOINCREMENT,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NULL,
    "deleted_at" TEXT NULL,
    "letter_date" TEXT NULL,
    "letter_type" TEXT NOT NULL,
    "printed" INTEGER NOT NULL,
    "school_year" TEXT NOT NULL,
    "student_code" TEXT NULL,
    "student_id" INTEGER NULL,
    "total_hours" REAL NOT NULL,
    CONSTRAINT "FK_correspondence_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT
);

CREATE INDEX "IX_correspondence_cycle_code" ON "correspondence" ("cycle_code");

CREATE INDEX "IX_correspondence_school_year_cycle_code" ON "correspondence" ("school_year", "cycle_code");

CREATE INDEX "IX_correspondence_school_year_student_code" ON "correspondence" ("school_year", "student_code");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| student_id, student_code | students.id / code + year and cycle | Optional owner and copied business code. No declared student FK. |

</details>

<details>
<summary><code>cycle_profile_assignments</code></summary>

```sql
CREATE TABLE "cycle_profile_assignments" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_cycle_profile_assignments" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "profile_version" TEXT NOT NULL,
    "rule_set_id" INTEGER NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "FK_cycle_profile_assignments_cycle_profiles_cycle_code_profile_version" FOREIGN KEY ("cycle_code", "profile_version") REFERENCES "cycle_profiles" ("cycle_code", "profile_version") ON DELETE RESTRICT,
    CONSTRAINT "FK_cycle_profile_assignments_stage_rule_sets_rule_set_id" FOREIGN KEY ("rule_set_id") REFERENCES "stage_rule_sets" ("id") ON DELETE RESTRICT
);

CREATE INDEX "IX_cycle_profile_assignments_cycle_code_profile_version" ON "cycle_profile_assignments" ("cycle_code", "profile_version");

CREATE INDEX "IX_cycle_profile_assignments_rule_set_id" ON "cycle_profile_assignments" ("rule_set_id");

CREATE UNIQUE INDEX "IX_cycle_profile_assignments_school_year_cycle_code" ON "cycle_profile_assignments" ("school_year", "cycle_code") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |
| school_year with rule_set_id | stage_rule_sets.school_year | The ID FK alone does not enforce the same calendar year. |

</details>

<details>
<summary><code>cycle_profiles</code></summary>

```sql
CREATE TABLE "cycle_profiles" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_cycle_profiles" PRIMARY KEY AUTOINCREMENT,
    "cycle_code" TEXT NOT NULL,
    "profile_version" TEXT NOT NULL,
    "uses_coefficients" INTEGER NOT NULL,
    "assessment_model" TEXT NOT NULL,
    "is_official" INTEGER NOT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "AK_cycle_profiles_cycle_code_profile_version" UNIQUE ("cycle_code", "profile_version"),
    CONSTRAINT "CK_cycle_profiles_assessment_model" CHECK (assessment_model IN ('exams','continuous','exams_activities')),
    CONSTRAINT "CK_cycle_profiles_is_official" CHECK (is_official IN (0, 1)),
    CONSTRAINT "CK_cycle_profiles_uses_coefficients" CHECK (uses_coefficients IN (0, 1))
);
```

Automatic indexes

- `sqlite_autoindex_cycle_profiles_1` on `cycle_code` (BINARY), `profile_version` (BINARY)

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |

</details>

<details>
<summary><code>cycles</code></summary>

```sql
CREATE TABLE "cycles" (
    "code" TEXT NOT NULL CONSTRAINT "PK_cycles" PRIMARY KEY,
    "label_ar" TEXT NOT NULL,
    "label_fr" TEXT NULL,
    "sort_order" INTEGER NOT NULL,
    "is_active" INTEGER NOT NULL,
    "source" TEXT NULL,
    "seed_version" INTEGER NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "CK_cycles_is_active" CHECK (is_active IN (0, 1)),
    CONSTRAINT "CK_cycles_source" CHECK (source IS NULL OR source IN ('official','custom'))
);

CREATE INDEX "IX_cycles_is_active_sort_order" ON "cycles" ("is_active", "sort_order");
```

Automatic indexes

- `sqlite_autoindex_cycles_1` on `code` (BINARY)

</details>

<details>
<summary><code>education_levels</code></summary>

```sql
CREATE TABLE "education_levels" (
    "level_code" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "label_ar" TEXT NOT NULL,
    "label_fr" TEXT NULL,
    "sort_order" INTEGER NOT NULL,
    "is_active" INTEGER NOT NULL,
    "is_wildcard" INTEGER NOT NULL,
    "source" TEXT NULL,
    "seed_version" INTEGER NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "PK_education_levels" PRIMARY KEY ("level_code", "cycle_code"),
    CONSTRAINT "CK_education_levels_is_active" CHECK (is_active IN (0, 1)),
    CONSTRAINT "CK_education_levels_source" CHECK (source IS NULL OR source IN ('official','custom'))
);

CREATE INDEX "IX_education_levels_cycle_code_is_active_sort_order" ON "education_levels" ("cycle_code", "is_active", "sort_order");
```

Automatic indexes

- `sqlite_autoindex_education_levels_1` on `level_code` (BINARY), `cycle_code` (BINARY)

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |

</details>

<details>
<summary><code>education_subjects</code></summary>

```sql
CREATE TABLE "education_subjects" (
    "subject_code" TEXT NOT NULL CONSTRAINT "PK_education_subjects" PRIMARY KEY,
    "label_ar" TEXT NOT NULL,
    "label_fr" TEXT NULL,
    "sort_order" INTEGER NOT NULL,
    "is_active" INTEGER NOT NULL,
    "source" TEXT NULL,
    "seed_version" INTEGER NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "CK_education_subjects_is_active" CHECK (is_active IN (0, 1)),
    CONSTRAINT "CK_education_subjects_source" CHECK (source IS NULL OR source IN ('official','custom'))
);
```

Automatic indexes

- `sqlite_autoindex_education_subjects_1` on `subject_code` (BINARY)

</details>

<details>
<summary><code>exam_count_rules</code></summary>

```sql
CREATE TABLE "exam_count_rules" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_exam_count_rules" PRIMARY KEY AUTOINCREMENT,
    "rule_set_id" INTEGER NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "level_code" TEXT NOT NULL,
    "subject_code" TEXT NOT NULL,
    "exam_count" INTEGER NOT NULL,
    "source" TEXT NOT NULL,
    "updated_by" TEXT NULL,
    "reason" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "CK_exam_count_rules_range" CHECK (exam_count BETWEEN 1 AND 12),
    CONSTRAINT "CK_exam_count_rules_source" CHECK (source IN ('official','custom')),
    CONSTRAINT "FK_exam_count_rules_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_exam_count_rules_education_levels_level_code_cycle_code" FOREIGN KEY ("level_code", "cycle_code") REFERENCES "education_levels" ("level_code", "cycle_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_exam_count_rules_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_exam_count_rules_stage_rule_sets_rule_set_id" FOREIGN KEY ("rule_set_id") REFERENCES "stage_rule_sets" ("id") ON DELETE RESTRICT
);

CREATE INDEX "IX_exam_count_rules_cycle_code" ON "exam_count_rules" ("cycle_code");

CREATE INDEX "IX_exam_count_rules_level_code_cycle_code" ON "exam_count_rules" ("level_code", "cycle_code");

CREATE UNIQUE INDEX "IX_exam_count_rules_rule_set_id_cycle_code_level_code_subject_code_source" ON "exam_count_rules" ("rule_set_id", "cycle_code", "level_code", "subject_code", "source") WHERE deleted_at IS NULL;

CREATE INDEX "IX_exam_count_rules_subject_code" ON "exam_count_rules" ("subject_code");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| updated_by | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |

</details>

<details>
<summary><code>exam_paper_receipt_events</code></summary>

```sql
CREATE TABLE "exam_paper_receipt_events" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_exam_paper_receipt_events" PRIMARY KEY AUTOINCREMENT,
    "receipt_id" INTEGER NOT NULL,
    "school_year" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "action" TEXT NOT NULL,
    "previous_status" TEXT NULL,
    "new_status" TEXT NOT NULL,
    "actor_user_id" INTEGER NOT NULL,
    "actor_user_name" TEXT NOT NULL,
    "occurred_at" TEXT NOT NULL,
    "reason" TEXT NULL,
    CONSTRAINT "CK_exam_paper_receipt_events_action" CHECK (action IN ('recorded','corrected')),
    CONSTRAINT "FK_exam_paper_receipt_events_exam_paper_receipts_receipt_id" FOREIGN KEY ("receipt_id") REFERENCES "exam_paper_receipts" ("id") ON DELETE RESTRICT
);

CREATE INDEX "ix_exam_paper_receipt_events_receipt_occurred" ON "exam_paper_receipt_events" ("receipt_id", "occurred_at");

CREATE INDEX "ix_exam_paper_receipt_events_scope" ON "exam_paper_receipt_events" ("school_year", "cycle_code");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |
| actor_user_id | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| school_year, cycle_code on the event versus receipt | exam_paper_receipts via receipt_id | The receipt ID has a real FK. SQLite does not enforce equality of copied event context. |

</details>

<details>
<summary><code>exam_paper_receipts</code></summary>

```sql
CREATE TABLE "exam_paper_receipts" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_exam_paper_receipts" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "semester" TEXT NOT NULL,
    "section" TEXT NOT NULL,
    "level_code" TEXT NULL,
    "subject_code" TEXT NOT NULL,
    "subject_label" TEXT NOT NULL,
    "assignment_id" INTEGER NOT NULL,
    "teacher_id" INTEGER NOT NULL,
    "teacher_name_snapshot" TEXT NOT NULL,
    "exam_number" INTEGER NOT NULL,
    "expected_exam_count_at_record" INTEGER NOT NULL,
    "status" TEXT NOT NULL,
    "received_at" TEXT NOT NULL,
    "recorded_by_user_id" INTEGER NOT NULL,
    "recorded_by_user_name" TEXT NOT NULL,
    "corrected_at" TEXT NULL,
    "corrected_by_user_id" INTEGER NULL,
    "corrected_by_user_name" TEXT NULL,
    "correction_reason" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "CK_exam_paper_receipts_exam_number" CHECK (exam_number >= 1 AND exam_number <= 12),
    CONSTRAINT "CK_exam_paper_receipts_semester" CHECK (semester IN ('1','2')),
    CONSTRAINT "CK_exam_paper_receipts_status" CHECK (status IN ('received','reverted_to_pending')),
    CONSTRAINT "FK_exam_paper_receipts_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_exam_paper_receipts_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_exam_paper_receipts_sections_section_cycle_code_school_year" FOREIGN KEY ("section", "cycle_code", "school_year") REFERENCES "sections" ("section_code", "cycle_code", "school_year") ON DELETE RESTRICT,
    CONSTRAINT "FK_exam_paper_receipts_teacher_teaching_assignments_assignment_id" FOREIGN KEY ("assignment_id") REFERENCES "teacher_teaching_assignments" ("id") ON DELETE RESTRICT,
    CONSTRAINT "FK_exam_paper_receipts_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

CREATE INDEX "IX_exam_paper_receipts_cycle_code" ON "exam_paper_receipts" ("cycle_code");

CREATE INDEX "IX_exam_paper_receipts_section_cycle_code_school_year" ON "exam_paper_receipts" ("section", "cycle_code", "school_year");

CREATE INDEX "IX_exam_paper_receipts_subject_code" ON "exam_paper_receipts" ("subject_code");

CREATE INDEX "IX_exam_paper_receipts_teacher_id_school_year" ON "exam_paper_receipts" ("teacher_id", "school_year");

CREATE INDEX "ix_exam_paper_receipts_assignment_id" ON "exam_paper_receipts" ("assignment_id");

CREATE INDEX "ix_exam_paper_receipts_scope" ON "exam_paper_receipts" ("school_year", "cycle_code", "semester");

CREATE UNIQUE INDEX "ix_exam_paper_receipts_unique_identity" ON "exam_paper_receipts" ("school_year", "cycle_code", "semester", "section", "subject_code", "assignment_id", "exam_number") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| recorded_by_user_id, corrected_by_user_id | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| level_code | education_levels.(level_code, cycle_code) | Level captured with the result or receipt. |
| assignment_id with section, teacher_id, subject_code and school_year | teacher_teaching_assignments context | Individual FKs exist. The assignment ID alone does not enforce agreement between all copied dimensions. |

</details>

<details>
<summary><code>fet_section_mappings</code></summary>

```sql
CREATE TABLE "fet_section_mappings" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_fet_section_mappings" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "source_name" TEXT NOT NULL,
    "section_code" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "FK_fet_section_mappings_sections_section_code_cycle_code_school_year" FOREIGN KEY ("section_code", "cycle_code", "school_year") REFERENCES "sections" ("section_code", "cycle_code", "school_year") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_fet_section_mappings_school_year_cycle_code_source_name" ON "fet_section_mappings" ("school_year", "cycle_code", "source_name") WHERE deleted_at IS NULL;

CREATE INDEX "IX_fet_section_mappings_section_code_cycle_code_school_year" ON "fet_section_mappings" ("section_code", "cycle_code", "school_year");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |

</details>

<details>
<summary><code>grade_import_batches</code></summary>

```sql
CREATE TABLE "grade_import_batches" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_grade_import_batches" PRIMARY KEY AUTOINCREMENT,
    "actor_user_id" INTEGER NULL,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "file_name" TEXT NOT NULL,
    "inserted" INTEGER NOT NULL,
    "school_year" TEXT NOT NULL,
    "section" TEXT NULL,
    "semester" TEXT NULL,
    "source_sha256" TEXT NULL,
    "subject_code" TEXT NOT NULL,
    "undone_at" TEXT NULL,
    "updated" INTEGER NOT NULL,
    CONSTRAINT "FK_grade_import_batches_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_grade_import_batches_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT
);

CREATE INDEX "IX_grade_import_batches_created_at" ON "grade_import_batches" ("created_at");

CREATE INDEX "IX_grade_import_batches_cycle_code" ON "grade_import_batches" ("cycle_code");

CREATE INDEX "IX_grade_import_batches_school_year_cycle_code_subject_code_semester" ON "grade_import_batches" ("school_year", "cycle_code", "subject_code", "semester");

CREATE INDEX "IX_grade_import_batches_subject_code" ON "grade_import_batches" ("subject_code");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| actor_user_id | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| section | sections.section_code + cycle + year | Section value. Some imports, historical records, and legacy sessions carry a label or lack full scope. |

</details>

<details>
<summary><code>grade_import_changes</code></summary>

```sql
CREATE TABLE "grade_import_changes" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_grade_import_changes" PRIMARY KEY AUTOINCREMENT,
    "action" TEXT NOT NULL,
    "batch_id" INTEGER NOT NULL,
    "grade_id" INTEGER NOT NULL,
    "new_absence" TEXT NULL,
    "new_grade" REAL NULL,
    "old_absence" TEXT NULL,
    "old_grade" REAL NULL,
    CONSTRAINT "CK_grade_import_changes_action" CHECK (action IN ('insert','update')),
    CONSTRAINT "FK_grade_import_changes_grade_import_batches_batch_id" FOREIGN KEY ("batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT,
    CONSTRAINT "FK_grade_import_changes_grades_grade_id" FOREIGN KEY ("grade_id") REFERENCES "grades" ("id") ON DELETE RESTRICT
);

CREATE INDEX "IX_grade_import_changes_batch_id" ON "grade_import_changes" ("batch_id");

CREATE INDEX "IX_grade_import_changes_grade_id" ON "grade_import_changes" ("grade_id");
```

</details>

<details>
<summary><code>grades</code></summary>

```sql
CREATE TABLE "grades" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_grades" PRIMARY KEY AUTOINCREMENT,
    "absence" TEXT NULL,
    "assessment" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "grade" REAL NULL,
    "import_batch_id" INTEGER NULL,
    "massar_student_id" INTEGER NULL,
    "school_year" TEXT NOT NULL,
    "section" TEXT NULL,
    "semester" TEXT NULL,
    "source_file_name" TEXT NULL,
    "source_sha256" TEXT NULL,
    "student_code" TEXT NOT NULL,
    "student_id" INTEGER NULL,
    "subject" TEXT NOT NULL,
    "subject_code" TEXT NULL,
    "teacher_id" INTEGER NULL,
    "teacher_name" TEXT NULL,
    "teacher_resolution" TEXT NULL,
    "updated_at" TEXT NOT NULL,
    CONSTRAINT "FK_grades_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_education_subjects_subject" FOREIGN KEY ("subject") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_grade_import_batches_import_batch_id" FOREIGN KEY ("import_batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT,
    CONSTRAINT "FK_grades_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

CREATE INDEX "IX_grades_cycle_code" ON "grades" ("cycle_code");

CREATE INDEX "IX_grades_import_batch_id" ON "grades" ("import_batch_id");

CREATE INDEX "IX_grades_school_year_cycle_code" ON "grades" ("school_year", "cycle_code");

CREATE INDEX "IX_grades_school_year_cycle_code_subject_code_semester" ON "grades" ("school_year", "cycle_code", "subject_code", "semester");

CREATE INDEX "IX_grades_school_year_teacher_id" ON "grades" ("school_year", "teacher_id");

CREATE INDEX "IX_grades_student_id_school_year" ON "grades" ("student_id", "school_year");

CREATE INDEX "IX_grades_subject" ON "grades" ("subject");

CREATE INDEX "IX_grades_subject_code" ON "grades" ("subject_code");

CREATE INDEX "IX_grades_teacher_id_school_year" ON "grades" ("teacher_id", "school_year");

CREATE UNIQUE INDEX "ix_grades_identity_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment", "semester") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NOT NULL AND deleted_at IS NULL;

CREATE UNIQUE INDEX "ix_grades_identity_null_semester_active" ON "grades" ("school_year", "student_code", "subject_code", "assessment") WHERE subject_code IS NOT NULL AND assessment IS NOT NULL AND semester IS NULL AND deleted_at IS NULL;

CREATE UNIQUE INDEX "ix_grades_legacy_active" ON "grades" ("school_year", "student_code", "subject", "semester") WHERE subject_code IS NULL AND semester IS NOT NULL AND deleted_at IS NULL;

CREATE UNIQUE INDEX "ix_grades_legacy_null_semester_active" ON "grades" ("school_year", "student_code", "subject") WHERE subject_code IS NULL AND semester IS NULL AND deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| student_code | students.code + data school year | Copied business key. Where present, the separate FK on student_id and school_year does not establish agreement with this code or the child cycle. |
| section | sections.section_code + cycle + year | Section value. Some imports, historical records, and legacy sessions carry a label or lack full scope. |
| batch context (year, cycle and applicable subject) | grade_import_batches | A batch ID already has a declared FK. Scope agreement is a separate logical relationship. |

</details>

<details>
<summary><code>import_batches</code></summary>

```sql
CREATE TABLE "import_batches" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_import_batches" PRIMARY KEY AUTOINCREMENT,
    "actor_user_id" INTEGER NOT NULL,
    "committed_count" INTEGER NOT NULL,
    "count_unit" TEXT NULL,
    "cycle_code" TEXT NULL,
    "error_code" TEXT NULL,
    "executor_instance_id" TEXT NOT NULL,
    "finished_at_utc" TEXT NULL,
    "grade_batch_id" INTEGER NULL,
    "kind" TEXT NULL,
    "raw_coverage" TEXT NOT NULL,
    "rejected_count" INTEGER NOT NULL,
    "school_year" TEXT NULL,
    "skipped_count" INTEGER NOT NULL,
    "source_file_name" TEXT NULL,
    "source_sha256" TEXT NULL,
    "started_at_utc" TEXT NOT NULL,
    "status" TEXT NOT NULL,
    CONSTRAINT "FK_import_batches_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_import_batches_grade_import_batches_grade_batch_id" FOREIGN KEY ("grade_batch_id") REFERENCES "grade_import_batches" ("id") ON DELETE RESTRICT
);

CREATE INDEX "IX_import_batches_cycle_code" ON "import_batches" ("cycle_code");

CREATE INDEX "IX_import_batches_grade_batch_id" ON "import_batches" ("grade_batch_id");

CREATE INDEX "ix_import_batches_school_year_cycle_code_started_at_utc" ON "import_batches" ("school_year", "cycle_code", "started_at_utc");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| actor_user_id | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| batch context (year, cycle and applicable subject) | grade_import_batches | A batch ID already has a declared FK. Scope agreement is a separate logical relationship. |

</details>

<details>
<summary><code>inspectors</code></summary>

```sql
CREATE TABLE "inspectors" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_inspectors" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "last_name" TEXT NOT NULL,
    "first_name" TEXT NOT NULL,
    "specialty" TEXT NOT NULL,
    "phone" TEXT NULL,
    "email" TEXT NULL,
    "status" TEXT NOT NULL,
    "last_visit_date" TEXT NULL,
    "notes" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL
);

CREATE INDEX "IX_inspectors_school_year" ON "inspectors" ("school_year");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |

</details>

<details>
<summary><code>level_aliases</code></summary>

```sql
CREATE TABLE "level_aliases" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_level_aliases" PRIMARY KEY AUTOINCREMENT,
    "cycle_code" TEXT NOT NULL,
    "raw_alias" TEXT NOT NULL,
    "normalized_alias" TEXT NOT NULL,
    "level_code" TEXT NOT NULL,
    "source" TEXT NULL,
    "normalizer_version" INTEGER NOT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "CK_level_aliases_level_no_wildcard" CHECK (level_code <> '*'),
    CONSTRAINT "FK_level_aliases_education_levels_level_code_cycle_code" FOREIGN KEY ("level_code", "cycle_code") REFERENCES "education_levels" ("level_code", "cycle_code") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_level_aliases_cycle_code_normalized_alias" ON "level_aliases" ("cycle_code", "normalized_alias") WHERE deleted_at IS NULL;

CREATE INDEX "IX_level_aliases_level_code_cycle_code" ON "level_aliases" ("level_code", "cycle_code");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |

</details>

<details>
<summary><code>login_attempts</code></summary>

```sql
CREATE TABLE "login_attempts" (
    "user_id" INTEGER NOT NULL CONSTRAINT "PK_login_attempts" PRIMARY KEY,
    "attempts" INTEGER NOT NULL,
    "locked_until_ms" INTEGER NOT NULL,
    "updated_at_ms" INTEGER NOT NULL,
    CONSTRAINT "FK_login_attempts_users_user_id" FOREIGN KEY ("user_id") REFERENCES "users" ("id") ON DELETE RESTRICT
);
```

</details>

<details>
<summary><code>page_role_access</code></summary>

```sql
CREATE TABLE "page_role_access" (
    "page_key" TEXT NOT NULL,
    "role" TEXT NOT NULL,
    "allowed" INTEGER NOT NULL,
    CONSTRAINT "PK_page_role_access" PRIMARY KEY ("page_key", "role")
);
```

Automatic indexes

- `sqlite_autoindex_page_role_access_1` on `page_key` (BINARY), `role` (BINARY)

</details>

<details>
<summary><code>rule_change_log</code></summary>

```sql
CREATE TABLE "rule_change_log" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_rule_change_log" PRIMARY KEY AUTOINCREMENT,
    "changed_at" TEXT NOT NULL,
    "changed_by" TEXT NOT NULL,
    "table_name" TEXT NOT NULL,
    "rule_set_id" INTEGER NULL,
    "entity_key" TEXT NOT NULL,
    "action" TEXT NOT NULL,
    "old_value" TEXT NULL,
    "new_value" TEXT NULL,
    "reason" TEXT NULL,
    "memo_ref" TEXT NULL,
    CONSTRAINT "CK_rule_change_log_action" CHECK (action IN ('upsert_custom','reset_official','seed_update','label_update','label_reset'))
);

CREATE INDEX "IX_rule_change_log_changed_at" ON "rule_change_log" ("changed_at");

CREATE INDEX "IX_rule_change_log_rule_set_id" ON "rule_change_log" ("rule_set_id");

CREATE INDEX "IX_rule_change_log_table_name" ON "rule_change_log" ("table_name");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| changed_by | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| rule_set_id | stage_rule_sets.id | Append-only provenance. The history may outlive the source. |
| table_name, entity_key | rule table selected by table_name | Polymorphic provenance. |

</details>

<details>
<summary><code>rule_cycle_policies</code></summary>

```sql
CREATE TABLE "rule_cycle_policies" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_rule_cycle_policies" PRIMARY KEY AUTOINCREMENT,
    "algorithm" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "effective_from" TEXT NOT NULL,
    "effective_to" TEXT NOT NULL,
    "grading_json" TEXT NOT NULL,
    "memo_ref" TEXT NOT NULL,
    "rule_set_id" INTEGER NOT NULL,
    "source_kind" TEXT NOT NULL,
    "source_note" TEXT NULL,
    "updated_at" TEXT NOT NULL,
    CONSTRAINT "FK_rule_cycle_policies_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_rule_cycle_policies_stage_rule_sets_rule_set_id" FOREIGN KEY ("rule_set_id") REFERENCES "stage_rule_sets" ("id") ON DELETE RESTRICT
);

CREATE INDEX "IX_rule_cycle_policies_cycle_code" ON "rule_cycle_policies" ("cycle_code");

CREATE UNIQUE INDEX "IX_rule_cycle_policies_rule_set_id_cycle_code" ON "rule_cycle_policies" ("rule_set_id", "cycle_code") WHERE deleted_at IS NULL;
```

</details>

<details>
<summary><code>school_file_letters</code></summary>

```sql
CREATE TABLE "school_file_letters" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_school_file_letters" PRIMARY KEY AUTOINCREMENT,
    "TransferId" INTEGER NOT NULL,
    "BatchId" TEXT NOT NULL,
    "Reference" TEXT NOT NULL,
    "LetterDate" TEXT NOT NULL,
    "RecipientSchool" TEXT NOT NULL,
    "RecipientDirectorate" TEXT NOT NULL,
    "RecipientAcademy" TEXT NOT NULL,
    "StudentCode" TEXT NOT NULL,
    "StudentName" TEXT NOT NULL,
    "Section" TEXT NOT NULL,
    "IncomingRequestReference" TEXT NULL,
    "IncomingRequestDate" TEXT NULL,
    "DispatchReference" TEXT NULL,
    "DispatchedOn" TEXT NULL,
    "ReceiptReference" TEXT NULL,
    "ReceivedOn" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    "DeletedAt" TEXT NULL,
    CONSTRAINT "FK_school_file_letters_student_massar_transfers_TransferId" FOREIGN KEY ("TransferId") REFERENCES "student_massar_transfers" ("Id") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_school_file_letters_BatchId_TransferId" ON "school_file_letters" ("BatchId", "TransferId");

CREATE INDEX "IX_school_file_letters_TransferId" ON "school_file_letters" ("TransferId");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| StudentCode, Section | student_massar_transfers via TransferId; annual students / sections | Copied identifiers on correspondence. TransferId already has a real FK. |

</details>

<details>
<summary><code>school_holidays</code></summary>

```sql
CREATE TABLE "school_holidays" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_school_holidays" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "holiday_date" TEXT NOT NULL,
    "label" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL
);

CREATE UNIQUE INDEX "ix_school_holidays_school_year_holiday_date" ON "school_holidays" ("school_year", "holiday_date") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |

</details>

<details>
<summary><code>school_identity</code></summary>

```sql
CREATE TABLE "school_identity" (
    "key" TEXT NOT NULL CONSTRAINT "PK_school_identity" PRIMARY KEY,
    "value" TEXT NOT NULL
);
```

Automatic indexes

- `sqlite_autoindex_school_identity_1` on `key` (BINARY)

</details>

<details>
<summary><code>school_years</code></summary>

```sql
CREATE TABLE "school_years" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_school_years" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "state" TEXT NOT NULL DEFAULT 'preparing',
    "start_date" TEXT NOT NULL,
    "end_date" TEXT NOT NULL,
    "closed_at" TEXT NULL,
    "reopened_by_user_id" INTEGER NULL,
    "reopened_at" TEXT NULL,
    "reopen_until" TEXT NULL,
    "reopen_reason" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL
);

CREATE UNIQUE INDEX "IX_school_years_school_year" ON "school_years" ("school_year") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| reopened_by_user_id | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |

</details>

<details>
<summary><code>section_aliases</code></summary>

```sql
CREATE TABLE "section_aliases" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_section_aliases" PRIMARY KEY AUTOINCREMENT,
    "cycle_code" TEXT NOT NULL,
    "raw_alias" TEXT NULL,
    "normalized_alias" TEXT NOT NULL,
    "section_code" TEXT NOT NULL,
    "source" TEXT NULL,
    "normalizer_version" INTEGER NOT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL
);

CREATE UNIQUE INDEX "IX_section_aliases_cycle_code_normalized_alias" ON "section_aliases" ("cycle_code", "normalized_alias") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |
| section_code | sections.section_code at lookup time | Alias is year-independent. The section catalog is annual. |

</details>

<details>
<summary><code>sections</code></summary>

```sql
CREATE TABLE "sections" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_sections" PRIMARY KEY AUTOINCREMENT,
    "section_code" TEXT NOT NULL,
    "raw_name" TEXT NOT NULL,
    "normalized_name" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "level_code" TEXT NOT NULL,
    "stream_code" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "is_active" INTEGER NOT NULL,
    "normalizer_version" INTEGER NOT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "AK_sections_section_code_cycle_code_school_year" UNIQUE ("section_code", "cycle_code", "school_year"),
    CONSTRAINT "CK_sections_is_active" CHECK (is_active IN (0, 1)),
    CONSTRAINT "CK_sections_level_no_wildcard" CHECK (level_code IS NULL OR level_code <> '*'),
    CONSTRAINT "CK_sections_stream_no_wildcard" CHECK (stream_code IS NULL OR stream_code <> '*'),
    CONSTRAINT "FK_sections_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_sections_education_levels_level_code_cycle_code" FOREIGN KEY ("level_code", "cycle_code") REFERENCES "education_levels" ("level_code", "cycle_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_sections_stream_master_stream_code_cycle_code" FOREIGN KEY ("stream_code", "cycle_code") REFERENCES "stream_master" ("stream_code", "cycle_code") ON DELETE RESTRICT
);

CREATE INDEX "IX_sections_cycle_code_level_code_school_year" ON "sections" ("cycle_code", "level_code", "school_year");

CREATE INDEX "IX_sections_level_code_cycle_code" ON "sections" ("level_code", "cycle_code");

CREATE INDEX "IX_sections_school_year_cycle_code" ON "sections" ("school_year", "cycle_code");

CREATE INDEX "IX_sections_stream_code_cycle_code" ON "sections" ("stream_code", "cycle_code");
```

Automatic indexes

- `sqlite_autoindex_sections_1` on `section_code` (BINARY), `cycle_code` (BINARY), `school_year` (BINARY)

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |

</details>

<details>
<summary><code>settings</code></summary>

```sql
CREATE TABLE "settings" (
    "key" TEXT NOT NULL CONSTRAINT "PK_settings" PRIMARY KEY,
    "value" TEXT NULL
);
```

Automatic indexes

- `sqlite_autoindex_settings_1` on `key` (BINARY)

</details>

<details>
<summary><code>sqlite_sequence</code></summary>

```sql
CREATE TABLE sqlite_sequence(name,seq);
```

</details>

<details>
<summary><code>staff_attendance</code></summary>

```sql
CREATE TABLE "staff_attendance" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_staff_attendance" PRIMARY KEY AUTOINCREMENT,
    "absence_period" TEXT NOT NULL,
    "arrival_time" TEXT NULL,
    "attendance_date" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "late_duration" INTEGER NULL,
    "notes" TEXT NULL,
    "reason" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "subject" TEXT NULL,
    "teacher_id" INTEGER NULL,
    "teacher_name" TEXT NULL,
    "type" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    CONSTRAINT "FK_staff_attendance_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

CREATE INDEX "IX_staff_attendance_school_year_attendance_date" ON "staff_attendance" ("school_year", "attendance_date");

CREATE INDEX "IX_staff_attendance_teacher_id_school_year" ON "staff_attendance" ("teacher_id", "school_year");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| subject | education_subjects.subject_code or label | Historic operational text. Check resolution policy. |

</details>

<details>
<summary><code>stage_rule_sets</code></summary>

```sql
CREATE TABLE "stage_rule_sets" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_stage_rule_sets" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "revision" INTEGER NOT NULL,
    "status" TEXT NOT NULL,
    "created_by" TEXT NULL,
    "reason" TEXT NOT NULL,
    "seed_version" INTEGER NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "CK_stage_rule_sets_status" CHECK (status IN ('draft','active','closed'))
);

CREATE INDEX "IX_stage_rule_sets_school_year" ON "stage_rule_sets" ("school_year");

CREATE UNIQUE INDEX "IX_stage_rule_sets_school_year_revision" ON "stage_rule_sets" ("school_year", "revision") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| created_by | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |

</details>

<details>
<summary><code>stream_master</code></summary>

```sql
CREATE TABLE "stream_master" (
    "cycle_code" TEXT NOT NULL,
    "stream_code" TEXT NOT NULL,
    "label_ar" TEXT NOT NULL,
    "is_active" INTEGER NOT NULL,
    "is_wildcard" INTEGER NOT NULL,
    "source" TEXT NULL,
    "seed_version" INTEGER NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "PK_stream_master" PRIMARY KEY ("cycle_code", "stream_code"),
    CONSTRAINT "AK_stream_master_stream_code_cycle_code" UNIQUE ("stream_code", "cycle_code"),
    CONSTRAINT "CK_stream_master_is_active" CHECK (is_active IN (0, 1)),
    CONSTRAINT "CK_stream_master_source" CHECK (source IS NULL OR source IN ('official','custom'))
);
```

Automatic indexes

- `sqlite_autoindex_stream_master_1` on `cycle_code` (BINARY), `stream_code` (BINARY)
- `sqlite_autoindex_stream_master_2` on `stream_code` (BINARY), `cycle_code` (BINARY)

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |

</details>

<details>
<summary><code>student_files</code></summary>

```sql
CREATE TABLE "student_files" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_student_files" PRIMARY KEY AUTOINCREMENT,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "doc_key" TEXT NOT NULL,
    "is_present" INTEGER NOT NULL,
    "school_year" TEXT NOT NULL,
    "student_id" INTEGER NOT NULL,
    "updated_at" TEXT NOT NULL,
    CONSTRAINT "FK_student_files_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_student_files_student_id_doc_key_school_year" ON "student_files" ("student_id", "doc_key", "school_year") WHERE deleted_at IS NULL;

CREATE INDEX "IX_student_files_student_id_school_year" ON "student_files" ("student_id", "school_year");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |

</details>

<details>
<summary><code>student_massar_transfers</code></summary>

```sql
CREATE TABLE "student_massar_transfers" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_student_massar_transfers" PRIMARY KEY AUTOINCREMENT,
    "StudentCode" TEXT NOT NULL,
    "FamilyName" TEXT NOT NULL,
    "GivenName" TEXT NOT NULL,
    "Direction" TEXT NOT NULL,
    "TransferDate" TEXT NOT NULL,
    "TransferType" TEXT NOT NULL,
    "OriginSchool" TEXT NOT NULL,
    "ReceivingSchool" TEXT NOT NULL,
    "OtherDirectorate" TEXT NOT NULL,
    "OtherAcademy" TEXT NOT NULL,
    "Level" TEXT NOT NULL,
    "SchoolYear" TEXT NOT NULL,
    "CycleCode" TEXT NOT NULL,
    "MovementId" INTEGER NULL,
    "CertificateNumber" TEXT NULL,
    "CertificateDate" TEXT NULL,
    "RequestNumber" TEXT NULL,
    "RequestDate" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    "DeletedAt" TEXT NULL
);

CREATE UNIQUE INDEX "IX_student_massar_transfers_SchoolYear_CycleCode_Direction_StudentCode_TransferDate" ON "student_massar_transfers" ("SchoolYear", "CycleCode", "Direction", "StudentCode", "TransferDate") WHERE "DeletedAt" IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| SchoolYear | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| CycleCode | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |
| StudentCode | students.code + school_year + cycle_code | Optional resolution of imported student code. The import supports unmatched students. |
| MovementId | student_movements.id | Optional operational link set by EfStudentTransferStore.LinkAsync. Retain unmatched imports. |
| Level | education_levels.(level_code, cycle_code) | Source-provided level may be display text. |

</details>

<details>
<summary><code>student_movements</code></summary>

```sql
CREATE TABLE "student_movements" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_student_movements" PRIMARY KEY AUTOINCREMENT,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "from_section" TEXT NULL,
    "movement_date" TEXT NOT NULL,
    "movement_type" TEXT NOT NULL,
    "notes" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "student_id" INTEGER NOT NULL,
    "to_section" TEXT NULL,
    "updated_at" TEXT NOT NULL,
    CONSTRAINT "FK_student_movements_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT
);

CREATE INDEX "IX_student_movements_school_year_cycle_code" ON "student_movements" ("school_year", "cycle_code");

CREATE INDEX "IX_student_movements_student_id_school_year" ON "student_movements" ("student_id", "school_year");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |
| from_section, to_section | sections.section_code + cycle + year | Historical placement at the event. |

</details>

<details>
<summary><code>student_orientation</code></summary>

```sql
CREATE TABLE "student_orientation" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_student_orientation" PRIMARY KEY AUTOINCREMENT,
    "student_id" INTEGER NOT NULL,
    "student_code" TEXT NOT NULL,
    "full_name" TEXT NULL,
    "gender" TEXT NULL,
    "section" TEXT NULL,
    "level" TEXT NULL,
    "origin_stream" TEXT NOT NULL,
    "choice_1" TEXT NULL,
    "choice_1_institution" TEXT NULL,
    "choice_2" TEXT NULL,
    "choice_2_institution" TEXT NULL,
    "choice_3" TEXT NULL,
    "choice_3_institution" TEXT NULL,
    "extra_choices_json" TEXT NULL,
    "assigned_stream" TEXT NULL,
    "receiving_institution" TEXT NULL,
    "decision_status" TEXT NOT NULL,
    "deviation_reason" TEXT NULL,
    "average" REAL NULL,
    "rank_num" INTEGER NULL,
    "notes" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "approved_by_user_id" INTEGER NULL,
    "approved_by_name" TEXT NULL,
    "approved_at_utc" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "CK_student_orientation_cycle_nonempty" CHECK (length(trim(cycle_code)) > 0),
    CONSTRAINT "CK_student_orientation_decision_status" CHECK (decision_status IN ('no_request','under_review','approved')),
    CONSTRAINT "FK_student_orientation_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_student_orientation_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT
);

CREATE INDEX "IX_student_orientation_cycle_code" ON "student_orientation" ("cycle_code");

CREATE INDEX "IX_student_orientation_school_year_cycle_code_decision_status" ON "student_orientation" ("school_year", "cycle_code", "decision_status");

CREATE INDEX "IX_student_orientation_school_year_cycle_code_section" ON "student_orientation" ("school_year", "cycle_code", "section");

CREATE INDEX "IX_student_orientation_school_year_origin_stream" ON "student_orientation" ("school_year", "origin_stream");

CREATE UNIQUE INDEX "IX_student_orientation_student_code_school_year" ON "student_orientation" ("student_code", "school_year") WHERE deleted_at IS NULL;

CREATE INDEX "IX_student_orientation_student_id_school_year" ON "student_orientation" ("student_id", "school_year");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| approved_by_user_id | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| student_code | students.code + data school year | Copied business key. Where present, the separate FK on student_id and school_year does not establish agreement with this code or the child cycle. |
| section | sections.section_code + cycle + year | Section value. Some imports, historical records, and legacy sessions carry a label or lack full scope. |
| level | education_levels.(level_code, cycle_code) | Verify code versus imported display value. |
| origin_stream, assigned_stream, extra_choices_json | stream_master.(stream_code, cycle_code) | Orientation preferences and outcomes. Resolve canonical values before choosing a constraint. |

</details>

<details>
<summary><code>student_profile_data</code></summary>

```sql
CREATE TABLE "student_profile_data" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_student_profile_data" PRIMARY KEY AUTOINCREMENT,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "data_json" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "student_code" TEXT NOT NULL,
    "student_id" INTEGER NOT NULL,
    "tab_key" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT NULL,
    CONSTRAINT "ck_profile_tab_key" CHECK (tab_key IN ('economic','social','health','followup','guidance')),
    CONSTRAINT "FK_student_profile_data_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_student_profile_data_student_code_tab_key_school_year" ON "student_profile_data" ("student_code", "tab_key", "school_year") WHERE deleted_at IS NULL;

CREATE INDEX "IX_student_profile_data_student_id_school_year" ON "student_profile_data" ("student_id", "school_year");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |
| updated_by | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| student_code | students.code + data school year | Copied business key. Where present, the separate FK on student_id and school_year does not establish agreement with this code or the child cycle. |

</details>

<details>
<summary><code>student_risk_snapshot</code></summary>

```sql
CREATE TABLE "student_risk_snapshot" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_student_risk_snapshot" PRIMARY KEY AUTOINCREMENT,
    "created_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "risk_level" TEXT NULL,
    "risk_score" INTEGER NULL,
    "school_year" TEXT NOT NULL,
    "student_code" TEXT NOT NULL,
    "student_id" INTEGER NOT NULL,
    "updated_at" TEXT NOT NULL,
    "updated_by" TEXT NULL,
    CONSTRAINT "FK_student_risk_snapshot_students_student_id_school_year" FOREIGN KEY ("student_id", "school_year") REFERENCES "students" ("id", "school_year") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_student_risk_snapshot_student_code_school_year" ON "student_risk_snapshot" ("student_code", "school_year") WHERE deleted_at IS NULL;

CREATE INDEX "IX_student_risk_snapshot_student_id_school_year" ON "student_risk_snapshot" ("student_id", "school_year");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| updated_by | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| student_code | students.code + data school year | Copied business key. Where present, the separate FK on student_id and school_year does not establish agreement with this code or the child cycle. |

</details>

<details>
<summary><code>students</code></summary>

```sql
CREATE TABLE "students" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_students" PRIMARY KEY AUTOINCREMENT,
    "birth_date" TEXT NULL,
    "birth_place" TEXT NOT NULL,
    "code" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "family_name" TEXT NULL,
    "full_name" TEXT NOT NULL,
    "gender" TEXT NULL,
    "level" TEXT NOT NULL,
    "normalized_full_name" TEXT NULL,
    "normalizer_version" INTEGER NULL,
    "registration_type" TEXT NOT NULL,
    "school_name" TEXT NOT NULL,
    "school_year" TEXT NOT NULL,
    "section" TEXT NULL,
    "status" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    CONSTRAINT "AK_students_id_school_year" UNIQUE ("id", "school_year"),
    CONSTRAINT "FK_students_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_students_sections_section_cycle_code_school_year" FOREIGN KEY ("section", "cycle_code", "school_year") REFERENCES "sections" ("section_code", "cycle_code", "school_year") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_students_code_school_year" ON "students" ("code", "school_year") WHERE deleted_at IS NULL;

CREATE INDEX "IX_students_cycle_code" ON "students" ("cycle_code");

CREATE INDEX "IX_students_school_year_cycle_code_normalized_full_name" ON "students" ("school_year", "cycle_code", "normalized_full_name");

CREATE INDEX "IX_students_school_year_cycle_code_section" ON "students" ("school_year", "cycle_code", "section");

CREATE INDEX "IX_students_school_year_cycle_code_status" ON "students" ("school_year", "cycle_code", "status");

CREATE INDEX "IX_students_section_cycle_code_school_year" ON "students" ("section", "cycle_code", "school_year");
```

Automatic indexes

- `sqlite_autoindex_students_1` on `id` (BINARY), `school_year` (BINARY)

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| level | education_levels.(level_code, cycle_code) | Verify code versus imported display value. |

</details>

<details>
<summary><code>subject_aliases</code></summary>

```sql
CREATE TABLE "subject_aliases" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_subject_aliases" PRIMARY KEY AUTOINCREMENT,
    "cycle_code" TEXT NOT NULL,
    "raw_alias" TEXT NOT NULL,
    "normalized_alias" TEXT NOT NULL,
    "subject_code" TEXT NOT NULL,
    "source" TEXT NULL,
    "normalizer_version" INTEGER NOT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "FK_subject_aliases_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_subject_aliases_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_subject_aliases_cycle_code_normalized_alias" ON "subject_aliases" ("cycle_code", "normalized_alias") WHERE deleted_at IS NULL;

CREATE INDEX "IX_subject_aliases_normalized_alias" ON "subject_aliases" ("normalized_alias");

CREATE INDEX "IX_subject_aliases_subject_code" ON "subject_aliases" ("subject_code");
```

</details>

<details>
<summary><code>subject_coefficients</code></summary>

```sql
CREATE TABLE "subject_coefficients" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_subject_coefficients" PRIMARY KEY AUTOINCREMENT,
    "rule_set_id" INTEGER NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "level_code" TEXT NOT NULL,
    "stream_code" TEXT NOT NULL,
    "subject_code" TEXT NOT NULL,
    "coefficient" INTEGER NOT NULL,
    "source" TEXT NOT NULL,
    "updated_by" TEXT NULL,
    "reason" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "CK_subject_coefficients_range" CHECK (coefficient BETWEEN 1 AND 20),
    CONSTRAINT "CK_subject_coefficients_source" CHECK (source IN ('official','custom')),
    CONSTRAINT "FK_subject_coefficients_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_subject_coefficients_education_levels_level_code_cycle_code" FOREIGN KEY ("level_code", "cycle_code") REFERENCES "education_levels" ("level_code", "cycle_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_subject_coefficients_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_subject_coefficients_stage_rule_sets_rule_set_id" FOREIGN KEY ("rule_set_id") REFERENCES "stage_rule_sets" ("id") ON DELETE RESTRICT,
    CONSTRAINT "FK_subject_coefficients_stream_master_stream_code_cycle_code" FOREIGN KEY ("stream_code", "cycle_code") REFERENCES "stream_master" ("stream_code", "cycle_code") ON DELETE RESTRICT
);

CREATE INDEX "IX_subject_coefficients_cycle_code" ON "subject_coefficients" ("cycle_code");

CREATE INDEX "IX_subject_coefficients_level_code_cycle_code" ON "subject_coefficients" ("level_code", "cycle_code");

CREATE UNIQUE INDEX "IX_subject_coefficients_rule_set_id_cycle_code_level_code_stream_code_subject_code_source" ON "subject_coefficients" ("rule_set_id", "cycle_code", "level_code", "stream_code", "subject_code", "source") WHERE deleted_at IS NULL;

CREATE INDEX "IX_subject_coefficients_stream_code_cycle_code" ON "subject_coefficients" ("stream_code", "cycle_code");

CREATE INDEX "IX_subject_coefficients_subject_code" ON "subject_coefficients" ("subject_code");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| updated_by | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |

</details>

<details>
<summary><code>subject_weight_rules</code></summary>

```sql
CREATE TABLE "subject_weight_rules" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_subject_weight_rules" PRIMARY KEY AUTOINCREMENT,
    "rule_set_id" INTEGER NOT NULL,
    "cycle_code" TEXT NOT NULL,
    "subject_code" TEXT NOT NULL,
    "exam_weight_bps" INTEGER NOT NULL,
    "activity_weight_bps" INTEGER NOT NULL,
    "source" TEXT NOT NULL,
    "updated_by" TEXT NULL,
    "reason" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    CONSTRAINT "CK_subject_weight_rules_range" CHECK (exam_weight_bps BETWEEN 0 AND 10000 AND activity_weight_bps BETWEEN 0 AND 10000),
    CONSTRAINT "CK_subject_weight_rules_source" CHECK (source IN ('official','custom')),
    CONSTRAINT "CK_subject_weight_rules_sum" CHECK (exam_weight_bps + activity_weight_bps = 10000),
    CONSTRAINT "FK_subject_weight_rules_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_subject_weight_rules_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_subject_weight_rules_stage_rule_sets_rule_set_id" FOREIGN KEY ("rule_set_id") REFERENCES "stage_rule_sets" ("id") ON DELETE RESTRICT
);

CREATE INDEX "IX_subject_weight_rules_cycle_code" ON "subject_weight_rules" ("cycle_code");

CREATE UNIQUE INDEX "IX_subject_weight_rules_rule_set_id_cycle_code_subject_code_source" ON "subject_weight_rules" ("rule_set_id", "cycle_code", "subject_code", "source") WHERE deleted_at IS NULL;

CREATE INDEX "IX_subject_weight_rules_subject_code" ON "subject_weight_rules" ("subject_code");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| updated_by | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |

</details>

<details>
<summary><code>support_sessions</code></summary>

```sql
CREATE TABLE "support_sessions" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_support_sessions" PRIMARY KEY AUTOINCREMENT,
    "teacher_id" INTEGER NULL,
    "teacher_name" TEXT NULL,
    "subject" TEXT NOT NULL,
    "section" TEXT NOT NULL,
    "room" TEXT NULL,
    "session_date" TEXT NOT NULL,
    "time_from" TEXT NOT NULL,
    "time_to" TEXT NOT NULL,
    "duration_hours" REAL NULL,
    "attendance_status" TEXT NOT NULL,
    "school_year" TEXT NOT NULL
);
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| teacher_id | teachers.id + school_year | Employment certificate or legacy session attribution. Confirm retention semantics for the snapshot before enforcing. |
| section | sections.section_code + cycle + year | Section value. Some imports, historical records, and legacy sessions carry a label or lack full scope. |
| subject | education_subjects.subject_code or label | Historic operational text. Check resolution policy. |

</details>

<details>
<summary><code>system_tags</code></summary>

```sql
CREATE TABLE "system_tags" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_system_tags" PRIMARY KEY AUTOINCREMENT,
    "tag_date" TEXT NOT NULL,
    "entity_type" TEXT NOT NULL,
    "entity_id" INTEGER NULL,
    "entity_name" TEXT NOT NULL,
    "tag_key" TEXT NOT NULL,
    "tag_label" TEXT NOT NULL,
    "details" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "note_group" TEXT NULL,
    "note_text" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL
);

CREATE INDEX "IX_system_tags_note_group" ON "system_tags" ("note_group");

CREATE INDEX "IX_system_tags_school_year_tag_date" ON "system_tags" ("school_year", "tag_date");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| entity_type, entity_id | record indicated by entity_type | Polymorphic target. A single ordinary FK cannot describe this pair. |

</details>

<details>
<summary><code>teacher_aliases</code></summary>

```sql
CREATE TABLE "teacher_aliases" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_aliases" PRIMARY KEY AUTOINCREMENT,
    "alias_name" TEXT NOT NULL,
    "alias_normalized" TEXT NOT NULL,
    "created_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "normalizer_version" INTEGER NOT NULL,
    "school_year" TEXT NOT NULL,
    "source" TEXT NULL,
    "teacher_id" INTEGER NOT NULL,
    "updated_at" TEXT NOT NULL,
    CONSTRAINT "FK_teacher_aliases_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

CREATE INDEX "IX_teacher_aliases_school_year_alias_normalized" ON "teacher_aliases" ("school_year", "alias_normalized");

CREATE INDEX "IX_teacher_aliases_teacher_id_school_year" ON "teacher_aliases" ("teacher_id", "school_year");

CREATE UNIQUE INDEX "IX_teacher_aliases_teacher_id_school_year_alias_normalized" ON "teacher_aliases" ("teacher_id", "school_year", "alias_normalized") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |

</details>

<details>
<summary><code>teacher_cycle_affiliations</code></summary>

```sql
CREATE TABLE "teacher_cycle_affiliations" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_cycle_affiliations" PRIMARY KEY AUTOINCREMENT,
    "cycle_code" TEXT NOT NULL,
    "is_active" INTEGER NOT NULL,
    "note" TEXT NULL,
    "reason" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "source" TEXT NOT NULL,
    "teacher_id" INTEGER NOT NULL,
    CONSTRAINT "FK_teacher_cycle_affiliations_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_teacher_cycle_affiliations_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

CREATE INDEX "IX_teacher_cycle_affiliations_cycle_code" ON "teacher_cycle_affiliations" ("cycle_code");

CREATE UNIQUE INDEX "IX_teacher_cycle_affiliations_teacher_id_school_year_cycle_code" ON "teacher_cycle_affiliations" ("teacher_id", "school_year", "cycle_code");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |

</details>

<details>
<summary><code>teacher_profile_details</code></summary>

```sql
CREATE TABLE "teacher_profile_details" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_profile_details" PRIMARY KEY AUTOINCREMENT,
    "activity_note" TEXT NULL,
    "administrative_score" REAL NULL,
    "children_count" INTEGER NULL,
    "created_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "inspection_score" REAL NULL,
    "inspection_year" TEXT NULL,
    "institution_appointment_date" TEXT NULL,
    "last_academic_qualification_institution" TEXT NULL,
    "last_academic_qualification_specialty" TEXT NULL,
    "last_academic_qualification_title" TEXT NULL,
    "last_academic_qualification_type" TEXT NULL,
    "last_academic_qualification_year" TEXT NULL,
    "last_professional_qualification_institution" TEXT NULL,
    "last_professional_qualification_specialty" TEXT NULL,
    "last_professional_qualification_title" TEXT NULL,
    "last_professional_qualification_year" TEXT NULL,
    "nationality" TEXT NULL,
    "notes" TEXT NULL,
    "reference_weekly_hours" INTEGER NULL,
    "salary_scale" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "spouse_ppr" TEXT NULL,
    "spouse_works_in_ministry" INTEGER NULL,
    "support_note" TEXT NULL,
    "teacher_id" INTEGER NOT NULL,
    "updated_at" TEXT NOT NULL,
    "weekly_activity_hours" REAL NULL,
    "weekly_support_hours" REAL NULL,
    CONSTRAINT "FK_teacher_profile_details_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_teacher_profile_details_teacher_id_school_year" ON "teacher_profile_details" ("teacher_id", "school_year") WHERE deleted_at IS NULL;
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |

</details>

<details>
<summary><code>teacher_qualifications</code></summary>

```sql
CREATE TABLE "teacher_qualifications" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_qualifications" PRIMARY KEY AUTOINCREMENT,
    "awarding_institution" TEXT NULL,
    "kind" TEXT NOT NULL,
    "sort_order" INTEGER NOT NULL DEFAULT 0,
    "specialty" TEXT NULL,
    "teacher_profile_details_id" INTEGER NOT NULL,
    "title" TEXT NULL,
    "year" TEXT NULL,
    CONSTRAINT "CK_teacher_qualifications_kind" CHECK (kind IN ('academic', 'professional')),
    CONSTRAINT "FK_teacher_qualifications_teacher_profile_details_teacher_profile_details_id" FOREIGN KEY ("teacher_profile_details_id") REFERENCES "teacher_profile_details" ("id") ON DELETE RESTRICT
);

CREATE INDEX "IX_teacher_qualifications_teacher_profile_details_id_sort_order" ON "teacher_qualifications" ("teacher_profile_details_id", "sort_order");
```

</details>

<details>
<summary><code>teacher_service_history</code></summary>

```sql
CREATE TABLE "teacher_service_history" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_service_history" PRIMARY KEY AUTOINCREMENT,
    "teacher_profile_details_id" INTEGER NOT NULL,
    "task" TEXT NULL,
    "institution" TEXT NULL,
    "locality" TEXT NULL,
    "directorate" TEXT NULL,
    "from_date" TEXT NULL,
    "to_date" TEXT NULL,
    "sort_order" INTEGER NOT NULL DEFAULT 0,
    CONSTRAINT "FK_teacher_service_history_teacher_profile_details_teacher_profile_details_id" FOREIGN KEY ("teacher_profile_details_id") REFERENCES "teacher_profile_details" ("id") ON DELETE RESTRICT
);

CREATE INDEX "IX_teacher_service_history_teacher_profile_details_id_sort_order" ON "teacher_service_history" ("teacher_profile_details_id", "sort_order");
```

</details>

<details>
<summary><code>teacher_teaching_assignments</code></summary>

```sql
CREATE TABLE "teacher_teaching_assignments" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_teacher_teaching_assignments" PRIMARY KEY AUTOINCREMENT,
    "confidence" TEXT NOT NULL DEFAULT 'review_required',
    "cycle_code" TEXT NOT NULL,
    "decided_at" TEXT NULL,
    "decided_by_user_id" INTEGER NULL,
    "decision_source" TEXT NOT NULL DEFAULT 'import_suggestion',
    "is_active" INTEGER NOT NULL,
    "level_code" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "section" TEXT NULL,
    "source" TEXT NOT NULL,
    "source_file_name" TEXT NULL,
    "subject_code" TEXT NULL,
    "subject_label" TEXT NULL,
    "teacher_id" INTEGER NOT NULL,
    CONSTRAINT "CK_teacher_teaching_assignments_level_no_wildcard" CHECK (level_code <> '*'),
    CONSTRAINT "FK_teacher_teaching_assignments_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_teacher_teaching_assignments_education_levels_level_code_cycle_code" FOREIGN KEY ("level_code", "cycle_code") REFERENCES "education_levels" ("level_code", "cycle_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_teacher_teaching_assignments_education_subjects_subject_code" FOREIGN KEY ("subject_code") REFERENCES "education_subjects" ("subject_code") ON DELETE RESTRICT,
    CONSTRAINT "FK_teacher_teaching_assignments_sections_section_cycle_code_school_year" FOREIGN KEY ("section", "cycle_code", "school_year") REFERENCES "sections" ("section_code", "cycle_code", "school_year") ON DELETE RESTRICT,
    CONSTRAINT "FK_teacher_teaching_assignments_teachers_teacher_id_school_year" FOREIGN KEY ("teacher_id", "school_year") REFERENCES "teachers" ("id", "school_year") ON DELETE RESTRICT
);

CREATE INDEX "IX_teacher_teaching_assignments_cycle_code" ON "teacher_teaching_assignments" ("cycle_code");

CREATE INDEX "IX_teacher_teaching_assignments_cycle_code_school_year" ON "teacher_teaching_assignments" ("cycle_code", "school_year");

CREATE INDEX "IX_teacher_teaching_assignments_cycle_code_school_year_confidence_is_active" ON "teacher_teaching_assignments" ("cycle_code", "school_year", "confidence", "is_active");

CREATE INDEX "IX_teacher_teaching_assignments_level_code_cycle_code" ON "teacher_teaching_assignments" ("level_code", "cycle_code");

CREATE INDEX "IX_teacher_teaching_assignments_section_cycle_code_school_year" ON "teacher_teaching_assignments" ("section", "cycle_code", "school_year");

CREATE INDEX "IX_teacher_teaching_assignments_subject_code" ON "teacher_teaching_assignments" ("subject_code");

CREATE INDEX "IX_teacher_teaching_assignments_teacher_id_school_year" ON "teacher_teaching_assignments" ("teacher_id", "school_year");

CREATE UNIQUE INDEX "ix_teacher_teaching_assignments_unique_scope"
ON "teacher_teaching_assignments" (
    "teacher_id",
    "school_year",
    "cycle_code",
    IFNULL("level_code", char(0)),
    IFNULL("section", char(0)),
    IFNULL("subject_code", char(0))
);
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| decided_by_user_id | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |

</details>

<details>
<summary><code>teachers</code></summary>

```sql
CREATE TABLE "teachers" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_teachers" PRIMARY KEY AUTOINCREMENT,
    "active" INTEGER NOT NULL DEFAULT 1,
    "address" TEXT NULL,
    "birth_date" TEXT NULL,
    "birth_place" TEXT NULL,
    "cadre" TEXT NULL,
    "cin" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL,
    "echelon" INTEGER NULL,
    "email" TEXT NULL,
    "full_name" TEXT NOT NULL,
    "full_name_fr" TEXT NULL,
    "function_title" TEXT NULL,
    "gender" TEXT NULL,
    "grade" TEXT NULL,
    "hire_date" TEXT NULL,
    "is_assigned" INTEGER NOT NULL DEFAULT 0,
    "is_surplus" INTEGER NOT NULL DEFAULT 0,
    "marital_status" TEXT NULL,
    "phone" TEXT NULL,
    "position" TEXT NULL,
    "ppr" TEXT NULL,
    "school_year" TEXT NOT NULL,
    "scope_type" TEXT NULL,
    "source" TEXT NULL,
    "source_function_code" TEXT NULL,
    "specialty_subject" TEXT NULL,
    "statut" TEXT NULL,
    "subject" TEXT NULL,
    "updated_at" TEXT NOT NULL,
    CONSTRAINT "AK_teachers_id_school_year" UNIQUE ("id", "school_year")
);

CREATE UNIQUE INDEX "IX_teachers_ppr_school_year" ON "teachers" ("ppr", "school_year") WHERE ppr IS NOT NULL AND ppr <> '' AND deleted_at IS NULL;

CREATE INDEX "IX_teachers_school_year" ON "teachers" ("school_year");
```

Automatic indexes

- `sqlite_autoindex_teachers_1` on `id` (BINARY), `school_year` (BINARY)

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| subject, specialty_subject | education_subjects.subject_code or label | Staff source values may be free text. |

</details>

<details>
<summary><code>timetable_data</code></summary>

```sql
CREATE TABLE "timetable_data" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_timetable_data" PRIMARY KEY AUTOINCREMENT,
    "cycle_code" TEXT NOT NULL,
    "data_json" TEXT NOT NULL,
    "school_year" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL
, "revision" INTEGER NOT NULL DEFAULT 1, "generation_id" TEXT NOT NULL DEFAULT '', "policy_json" TEXT NULL);

CREATE UNIQUE INDEX "IX_timetable_data_school_year_cycle_code" ON "timetable_data" ("school_year", "cycle_code");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| cycle_code | cycles.code | Cycle context. Some tables reach the catalog through another composite FK. Frozen documents retain their original context. |
| data_json | teachers, sections, subjects and timetable resources | Embedded activity references depend on the payload version and are outside ordinary scalar FKs. |

</details>

<details>
<summary><code>unresolved_reference</code></summary>

```sql
CREATE TABLE "unresolved_reference" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_unresolved_reference" PRIMARY KEY AUTOINCREMENT,
    "entity_type" TEXT NOT NULL,
    "entity_row_id" INTEGER NOT NULL,
    "column_name" TEXT NOT NULL,
    "raw_text" TEXT NOT NULL,
    "suggested_canonical" TEXT NULL,
    "score" REAL NULL,
    "status" TEXT NOT NULL,
    "reviewed_by" TEXT NULL,
    "reviewed_at" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL
);

CREATE UNIQUE INDEX "IX_unresolved_reference_entity_type_entity_row_id_column_name" ON "unresolved_reference" ("entity_type", "entity_row_id", "column_name") WHERE deleted_at IS NULL;

CREATE INDEX "IX_unresolved_reference_status" ON "unresolved_reference" ("status");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| reviewed_by | users.id / actor identity | Audit attribution. Check type, system/import actors, and retention before choosing a user FK. |
| entity_type, entity_row_id, column_name | record indicated by entity_type | Polymorphic import resolution target. Suggested values can remain unresolved. |
| suggested_canonical | candidate lookup selected by entity and column | A suggestion can be provisional. |

</details>

<details>
<summary><code>user_cycle_access</code></summary>

```sql
CREATE TABLE "user_cycle_access" (
    "user_id" INTEGER NOT NULL,
    "cycle_code" TEXT NOT NULL,
    CONSTRAINT "PK_user_cycle_access" PRIMARY KEY ("user_id", "cycle_code"),
    CONSTRAINT "FK_user_cycle_access_cycles_cycle_code" FOREIGN KEY ("cycle_code") REFERENCES "cycles" ("code") ON DELETE RESTRICT,
    CONSTRAINT "FK_user_cycle_access_users_user_id" FOREIGN KEY ("user_id") REFERENCES "users" ("id") ON DELETE RESTRICT
);

CREATE INDEX "IX_user_cycle_access_cycle_code_user_id" ON "user_cycle_access" ("cycle_code", "user_id");
```

Automatic indexes

- `sqlite_autoindex_user_cycle_access_1` on `user_id` (BINARY), `cycle_code` (BINARY)

</details>

<details>
<summary><code>users</code></summary>

```sql
CREATE TABLE "users" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_users" PRIMARY KEY AUTOINCREMENT,
    "created_at" TEXT NOT NULL,
    "disabled" INTEGER NOT NULL,
    "email" TEXT NULL,
    "last_login_at" TEXT NULL,
    "must_change_password" INTEGER NOT NULL,
    "name" TEXT COLLATE NOCASE NOT NULL,
    "password_hash" TEXT NULL,
    "role" TEXT NOT NULL
);

CREATE UNIQUE INDEX "IX_users_email" ON "users" ("email");

CREATE UNIQUE INDEX "IX_users_name" ON "users" ("name");
```

</details>

<details>
<summary><code>work_certificates</code></summary>

```sql
CREATE TABLE "work_certificates" (
    "id" INTEGER NOT NULL CONSTRAINT "PK_work_certificates" PRIMARY KEY AUTOINCREMENT,
    "school_year" TEXT NOT NULL,
    "number" INTEGER NOT NULL,
    "language" TEXT NOT NULL,
    "issue_date" TEXT NOT NULL,
    "teacher_id" INTEGER NOT NULL,
    "employee_name" TEXT NOT NULL,
    "ppr" TEXT NULL,
    "cin" TEXT NULL,
    "cadre" TEXT NULL,
    "function" TEXT NULL,
    "hire_date" TEXT NULL,
    "created_at" TEXT NOT NULL,
    "updated_at" TEXT NOT NULL,
    "deleted_at" TEXT NULL
, "gender" TEXT NULL);

CREATE UNIQUE INDEX "IX_work_certificates_school_year_number_language" ON "work_certificates" ("school_year", "number", "language");
```

| Implicit reference or scope check | Target | Interpretation |
|---|---|---|
| school_year | school_years.school_year | Calendar context. Parent rows are optional today. A composite FK to another annual entity may already enforce year agreement. |
| teacher_id | teachers.id + school_year | Employment certificate or legacy session attribution. Confirm retention semantics for the snapshot before enforcing. |

</details>

## Appendix C. Source-access inventory

The static scan identified 227 production files with persistence, model, SQL, or lifecycle references. Each line below points to the first matching location in that file for each access category. The separate interface list covers declarations, registration, and indirect callers. These entries describe source coverage, not runtime call frequency.

<details>
<summary>Developer tools (6 files)</summary>

- [Program.cs L32](../../dotnet/tools/ImportBatchCrashProbe/Program.cs#L32) — ADO or SQL L32, EF access L35
- [HarnessHost.cs L49](../../dotnet/tools/NavPerf/HarnessHost.cs#L49) — EF access L49, ADO or SQL L54, file or lifecycle L130
- [ReportWriter.cs L212](../../dotnet/tools/NavPerf/ReportWriter.cs#L212) — ADO or SQL L212
- [Seeding.cs L48](../../dotnet/tools/NavPerf/Seeding.cs#L48) — EF access L48
- [UiMeasurements.cs L182](../../dotnet/tools/NavPerf/UiMeasurements.cs#L182) — file or lifecycle L182, EF access L369, ADO or SQL L372, SQL text L373
- [synthetic-db.js L98](../../dotnet/tools/SyntheticDb/synthetic-db.js#L98) — SQL text L98, ADO or SQL L99

</details>

<details>
<summary>Pencil2.App (15 files)</summary>

- [App.xaml.cs L64](../../dotnet/src/Pencil2.App/App.xaml.cs#L64) — ADO or SQL L64, file or lifecycle L126
- [ImportCenterViewModel.cs L59](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L59) — file or lifecycle L59, EF access L942
- [AppComposition.cs L56](../../dotnet/src/Pencil2.App/Services/AppComposition.cs#L56) — EF access L56
- [AppHostFactory.cs L77](../../dotnet/src/Pencil2.App/Services/AppHostFactory.cs#L77) — ADO or SQL L77, file or lifecycle L126, EF access L175
- [DatabaseLifecycle.cs L40](../../dotnet/src/Pencil2.App/Services/DatabaseLifecycle.cs#L40) — file or lifecycle L40
- [GatedBackupService.cs L9](../../dotnet/src/Pencil2.App/Services/GatedBackupService.cs#L9) — file or lifecycle L9
- [GatedDatabaseKeySlot.cs L11](../../dotnet/src/Pencil2.App/Services/GatedDatabaseKeySlot.cs#L11) — file or lifecycle L11
- [GatedUnitOfWork.cs L8](../../dotnet/src/Pencil2.App/Services/GatedUnitOfWork.cs#L8) — file or lifecycle L8
- [ReferenceDataComposition.cs L23](../../dotnet/src/Pencil2.App/Services/ReferenceDataComposition.cs#L23) — EF access L23
- [ShellViewModel.cs L113](../../dotnet/src/Pencil2.App/Shell/ShellViewModel.cs#L113) — file or lifecycle L113
- [ShellWindow.xaml.cs L23](../../dotnet/src/Pencil2.App/Shell/ShellWindow.xaml.cs#L23) — file or lifecycle L23
- [ShutdownCoordinator.cs L20](../../dotnet/src/Pencil2.App/Shell/ShutdownCoordinator.cs#L20) — file or lifecycle L20
- [StartupCoordinator.cs L36](../../dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs#L36) — file or lifecycle L36, EF access L38
- [StartupRecovery.cs L79](../../dotnet/src/Pencil2.App/Startup/StartupRecovery.cs#L79) — file or lifecycle L79
- [StudentProfileViewModel.cs L46](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs#L46) — EF access L46, file or lifecycle L47

</details>

<details>
<summary>Pencil2.Application (2 files)</summary>

- [AbsenceService.cs L178](../../dotnet/src/Pencil2.Application/Absences/AbsenceService.cs#L178) — EF access L178
- [GradeStore.cs L312](../../dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L312) — EF access L312

</details>

<details>
<summary>Pencil2.Infrastructure/Audit (6 files)</summary>

- [AuditEntityConfiguration.cs L9](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditEntityConfiguration.cs#L9) — EF model L9
- [AuditReader.cs L95](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditReader.cs#L95) — EF access L95
- [AuditRetentionService.cs L17](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditRetentionService.cs#L17) — EF access L17, ADO or SQL L51, SQL text L53
- [AuditSaveChangesInterceptor.cs L54](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L54) — EF access L54
- [EfImportAuditSink.cs L18](../../dotnet/src/Pencil2.Infrastructure/Audit/EfImportAuditSink.cs#L18) — EF access L18
- [EfTimetableAuditSink.cs L17](../../dotnet/src/Pencil2.Infrastructure/Audit/EfTimetableAuditSink.cs#L17) — EF access L17

</details>

<details>
<summary>Pencil2.Infrastructure/Backup (2 files)</summary>

- [EncryptedBackupService.cs L18](../../dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs#L18) — file or lifecycle L18, ADO or SQL L44, SQL text L441
- [IBackupService.cs L11](../../dotnet/src/Pencil2.Infrastructure/Backup/IBackupService.cs#L11) — file or lifecycle L11

</details>

<details>
<summary>Pencil2.Infrastructure/Data (76 files)</summary>

- [AbsenceCorrectionPlan.cs L17](../../dotnet/src/Pencil2.Infrastructure/Data/AbsenceCorrectionPlan.cs#L17) — EF access L17
- [AbsenceDayEntityConfiguration.cs L8](../../dotnet/src/Pencil2.Infrastructure/Data/AbsenceDayEntityConfiguration.cs#L8) — EF model L8
- [AbsenceEntityConfiguration.cs L13](../../dotnet/src/Pencil2.Infrastructure/Data/AbsenceEntityConfiguration.cs#L13) — EF model L13
- [AbsenceDayBackfill.cs L12](../../dotnet/src/Pencil2.Infrastructure/Data/Absences/AbsenceDayBackfill.cs#L12) — EF access L12, ADO or SQL L15
- [AffiliationCorrectionPlan.cs L32](../../dotnet/src/Pencil2.Infrastructure/Data/AffiliationCorrectionPlan.cs#L32) — EF access L32
- [AmbientDbScope.cs L13](../../dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs#L13) — EF access L13
- [AssignmentCorrectionPlan.cs L18](../../dotnet/src/Pencil2.Infrastructure/Data/AssignmentCorrectionPlan.cs#L18) — EF access L18
- [ClassSessionStatusEntityConfiguration.cs L8](../../dotnet/src/Pencil2.Infrastructure/Data/ClassSessionStatusEntityConfiguration.cs#L8) — EF model L8
- [ClosedYearBackstop.cs L72](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L72) — EF access L72
- [CompensationSessionEntityConfiguration.cs L16](../../dotnet/src/Pencil2.Infrastructure/Data/CompensationSessionEntityConfiguration.cs#L16) — EF model L16
- [CorrespondenceLetterEntityConfiguration.cs L12](../../dotnet/src/Pencil2.Infrastructure/Data/CorrespondenceLetterEntityConfiguration.cs#L12) — EF model L12
- [ClassCouncilDecisionConfiguration.cs L10](../../dotnet/src/Pencil2.Infrastructure/Data/Councils/ClassCouncilDecisionConfiguration.cs#L10) — EF model L10
- [ClassCouncilDecisionGuard.cs L17](../../dotnet/src/Pencil2.Infrastructure/Data/Councils/ClassCouncilDecisionGuard.cs#L17) — EF access L17
- [DatabaseHolidayProvider.cs L9](../../dotnet/src/Pencil2.Infrastructure/Data/DatabaseHolidayProvider.cs#L9) — EF access L9
- [DbContextLease.cs L10](../../dotnet/src/Pencil2.Infrastructure/Data/DbContextLease.cs#L10) — EF access L10
- [EfFetMappingCorrectionPlanScope.cs L10](../../dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs#L10) — EF access L10
- [EfSchoolYearCalendarRepository.cs L9](../../dotnet/src/Pencil2.Infrastructure/Data/EfSchoolYearCalendarRepository.cs#L9) — EF access L9
- [EfUnitOfWork.cs L14](../../dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs#L14) — EF access L14
- [FetMappingCorrectionPlan.cs L16](../../dotnet/src/Pencil2.Infrastructure/Data/FetMappingCorrectionPlan.cs#L16) — EF access L16
- [GradeCorrectionPlan.cs L15](../../dotnet/src/Pencil2.Infrastructure/Data/GradeCorrectionPlan.cs#L15) — EF access L15
- [ExamPaperReceiptConfiguration.cs L9](../../dotnet/src/Pencil2.Infrastructure/Data/Grades/ExamPaperReceiptConfiguration.cs#L9) — EF model L9
- [GradeAssessmentBackfill.cs L20](../../dotnet/src/Pencil2.Infrastructure/Data/Grades/GradeAssessmentBackfill.cs#L20) — EF access L20, ADO or SQL L161, SQL text L163
- [GradeTeacherCorrectionPlan.cs L21](../../dotnet/src/Pencil2.Infrastructure/Data/GradeTeacherCorrectionPlan.cs#L21) — EF access L21
- [GradeTeacherIdentityConfiguration.cs L14](../../dotnet/src/Pencil2.Infrastructure/Data/GradeTeacherIdentityConfiguration.cs#L14) — EF model L14
- [IdentityEntityConfigurations.cs L11](../../dotnet/src/Pencil2.Infrastructure/Data/IdentityEntityConfigurations.cs#L11) — EF model L11
- [ImportBatchEntityConfiguration.cs L14](../../dotnet/src/Pencil2.Infrastructure/Data/ImportBatchEntityConfiguration.cs#L14) — EF model L14
- [InspectorEntityConfiguration.cs L14](../../dotnet/src/Pencil2.Infrastructure/Data/InspectorEntityConfiguration.cs#L14) — EF model L14
- [CalculationIssuanceConfiguration.cs L8](../../dotnet/src/Pencil2.Infrastructure/Data/Issuance/CalculationIssuanceConfiguration.cs#L8) — EF model L8
- [CalculationIssuanceGuard.cs L19](../../dotnet/src/Pencil2.Infrastructure/Data/Issuance/CalculationIssuanceGuard.cs#L19) — EF access L19
- [LookupChildEntityConfigurations.cs L31](../../dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs#L31) — EF model L31
- [LookupIndexConfigurations.cs L19](../../dotnet/src/Pencil2.Infrastructure/Data/LookupIndexConfigurations.cs#L19) — EF model L19
- [FetSectionMappingEntityConfiguration.cs L7](../../dotnet/src/Pencil2.Infrastructure/Data/Lookups/FetSectionMappingEntityConfiguration.cs#L7) — EF model L7
- [LookupEntityConfigurations.cs L18](../../dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupEntityConfigurations.cs#L18) — EF model L18
- [LookupSeeder.cs L19](../../dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupSeeder.cs#L19) — EF access L19
- [QualifiantSectionLevelBackfill.cs L17](../../dotnet/src/Pencil2.Infrastructure/Data/Lookups/QualifiantSectionLevelBackfill.cs#L17) — EF access L17
- [RuleChangeLogEntityConfiguration.cs L11](../../dotnet/src/Pencil2.Infrastructure/Data/Lookups/RuleChangeLogEntityConfiguration.cs#L11) — EF model L11
- [MigrationCatalog.cs L9](../../dotnet/src/Pencil2.Infrastructure/Data/MigrationCatalog.cs#L9) — EF access L9, EF model L11
- [ModelBuilderExtensions.cs L15](../../dotnet/src/Pencil2.Infrastructure/Data/ModelBuilderExtensions.cs#L15) — EF model L15
- [Pencil2DbContext.cs L19](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L19) — EF access L19, EF model L90
- [Pencil2DbContext.Modules.cs L19](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.Modules.cs#L19) — EF access L19, EF model L21
- [Pencil2DbContextFactory.cs L18](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContextFactory.cs#L18) — EF access L18, ADO or SQL L29
- [ProfileCorrectionPlan.cs L27](../../dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs#L27) — EF access L27
- [SchoolFileLetterConfiguration.cs L7](../../dotnet/src/Pencil2.Infrastructure/Data/SchoolFileLetterConfiguration.cs#L7) — EF model L7
- [SchoolHolidayConfiguration.cs L7](../../dotnet/src/Pencil2.Infrastructure/Data/SchoolHolidayConfiguration.cs#L7) — EF model L7
- [SchoolYearEntityConfiguration.cs L8](../../dotnet/src/Pencil2.Infrastructure/Data/SchoolYearEntityConfiguration.cs#L8) — EF model L8
- [ServiceCollectionExtensions.cs L44](../../dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs#L44) — EF access L44, file or lifecycle L147
- [SqliteMigrationRunner.cs L31](../../dotnet/src/Pencil2.Infrastructure/Data/SqliteMigrationRunner.cs#L31) — file or lifecycle L31, EF access L37, ADO or SQL L41, SQL text L126
- [StaffAttendanceRecordEntityConfiguration.cs L17](../../dotnet/src/Pencil2.Infrastructure/Data/StaffAttendanceRecordEntityConfiguration.cs#L17) — EF model L17
- [EfReferenceDataService.Correction.cs L32](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfReferenceDataService.Correction.cs#L32) — EF access L32
- [EfReferenceDataService.cs L42](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfReferenceDataService.cs#L42) — EF access L42
- [EfRulePackageService.cs L19](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfRulePackageService.cs#L19) — EF access L19
- [EfRulePackageService.Storage.cs L13](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfRulePackageService.Storage.cs#L13) — EF access L13
- [EfStageRuleSetStore.cs L18](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfStageRuleSetStore.cs#L18) — EF access L18
- [PublishedRuleRowGuard.cs L10](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/PublishedRuleRowGuard.cs#L10) — EF access L10
- [RuleCorrectionPlan.cs L16](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleCorrectionPlan.cs#L16) — EF access L16
- [RuleCyclePolicy.cs L21](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleCyclePolicy.cs#L21) — EF model L21
- [RulePackageCorrectionPlan.cs L35](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RulePackageCorrectionPlan.cs#L35) — EF access L35
- [RulePolicyWriteGuard.cs L13](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RulePolicyWriteGuard.cs#L13) — EF access L13
- [RuleProvisioner.cs L78](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleProvisioner.cs#L78) — EF access L78
- [RuleRevisionPublisher.cs L14](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L14) — EF access L14
- [StudentEntityConfiguration.cs L11](../../dotnet/src/Pencil2.Infrastructure/Data/StudentEntityConfiguration.cs#L11) — EF model L11
- [StudentFileCorrectionPlan.cs L17](../../dotnet/src/Pencil2.Infrastructure/Data/StudentFileCorrectionPlan.cs#L17) — EF access L17
- [StudentFileEntityConfiguration.cs L11](../../dotnet/src/Pencil2.Infrastructure/Data/StudentFileEntityConfiguration.cs#L11) — EF model L11
- [StudentMovementCorrectionPlan.cs L23](../../dotnet/src/Pencil2.Infrastructure/Data/StudentMovementCorrectionPlan.cs#L23) — EF access L23
- [StudentMovementEntityConfiguration.cs L9](../../dotnet/src/Pencil2.Infrastructure/Data/StudentMovementEntityConfiguration.cs#L9) — EF model L9
- [StudentOrientationEntityConfiguration.cs L9](../../dotnet/src/Pencil2.Infrastructure/Data/StudentOrientationEntityConfiguration.cs#L9) — EF model L9
- [StudentProfileDataConfiguration.cs L9](../../dotnet/src/Pencil2.Infrastructure/Data/StudentProfileDataConfiguration.cs#L9) — EF model L9
- [StudentTransferConfiguration.cs L7](../../dotnet/src/Pencil2.Infrastructure/Data/StudentTransferConfiguration.cs#L7) — EF model L7
- [SupportSessionEntityConfiguration.cs L14](../../dotnet/src/Pencil2.Infrastructure/Data/SupportSessionEntityConfiguration.cs#L14) — EF model L14
- [SystemTagEntityConfiguration.cs L17](../../dotnet/src/Pencil2.Infrastructure/Data/SystemTagEntityConfiguration.cs#L17) — EF model L17
- [TeacherCorrectionEffects.cs L20](../../dotnet/src/Pencil2.Infrastructure/Data/TeacherCorrectionEffects.cs#L20) — EF access L20
- [TeacherEntityConfiguration.cs L15](../../dotnet/src/Pencil2.Infrastructure/Data/TeacherEntityConfiguration.cs#L15) — EF model L15
- [TeacherProfileDetailsEntityConfiguration.cs L9](../../dotnet/src/Pencil2.Infrastructure/Data/TeacherProfileDetailsEntityConfiguration.cs#L9) — EF model L9
- [TimetableDataRowEntityConfiguration.cs L12](../../dotnet/src/Pencil2.Infrastructure/Data/TimetableDataRowEntityConfiguration.cs#L12) — EF model L12
- [UnresolvedReferenceEntityConfiguration.cs L9](../../dotnet/src/Pencil2.Infrastructure/Data/UnresolvedReferenceEntityConfiguration.cs#L9) — EF model L9
- [WorkCertificateConfiguration.cs L8](../../dotnet/src/Pencil2.Infrastructure/Data/WorkCertificateConfiguration.cs#L8) — EF model L8

</details>

<details>
<summary>Pencil2.Infrastructure/Encryption (4 files)</summary>

- [DatabaseKeyManager.cs L50](../../dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs#L50) — file or lifecycle L50, ADO or SQL L304
- [DatabaseKeySlotPasswordSync.cs L11](../../dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeySlotPasswordSync.cs#L11) — file or lifecycle L11
- [DatabaseKeySource.cs L104](../../dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeySource.cs#L104) — ADO or SQL L104
- [SqliteConnectionFactory.cs L9](../../dotnet/src/Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs#L9) — ADO or SQL L9, SQL text L201

</details>

<details>
<summary>Pencil2.Infrastructure/Importer (9 files)</summary>

- [ElectronDbImporter.cs L20](../../dotnet/src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs#L20) — file or lifecycle L20, ADO or SQL L80, EF access L215, SQL text L450
- [AliasMigration.cs L120](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/AliasMigration.cs#L120) — EF access L120, ADO or SQL L191, SQL text L236
- [EfUnresolvedEntityWriter.cs L25](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/EfUnresolvedEntityWriter.cs#L25) — EF access L25, ADO or SQL L67
- [LookupResolveStage.cs L16](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/LookupResolveStage.cs#L16) — ADO or SQL L16
- [SectionLevelBackfill.cs L82](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/SectionLevelBackfill.cs#L82) — ADO or SQL L82, SQL text L92
- [SqliteLookupCatalogLoader.cs L20](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/SqliteLookupCatalogLoader.cs#L20) — ADO or SQL L20, SQL text L24
- [UnresolvedReferenceStore.cs L67](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedReferenceStore.cs#L67) — EF access L67, ADO or SQL L124, SQL text L126
- [UnresolvedWorklistService.cs L66](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedWorklistService.cs#L66) — EF access L66
- [SqliteImportTarget.cs L34](../../dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs#L34) — file or lifecycle L34, EF access L63, ADO or SQL L85, SQL text L374

</details>

<details>
<summary>Pencil2.Infrastructure/Migrations (68 files)</summary>

- [20261021034657_0001_Baseline.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261021034657_0001_Baseline.cs#L12) — EF model L12
- [20261021034657_0001_Baseline.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261021034657_0001_Baseline.Designer.cs#L13) — EF access L13, EF model L14
- [20261021214653_SoftDeleteUniqueIndexes.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261021214653_SoftDeleteUniqueIndexes.cs#L11) — EF model L11
- [20261021214653_SoftDeleteUniqueIndexes.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261021214653_SoftDeleteUniqueIndexes.Designer.cs#L13) — EF access L13, EF model L14
- [20261025012000_0003_TeachersStaff.cs L8](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025012000_0003_TeachersStaff.cs#L8) — EF model L8, SQL text L47
- [20261025012000_0003_TeachersStaff.Designer.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025012000_0003_TeachersStaff.Designer.cs#L12) — EF access L12, EF model L13
- [20261025125223_0004_Inspectors.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025125223_0004_Inspectors.cs#L11) — EF model L11
- [20261025125223_0004_Inspectors.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025125223_0004_Inspectors.Designer.cs#L13) — EF access L13, EF model L14
- [20261025130854_0005_StaffOperations.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025130854_0005_StaffOperations.cs#L12) — EF model L12
- [20261025130854_0005_StaffOperations.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025130854_0005_StaffOperations.Designer.cs#L13) — EF access L13, EF model L14
- [20261025131018_0006_TimetableData.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025131018_0006_TimetableData.cs#L11) — EF model L11
- [20261025131018_0006_TimetableData.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025131018_0006_TimetableData.Designer.cs#L13) — EF access L13, EF model L14
- [20261025131159_0007_PerformanceInputs.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025131159_0007_PerformanceInputs.cs#L12) — EF model L12
- [20261025131159_0007_PerformanceInputs.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025131159_0007_PerformanceInputs.Designer.cs#L13) — EF access L13, EF model L14
- [20261025204804_0008_AssignmentReview.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025204804_0008_AssignmentReview.cs#L11) — EF model L11
- [20261025204804_0008_AssignmentReview.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025204804_0008_AssignmentReview.Designer.cs#L13) — EF access L13, EF model L14
- [20261025205958_0009_GradeTeacherResolution.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025205958_0009_GradeTeacherResolution.cs#L11) — EF model L11
- [20261025205958_0009_GradeTeacherResolution.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025205958_0009_GradeTeacherResolution.Designer.cs#L13) — EF access L13, EF model L14
- [20261025230951_0010_GradeAssessments.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025230951_0010_GradeAssessments.cs#L11) — EF model L11
- [20261025230951_0010_GradeAssessments.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261025230951_0010_GradeAssessments.Designer.cs#L13) — EF access L13, EF model L14
- [20261026235221_0011_TimetableDataCycle.cs L23](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261026235221_0011_TimetableDataCycle.cs#L23) — SQL text L23, EF model L82
- [20261026235221_0011_TimetableDataCycle.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261026235221_0011_TimetableDataCycle.Designer.cs#L13) — EF access L13, EF model L14
- [20261027120000_0012_AbsenceDaysAndClassSessionStatus.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261027120000_0012_AbsenceDaysAndClassSessionStatus.cs#L13) — SQL text L13, EF model L91
- [20261027120000_0012_AbsenceDaysAndClassSessionStatus.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261027120000_0012_AbsenceDaysAndClassSessionStatus.Designer.cs#L13) — EF access L13, EF model L14
- [20261028000000_0013_SchoolYears.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261028000000_0013_SchoolYears.cs#L12) — EF model L12
- [20261028000000_0013_SchoolYears.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261028000000_0013_SchoolYears.Designer.cs#L13) — EF access L13, EF model L14
- [20261030224635_0014_StudentProfile.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261030224635_0014_StudentProfile.cs#L11) — EF model L11
- [20261030224635_0014_StudentProfile.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261030224635_0014_StudentProfile.Designer.cs#L13) — EF access L13, EF model L14
- [20261101000000_0015_ConcurrencyTokens.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261101000000_0015_ConcurrencyTokens.cs#L11) — EF model L11
- [20261101000000_0015_ConcurrencyTokens.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261101000000_0015_ConcurrencyTokens.Designer.cs#L13) — EF access L13, EF model L14
- [20261101010000_0016_AbsenceCycleBackfill.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261101010000_0016_AbsenceCycleBackfill.cs#L11) — EF model L11, SQL text L14
- [20261101010000_0016_AbsenceCycleBackfill.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261101010000_0016_AbsenceCycleBackfill.Designer.cs#L13) — EF access L13, EF model L14
- [20261101020000_0017_GradesAuditAndLegacyUniqueness.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261101020000_0017_GradesAuditAndLegacyUniqueness.cs#L11) — EF model L11, SQL text L32
- [20261101020000_0017_GradesAuditAndLegacyUniqueness.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261101020000_0017_GradesAuditAndLegacyUniqueness.Designer.cs#L13) — EF access L13, EF model L14
- [20261101030000_0018_SchoolHolidays.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261101030000_0018_SchoolHolidays.cs#L12) — EF model L12
- [20261101030000_0018_SchoolHolidays.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261101030000_0018_SchoolHolidays.Designer.cs#L13) — EF access L13, EF model L14
- [20261102000000_0019_TimetableRevisionAndConcurrency.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261102000000_0019_TimetableRevisionAndConcurrency.cs#L12) — EF model L12
- [20261102000000_0019_TimetableRevisionAndConcurrency.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261102000000_0019_TimetableRevisionAndConcurrency.Designer.cs#L13) — EF access L13, EF model L14
- [20261104090000_0020_ImportBatches.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261104090000_0020_ImportBatches.cs#L12) — EF model L12
- [20261104090000_0020_ImportBatches.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261104090000_0020_ImportBatches.Designer.cs#L13) — EF access L13, EF model L14
- [20261104120000_0021_FetSectionMappings.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261104120000_0021_FetSectionMappings.cs#L11) — EF model L11
- [20261104120000_0021_FetSectionMappings.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261104120000_0021_FetSectionMappings.Designer.cs#L13) — EF access L13, EF model L14
- [20261105101510_0022_RuleCyclePolicies.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261105101510_0022_RuleCyclePolicies.cs#L11) — EF model L11
- [20261105101510_0022_RuleCyclePolicies.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261105101510_0022_RuleCyclePolicies.Designer.cs#L13) — EF access L13, EF model L14
- [20261105120000_0023_CalculationIssuances.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261105120000_0023_CalculationIssuances.cs#L11) — EF model L11
- [20261105120000_0023_CalculationIssuances.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261105120000_0023_CalculationIssuances.Designer.cs#L13) — EF access L13, EF model L14
- [20261115174147_0024_TeacherProfileDetails.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261115174147_0024_TeacherProfileDetails.cs#L11) — EF model L11
- [20261115174147_0024_TeacherProfileDetails.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261115174147_0024_TeacherProfileDetails.Designer.cs#L13) — EF access L13, EF model L14
- [20261116223000_0025_SchemaDriftAndUniqueIndexes.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261116223000_0025_SchemaDriftAndUniqueIndexes.cs#L11) — EF model L11, SQL text L23
- [20261116223000_0025_SchemaDriftAndUniqueIndexes.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261116223000_0025_SchemaDriftAndUniqueIndexes.Designer.cs#L13) — EF access L13, EF model L14
- [20261116223500_0026_CompositeAnnualForeignKeys.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261116223500_0026_CompositeAnnualForeignKeys.cs#L12) — SQL text L12, EF model L3132, ADO or SQL L3137
- [20261116223500_0026_CompositeAnnualForeignKeys.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261116223500_0026_CompositeAnnualForeignKeys.Designer.cs#L13) — EF access L13, EF model L14
- [20261120193854_0027_ResultsManagementPages.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261120193854_0027_ResultsManagementPages.cs#L12) — EF model L12
- [20261120193854_0027_ResultsManagementPages.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261120193854_0027_ResultsManagementPages.Designer.cs#L13) — EF access L13, EF model L14
- [20261129010903_0028_WorkCertificates.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261129010903_0028_WorkCertificates.cs#L12) — EF model L12
- [20261129010903_0028_WorkCertificates.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261129010903_0028_WorkCertificates.Designer.cs#L13) — EF access L13, EF model L14
- [20261129144529_0029_WorkCertificateGender.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261129144529_0029_WorkCertificateGender.cs#L11) — EF model L11
- [20261129144529_0029_WorkCertificateGender.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261129144529_0029_WorkCertificateGender.Designer.cs#L13) — EF access L13, EF model L14
- [20261129173000_0030_NormalizeTeacherPprCase.cs L11](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261129173000_0030_NormalizeTeacherPprCase.cs#L11) — EF model L11, SQL text L18
- [20261129173000_0030_NormalizeTeacherPprCase.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261129173000_0030_NormalizeTeacherPprCase.Designer.cs#L13) — EF access L13, EF model L14
- [20261205231255_0031_StudentMassarTransfers.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261205231255_0031_StudentMassarTransfers.cs#L12) — EF model L12
- [20261205231255_0031_StudentMassarTransfers.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261205231255_0031_StudentMassarTransfers.Designer.cs#L13) — EF access L13, EF model L14
- [20261205233110_0032_SchoolFileCorrespondence.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261205233110_0032_SchoolFileCorrespondence.cs#L12) — EF model L12
- [20261205233110_0032_SchoolFileCorrespondence.Designer.cs L13](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261205233110_0032_SchoolFileCorrespondence.Designer.cs#L13) — EF access L13, EF model L14
- [Pencil2DbContextModelSnapshot.cs L12](../../dotnet/src/Pencil2.Infrastructure/Migrations/Pencil2DbContextModelSnapshot.cs#L12) — EF access L12, EF model L13
- [Pencil2DesignTimeDbContextFactory.cs L9](../../dotnet/src/Pencil2.Infrastructure/Migrations/Pencil2DesignTimeDbContextFactory.cs#L9) — EF access L9
- [SchemaIntegrityMigrationHistory.cs L16](../../dotnet/src/Pencil2.Infrastructure/Migrations/SchemaIntegrityMigrationHistory.cs#L16) — SQL text L16
- [SchemaIntegrityMigrationPreflight.cs L18](../../dotnet/src/Pencil2.Infrastructure/Migrations/SchemaIntegrityMigrationPreflight.cs#L18) — SQL text L18

</details>

<details>
<summary>Pencil2.Infrastructure/Repositories (45 files)</summary>

- [EfAbsenceCorrectionStore.cs L16](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceCorrectionStore.cs#L16) — EF access L16
- [EfAbsenceRepository.cs L23](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs#L23) — EF access L23, ADO or SQL L918
- [EfAffiliationCorrectionStore.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAffiliationCorrectionStore.cs#L14) — EF access L14
- [EfAffiliationRepository.cs L20](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAffiliationRepository.cs#L20) — EF access L20
- [EfAssignmentCorrectionStore.cs L16](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentCorrectionStore.cs#L16) — EF access L16
- [EfAssignmentReviewRepository.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentReviewRepository.cs#L14) — EF access L14, SQL text L34
- [EfCalculationIssuanceStore.cs L11](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCalculationIssuanceStore.cs#L11) — EF access L11
- [EfClassCouncilRepository.cs L13](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfClassCouncilRepository.cs#L13) — EF access L13
- [EfCompensationRepository.cs L16](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCompensationRepository.cs#L16) — EF access L16
- [EfCorrespondenceRepository.cs L20](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCorrespondenceRepository.cs#L20) — EF access L20
- [EfExamPaperReceiptRepository.cs L13](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfExamPaperReceiptRepository.cs#L13) — EF access L13, SQL text L50
- [EfFetSectionMappingStore.cs L15](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfFetSectionMappingStore.cs#L15) — EF access L15
- [EfGradeCorrectionStore.cs L13](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeCorrectionStore.cs#L13) — EF access L13
- [EfGradeImportStore.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeImportStore.cs#L14) — EF access L14
- [EfGradeStore.cs L26](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs#L26) — EF access L26
- [EfGradeTeacherCorrectionStore.cs L16](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeTeacherCorrectionStore.cs#L16) — EF access L16
- [EfIdentityStores.cs L21](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfIdentityStores.cs#L21) — EF access L21, ADO or SQL L202, SQL text L205
- [EfImportBatchHistoryReader.cs L43](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfImportBatchHistoryReader.cs#L43) — EF access L43
- [EfImportBatchStore.cs L35](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfImportBatchStore.cs#L35) — EF access L35
- [EfInspectorRepository.cs L12](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfInspectorRepository.cs#L12) — EF access L12
- [EfOrientationRepository.cs L17](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfOrientationRepository.cs#L17) — EF access L17
- [EfPeriodicTeachingAssignmentReader.cs L19](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfPeriodicTeachingAssignmentReader.cs#L19) — EF access L19, SQL text L51
- [EfProfileCorrectionStore.cs L17](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileCorrectionStore.cs#L17) — EF access L17
- [EfProfileRepository.cs L10](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileRepository.cs#L10) — EF access L10
- [EfSchoolFileLetterStore.cs L8](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSchoolFileLetterStore.cs#L8) — EF access L8
- [EfSectionStore.cs L13](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSectionStore.cs#L13) — EF access L13
- [EfStaffAttendanceRepository.cs L18](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStaffAttendanceRepository.cs#L18) — EF access L18
- [EfStudentFileCorrectionStore.cs L17](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentFileCorrectionStore.cs#L17) — EF access L17
- [EfStudentMovementCorrectionStore.cs L17](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentMovementCorrectionStore.cs#L17) — EF access L17
- [EfStudentRepository.cs L23](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L23) — EF access L23, SQL text L879
- [EfStudentTransferStore.cs L9](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentTransferStore.cs#L9) — EF access L9
- [EfSubjectAliasStore.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSubjectAliasStore.cs#L14) — EF access L14
- [EfSupportSessionReader.cs L11](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSupportSessionReader.cs#L11) — EF access L11
- [EfTagNoteRepository.cs L13](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTagNoteRepository.cs#L13) — EF access L13
- [EfTeacherCorrectionStore.cs L9](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherCorrectionStore.cs#L9) — EF access L9
- [EfTeacherImportStore.cs L15](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherImportStore.cs#L15) — EF access L15
- [EfTeacherProfileDetailsRepository.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherProfileDetailsRepository.cs#L14) — EF access L14
- [EfTeacherRepository.cs L18](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRepository.cs#L18) — EF access L18
- [EfTeacherRosterQuery.cs L12](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRosterQuery.cs#L12) — EF access L12
- [EfTimetableDataStore.cs L12](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTimetableDataStore.cs#L12) — EF access L12
- [EfWorkCertificateRepository.cs L9](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfWorkCertificateRepository.cs#L9) — EF access L9
- [JsonStaffTimetableReader.cs L27](../../dotnet/src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs#L27) — EF access L27
- [SectionLevelProvider.cs L13](../../dotnet/src/Pencil2.Infrastructure/Repositories/SectionLevelProvider.cs#L13) — EF access L13
- [TeacherCycleEligibilityQueries.cs L15](../../dotnet/src/Pencil2.Infrastructure/Repositories/TeacherCycleEligibilityQueries.cs#L15) — EF access L15, SQL text L65
- [TeacherPprConstraint.cs L31](../../dotnet/src/Pencil2.Infrastructure/Repositories/TeacherPprConstraint.cs#L31) — EF access L31

</details>

<details>
<summary>Tests (160 files)</summary>

- [AuditAndBackupTests.cs L71](../../dotnet/tests/Pencil2.App.Tests/AuditAndBackupTests.cs#L71) — file or lifecycle L71
- [LookupBenchmarkHarness.cs L101](../../dotnet/tests/Pencil2.App.Tests/Benchmarks/LookupBenchmarkHarness.cs#L101) — EF access L101
- [LookupBenchmarks.cs L38](../../dotnet/tests/Pencil2.App.Tests/Benchmarks/LookupBenchmarks.cs#L38) — EF access L38, ADO or SQL L239, SQL text L337
- [CompositionTests.cs L91](../../dotnet/tests/Pencil2.App.Tests/CompositionTests.cs#L91) — file or lifecycle L91
- [DashboardTests.cs L97](../../dotnet/tests/Pencil2.App.Tests/DashboardTests.cs#L97) — EF access L97
- [GradeTeacherCorrectionUiTests.cs L345](../../dotnet/tests/Pencil2.App.Tests/Grades/GradeTeacherCorrectionUiTests.cs#L345) — EF access L345
- [ImportCenterViewModelTests.cs L676](../../dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterViewModelTests.cs#L676) — file or lifecycle L676, EF access L800
- [DatabaseLifecycleTests.cs L14](../../dotnet/tests/Pencil2.App.Tests/Services/DatabaseLifecycleTests.cs#L14) — file or lifecycle L14
- [GatedDatabaseKeySlotTests.cs L35](../../dotnet/tests/Pencil2.App.Tests/Services/GatedDatabaseKeySlotTests.cs#L35) — file or lifecycle L35
- [ShutdownCoordinatorTests.cs L302](../../dotnet/tests/Pencil2.App.Tests/Shell/ShutdownCoordinatorTests.cs#L302) — file or lifecycle L302
- [ShellViewModelTests.cs L28](../../dotnet/tests/Pencil2.App.Tests/ShellViewModelTests.cs#L28) — file or lifecycle L28
- [SqliteProviderInit.cs L14](../../dotnet/tests/Pencil2.App.Tests/SqliteProviderInit.cs#L14) — ADO or SQL L14
- [HistoricalRuleCorrectionUiTests.cs L67](../../dotnet/tests/Pencil2.App.Tests/StageRules/HistoricalRuleCorrectionUiTests.cs#L67) — EF access L67
- [HistoricalRulePackageUiTests.cs L45](../../dotnet/tests/Pencil2.App.Tests/StageRules/HistoricalRulePackageUiTests.cs#L45) — EF access L45, ADO or SQL L98, SQL text L99
- [RulePackageUiTests.cs L57](../../dotnet/tests/Pencil2.App.Tests/StageRules/RulePackageUiTests.cs#L57) — EF access L57
- [RuleYearActivationTests.cs L30](../../dotnet/tests/Pencil2.App.Tests/StageRules/RuleYearActivationTests.cs#L30) — EF access L30
- [PreMigrationBackupTests.cs L27](../../dotnet/tests/Pencil2.App.Tests/Startup/PreMigrationBackupTests.cs#L27) — ADO or SQL L27, SQL text L31, file or lifecycle L64, EF access L68
- [StartupMigrationLockRegressionTests.cs L26](../../dotnet/tests/Pencil2.App.Tests/Startup/StartupMigrationLockRegressionTests.cs#L26) — ADO or SQL L26, SQL text L32
- [StartupRecoveryTests.cs L47](../../dotnet/tests/Pencil2.App.Tests/Startup/StartupRecoveryTests.cs#L47) — EF access L47, file or lifecycle L65
- [StartupFlowTests.cs L68](../../dotnet/tests/Pencil2.App.Tests/StartupFlowTests.cs#L68) — file or lifecycle L68
- [StudentProfileCorrectionUiTests.cs L438](../../dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfileCorrectionUiTests.cs#L438) — EF access L438
- [StudentProfilePrintIssuanceIntegrationTests.cs L39](../../dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfilePrintIssuanceIntegrationTests.cs#L39) — EF access L39
- [StudentCardViewModelTests.cs L82](../../dotnet/tests/Pencil2.App.Tests/Students/StudentCardViewModelTests.cs#L82) — EF access L82
- [StudentCorrectionUiTests.cs L39](../../dotnet/tests/Pencil2.App.Tests/Students/StudentCorrectionUiTests.cs#L39) — EF access L39, ADO or SQL L42, SQL text L43
- [StudentEditorValidationTests.cs L55](../../dotnet/tests/Pencil2.App.Tests/Students/StudentEditorValidationTests.cs#L55) — EF access L55
- [TeacherCorrectionUiTests.cs L93](../../dotnet/tests/Pencil2.App.Tests/Teachers/TeacherCorrectionUiTests.cs#L93) — EF access L93
- [TestDb.cs L14](../../dotnet/tests/Pencil2.App.Tests/TestDb.cs#L14) — ADO or SQL L14
- [TestHost.cs L16](../../dotnet/tests/Pencil2.App.Tests/TestHost.cs#L16) — ADO or SQL L16
- [TimetableRedistributionInteractionTests.cs L184](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs#L184) — EF access L184
- [UserAccountTests.cs L204](../../dotnet/tests/Pencil2.App.Tests/UserAccountTests.cs#L204) — EF access L204
- [AuditHarnessTests.cs L141](../../dotnet/tests/Pencil2.Infrastructure.Tests/Audit/AuditHarnessTests.cs#L141) — ADO or SQL L141, SQL text L240
- [BackupSequenceAndTierTests.cs L28](../../dotnet/tests/Pencil2.Infrastructure.Tests/Backup/BackupSequenceAndTierTests.cs#L28) — ADO or SQL L28, SQL text L31, file or lifecycle L64
- [BackupStaleCleanupTests.cs L27](../../dotnet/tests/Pencil2.Infrastructure.Tests/Backup/BackupStaleCleanupTests.cs#L27) — ADO or SQL L27, SQL text L30, file or lifecycle L62
- [EncryptedBackupServiceAtomicityTests.cs L30](../../dotnet/tests/Pencil2.Infrastructure.Tests/Backup/EncryptedBackupServiceAtomicityTests.cs#L30) — ADO or SQL L30, SQL text L33, file or lifecycle L73
- [EncryptedBackupServiceExportTests.cs L29](../../dotnet/tests/Pencil2.Infrastructure.Tests/Backup/EncryptedBackupServiceExportTests.cs#L29) — file or lifecycle L29, ADO or SQL L33, SQL text L38
- [EncryptedBackupServiceKeyCopyTests.cs L31](../../dotnet/tests/Pencil2.Infrastructure.Tests/Backup/EncryptedBackupServiceKeyCopyTests.cs#L31) — file or lifecycle L31, ADO or SQL L34, SQL text L38
- [EncryptedBackupServicePortabilityTests.cs L44](../../dotnet/tests/Pencil2.Infrastructure.Tests/Backup/EncryptedBackupServicePortabilityTests.cs#L44) — ADO or SQL L44, SQL text L47, file or lifecycle L90
- [EncryptedBackupServiceRestoreTests.cs L23](../../dotnet/tests/Pencil2.Infrastructure.Tests/Backup/EncryptedBackupServiceRestoreTests.cs#L23) — ADO or SQL L23, SQL text L26, file or lifecycle L68
- [EncryptedBackupServiceRotationTests.cs L24](../../dotnet/tests/Pencil2.Infrastructure.Tests/Backup/EncryptedBackupServiceRotationTests.cs#L24) — ADO or SQL L24, SQL text L27, file or lifecycle L77
- [PreMigrationBackupChainRetentionRegressionTests.cs L34](../../dotnet/tests/Pencil2.Infrastructure.Tests/Backup/PreMigrationBackupChainRetentionRegressionTests.cs#L34) — file or lifecycle L34, ADO or SQL L88, SQL text L93
- [ClassCouncilPersistenceTests.cs L19](../../dotnet/tests/Pencil2.Infrastructure.Tests/Councils/ClassCouncilPersistenceTests.cs#L19) — EF access L19
- [AbsenceCycleBackfillMigrationTests.cs L21](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AbsenceCycleBackfillMigrationTests.cs#L21) — EF access L21, ADO or SQL L36, SQL text L37
- [AbsenceDaysMigrationTests.cs L31](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AbsenceDaysMigrationTests.cs#L31) — EF access L31, SQL text L47, ADO or SQL L55, file or lifecycle L183
- [AbsenceHistoricalCorrectionIntegrationTests.cs L51](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AbsenceHistoricalCorrectionIntegrationTests.cs#L51) — EF access L51, SQL text L264, ADO or SQL L692
- [AbsencePersistenceTests.cs L79](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AbsencePersistenceTests.cs#L79) — EF access L79
- [AbsenceServiceAtomicityTests.cs L129](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AbsenceServiceAtomicityTests.cs#L129) — EF access L129
- [AbsenceStudentResolverQueryCountTests.cs L29](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AbsenceStudentResolverQueryCountTests.cs#L29) — EF access L29, ADO or SQL L30
- [AffiliationCorrectionIntegrationTests.cs L48](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AffiliationCorrectionIntegrationTests.cs#L48) — EF access L48, ADO or SQL L393, SQL text L405
- [AssignmentCorrectionIntegrationTests.cs L56](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AssignmentCorrectionIntegrationTests.cs#L56) — EF access L56, ADO or SQL L332, SQL text L344
- [AuditIdentityTests.cs L47](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AuditIdentityTests.cs#L47) — EF access L47, ADO or SQL L135
- [AuditReaderTests.cs L20](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AuditReaderTests.cs#L20) — EF access L20
- [AuditRetentionTests.cs L36](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/AuditRetentionTests.cs#L36) — EF access L36
- [BulkWriteAllowlistTests.cs L55](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/BulkWriteAllowlistTests.cs#L55) — file or lifecycle L55, ADO or SQL L86, EF access L237, SQL text L245
- [ClassResultsScopedGradeReadTests.cs L209](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ClassResultsScopedGradeReadTests.cs#L209) — EF access L209, ADO or SQL L353
- [ClockStampingTests.cs L26](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ClockStampingTests.cs#L26) — EF access L26
- [ClosedYearBackstopTests.cs L26](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ClosedYearBackstopTests.cs#L26) — EF access L26
- [ConcurrencyTokensMigrationTests.cs L22](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ConcurrencyTokensMigrationTests.cs#L22) — EF access L22, ADO or SQL L37, SQL text L38
- [DbContextLeaseAllowlistTests.cs L18](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/DbContextLeaseAllowlistTests.cs#L18) — EF access L18, file or lifecycle L20
- [DbFailureClassifierTests.cs L14](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/DbFailureClassifierTests.cs#L14) — ADO or SQL L14, SQL text L17
- [EditorConcurrencyTests.cs L16](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/EditorConcurrencyTests.cs#L16) — EF access L16
- [EfGradeStoreTests.cs L60](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/EfGradeStoreTests.cs#L60) — EF access L60, ADO or SQL L499
- [EfOrientationRepositoryTests.cs L106](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/EfOrientationRepositoryTests.cs#L106) — EF access L106
- [EfSubjectAliasStoreTests.cs L19](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/EfSubjectAliasStoreTests.cs#L19) — EF access L19
- [EfUserCredentialStoreTests.cs L18](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/EfUserCredentialStoreTests.cs#L18) — EF access L18
- [ExamPaperReceiptPersistenceTests.cs L106](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ExamPaperReceiptPersistenceTests.cs#L106) — EF access L106, ADO or SQL L197, SQL text L199
- [FkMatrixTests.cs L55](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/FkMatrixTests.cs#L55) — EF access L55, EF model L62, ADO or SQL L104, SQL text L788
- [GradeAssessmentBackfillTests.cs L28](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/GradeAssessmentBackfillTests.cs#L28) — EF access L28, ADO or SQL L394, SQL text L395
- [GradeAssessmentMigrationTests.cs L43](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/GradeAssessmentMigrationTests.cs#L43) — EF access L43, SQL text L57, ADO or SQL L69
- [GradeAuditAndUniquenessTests.cs L24](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/GradeAuditAndUniquenessTests.cs#L24) — EF access L24, ADO or SQL L387
- [GradeCorrectionIntegrationTests.cs L39](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/GradeCorrectionIntegrationTests.cs#L39) — EF access L39, SQL text L149, ADO or SQL L151
- [GradesAuditAndLegacyUniquenessMigrationTests.cs L22](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/GradesAuditAndLegacyUniquenessMigrationTests.cs#L22) — EF access L22, ADO or SQL L37, SQL text L38
- [GradeTeacherCorrectionIntegrationTests.cs L57](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/GradeTeacherCorrectionIntegrationTests.cs#L57) — EF access L57, ADO or SQL L472, SQL text L473
- [HistoricalCorrectionTests.cs L34](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/HistoricalCorrectionTests.cs#L34) — EF access L34, ADO or SQL L340, SQL text L341
- [IdentityAuditTests.cs L36](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/IdentityAuditTests.cs#L36) — EF access L36
- [ImportBatchesMigrationTests.cs L47](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ImportBatchesMigrationTests.cs#L47) — EF access L47, SQL text L182, ADO or SQL L228
- [ImportBatchHistoryReaderTests.cs L260](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ImportBatchHistoryReaderTests.cs#L260) — EF access L260
- [ImportBatchPersistenceTests.cs L75](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ImportBatchPersistenceTests.cs#L75) — EF access L75
- [Migration0025ReviewRegressionTests.cs L24](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/Migration0025ReviewRegressionTests.cs#L24) — EF access L24, ADO or SQL L31, SQL text L33
- [Migration0026ReviewRegressionTests.cs L24](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/Migration0026ReviewRegressionTests.cs#L24) — EF access L24, ADO or SQL L27, SQL text L29
- [ModelMigrationParityTests.cs L23](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ModelMigrationParityTests.cs#L23) — EF access L23, EF model L32, ADO or SQL L46, file or lifecycle L78, SQL text L84
- [ProfileConcurrencyTests.cs L17](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ProfileConcurrencyTests.cs#L17) — EF access L17
- [ProfileCorrectionIntegrationTests.cs L79](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ProfileCorrectionIntegrationTests.cs#L79) — EF access L79, ADO or SQL L401, SQL text L402
- [RepositoryRoundTripTests.cs L46](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/RepositoryRoundTripTests.cs#L46) — EF access L46, file or lifecycle L1627
- [ResultsManagementMigrationUpgradeTests.cs L25](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/ResultsManagementMigrationUpgradeTests.cs#L25) — EF access L25
- [RuleChangeLogSchemaTests.cs L23](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/RuleChangeLogSchemaTests.cs#L23) — EF access L23, ADO or SQL L155, SQL text L156
- [SchemaIntegrityConstraintTests.cs L30](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchemaIntegrityConstraintTests.cs#L30) — EF access L30, ADO or SQL L54, SQL text L87, file or lifecycle L639
- [SchemaMigrationRecoveryTests.cs L32](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchemaMigrationRecoveryTests.cs#L32) — EF access L32, ADO or SQL L35, SQL text L36, file or lifecycle L319
- [SchoolCalendarAuditTests.cs L19](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchoolCalendarAuditTests.cs#L19) — EF access L19
- [SchoolHolidaysMigrationTests.cs L22](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchoolHolidaysMigrationTests.cs#L22) — EF access L22, ADO or SQL L47, SQL text L48
- [SchoolHolidayValidationTests.cs L30](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchoolHolidayValidationTests.cs#L30) — EF access L30, ADO or SQL L267, SQL text L267
- [SchoolYearsMigrationTests.cs L24](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchoolYearsMigrationTests.cs#L24) — EF access L24, SQL text L40, ADO or SQL L166
- [SectionLevelProviderTests.cs L32](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/SectionLevelProviderTests.cs#L32) — EF access L32
- [SoftDeleteUniqueIndexesMigrationTests.cs L27](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/SoftDeleteUniqueIndexesMigrationTests.cs#L27) — EF access L27, ADO or SQL L46, SQL text L49
- [SqliteMigrationRuntimeRecoveryRegressionTests.cs L31](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/SqliteMigrationRuntimeRecoveryRegressionTests.cs#L31) — EF access L31, ADO or SQL L37, SQL text L39, file or lifecycle L65
- [StaffAttendanceConfigurationTests.cs L15](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/StaffAttendanceConfigurationTests.cs#L15) — EF access L15, SQL text L36
- [StaffRepositoriesRoundTripTests.cs L29](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/StaffRepositoriesRoundTripTests.cs#L29) — EF access L29
- [StudentAgeRiskHistoryContractTests.cs L28](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentAgeRiskHistoryContractTests.cs#L28) — EF access L28
- [StudentCommandAtomicityTests.cs L99](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentCommandAtomicityTests.cs#L99) — EF access L99
- [StudentFileCorrectionIntegrationTests.cs L100](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentFileCorrectionIntegrationTests.cs#L100) — EF access L100, ADO or SQL L496, SQL text L497
- [StudentMovementCorrectionIntegrationTests.cs L87](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentMovementCorrectionIntegrationTests.cs#L87) — EF access L87, SQL text L854, ADO or SQL L887
- [TeacherCorrectionTests.cs L146](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TeacherCorrectionTests.cs#L146) — EF access L146, ADO or SQL L460, SQL text L461
- [TeacherPersistenceTests.cs L99](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TeacherPersistenceTests.cs#L99) — EF access L99
- [TeacherProfilePersistenceTests.cs L87](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TeacherProfilePersistenceTests.cs#L87) — EF access L87
- [TeachersStaffMigrationTests.cs L31](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TeachersStaffMigrationTests.cs#L31) — EF access L31, SQL text L43, ADO or SQL L47
- [TimetableDataCycleMigrationTests.cs L28](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TimetableDataCycleMigrationTests.cs#L28) — ADO or SQL L28, EF access L30, SQL text L67
- [TimetableGradeSyncIntegrationTests.cs L87](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TimetableGradeSyncIntegrationTests.cs#L87) — EF access L87
- [TimetableRevisionAndConcurrencyMigrationTests.cs L24](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TimetableRevisionAndConcurrencyMigrationTests.cs#L24) — ADO or SQL L24, EF access L26, SQL text L39
- [TimetableSaveServiceIntegrationTests.cs L117](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TimetableSaveServiceIntegrationTests.cs#L117) — EF access L117
- [UnitOfWorkTests.cs L194](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/UnitOfWorkTests.cs#L194) — EF access L194
- [CipherProviderGuardTests.cs L15](../../dotnet/tests/Pencil2.Infrastructure.Tests/Encryption/CipherProviderGuardTests.cs#L15) — ADO or SQL L15, EF access L38
- [DatabaseKeyManagerAtomicSaveTests.cs L24](../../dotnet/tests/Pencil2.Infrastructure.Tests/Encryption/DatabaseKeyManagerAtomicSaveTests.cs#L24) — file or lifecycle L24
- [DatabaseKeyManagerHardeningTests.cs L11](../../dotnet/tests/Pencil2.Infrastructure.Tests/Encryption/DatabaseKeyManagerHardeningTests.cs#L11) — file or lifecycle L11
- [DatabaseKeyRotationTests.cs L22](../../dotnet/tests/Pencil2.Infrastructure.Tests/Encryption/DatabaseKeyRotationTests.cs#L22) — ADO or SQL L22, SQL text L25, file or lifecycle L39
- [KeyHygieneTests.cs L33](../../dotnet/tests/Pencil2.Infrastructure.Tests/Encryption/KeyHygieneTests.cs#L33) — EF access L33, ADO or SQL L34, SQL text L67
- [PasswordSlotStagingTests.cs L52](../../dotnet/tests/Pencil2.Infrastructure.Tests/Encryption/PasswordSlotStagingTests.cs#L52) — ADO or SQL L52, SQL text L55, file or lifecycle L69
- [RecoveryKeyTests.cs L56](../../dotnet/tests/Pencil2.Infrastructure.Tests/Encryption/RecoveryKeyTests.cs#L56) — file or lifecycle L56
- [SqlCipherProviderTests.cs L15](../../dotnet/tests/Pencil2.Infrastructure.Tests/Encryption/SqlCipherProviderTests.cs#L15) — ADO or SQL L15, SQL text L37
- [SqliteConnectionFactoryTests.cs L18](../../dotnet/tests/Pencil2.Infrastructure.Tests/Encryption/SqliteConnectionFactoryTests.cs#L18) — ADO or SQL L18, SQL text L21
- [FetMappingCorrectionIntegrationTests.cs L55](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetMappingCorrectionIntegrationTests.cs#L55) — EF access L55
- [FetSectionMappingIntegrationTests.cs L37](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetSectionMappingIntegrationTests.cs#L37) — EF access L37
- [FetSectionMappingMigrationTests.cs L19](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetSectionMappingMigrationTests.cs#L19) — EF access L19, ADO or SQL L37, SQL text L39
- [FetTimetableCommitIntegrationTests.cs L172](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetTimetableCommitIntegrationTests.cs#L172) — EF access L172
- [GradeImportCommitTests.cs L79](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/GradeImportCommitTests.cs#L79) — EF access L79, ADO or SQL L230
- [ImportAuditAtomicityTests.cs L26](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/ImportAuditAtomicityTests.cs#L26) — EF access L26
- [ImportBatchCrashTests.cs L37](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/ImportBatchCrashTests.cs#L37) — EF access L37
- [ImportBatchPipelineIntegrationTests.cs L86](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/ImportBatchPipelineIntegrationTests.cs#L86) — EF access L86
- [ImportBatchTestDatabase.cs L22](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/ImportBatchTestDatabase.cs#L22) — EF access L22
- [PprTeachersCommitTests.cs L654](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/PprTeachersCommitTests.cs#L654) — EF access L654
- [SchoolFileCorrespondenceTests.cs L28](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/SchoolFileCorrespondenceTests.cs#L28) — EF access L28
- [StudentsCommitterTests.cs L17](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/StudentsCommitterTests.cs#L17) — EF access L17
- [StudentTransferImportTests.cs L34](../../dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/StudentTransferImportTests.cs#L34) — EF access L34
- [AbsenceCycleImportTests.cs L24](../../dotnet/tests/Pencil2.Infrastructure.Tests/Importer/AbsenceCycleImportTests.cs#L24) — ADO or SQL L24, EF access L40, file or lifecycle L91
- [ImportCommandBenchmarkTests.cs L26](../../dotnet/tests/Pencil2.Infrastructure.Tests/Importer/Benchmarks/ImportCommandBenchmarkTests.cs#L26) — ADO or SQL L26, EF access L45, file or lifecycle L77
- [ElectronImportEndToEndTests.cs L32](../../dotnet/tests/Pencil2.Infrastructure.Tests/Importer/ElectronImportEndToEndTests.cs#L32) — ADO or SQL L32, EF access L52, file or lifecycle L61, SQL text L90
- [LegacyEdgeCaseImportTests.cs L34](../../dotnet/tests/Pencil2.Infrastructure.Tests/Importer/LegacyEdgeCaseImportTests.cs#L34) — ADO or SQL L34, EF access L50, file or lifecycle L67, SQL text L149
- [ResolveStageTests.cs L31](../../dotnet/tests/Pencil2.Infrastructure.Tests/Importer/LookupResolve/ResolveStageTests.cs#L31) — ADO or SQL L31, SQL text L55, EF access L113, file or lifecycle L131
- [UnresolvedWorklistTests.cs L32](../../dotnet/tests/Pencil2.Infrastructure.Tests/Importer/LookupResolve/UnresolvedWorklistTests.cs#L32) — ADO or SQL L32, EF access L48
- [TimetableCycleImportTests.cs L23](../../dotnet/tests/Pencil2.Infrastructure.Tests/Importer/TimetableCycleImportTests.cs#L23) — ADO or SQL L23, EF access L33, file or lifecycle L43
- [CalculationIssuanceMigrationAndStorageTests.cs L19](../../dotnet/tests/Pencil2.Infrastructure.Tests/Issuance/CalculationIssuanceMigrationAndStorageTests.cs#L19) — EF access L19, ADO or SQL L39, SQL text L40
- [ImportDriftTest.cs L124](../../dotnet/tests/Pencil2.Infrastructure.Tests/Lookups/ImportDriftTest.cs#L124) — EF access L124
- [LookupPlumbingTests.cs L26](../../dotnet/tests/Pencil2.Infrastructure.Tests/Lookups/LookupPlumbingTests.cs#L26) — EF access L26, file or lifecycle L386
- [LookupSeederQueryCountTests.cs L20](../../dotnet/tests/Pencil2.Infrastructure.Tests/Lookups/LookupSeederQueryCountTests.cs#L20) — ADO or SQL L20, EF access L49
- [NationalStructureSeedTests.cs L45](../../dotnet/tests/Pencil2.Infrastructure.Tests/Lookups/NationalStructureSeedTests.cs#L45) — EF access L45
- [AbsenceAnalyticsRepositoryTests.cs L99](../../dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/AbsenceAnalyticsRepositoryTests.cs#L99) — EF access L99, ADO or SQL L217
- [DailyReportCompensationPersistenceIntegrationTests.cs L51](../../dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/DailyReportCompensationPersistenceIntegrationTests.cs#L51) — EF access L51
- [EfWorkCertificateRepositoryTests.cs L55](../../dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/EfWorkCertificateRepositoryTests.cs#L55) — EF access L55
- [JsonStaffTimetableReaderIntegrationTests.cs L18](../../dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/JsonStaffTimetableReaderIntegrationTests.cs#L18) — ADO or SQL L18, EF access L24
- [StaffAttendanceAndCompensationIntegrationTests.cs L24](../../dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceAndCompensationIntegrationTests.cs#L24) — EF access L24
- [StaffAttendanceMutationIntegrationTests.cs L46](../../dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceMutationIntegrationTests.cs#L46) — EF access L46
- [TimetableRepositoryRaceTests.cs L81](../../dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/TimetableRepositoryRaceTests.cs#L81) — EF access L81, ADO or SQL L121
- [SchoolIdentityPersistenceAndCompatibilityTests.cs L25](../../dotnet/tests/Pencil2.Infrastructure.Tests/Settings/SchoolIdentityPersistenceAndCompatibilityTests.cs#L25) — ADO or SQL L25, file or lifecycle L66, EF access L70, SQL text L146
- [SqliteProviderInit.cs L14](../../dotnet/tests/Pencil2.Infrastructure.Tests/SqliteProviderInit.cs#L14) — ADO or SQL L14
- [EfStageRuleSetStoreTests.cs L27](../../dotnet/tests/Pencil2.Infrastructure.Tests/StageRules/EfStageRuleSetStoreTests.cs#L27) — EF access L27
- [HistoricalRuleCorrectionTests.cs L40](../../dotnet/tests/Pencil2.Infrastructure.Tests/StageRules/HistoricalRuleCorrectionTests.cs#L40) — EF access L40
- [HistoricalRulePackageTests.cs L38](../../dotnet/tests/Pencil2.Infrastructure.Tests/StageRules/HistoricalRulePackageTests.cs#L38) — EF access L38, ADO or SQL L98, SQL text L99
- [ReferenceDataEndToEndTests.cs L30](../../dotnet/tests/Pencil2.Infrastructure.Tests/StageRules/ReferenceDataEndToEndTests.cs#L30) — EF access L30
- [ReferenceDataServiceTests.cs L45](../../dotnet/tests/Pencil2.Infrastructure.Tests/StageRules/ReferenceDataServiceTests.cs#L45) — EF access L45, ADO or SQL L539, SQL text L540
- [RulePackagePublicationTests.cs L68](../../dotnet/tests/Pencil2.Infrastructure.Tests/StageRules/RulePackagePublicationTests.cs#L68) — EF access L68, ADO or SQL L72, SQL text L72
- [RuleProvisionerTests.cs L35](../../dotnet/tests/Pencil2.Infrastructure.Tests/StageRules/RuleProvisionerTests.cs#L35) — EF access L35, ADO or SQL L597, SQL text L598
- [TestDb.cs L14](../../dotnet/tests/Pencil2.Infrastructure.Tests/TestDb.cs#L14) — ADO or SQL L14

</details>

<details>
<summary>Persistence interface references (213 files)</summary>

- [AbsenceWeeklyViewModel.cs L58](../../dotnet/src/Pencil2.App/Absences/AbsenceWeeklyViewModel.cs#L58) — `IStudentRepository`
- [DailyAbsencesViewModel.cs L309](../../dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs#L309) — `IStudentRepository`
- [AbsenceDocumentOutput.cs L10](../../dotnet/src/Pencil2.App/Absences/Documents/AbsenceDocumentOutput.cs#L10) — `ISchoolIdentityStore`
- [App.xaml.cs L127](../../dotnet/src/Pencil2.App/App.xaml.cs#L127) — `IBackupService`
- [DocumentSnapshotFactory.cs L24](../../dotnet/src/Pencil2.App/Common/Documents/DocumentSnapshotFactory.cs#L24) — `ISchoolIdentityStore`
- [FlowDocumentPrintHelper.cs L17](../../dotnet/src/Pencil2.App/Common/Documents/FlowDocumentPrintHelper.cs#L17) — `ISchoolIdentityStore`
- [PrintPreviewService.cs L34](../../dotnet/src/Pencil2.App/Common/PrintPreviewService.cs#L34) — `ISchoolIdentityStore`
- [SharedBlocksComposition.cs L17](../../dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs#L17) — `IStaffTimetableReader`
- [CorrespondenceViewModel.cs L41](../../dotnet/src/Pencil2.App/Correspondence/CorrespondenceViewModel.cs#L41) — `IStudentRepository`
- [SchoolFileLetterOutput.cs L15](../../dotnet/src/Pencil2.App/Correspondence/Documents/SchoolFileLetterOutput.cs#L15) — `ISchoolIdentityStore`
- [ClassCouncilViewModel.cs L72](../../dotnet/src/Pencil2.App/Councils/ClassCouncilViewModel.cs#L72) — `ISectionStore`
- [ClassCouncilPrintService.cs L45](../../dotnet/src/Pencil2.App/Councils/Documents/ClassCouncilPrintService.cs#L45) — `ISchoolIdentityStore`
- [StudentDashboardQuery.cs L27](../../dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs#L27) — `IStudentRepository`
- [ExamPaperTrackingPrintService.cs L18](../../dotnet/src/Pencil2.App/Grades/Documents/ExamPaperTrackingPrintService.cs#L18) — `ISchoolIdentityStore`
- [PeriodicGradeSheetPrintService.cs L25](../../dotnet/src/Pencil2.App/Grades/Documents/PeriodicGradeSheetPrintService.cs#L25) — `ISchoolIdentityStore`
- [ExamPaperTrackingViewModel.cs L208](../../dotnet/src/Pencil2.App/Grades/ExamPaperTrackingViewModel.cs#L208) — `ISchoolIdentityStore`
- [GradesViewModels.cs L200](../../dotnet/src/Pencil2.App/Grades/GradesViewModels.cs#L200) — `ISectionStore`
- [PeriodicGradeSheetsViewModel.cs L38](../../dotnet/src/Pencil2.App/Grades/PeriodicGradeSheetsViewModel.cs#L38) — `ISchoolIdentityStore`
- [ImportCenterViewModel.cs L38](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L38) — `IStudentRepository`
- [ImportCenterViewModel.Fet.cs L1259](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs#L1259) — `ITimetableDataStore`
- [OrientationPrintService.cs L33](../../dotnet/src/Pencil2.App/Orientation/Documents/OrientationPrintService.cs#L33) — `ISchoolIdentityStore`
- [OrientationViewModel.cs L66](../../dotnet/src/Pencil2.App/Orientation/OrientationViewModel.cs#L66) — `ISchoolIdentityStore`
- [AppComposition.cs L65](../../dotnet/src/Pencil2.App/Services/AppComposition.cs#L65) — `IStudentRepository`
- [AppHostFactory.cs L166](../../dotnet/src/Pencil2.App/Services/AppHostFactory.cs#L166) — `IBackupService`
- [CorrectionStoreComposition.cs L27](../../dotnet/src/Pencil2.App/Services/CorrectionStoreComposition.cs#L27) — `ITeacherCorrectionStore`
- [GatedBackupService.cs L9](../../dotnet/src/Pencil2.App/Services/GatedBackupService.cs#L9) — `IBackupService`
- [GatedUnitOfWork.cs L8](../../dotnet/src/Pencil2.App/Services/GatedUnitOfWork.cs#L8) — `IUnitOfWork`
- [ReferenceDataComposition.cs L37](../../dotnet/src/Pencil2.App/Services/ReferenceDataComposition.cs#L37) — `IStageRuleSetStore`
- [Session.cs L39](../../dotnet/src/Pencil2.App/Services/Session.cs#L39) — `IStudentRepository`
- [SchoolIdentityViewModel.cs L45](../../dotnet/src/Pencil2.App/Settings/SchoolIdentityViewModel.cs#L45) — `ISchoolIdentityStore`
- [ShellViewModel.cs L114](../../dotnet/src/Pencil2.App/Shell/ShellViewModel.cs#L114) — `IBackupService`
- [ShutdownCoordinator.cs L20](../../dotnet/src/Pencil2.App/Shell/ShutdownCoordinator.cs#L20) — `IBackupService`
- [CompensationPrintService.cs L42](../../dotnet/src/Pencil2.App/Staff/CompensationPrintService.cs#L42) — `ISchoolIdentityStore`
- [CompensationViewModel.cs L60](../../dotnet/src/Pencil2.App/Staff/CompensationViewModel.cs#L60) — `ISchoolIdentityStore`
- [DailyReportPrintService.cs L33](../../dotnet/src/Pencil2.App/Staff/DailyReportPrintService.cs#L33) — `ISchoolIdentityStore`
- [DailyReportViewModel.cs L76](../../dotnet/src/Pencil2.App/Staff/DailyReportViewModel.cs#L76) — `ISchoolIdentityStore`
- [PerformancePrintService.cs L34](../../dotnet/src/Pencil2.App/Staff/PerformancePrintService.cs#L34) — `ISchoolIdentityStore`
- [PerformanceViewModel.cs L41](../../dotnet/src/Pencil2.App/Staff/PerformanceViewModel.cs#L41) — `ISchoolIdentityStore`
- [StaffDocumentOutput.cs L24](../../dotnet/src/Pencil2.App/Staff/StaffDocumentOutput.cs#L24) — `ISchoolIdentityStore`
- [HistoricalRuleEditor.cs L12](../../dotnet/src/Pencil2.App/StageRules/HistoricalRuleEditor.cs#L12) — `IStageRuleSetStore`
- [StartupCoordinator.cs L40](../../dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs#L40) — `ISchoolIdentityStore`
- [ProfilePrintPreview.cs L52](../../dotnet/src/Pencil2.App/StudentProfile/ProfilePrintPreview.cs#L52) — `ICalculationIssuanceStore`
- [StudentProfileIssuanceHistoryViewModel.cs L19](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfileIssuanceHistoryViewModel.cs#L19) — `ICalculationIssuanceStore`
- [StudentProfilePrintCoordinator.cs L314](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintCoordinator.cs#L314) — `ICalculationIssuanceStore`
- [StudentProfilePrintService.cs L34](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintService.cs#L34) — `ISchoolIdentityStore`
- [StudentProfileViewModel.cs L45](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs#L45) — `ICalculationIssuanceStore`
- [StudentAccessOutput.cs L23](../../dotnet/src/Pencil2.App/Students/Documents/StudentAccessOutput.cs#L23) — `ISchoolIdentityStore`
- [StudentFilesViewModel.cs L28](../../dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs#L28) — `IStudentFileCorrectionStore`
- [StudentListPrintService.cs L39](../../dotnet/src/Pencil2.App/Students/StudentListPrintService.cs#L39) — `ISchoolIdentityStore`
- [StudentMovementReports.cs L11](../../dotnet/src/Pencil2.App/Students/StudentMovementReports.cs#L11) — `ISchoolIdentityStore`
- [StudentsListViewModel.cs L59](../../dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs#L59) — `ISchoolIdentityStore`
- [StudentTransfersViewModel.cs L19](../../dotnet/src/Pencil2.App/Students/StudentTransfersViewModel.cs#L19) — `ISchoolIdentityStore`
- [TeacherDetailViewModel.cs L53](../../dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.cs#L53) — `ITeacherRepository`
- [TeacherListPrintService.cs L45](../../dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs#L45) — `ISchoolIdentityStore`
- [TeachersViewModel.cs L40](../../dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs#L40) — `ISchoolIdentityStore`
- [TeacherWorkspaceViewModel.cs L29](../../dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.cs#L29) — `ISchoolIdentityStore`
- [JsonTimetableQuery.cs L14](../../dotnet/src/Pencil2.App/Timetable/JsonTimetableQuery.cs#L14) — `ITimetableDataStore`
- [FlowDocumentTimetablePrintService.cs L15](../../dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs#L15) — `ISchoolIdentityStore`
- [TimetableOutputService.cs L31](../../dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs#L31) — `ISchoolIdentityStore`
- [TimetableRedistributionViewModel.cs L129](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L129) — `ISchoolIdentityStore`
- [TimetableViewModel.cs L65](../../dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs#L65) — `ISchoolIdentityStore`
- [AbsenceCorrection.cs L42](../../dotnet/src/Pencil2.Application/Absences/AbsenceCorrection.cs#L42) — `IAbsenceCorrectionStore`
- [AbsenceService.cs L42](../../dotnet/src/Pencil2.Application/Absences/AbsenceService.cs#L42) — `IAbsenceRepository`
- [CorrespondenceService.cs L17](../../dotnet/src/Pencil2.Application/Absences/CorrespondenceService.cs#L17) — `ICorrespondenceRepository`
- [IAbsenceRepository.cs L12](../../dotnet/src/Pencil2.Application/Absences/IAbsenceRepository.cs#L12) — `IAbsenceRepository`
- [ICorrespondenceRepository.cs L21](../../dotnet/src/Pencil2.Application/Absences/ICorrespondenceRepository.cs#L21) — `ICorrespondenceRepository`
- [LoginService.cs L66](../../dotnet/src/Pencil2.Application/Auth/LoginService.cs#L66) — `IUserCredentialStore`
- [ISchoolYearCalendarRepository.cs L8](../../dotnet/src/Pencil2.Application/Calendar/ISchoolYearCalendarRepository.cs#L8) — `ISchoolYearCalendarRepository`
- [SchoolCalendarService.cs L16](../../dotnet/src/Pencil2.Application/Calendar/SchoolCalendarService.cs#L16) — `ISchoolYearCalendarRepository`
- [ClassCouncilService.cs L18](../../dotnet/src/Pencil2.Application/Councils/ClassCouncilService.cs#L18) — `IClassCouncilRepository`
- [IClassCouncilDecisionSummaryReader.cs L11](../../dotnet/src/Pencil2.Application/Councils/IClassCouncilDecisionSummaryReader.cs#L11) — `IClassCouncilDecisionSummaryReader`
- [IClassCouncilRepository.cs L6](../../dotnet/src/Pencil2.Application/Councils/IClassCouncilRepository.cs#L6) — `IClassCouncilRepository`
- [IUnitOfWork.cs L8](../../dotnet/src/Pencil2.Application/Data/IUnitOfWork.cs#L8) — `IUnitOfWork`
- [ClassResultsCalculationService.cs L35](../../dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs#L35) — `IGradeStore`
- [ExamPaperTrackingService.cs L179](../../dotnet/src/Pencil2.Application/Grades/ExamPaperTrackingService.cs#L179) — `IExamPaperReceiptRepository`
- [GradeCorrection.cs L45](../../dotnet/src/Pencil2.Application/Grades/GradeCorrection.cs#L45) — `IGradeCorrectionStore`
- [GradeStore.cs L126](../../dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L126) — `IGradeStore`
- [GradeTeacherCorrection.cs L72](../../dotnet/src/Pencil2.Application/Grades/GradeTeacherCorrection.cs#L72) — `IGradeTeacherCorrectionStore`
- [IExamPaperReceiptRepository.cs L73](../../dotnet/src/Pencil2.Application/Grades/IExamPaperReceiptRepository.cs#L73) — `IExamPaperReceiptRepository`
- [PeriodicGradeSheetModels.cs L125](../../dotnet/src/Pencil2.Application/Grades/PeriodicGradeSheetModels.cs#L125) — `IPeriodicTeachingAssignmentReader`
- [PeriodicGradeSheetService.cs L26](../../dotnet/src/Pencil2.Application/Grades/PeriodicGradeSheetService.cs#L26) — `IStudentRepository`
- [AbsencesCommitter.cs L14](../../dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesCommitter.cs#L14) — `IUnitOfWork`
- [AbsencesValidator.cs L16](../../dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesValidator.cs#L16) — `IStudentRepository`
- [FetSectionMappingService.cs L43](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetSectionMappingService.cs#L43) — `ISectionStore`
- [FetSubjectMappingService.cs L43](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetSubjectMappingService.cs#L43) — `ISubjectAliasStore`
- [FetTeacherMappingService.cs L78](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTeacherMappingService.cs#L78) — `ITeacherImportStore`
- [FetTimetableCommitter.cs L41](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs#L41) — `ITimetableDataStore`
- [FetTimetableValidator.cs L36](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs#L36) — `ITeacherImportStore`
- [IFetMappingCorrectionPlanScope.cs L36](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/IFetMappingCorrectionPlanScope.cs#L36) — `IFetMappingCorrectionPlanScope`
- [IFetSectionMappingStore.cs L8](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/IFetSectionMappingStore.cs#L8) — `IFetSectionMappingStore`
- [ISectionStore.cs L8](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/ISectionStore.cs#L8) — `ISectionStore`
- [ISubjectAliasStore.cs L9](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/ISubjectAliasStore.cs#L9) — `ISubjectAliasStore`
- [GradeImportUndoService.cs L44](../../dotnet/src/Pencil2.Application/ImportCenter/GradeImportUndoService.cs#L44) — `IGradeImportStore`
- [GradesCommitter.cs L19](../../dotnet/src/Pencil2.Application/ImportCenter/GradesCommitter.cs#L19) — `IGradeImportStore`
- [GradesValidator.cs L19](../../dotnet/src/Pencil2.Application/ImportCenter/GradesValidator.cs#L19) — `IStudentRepository`
- [IGradeImportStore.cs L12](../../dotnet/src/Pencil2.Application/ImportCenter/IGradeImportStore.cs#L12) — `IGradeImportStore`
- [IImportBatchHistoryReader.cs L16](../../dotnet/src/Pencil2.Application/ImportCenter/IImportBatchHistoryReader.cs#L16) — `IImportBatchHistoryReader`
- [IImportBatchStore.cs L16](../../dotnet/src/Pencil2.Application/ImportCenter/IImportBatchStore.cs#L16) — `IImportBatchStore`
- [ImportBatchHistoryService.cs L32](../../dotnet/src/Pencil2.Application/ImportCenter/ImportBatchHistoryService.cs#L32) — `IImportBatchHistoryReader`
- [ImportPipeline.cs L268](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L268) — `IUnitOfWork`
- [ITimetableDataStore.cs L6](../../dotnet/src/Pencil2.Application/ImportCenter/ITimetableDataStore.cs#L6) — `ITimetableDataStore`
- [PprTeachersCommitter.cs L17](../../dotnet/src/Pencil2.Application/ImportCenter/Ppr/PprTeachersCommitter.cs#L17) — `ITeacherImportStore`
- [PprTeachersValidator.cs L35](../../dotnet/src/Pencil2.Application/ImportCenter/Ppr/PprTeachersValidator.cs#L35) — `ITeacherRepository`
- [StudentsCommitter.cs L10](../../dotnet/src/Pencil2.Application/ImportCenter/StudentsCommitter.cs#L10) — `IStudentRepository`
- [StudentStatusValidator.cs L50](../../dotnet/src/Pencil2.Application/ImportCenter/StudentStatusValidator.cs#L50) — `IStudentRepository`
- [StudentsValidator.cs L10](../../dotnet/src/Pencil2.Application/ImportCenter/StudentsValidator.cs#L10) — `IStudentRepository`
- [StudentTransferImport.cs L9](../../dotnet/src/Pencil2.Application/ImportCenter/StudentTransferImport.cs#L9) — `IStudentTransferStore`
- [ICalculationIssuanceStore.cs L8](../../dotnet/src/Pencil2.Application/Issuance/ICalculationIssuanceStore.cs#L8) — `ICalculationIssuanceStore`
- [OrientationService.cs L229](../../dotnet/src/Pencil2.Application/Profile/OrientationService.cs#L229) — `IOrientationRepository`
- [ProfileCorrection.cs L39](../../dotnet/src/Pencil2.Application/Profile/ProfileCorrection.cs#L39) — `IProfileCorrectionStore`
- [ProfileService.cs L61](../../dotnet/src/Pencil2.Application/Profile/ProfileService.cs#L61) — `IProfileRepository`
- [StudentProfileQuery.cs L52](../../dotnet/src/Pencil2.Application/Profile/StudentProfileQuery.cs#L52) — `IStudentRepository`
- [ISchoolIdentityStore.cs L4](../../dotnet/src/Pencil2.Application/SettingsMin/ISchoolIdentityStore.cs#L4) — `ISchoolIdentityStore`
- [LevelAgePolicyService.cs L105](../../dotnet/src/Pencil2.Application/SettingsMin/LevelAgePolicyService.cs#L105) — `IUnitOfWork`
- [SchoolIdentityService.cs L53](../../dotnet/src/Pencil2.Application/SettingsMin/SchoolIdentityService.cs#L53) — `ISchoolIdentityStore`
- [SettingsMinStores.cs L30](../../dotnet/src/Pencil2.Application/SettingsMin/SettingsMinStores.cs#L30) — `ISettingsStore`
- [UserAdmin.cs L57](../../dotnet/src/Pencil2.Application/SettingsMin/UserAdmin.cs#L57) — `IUserAdminStore`
- [CompensationService.cs L29](../../dotnet/src/Pencil2.Application/Staff/CompensationService.cs#L29) — `ICompensationRepository`
- [DailyReportService.cs L48](../../dotnet/src/Pencil2.Application/Staff/DailyReportService.cs#L48) — `IStaffAttendanceRepository`
- [InspectorService.cs L29](../../dotnet/src/Pencil2.Application/Staff/InspectorService.cs#L29) — `IInspectorRepository`
- [MentionIndex.cs L26](../../dotnet/src/Pencil2.Application/Staff/MentionIndex.cs#L26) — `IStudentRepository`
- [StaffAttendanceService.cs L37](../../dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs#L37) — `IStaffAttendanceRepository`
- [StaffMinutesService.cs L12](../../dotnet/src/Pencil2.Application/Staff/StaffMinutesService.cs#L12) — `ITeacherRepository`
- [StaffPorts.cs L26](../../dotnet/src/Pencil2.Application/Staff/StaffPorts.cs#L26) — `IInspectorRepository`
- [StaffTimetable.cs L46](../../dotnet/src/Pencil2.Application/Staff/StaffTimetable.cs#L46) — `IStaffTimetableReader`
- [TagNoteService.cs L19](../../dotnet/src/Pencil2.Application/Staff/TagNoteService.cs#L19) — `ITagNoteRepository`
- [TeacherPerformanceService.cs L31](../../dotnet/src/Pencil2.Application/Staff/TeacherPerformanceService.cs#L31) — `IGradeStore`
- [WorkCertificateService.cs L11](../../dotnet/src/Pencil2.Application/Staff/WorkCertificateService.cs#L11) — `ITeacherRepository`
- [RuleSetPayload.cs L20](../../dotnet/src/Pencil2.Application/StageRules/RuleSetPayload.cs#L20) — `IStageRuleSetStore`
- [SchoolFileCorrespondence.cs L17](../../dotnet/src/Pencil2.Application/Students/SchoolFileCorrespondence.cs#L17) — `ISchoolFileLetterStore`
- [StudentAgeRiskQueryService.cs L45](../../dotnet/src/Pencil2.Application/Students/StudentAgeRiskQueryService.cs#L45) — `IStudentRepository`
- [StudentCardQuery.cs L58](../../dotnet/src/Pencil2.Application/Students/StudentCardQuery.cs#L58) — `IAbsenceRepository`
- [StudentCommands.cs L36](../../dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L36) — `IStudentRepository`
- [StudentFileCorrection.cs L36](../../dotnet/src/Pencil2.Application/Students/StudentFileCorrection.cs#L36) — `IStudentFileCorrectionStore`
- [StudentListQuery.cs L417](../../dotnet/src/Pencil2.Application/Students/StudentListQuery.cs#L417) — `IStudentRepository`
- [StudentMovementCorrection.cs L66](../../dotnet/src/Pencil2.Application/Students/StudentMovementCorrection.cs#L66) — `IStudentMovementCorrectionStore`
- [StudentPorts.cs L19](../../dotnet/src/Pencil2.Application/Students/StudentPorts.cs#L19) — `IStudentRepository`
- [StudentQueries.cs L11](../../dotnet/src/Pencil2.Application/Students/StudentQueries.cs#L11) — `IStudentRepository`
- [StudentTransfers.cs L19](../../dotnet/src/Pencil2.Application/Students/StudentTransfers.cs#L19) — `IStudentTransferStore`
- [AffiliationCorrection.cs L52](../../dotnet/src/Pencil2.Application/Teachers/AffiliationCorrection.cs#L52) — `IAffiliationCorrectionStore`
- [AffiliationService.cs L55](../../dotnet/src/Pencil2.Application/Teachers/AffiliationService.cs#L55) — `IAffiliationRepository`
- [AssignmentCorrection.cs L65](../../dotnet/src/Pencil2.Application/Teachers/AssignmentCorrection.cs#L65) — `IAssignmentCorrectionStore`
- [AssignmentReview.cs L27](../../dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs#L27) — `IAssignmentReviewRepository`
- [ITeacherImportStore.cs L7](../../dotnet/src/Pencil2.Application/Teachers/ITeacherImportStore.cs#L7) — `ITeacherImportStore`
- [TeacherContracts.cs L75](../../dotnet/src/Pencil2.Application/Teachers/TeacherContracts.cs#L75) — `ITeacherRepository`
- [TeacherCorrection.cs L25](../../dotnet/src/Pencil2.Application/Teachers/TeacherCorrection.cs#L25) — `ITeacherCorrectionStore`
- [TeacherProfileData.cs L76](../../dotnet/src/Pencil2.Application/Teachers/TeacherProfileData.cs#L76) — `ITeacherProfileDetailsRepository`
- [TeacherService.cs L16](../../dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L16) — `ITeacherRepository`
- [TeacherTeachingData.cs L94](../../dotnet/src/Pencil2.Application/Teachers/TeacherTeachingData.cs#L94) — `ITeacherRepository`
- [GradeReassignmentParticipantFactory.cs L7](../../dotnet/src/Pencil2.Application/Timetable/GradeReassignmentParticipantFactory.cs#L7) — `IGradeStore`
- [GradeReassignmentReviewService.cs L59](../../dotnet/src/Pencil2.Application/Timetable/GradeReassignmentReviewService.cs#L59) — `IGradeStore`
- [GradeReassignmentSaveParticipant.cs L16](../../dotnet/src/Pencil2.Application/Timetable/GradeReassignmentSaveParticipant.cs#L16) — `IGradeStore`
- [TimetableCandidateTeachersProvider.cs L41](../../dotnet/src/Pencil2.Application/Timetable/TimetableCandidateTeachersProvider.cs#L41) — `ITeacherRepository`
- [TimetableSaveService.cs L18](../../dotnet/src/Pencil2.Application/Timetable/TimetableSaveService.cs#L18) — `IUnitOfWork`
- [TimetableWorkspaceSession.cs L13](../../dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs#L13) — `ITimetableDataStore`
- [AuditReader.cs L27](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditReader.cs#L27) — `IAuditReader`
- [AuditRetentionService.cs L18](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditRetentionService.cs#L18) — `ISettingsStore`
- [EncryptedBackupService.cs L18](../../dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs#L18) — `IBackupService`
- [IBackupService.cs L11](../../dotnet/src/Pencil2.Infrastructure/Backup/IBackupService.cs#L11) — `IBackupService`
- [EfFetMappingCorrectionPlanScope.cs L8](../../dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs#L8) — `IFetMappingCorrectionPlanScope`
- [EfSchoolYearCalendarRepository.cs L7](../../dotnet/src/Pencil2.Infrastructure/Data/EfSchoolYearCalendarRepository.cs#L7) — `ISchoolYearCalendarRepository`
- [EfUnitOfWork.cs L12](../../dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs#L12) — `IUnitOfWork`
- [SchoolCalendar.cs L12](../../dotnet/src/Pencil2.Infrastructure/Data/SchoolCalendar.cs#L12) — `ISchoolYearCalendarRepository`
- [ServiceCollectionExtensions.cs L57](../../dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs#L57) — `IUnitOfWork`
- [EfStageRuleSetStore.cs L16](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfStageRuleSetStore.cs#L16) — `IStageRuleSetStore`
- [DatabaseKeySlotPasswordSync.cs L13](../../dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeySlotPasswordSync.cs#L13) — `IBackupService`
- [ElectronDbImporter.cs L20](../../dotnet/src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs#L20) — `IElectronDbImporter`
- [IElectronDbImporter.cs L72](../../dotnet/src/Pencil2.Infrastructure/Importer/IElectronDbImporter.cs#L72) — `IImportTarget`
- [AliasMigration.cs L43](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/AliasMigration.cs#L43) — `IImportTarget`
- [LookupResolveStage.cs L16](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/LookupResolveStage.cs#L16) — `IImportTarget`
- [SectionLevelBackfill.cs L31](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/SectionLevelBackfill.cs#L31) — `IImportTarget`
- [UnresolvedWorklistService.cs L39](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedWorklistService.cs#L39) — `IUnitOfWork`
- [SqliteImportTarget.cs L34](../../dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs#L34) — `IImportTarget`
- [EfAbsenceCorrectionStore.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceCorrectionStore.cs#L14) — `IAbsenceCorrectionStore`
- [EfAbsenceRepository.cs L21](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs#L21) — `IAbsenceRepository`
- [EfAffiliationCorrectionStore.cs L12](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAffiliationCorrectionStore.cs#L12) — `IAffiliationCorrectionStore`
- [EfAffiliationRepository.cs L18](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAffiliationRepository.cs#L18) — `IAffiliationRepository`
- [EfAssignmentCorrectionStore.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentCorrectionStore.cs#L14) — `IAssignmentCorrectionStore`
- [EfAssignmentReviewRepository.cs L12](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentReviewRepository.cs#L12) — `IAssignmentReviewRepository`
- [EfCalculationIssuanceStore.cs L9](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCalculationIssuanceStore.cs#L9) — `ICalculationIssuanceStore`
- [EfClassCouncilRepository.cs L11](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfClassCouncilRepository.cs#L11) — `IClassCouncilRepository`
- [EfCompensationRepository.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCompensationRepository.cs#L14) — `ICompensationRepository`
- [EfCorrespondenceRepository.cs L18](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCorrespondenceRepository.cs#L18) — `ICorrespondenceRepository`
- [EfExamPaperReceiptRepository.cs L11](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfExamPaperReceiptRepository.cs#L11) — `IExamPaperReceiptRepository`
- [EfFetSectionMappingStore.cs L13](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfFetSectionMappingStore.cs#L13) — `IFetSectionMappingStore`
- [EfGradeCorrectionStore.cs L11](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeCorrectionStore.cs#L11) — `IGradeCorrectionStore`
- [EfGradeImportStore.cs L12](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeImportStore.cs#L12) — `IGradeImportStore`
- [EfGradeStore.cs L24](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs#L24) — `IGradeStore`
- [EfGradeTeacherCorrectionStore.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeTeacherCorrectionStore.cs#L14) — `IGradeTeacherCorrectionStore`
- [EfIdentityStores.cs L19](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfIdentityStores.cs#L19) — `ISettingsStore`
- [EfImportBatchHistoryReader.cs L20](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfImportBatchHistoryReader.cs#L20) — `IImportBatchHistoryReader`
- [EfImportBatchStore.cs L33](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfImportBatchStore.cs#L33) — `IImportBatchStore`
- [EfInspectorRepository.cs L10](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfInspectorRepository.cs#L10) — `IInspectorRepository`
- [EfOrientationRepository.cs L15](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfOrientationRepository.cs#L15) — `IOrientationRepository`
- [EfPeriodicTeachingAssignmentReader.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfPeriodicTeachingAssignmentReader.cs#L14) — `IPeriodicTeachingAssignmentReader`
- [EfProfileCorrectionStore.cs L15](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileCorrectionStore.cs#L15) — `IProfileCorrectionStore`
- [EfProfileRepository.cs L8](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileRepository.cs#L8) — `IProfileRepository`
- [EfSchoolFileLetterStore.cs L8](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSchoolFileLetterStore.cs#L8) — `ISchoolFileLetterStore`
- [EfSectionStore.cs L11](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSectionStore.cs#L11) — `ISectionStore`
- [EfStaffAttendanceRepository.cs L14](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStaffAttendanceRepository.cs#L14) — `IStaffAttendanceRepository`
- [EfStudentFileCorrectionStore.cs L15](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentFileCorrectionStore.cs#L15) — `IStudentFileCorrectionStore`
- [EfStudentMovementCorrectionStore.cs L15](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentMovementCorrectionStore.cs#L15) — `IStudentMovementCorrectionStore`
- [EfStudentRepository.cs L21](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L21) — `IStudentRepository`
- [EfStudentTransferStore.cs L9](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentTransferStore.cs#L9) — `IUnitOfWork`
- [EfSubjectAliasStore.cs L12](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSubjectAliasStore.cs#L12) — `ISubjectAliasStore`
- [EfSupportSessionReader.cs L9](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfSupportSessionReader.cs#L9) — `ISupportSessionReader`
- [EfTagNoteRepository.cs L11](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTagNoteRepository.cs#L11) — `ITagNoteRepository`
- [EfTeacherCorrectionStore.cs L9](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherCorrectionStore.cs#L9) — `ITeacherCorrectionStore`
- [EfTeacherImportStore.cs L13](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherImportStore.cs#L13) — `ITeacherImportStore`
- [EfTeacherProfileDetailsRepository.cs L12](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherProfileDetailsRepository.cs#L12) — `ITeacherProfileDetailsRepository`
- [EfTeacherRepository.cs L16](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRepository.cs#L16) — `ITeacherRepository`
- [EfTimetableDataStore.cs L10](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTimetableDataStore.cs#L10) — `ITimetableDataStore`
- [JsonStaffTimetableReader.cs L20](../../dotnet/src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs#L20) — `IStaffTimetableReader`

</details>

The working tree also contains `dotnet/migrations-preview.sql`. Historical SQL references include [audit-kit-A1-A10.sql](../../docs/audits/audit-kit-A1-A10.sql), [column-confirmation.sql](../../docs/audits/column-confirmation.sql), [schema.final.sql](../../docs/dotnet-migration/schema.final.sql).
