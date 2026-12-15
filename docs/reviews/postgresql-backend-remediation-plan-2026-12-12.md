# Pencil2 PostgreSQL and backend remediation plan

12 December 2026 · Local implementation reviewed · Based on the working tree at `cc745556` with concurrent local edits

**[Implementation record and local verification](postgresql-backend-implementation-2026-12-12.md)**

This plan records the original assessment of ten findings. The team approved local migrations and tests. Corrected student codes propagate to linked grade and attendance records and leave issued snapshots unchanged. The baseline descriptions below refer to the original checkout. Production release, backup rehearsal and optional index work remain open.

## Baseline and scope

- The audit applied generated EF SQL through `0002_GradeRecordConcurrencyToken` to disposable PostgreSQL 19 with C collation. The main model had 61 tables, 79 foreign keys, 40 checks and 226 indexes including key indexes. Seven operational tables have a separate bootstrap path.
- Synthetic writes reproduced five integrity gaps. The same fixture rejected a cross-year grade reference, a primary mark of 17 and a duplicate complete grade key. **Production data quality remains unknown.**
- The audit recorded 467 passing tests and one application architecture failure across selected suites and the full Domain project. The clean PostgreSQL runs passed 74 Infrastructure and four Server tests. These are historical results. Re-run them on the implementation branch.
- Follow [AGENTS.md](../../AGENTS.md), the [glossary](../../GLOSSARY.md), [database standards](../audits/pencil2-database-standards.md) and [ADR-0003](../adr/0003-postgresql-and-central-server.md). Preserve UTC text timestamps, existing concurrency tokens, server-only production access and `ServerPilot.Enabled = true`. Use SQLite only in automated tests.
- Keep source evidence outside school entities under [ADR-0001](../adr/0001-import-boundary-and-raw-row-provenance.md). Preserve import attempt identity, grade undo history and the restrictions on raw data retention in [ADR-0002](../adr/0002-import-attempt-lifecycle-and-raw-retention.md). The [earlier schema design](../designs/database-schema-integrity-and-hardening.md) explains legacy exceptions. Its SQLite rebuild procedures do not apply to PostgreSQL.

## Delivery order

Each row is a reviewable change or a sequence of small changes. Mark it complete only after recording the tests, evidence and rollback outcome.

| Done | Work | Audit finding | Depends on | Exit condition |
| --- | --- | --- | --- | --- |
| [x] | A. Attendance lock ownership | 10 | Current failing test reproduced | Architecture and concurrent import tests pass |
| [x] | B. Upgrade command and migration tests | 2, 7 | Disposable PostgreSQL 19 | Populated upgrade, repeat run and failure recovery work |
| [x] | C. Teaching assignments | 1 | B for index, identity decision | Duplicate requests converge and query count scales by batch |
| [x] | D. Grade identity and ownership | 3, 4 | B, legacy reconciliation decisions | Invalid writes fail and historical results survive |
| [x] | E. Stage rule publication | 5 | B, annual publication rule confirmed | Two publishers cannot leave two active revisions |
| [x] | F. Attendance integrity | 6 | A, B, owner and value rules confirmed | Invalid rows fail and accepted imports still reconcile |
| [x] | G. Operational schema | 7 | B, explicit approval for seven tables | New and existing installations converge without losing state |
| [x] | H1–H2. Weekly attendance and roster queries | 8, 9 | Result fixtures and query measurements | Same responses with bounded reads |
| [ ] | H3. Optional index review | Performance follow-up | Representative usage | Measure before adding any further indexes |
| [ ] | I. Release rehearsal | All shipped changes | Each relevant row above | Upgrade, recovery and smoke tests documented |

## A. Keep monthly locks inside the attendance use case

**Current behavior.** [AbsenceService](../../dotnet/src/Pencil2.Application/Absences/AbsenceService.cs) publicly forwards month-lock requests. The [architecture test](../../dotnet/tests/Pencil2.Application.Tests/Architecture/ApplicationAuthorizationArchitectureTests.cs) flags that surface. [AbsencesCommitter](../../dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesCommitter.cs) checks the actor and destination before requesting locks. The audit demonstrated a test failure, not an unauthorized write.

1. Reproduce `EveryApplicationWriteMethodCallsAuthorizationGuardOrIsJustified` and inventory all callers. Coordinate with the [monthly import work](clean-code-guard-remediation-plan-2026-12-11.md) to avoid duplicating it.
2. Keep the helper internal to the guarded workflow or inject a narrow internal lock coordinator. Preserve cycle, data school year, capability and confirmed correction checks. Do not add a blanket test exemption.
3. Within the same transaction, canonicalize and deduplicate student, year and month keys, acquire locks in deterministic order **before the first stored-total read**, then validate, write and commit. Preserve cancellation and retry boundaries.
4. Test denied destinations, concurrent daily saves and monthly imports, blank cells retaining stored values, reverse input order, rollback and retry. Verify that each affected total matches the accepted changes.

**Rollback.** Revert the interface refactor as a unit while retaining the existing lock order. No DDL.

## B. Make PostgreSQL upgrades independent of data transfer

[SqliteToPostgresMigrator](../../dotnet/src/Pencil2.Migrator/SqliteToPostgresMigrator.cs) currently reaches EF migrations only when an expected table is missing. An index-only update can be skipped. [StagingVerify](../../dotnet/tools/Pencil2.StagingVerify/Program.cs) already calls EF migrations directly.

1. Add a proposed `apply-schema` command to [Pencil2.Migrator](../../dotnet/src/Pencil2.Migrator/Program.cs). Share the PostgreSQL context and migrations assembly setup with the staging path. Require a migration-owner connection supplied through the existing environment-based configuration. Report only migration IDs and aggregate outcomes.
2. Compare known, applied and pending migrations. Refuse an unknown newer history, an unrecognized populated schema without history, or unexpected drift in required objects. Never infer version from table counts. Apply pending migrations, then verify the expected head and the actual changed objects.
3. Keep this command independent of source files, copying, truncation, sequence resets and operational-state invalidation. For an explicit transfer with `--apply-migrations`, check pending migrations even when all tables exist. Preserve the no-write dry run.
4. Add migration-backed tests alongside the [Infrastructure fixture](../../dotnet/tests/Pencil2.Infrastructure.Tests/PostgreSql/PostgresTestEnvironment.cs) and [Server fixture](../../dotnet/tests/Pencil2.Server.Tests/Phase2PostgreSqlAcceptanceTests.cs). Both currently use `EnsureCreatedAsync`. Provision a separate empty database for each migration test and use the actual PostgreSQL migration assembly.
5. Test empty → latest, populated 0001 → 0002 with all tables present, repeat → no-op, interrupted upgrade → clean retry and unexpected history → refusal. Migration 0002 changes EF concurrency metadata only. When C lands, add populated 0002 → next migration and prove the index exists and rejects duplicates. Compare IDs, counts, sequence high-water marks and grade undo links.

**Rollback.** Revert the CLI change independently. If a migration ran, inspect history and catalog state before retrying. Reverting the executable cannot undo DDL. Update the [readiness instructions](../../deploy/postgresql/phase4-readiness.md) after the command is implemented and tested.

## C. Guarantee teaching assignment uniqueness and batch suggestions

[The endpoint](../../dotnet/src/Pencil2.Server/Endpoints/StaffAttendanceAndTeachersEndpoints.cs) checks teacher scope per suggestion. [The repository](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentReviewRepository.cs) checks existence per row and saves after the loop. Unsaved additions and concurrent inserts can evade this check. The [mapping](../../dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs) refers to a SQLite-only expression index.

1. Confirm whether two suggestions with the same six fields but different source labels and no subject code represent the same assignment. Confirm whether inactive rows reserve the key and how blanks, whitespace and case compare. Preserve the current exact comparison until a change is approved.
2. Centralize scoped batch processing in [AssignmentReviewService](../../dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs) or an adjacent application use case. Derive cycle and year from the request context. Preserve manager checks and existing response semantics. Cover both the HTTP batch and grade-resolution callers.
3. Fetch distinct teacher IDs and affiliations in bounded batches. Reject out-of-scope input before writing. Deduplicate within the request and query existing keys in batches. Preserve confirmed decisions. Return the number actually inserted. Handle conflicts on the intended index only, with the current transaction and audit behavior intact.
4. Run the aggregate checks below and inspect dependent exam paper receipts on an authorized copy. Stop on ambiguous duplicates. Require an approved mapping of survivor and dependent IDs before any data repair.
5. If the six-field identity is confirmed and the next number is still available, scaffold `0003_TeachingAssignmentUniqueness`. Configure the Npgsql model for null-equal uniqueness and review the generated SQL against this candidate.

```sql
CREATE UNIQUE INDEX ix_teacher_teaching_assignments_unique_scope
ON teacher_teaching_assignments
    (teacher_id, school_year, cycle_code, level_code, section, subject_code)
NULLS NOT DISTINCT;
```

**Evidence.** Test all eight null combinations for level, section and subject, repeated inputs in one batch, concurrent requests, reruns, distinct years and cycles, archived teachers and existing confirmed rows. Count SQL commands for 1, 50 and 500 suggestions. Reads should grow with batches, not suggestions.

**Risk and rollback.** A regular index build blocks writes. Measure a rehearsal first. If concurrent construction is needed, isolate the nontransactional step, check index validity and rehearse cleanup of an invalid build. Revert code that depends on the index before dropping it. Preserve any approved repair mapping separately.

## D. Protect grade identity in two changes

### D1. Close the incomplete assessment key gap

The four [grade indexes](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261208200844_0001_PostgreSqlBaseline.cs) leave rows with a subject code and a null assessment outside both identity schemes. [EfGradeStore](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs) already normalizes incomplete inputs to legacy form.

- Count null, blank and whitespace-only keys, including soft-deleted rows. Simulate the approved normalization and group by the resulting legacy and assessment keys with both null and populated semesters. Stop on collisions or ambiguous subject mapping.
- Align entry, correction, import and undo writers. Add a named check requiring a nonblank assessment and nonblank subject code whenever subject code is present. Confirm the reverse rule separately. Preserve legitimate legacy subject strings and never infer an assessment solely to satisfy the check.
- Test both identity schemes, partial keys, null semesters, soft deletion, zero marks, blank marks, justified absences and native 0–10 and 0–20 scales. Verify grade IDs, batch links and undo behavior after upgrade.

### D2. Match each resolved grade to its actual student record

The existing FK checks student ID and year. A synthetic primary student ID accepted a different code and a secondary cycle, allowing a mark of 17.

- Separate missing IDs, missing parents, conflicting codes and conflicting cycles. Establish how code corrections and historical student records behave. Leave optional IDs unresolved when the domain permits it.
- Evaluate a unique principal key on `students(id, school_year, code, cycle_code)` and a matching FK from `grades(student_id, school_year, student_code, cycle_code)` with restrictive deletion. Keep existing column types. Check EF alternate-key immutability against supported student code edits before adopting this design.
- Rehearse the wider index cost, add the relationship in stages and retain the current FK during validation. Stop on ambiguous owners. Test valid and conflicting references across years and cycles, nullable IDs, student code changes, import undo and reprinting an issued calculation.

**Rollback for D1 and D2.** Deploy compatible writers first. Where appropriate, add checks or FKs as `NOT VALID`, reconcile approved rows in resumable batches, then validate. New or updated rows must satisfy an unvalidated constraint. Revert the new FK before its supporting key. Removing checks cannot recover modified values. Preserve original values in the approved protected recovery process.

## E. Publish one active stage rule set per data school year

[The calculation reader](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfStageRuleSetStore.cs) selects the latest active revision. [The package service](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfRulePackageService.cs) expects exactly one. Duplicate active revisions make those behaviors disagree.

1. Confirm that a single active revision is shared across education cycles for a year. If the scope differs, revise both readers and the key together. Preserve legitimate years with no published revision.
2. Identify conflicts, trace cycle profile assignments and calculation issuances, and obtain a decision on the correct revision. Never choose a survivor by revision number alone.
3. If confirmed, add a unique index on `stage_rule_sets(school_year)` filtered by `status = 'active' AND deleted_at IS NULL`. In [RuleRevisionPublisher](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs), serialize competing publications, recheck the predecessor, persist its closure before activating the successor and commit both steps in one transaction. Keep all existing write guards.
4. Test first publication, replacement, two simultaneous publishers, failure between saves, closed years and historical reprints. A failed replacement must leave the prior revision active and its assignments intact.

**Rollback.** Revert the publishing change with a compatible index strategy. Dropping the partial index does not undo completed publications. Preserve historical issuance snapshots.

## F. Reconcile attendance without losing legitimate legacy records

[Absence day](../../dotnet/src/Pencil2.Infrastructure/Data/AbsenceDayEntityConfiguration.cs) and [absence total](../../dotnet/src/Pencil2.Infrastructure/Data/AbsenceEntityConfiguration.cs) currently carry optional wide student IDs. The audit inserted an invalid ID, negative hours and an unknown classification directly into an absence day.

1. Inventory both tables separately. Count missing IDs, unmatched or cross-year IDs, conflicting codes or cycles, invalid classifications, negative amounts and nonfinite numbers. Compare stored totals with daily detail only where the source guarantees that they are comparable.
2. Confirm valid stored values and units with the domain, converters, correction flow and import adapters. Keep the existing ID width. Decide whether an unresolved legacy reference can be absent and how to handle a supplied but inconsistent ID.
3. Ship value checks independently of any FK. Compare provider compatibility and owner-key options using a populated copy. Add a relationship only when the model and existing data support it. Never assign an owner from a name or discard unreconciled history.
4. Test full-day and slot records, both justification classes, monthly imports without daily detail, blank cells, concurrent saves, transfers and confirmed corrections. Verify the original and destination school years on changed ownership.

**Rollback.** Remove only new constraints in reverse dependency order. Use the approved repair record to reverse changed values. Reconcile any later writes first.

## G. Version the seven operational tables

[Production SQL](../../deploy/postgresql/initdb/02-create-server-operational-tables.sql), [the operational context](../../dotnet/src/Pencil2.Server/Persistence/ServerOperationalDbContext.cs) and [conditional startup](../../dotnet/src/Pencil2.Server/Program.cs) currently define separate creation paths. Creation-if-absent cannot upgrade a changed definition.

1. Compare names, columns, types, nullability, defaults, PKs, indexes and ownership for sessions, user session generations, idempotency outcomes, configuration state, import leases, attempt fences and staged uploads. Compare metadata and aggregate counts only.
2. **Obtain approval before changing these seven tables.** Propose a separately versioned EF migration stream for the operational context under `Pencil2.Infrastructure.PostgreSql/Migrations`. Resolve the Server → PostgreSQL project dependency first. Extract provider mappings into a shared infrastructure component if needed. Avoid a reverse project reference to Server.
3. On a disposable database, create missing objects for a blank install and adopt an existing schema only after verifying its shape. Refuse unexpected drift with an actionable object name. Preserve all rows. Give one migration owner responsibility for upgrades and keep runtime startup compatible during the transition.
4. Test fresh installation, bootstrap adoption, missing index, incompatible definition, rerun and failed upgrade. Verify configuration versions, import fencing, staged upload references and recorded operation outcomes survive unchanged. Retire duplicate creation paths only after both installation routes pass.

**Rollback.** Keep the previous runtime compatible with additive changes. Never drop operational tables or clear existing state to repeat adoption.

## H. Reduce database work before adding indexes

### H1. Weekly attendance

[WeeklyAbsenceEndpoints](../../dotnet/src/Pencil2.Server/Endpoints/WeeklyAbsenceEndpoints.cs) requests all legacy totals for a section. [EfAbsenceRepository](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs) first materializes the complete cycle and year. The audit measured the following legacy lookup in one warm synthetic run. The separate daily and roster queries were excluded.

| Shape | Rows returned | Shared buffer hits | Execution time |
| --- | ---: | ---: | ---: |
| Existing student lookup | 2,000 | 37 | 0.769 ms |
| Existing ordered totals | 20,000 | 20,033 | 26.592 ms |
| Candidate scoped projection | 40 | 567 | 0.660 ms |

- Add a week-specific repository method. Filter by data school year, cycle, section, roster membership and Monday through Saturday in SQL. Preserve ID-first owner resolution with code fallback, archive semantics and soft-delete filters. Project only student code, date and classification. Leave callers that need all months unchanged.
- Recreate 50 sections of 40 students with ten monthly rows per student. Compare old and new responses for week boundaries, missing owners, stale IDs, changed sections, empty rosters and undated totals. For the audit fixture the candidate should return 40 marks without loading the annual roster and totals.
- Record query count, rows, allocations and `EXPLAIN (ANALYZE, BUFFERS)` on synthetic reads. Repeat with sparse and dense years and record median and p95 endpoint latency. The single SQL sample is a baseline, not a latency guarantee.

### H2. Filter and page the roster in PostgreSQL

[RosterEndpoints](../../dotnet/src/Pencil2.Server/Endpoints/RosterEndpoints.cs) bypasses [EfStudentListPageStore](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentListPageStore.cs) when search or status is set.

- Extend [the application query contract](../../dotnet/src/Pencil2.Application/Students/StudentListPage.cs) to carry status and search. Apply the same predicates before counting and paging. Project only the required fields and preserve the existing page-size cap, out-of-range behavior, filter choices and response contract.
- Preserve the current ordering for each path, including ID tie-breaking. Test trimmed section matches, Arabic normalization, French text, code substrings, literal wildcard characters, missing normalized names, duplicate names and combined filters. Compare IDs, order and totals page by page with the original implementation.
- Measure 2,000 and 20,000 synthetic student records. Confirm database paging and bounded row materialization for filtered requests. Inspect SQL plans before proposing text-search indexes.

### H3. Review index candidates

The audit found six FK paths without a full, unfiltered leading index. These cover subject aliases by cycle, four rule tables by rule set (exam counts, cycle policies, subject weights and coefficients), and teacher profile details by teacher and year. Check parent key changes, deletion frequency, table sizes and existing partial indexes. Record before/after plans, buffers, index size and write overhead. Keep an index only if a measured workload justifies it.

**Rollback.** Ship H1 and H2 separately and revert either query implementation independently. Any approved index gets its own reviewed migration and rollback. No speculative index drops.

## I. Verification and release rehearsal

### Read-only baseline

Use a disposable synthetic database or an explicitly authorized copy in the approved data location. This is the six-count screen tested during the audit. It does not cover every repair decision above. A single row can contribute to multiple counts. Run the additional checks for the relevant phase before tightening constraints.

```sql
-- Pencil2 PostgreSQL audit. Read-only aggregate checks for a synthetic or authorized copy.
-- Counts flag records for review. They are not instructions to delete records.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '30s';
SELECT 'assignment_duplicate_groups' AS check_name, count(*) AS affected
FROM (SELECT 1 FROM public.teacher_teaching_assignments
      GROUP BY teacher_id, school_year, cycle_code, level_code, section, subject_code
      HAVING count(*) > 1) d
UNION ALL
SELECT 'grade_owner_disagreement', count(*)
FROM public.grades g
LEFT JOIN public.students s ON (s.id,s.school_year) = (g.student_id,g.school_year)
WHERE g.student_id IS NOT NULL AND (s.id IS NULL OR s.code IS DISTINCT FROM g.student_code OR s.cycle_code IS DISTINCT FROM g.cycle_code)
UNION ALL
SELECT 'incomplete_grade_key', count(*) FROM public.grades
WHERE subject_code IS NOT NULL AND (btrim(subject_code) = '' OR NULLIF(btrim(assessment),'') IS NULL)
UNION ALL
SELECT 'years_with_multiple_active_rule_sets', count(*)
FROM (SELECT 1 FROM public.stage_rule_sets WHERE status='active' AND deleted_at IS NULL
      GROUP BY school_year HAVING count(*) > 1) d
UNION ALL
SELECT 'absence_day_owner_disagreement', count(*) FROM public.absence_days d
LEFT JOIN public.students s ON (s.id,s.school_year) = (d.student_id,d.school_year)
WHERE d.student_id IS NOT NULL AND (s.id IS NULL OR s.code IS DISTINCT FROM d.student_code OR s.cycle_code IS DISTINCT FROM d.cycle_code)
UNION ALL
SELECT 'negative_absence_day_hours', count(*) FROM public.absence_days WHERE hours < 0;
ROLLBACK;
```

On the original empty migrated fixture all counts were zero. With deliberately inconsistent rows, the counts by name were one duplicate assignment group, two grade owner disagreements, two incomplete grade keys, one year with multiple active revisions, one absence day owner disagreement and one negative-hours row.

### Build and test

Run from the repository root with dedicated disposable PostgreSQL 19 test connections configured outside source control. Never use a deployed database for these tests. The provider fixtures can create and remove databases. Review the separate Migrator test fixture before opting into any data transfer test.

```powershell
$pg = 'dotnet/src/Pencil2.Infrastructure.PostgreSql'
$env:PENCIL2_REQUIRE_POSTGRES_TESTS = '1'
if (!$env:PENCIL2_TEST_POSTGRES_CS -or !$env:PENCIL2_TEST_POSTGRES19_CS) {
    throw 'Configure both disposable PostgreSQL 19 fixtures first.'
}
dotnet build $pg
dotnet build dotnet/src/Pencil2.Migrator
dotnet build dotnet/src/Pencil2.Server
dotnet test dotnet/tests/Pencil2.Domain.Tests
dotnet test dotnet/tests/Pencil2.Application.Tests
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests
dotnet test dotnet/tests/Pencil2.Migrator.Tests
dotnet test dotnet/tests/Pencil2.Server.Tests
dotnet ef migrations has-pending-model-changes --project $pg
```

Record the exact commit, local changes, PostgreSQL version, fixture size, command, pass/fail/skip counts and failures. A skipped provider suite is insufficient evidence. Re-run the architecture test and each new regression test on the same build as the release candidate.

### Migration and release checklist

- [x] Confirm the next sequential migration name at implementation time. Use EF tooling to scaffold each change in [the PostgreSQL migrations project](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations). Never edit the snapshot manually or rewrite applied migrations.
- [x] Generate the incremental script with `dotnet ef migrations script <from-id> <to-id> --project dotnet/src/Pencil2.Infrastructure.PostgreSql` and review the full from-zero script too. Inspect transaction boundaries, locks, dependent objects, defaults and any changes to existing rows. Rehearse rollback SQL only on a disposable copy.
- [ ] Require explicit approval for destructive changes, multi-table changes and unresolved business decisions. For every repair, document the authoritative source, stable key, before/after counts, retry behavior, recovery method and reviewer. Use parameterized operations, bounded batches and redacted aggregate diagnostics. Prove a second run changes zero already-repaired rows.
- [ ] Verify a protected backup by restoring to an isolated authorized environment. Rehearse with representative volume. Record the longest lock, maintenance window, timeout and stop criteria. Stop on unexplained differences, invalid indexes, unexpected history, failed validation or untested recovery.
- [ ] For an explicitly authorized release, sequence compatible writers, schema changes, reconciliation and validation. Apply PostgreSQL migrations via **Pencil2.Migrator** after B is verified. Rebuild and redeploy **Pencil2.Server** at [nibras.flashhub.net](https://nibras.flashhub.net/) for backend changes. Keep the desktop in server mode.
- [ ] Verify migration IDs, physical constraints, row counts and selected school workflows with approved test records. Check assignment counts, grade undo and reprints, stage rule publication, daily and weekly attendance, roster pagination and import outcomes.
- [ ] If rollback is needed, stop affected writes and reconcile post-upgrade changes first. Separate application rollback, schema rollback and data recovery. A backup restore can overwrite newer records. Obtain explicit approval before any production restore.
