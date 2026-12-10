# @grok database review, 9 December 2026

Reviewer: @grok (PostgreSQL 19 / EF Core 10 / Npgsql). Read-only. Working tree on top of `ceda51f9`, including uncommitted server and infrastructure changes. Line numbers are from that tree.

Composition that reaches these findings: `Database:Provider=PostgreSql` through `AddPencil2PostgreSqlData` (`dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs`). SQLite composition, including the automated test host, takes no advisory locks (`PostgresAdvisoryLocks` returns immediately when `IsNpgsql()` is false). `dotnet/migrations-preview.sql` is SQLite DDL (`AUTOINCREMENT`); it is not the PostgreSQL baseline.

No database was opened. No migration was applied. No `EXPLAIN` was executed. Statements about PostgreSQL 19 behaviour cite the 19 documentation below.

Overall risk: **High**

## Summary

- Synchronous `SaveChanges` on PostgreSQL never takes the school-year advisory lock or re-reads `school_years`. Teacher create, update, and soft-delete on `Pencil2.Server` use that path, and the guard they do run reads a process-wide cached calendar snapshot. A close that commits after the snapshot was loaded can still accept a teacher write. This breaks the ADR-0003 closed-year ordering invariant.
- School-identity save and school-file dispatch call `pg_advisory_xact_lock(int, int)` as a single autocommit statement, then dispose the context before the write. PostgreSQL releases a transaction-level advisory lock when that statement's transaction ends, so the lock does not cover the read-modify-write it was added for.
- Grade sheet saves load existing cells, mutate them, and call `SaveChangesAsync` with no `updated_at` concurrency token and no row lock. The only retry is a unique-violation replay. Two concurrent sheet saves can lose a mark.
- CI (`.github/workflows/dotnet.yml`) has no PostgreSQL service. Live lock tests return success when `PENCIL2_TEST_POSTGRES_CS` is unset. The absence-month lock, the post-lock re-read, and `40001`/`40P01` retry are untested on the default build.
- Backup is a sound encrypted `pg_dump -Fc` stream, and port 5432 stays off the host network. Nothing in `deploy/` schedules that script, and restore verification passes when `MIN_TABLES` is left at 0. Cutover RPO is "someone ran the script", not "a timer ran the script".

The baseline itself is in good shape where the async save path is used: foreign keys sampled in `0001_PostgreSqlBaseline` are `ON DELETE RESTRICT`, soft-delete partial unique indexes are present on students, absences, absence days, and grades, and `UtcTextValueConverter` writes a fixed-width `yyyy-MM-ddTHH:mm:ss.fffZ` value that sorts under `LC_COLLATE = 'C'`. Daily absence recording takes the month lock inside `EfUnitOfWork` before it reads prior absence days. `SaveChangesAsync` then takes shared year locks in sorted order and re-reads `school_years` with `FOR SHARE`.

## Findings

| ID | Severity | Title | Evidence | Impact | Fix | Effort | Verify-by |
| --- | --- | --- | --- | --- | --- | --- | --- |
| DB-01 | P0 | Synchronous PostgreSQL save skips the school-year lock and the post-lock re-read | `Pencil2DbContext.SaveChanges` calls `ClosedYearBackstop.ThrowIfBlocked` and never `ThrowIfBlockedWithAdvisoryLockAsync` (`dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs` 279–290). The async override does take the locks, then `FOR SHARE` (`296–313`, `ClosedYearBackstop.cs` 213–229). `EfTeacherRepository.Add/Update/SoftDelete/SoftDeleteByYear` call `SaveChanges()` (`EfTeacherRepository.cs` 65, 91, 108, 125). Server endpoints call those methods after `guard.Require` (`StaffAttendanceAndTeachersEndpoints.cs` 232–236, 247–256, 267–273, 284–286). The snapshot closed over by the PostgreSQL factory is `SchoolCalendar.Snapshot`, a `volatile` field refreshed only by `RefreshAsync` (`ServiceCollectionExtensions.cs` 87–96, `SchoolCalendar.cs` 14–29 and 61, `Program.cs` 72–74). The same synchronous save is used by orientation import, year clear, and single-row delete (`EfOrientationRepository.cs` 181, 219, 250). | A teacher write (and those orientation writes) evaluates the closed-year rule against a cached snapshot. ADR-0003 requires the lock first and a re-read of `school_years` after it, because a pre-lock snapshot can miss a committed close. The async absence and grade paths do this. The teacher path does not. | Make `SaveChanges` on Npgsql fail closed when a snapshot accessor is installed, and move these repository writes to `SaveChangesAsync` inside one transaction that already holds the year lock. Keep lock order: year locks sorted, then the write. | M | Two PostgreSQL 19 sessions on synthetic data: session A holds `pg_advisory_xact_lock` for the year and commits `school_years.state` to closed; session B's teacher update, started from the previous snapshot, must fail with the closed-year error and must persist zero teacher rows. |
| DB-02 | P1 | Identity and school-file advisory locks end before the write | `SaveSchoolIdentityAsync` runs `SELECT pg_advisory_xact_lock(134546, 1)` on a leased context and then calls `identityService.SaveAsync` (`CalendarAndSettingsEndpoints.cs` 422–437). `RequireWriteScopeAsync` runs `pg_advisory_xact_lock(134546, 2)` and disposes that lease before `RecordDispatchAsync` / `RecordReceiptAsync` (`SchoolFileEndpoints.cs` 80–88, 62–77). `EfSchoolIdentityStore.SaveAsync` opens its own lease and writes key/value rows with no token (`EfIdentityStores.cs` 75–94). PostgreSQL 19 holds `pg_advisory_xact_lock` only until the current transaction ends, and the one-bigint and two-integer key spaces do not overlap ([functions-admin](https://www.postgresql.org/docs/19/functions-admin.html)). A single `ExecuteSqlRawAsync` with no `BeginTransaction` is its own transaction. | The lock is gone before `GetAsync` / `SaveAsync`. Two staff saves of school identity, or two school-file dispatches, can both pass the in-memory revision check and overwrite each other. These keys do not collide with `PostgresAdvisoryLocks`' bigint keys; the defect is the missing transaction, not the key space. | Take one explicit transaction, acquire the lock through `PostgresAdvisoryLocks` (add a named key there; drop the bare `134546` literals), perform the read and the write on that same context, then commit. | S | Two concurrent synthetic requests with the same expected revision: exactly one commit, the other returns the existing Arabic conflict response. `pg_locks` during the save must show the advisory lock held by the backend that is executing the `UPDATE`. |
| DB-03 | P1 | Grade cell updates have no concurrency token and are read before the transaction | `grades.grade` is `double precision`. `updated_at` is `TEXT NOT NULL` and is not `IsConcurrencyToken()` (`20261208200844_0001_PostgreSqlBaseline.cs` 1572 and 1584; `LookupChildEntityConfigurations.cs` 69–79). `SaveCoreWithRetryAsync` loads every grade for the staged student codes (`EfGradeStore.cs` 685–691), applies updates in memory (`756–759`), and retries only when `DbFailureClassifier` reports a duplicate (`766–791`). No `BeginTransaction` wraps the load. `SaveChangesAsync` starts its own transaction later, inside the context override. | Two sheet saves of the same cell both read mark A. Both write. The second commit replaces the first with no `DbUpdateConcurrencyException`. The partial unique indexes stop a second insert; they do not stop a second update. The duplicate retry then reloads and can still overwrite. | Add `IsConcurrencyToken()` on `grades.updated_at` (already the project-wide token) and send the original stamp from the client. On `23505`/`DbUpdateConcurrencyException`, reload and surface the Arabic conflict. Filter the preload to the staged subject/assessment keys. | M | Two synthetic transactions load the same grade row, change the mark to different values, and save. The second save fails. One row remains, with the first mark and its new `updated_at`. |
| DB-04 | P1 | PostgreSQL lock and concurrency tests do not run unless an env var is set, and CI never sets it | `PostgresTestEnvironment.TryCreateAsync` returns null when `PENCIL2_TEST_POSTGRES_CS` is empty, and the live tests then `return` (`PostgresTestEnvironment.cs` 12–14 and 61–64; `PostgresLiveIntegrationTests.cs` 31–34 and 274–277). `.github/workflows/dotnet.yml` runs `dotnet test` on `windows-latest` with no PostgreSQL service and no `PENCIL2_TEST_POSTGRES_CS`. Repository search found no Testcontainers reference. `Phase2PostgreSqlAcceptanceTests` skips unless `PENCIL2_TEST_POSTGRES19_CS` is set. | A green CI run does not execute advisory-lock blocking, `FOR SHARE` re-read, partial unique indexes, or `40001`/`40P01` retry. SQLite cannot represent those behaviours: the lock helper is a no-op there. | Add a CI job that starts `postgres:19.0-alpine` with `--locale=C --encoding=UTF8` (Testcontainers or a service container) and fails the job when the connection string is missing. Cover DB-01, DB-02, DB-03, and the absence-month lock. | M | The new job fails if the container is stopped. `PostgresAdvisoryLocksBlockAndGuaranteePostLockCommittedReads` must assert, not return. |
| DB-05 | P1 | Restore verification can pass an empty database, and no unit schedules the backup | `verify-restore.sh` defaults `MIN_TABLES` to 0 (line 68) and passes when `SELECT 1` works and the table count is at least that floor (lines 130–152). It does not compare row counts or checksums to the source. `backup.sh` streams `pg_dump -Fc` into `age` (lines 97–99) and rotates local files after 14 days (lines 118–121). `docker-compose.yml` has no cron, timer, or backup sidecar. `deploy/postgresql/README.md` section 6 describes a 24-hour RPO that depends on "a single cron", and that cron is not in the repo. `MOROCCO_SYNC_MODE` defaults to `none` (`backup.sh` 69). | A truncated or wrong archive can restore zero user tables and still print `PASS`. A host that never installs a timer has no backup at all. The dump format itself is appropriate for this schema; the gap is scheduling and the success gate. WAL archiving is a separate, already-documented RPO choice (see ADR revisit). | Default `MIN_TABLES` to the baseline plus the seven `server_*` tables from `initdb/02-create-server-operational-tables.sql`, and fail when the manifest is missing (today a missing manifest is only a warning unless `STAGING_SYNTHETIC_ONLY=1`, lines 96–107). Add a systemd timer or compose profile that runs `backup.sh` and then `verify-restore.sh` against synthetic or the latest archive on a disposable database. Keep `age` and `--region af-casablanca-1`. | S | On synthetic staging, `verify-restore.sh` exits non-zero for an archive restored into an empty database. A timer unit is present and a manual run writes `pencil2_*.dump.age` plus a `.sha256` that `sha256sum -c` accepts. |
| DB-06 | P2 | Several domain rules exist only in C#, and measured quantities are `double precision` | Absences have no foreign key to students; the configuration says ownership is repository-enforced because `student_id` is `bigint` while `Student.Id` is `int` (`AbsenceEntityConfiguration.cs` 1–6; baseline `absences` at 548–569). `hours` and `days` are `double precision` with no `CHECK`. `AbsenceService` documents 0–24 hours and 0–31 days in C#. `grades.grade` and `absence_days.hours` are also `double precision` (baseline 1572 and 528). `LookupChildEntityConfigurations.cs` 13–16 records a deliberate no-go on a `school_year` foreign key to `school_years`. Grade `CHECK` `CK_grades_mark_absence` does cap primary at 10 and other cycles at 20 (baseline 1591). The `typeof()` SQLite guards are stripped for PostgreSQL (`Pencil2DbContext.cs` 205–233); the generated constraint no longer contains `typeof`. | A writer that bypasses the repository can store an absence for an unknown student, a non-existent school year, or a non-finite hour total. `float8` equality is a poor match for quarter-point marks; that calculation risk belongs with @gpt-sol, and the column type is what makes it durable. | Add `CHECK` constraints for absence hours and days that match the C# bounds, rejecting NaN. Keep the school-year foreign key as an ADR revisit until `school_years` is the master the lookup matrix expects. Plan `numeric` for marks only with a reconciliation of existing SQLite values (ADR revisit, not this cutover). | M | Synthetic inserts: hours `-1`, `NaN`, and `24.01` fail. Hours `24` succeeds. A grade `11` on `cycle_code = 'primary'` still fails `CK_grades_mark_absence`. |
| DB-07 | P2 | Hot reads pull a whole education-cycle year into memory, and the grade-sheet predicate hides the section index | `GetBySectionAsync` loads every student and every absence for the year and cycle, then filters the section in the process (`EfAbsenceRepository.cs` 99–113). `ListByYearAsync` and `LoadAnalyticsSnapshotAsync` do the same (`34–41`, `956–993`). `DeleteByYearAsync` materialises absences, absence days, and class-session rows (`384–399`). `QueryGradeSheetAsync` compares `Section.Trim()` and `Semester.Trim()` (`AcademicFacadesEndpoints.GradeSheetScope.cs` 108–126), so the btree on `(school_year, cycle_code, section, …)` (`LookupChildEntityConfigurations.cs` 59–60) cannot satisfy the section predicate as an equality. `ListByYearAsync` on students is unbounded (`EfStudentRepository.cs` 52–61) beside a paged method (`37–48`). `UpsertAsync` filters the month with `AbsenceMonth.Canonicalize` after the SQL round-trip (`EfAbsenceRepository.cs` 140–146). | At the reconciled size (ADR-0003: 13,463 rows) this is latency, not an outage. A full cycle of absence days over a school year is the first shape that grows. `Trim` also forces a wider index scan on every grade-sheet open. | Push section and canonical month into SQL. Page or aggregate analytics in the database. Store the section already trimmed and compare the raw column. Suggested indexes are in the query list below; several of the required indexes already exist. | M | `EXPLAIN` on synthetic staging for the rewritten section query shows an index scan on `(school_year, cycle_code, section)` and does not return other sections. |
| DB-08 | P2 | The unit of work most writes use does not retry `40001` or `40P01` | `EfUnitOfWork.RunAsync` opens the provider default transaction and has no retry loop (`EfUnitOfWork.cs` 120–126). `RunImmediateAsync` uses `IsolationLevel.Serializable` and retries SQLSTATE `40001` and `40P01` up to three times (`74–99`, `168–171`). Daily absence save uses `ExecuteAsync` (`AbsenceService.cs` 317), which is `RunAsync`. `ExecuteImmediateAsync` is used by school-file correction and roster archive, not by absence or grade saves. Npgsql retry strategy registration was not found. | Absence month locks plus the later shared year lock make the lost-update race on absence totals unlikely under Read Committed. A deadlock (`40P01`) on that path, or a serialization failure if a caller nests inside an already-serializable transaction, surfaces to the client with no retry. Default isolation for `BeginTransactionAsync()` with no level is the PostgreSQL session default, Read Committed. | Route the absence and grade write units through the existing retry helper when the provider is Npgsql, and keep the lock order stable so a retry does not invert it. | M | A synthetic test that raises `40P01` once inside `ExecuteAsync` commits on the second attempt. A test that raises it three times returns the original error. |
| DB-09 | P2 | The runtime role can delete every table, including `audit_log` | `initdb/01-create-app-role.sh` 16–31 creates `POSTGRES_APP_USER` as `NOSUPERUSER NOCREATEDB NOCREATEROLE` and grants `SELECT, INSERT, UPDATE, DELETE` on all current and future tables created by the bootstrap role. The server connects as that role (`docker-compose.yml` 97–102) and does not call `Database.Migrate` (only `Pencil2.Migrator` does). | The role is not a superuser, and that part matches ADR-0003. `DELETE` on `audit_log` means a compromised server credential can remove audit rows. Init-script default privileges do cover tables created later by `POSTGRES_USER`; this review did not bootstrap a cluster to watch `pg_class.relacl`. | `REVOKE DELETE` on `audit_log` from the app role after each migration. Keep migrations on `POSTGRES_USER`. | S | As `POSTGRES_APP_USER` on synthetic staging, `DELETE FROM audit_log` fails and `INSERT` into a domain table still succeeds. |
| DB-10 | P3 | `work_certificates` unique number index ignores `deleted_at` | The table has `deleted_at` (baseline 1195) and a unique index on `(school_year, number, language)` with no `WHERE` clause (`WorkCertificateConfiguration.cs` 37–39; baseline 2882–2886). Students, grades, and absences use `deleted_at IS NULL` partial uniques. | After a soft delete, that certificate number cannot be issued again in the same year and language. That is the right rule if numbers are never recycled. It is the wrong rule if staff delete a draft and reuse the number. | Confirm the document-number rule. If numbers are immortal, leave the index and comment it next to the partial indexes. If drafts may be reused, add `WHERE deleted_at IS NULL`. | S | Whichever rule is chosen, a synthetic soft-deleted row either blocks or allows the same `(school_year, number, language)`. |
| DB-11 | P3 | `dotnet/migrations-preview.sql` is SQLite, not the PostgreSQL baseline | The file starts with `CREATE TABLE "teachers" (... INTEGER ... AUTOINCREMENT)` (`dotnet/migrations-preview.sql` 1–4). The PostgreSQL schema is `20261208200844_0001_PostgreSqlBaseline`. | Applying the preview script to PostgreSQL 19 fails or, if edited carelessly, drifts from the EF model. | Point the preview header at the Npgsql migration and at `dotnet/src/Pencil2.Infrastructure.PostgreSql`. | S | A reader can tell which file is applied to `postgres:19.0-alpine`. |

### Top 10 riskiest queries

These were not executed. Run them only on synthetic staging (`pencil2_staging_pg19_data`), never on a database that holds real student or staff rows. Replace the literals with a synthetic school year, education cycle, and section. `EXPLAIN (ANALYZE, BUFFERS)` reads and writes buffer counters; keep it off production.

1. **Section absence list loads the whole cycle, then filters in memory.** `EfAbsenceRepository.GetBySectionAsync` (`99–113`). The SQL that actually runs is "all absences for year + cycle" plus "all students for year + cycle". Rewrite as a join on `students.section`. Index already present: `students (school_year, cycle_code, section)` (`LookupIndexConfigurations.cs` 24) and `absences (school_year, student_code)` (`36`).

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT a.*
FROM absences a
JOIN students s
  ON s.school_year = a.school_year
 AND s.code = a.student_code
 AND s.deleted_at IS NULL
WHERE a.deleted_at IS NULL
  AND a.school_year = '2025/2026'
  AND a.cycle_code = 'college'
  AND s.section = '1APIC-1';
```

2. **Absence analytics loads every monthly total and the whole roster.** `LoadAnalyticsSnapshotAsync` (`956–993`), also used by `GetAnalyticsAsync`, `GetStatsAsync`, and `GetSummaryByStudentAsync`. Rewrite as `SUM(hours)` / `SUM(days)` grouped by student and section. Same indexes as query 1, plus `absences (school_year, cycle_code)` (`AbsenceEntityConfiguration.cs` 34).

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT s.section, a.student_code, a.absence_type,
       sum(a.hours) AS hours, sum(a.days) AS days
FROM absences a
JOIN students s
  ON s.school_year = a.school_year
 AND s.code = a.student_code
 AND s.deleted_at IS NULL
WHERE a.deleted_at IS NULL
  AND a.school_year = '2025/2026'
  AND a.cycle_code = 'college'
GROUP BY s.section, a.student_code, a.absence_type;
```

3. **Year-and-cycle absence list is unbounded.** `ListByYearAsync` (`34–41`). Callers that need one section should use query 1. A full-cycle export should stay server-side and stream.

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT id, student_code, month, absence_type, hours, days
FROM absences
WHERE deleted_at IS NULL
  AND school_year = '2025/2026'
  AND cycle_code = 'college';
```

4. **Grade sheet applies `Trim` to section and semester.** `QueryGradeSheetAsync` (`108–152`). The useful index is `grades (school_year, cycle_code, section, student_code, subject, semester) WHERE deleted_at IS NULL` (`LookupChildEntityConfigurations.cs` 59–60). Compare the stored section without `TRIM`, or add a functional index only if the column cannot be normalized.

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT g.student_code, g.subject, g.subject_code, g.assessment, g.grade, g.absence
FROM grades g
WHERE g.deleted_at IS NULL
  AND g.school_year = '2025/2026'
  AND g.cycle_code = 'college'
  AND g.section = '1APIC-1'
  AND g.semester IN ('1', '1.0', 'S1', 's1');
```

5. **Grade save preloads every subject for the staged students, outside a lock.** `EfGradeStore.cs` `689–691`. Narrow the predicate to the staged `(subject_code, assessment, semester)` keys and use the partial unique index `ix_grades_identity_active` (baseline filter at 2317). Pair with DB-03.

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT id, student_code, subject_code, assessment, semester, grade, updated_at
FROM grades
WHERE deleted_at IS NULL
  AND school_year = '2025/2026'
  AND student_code = 'M10001'
  AND subject_code = 'MATH'
  AND assessment IS NOT NULL
  AND semester = '1';
```

6. **Delete-by-year materialises three tables.** `DeleteByYearAsync` (`384–399`). The exclusive year lock is taken first on PostgreSQL (`376–381`), which is the right order relative to the later shared lock. The read can still be a single `UPDATE … SET deleted_at` (the interceptor turns deletes into soft deletes, so a bulk `UPDATE` must stay on that path). Index: `absences (school_year, cycle_code)`, `absence_days (school_year, cycle_code, absence_date)` (`AbsenceDayEntityConfiguration.cs` 33).

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT id FROM absences
WHERE deleted_at IS NULL
  AND school_year = '2025/2026'
  AND cycle_code = 'college';
```

7. **Student roster for a whole cycle, unordered in the database beyond section and name.** `EfStudentRepository.ListByYearAsync` (`52–61`). The paged method at `37–48` is the shape to prefer. Index `(school_year, cycle_code, section)` supports the filter and the section ordering; the name sort is a separate sort under `C`.

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT id, code, full_name, section
FROM students
WHERE deleted_at IS NULL
  AND archived_at IS NULL
  AND school_year = '2025/2026'
  AND cycle_code = 'college'
ORDER BY section, full_name;
```

8. **Single absence upsert loads every month for that student and type.** `UpsertAsync` (`140–146`) canonicalises `month` in C# after the query. Put the canonical month in the SQL predicate so the partial unique index `(student_code, month, school_year, absence_type) WHERE deleted_at IS NULL` is an equality lookup (`AbsenceEntityConfiguration.cs` 33).

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT id, month, hours, days
FROM absences
WHERE deleted_at IS NULL
  AND student_code = 'M10001'
  AND school_year = '2025/2026'
  AND absence_type = 'unjustified'
  AND month = '10';
```

9. **Absence-day range for a section is a semi-join, which is the right shape.** `ListDaysInRangeAsync` (`657–684`) filters `school_year, cycle_code, absence_date` and then `student_code IN (students in section)`. Confirm the plan uses `absence_days (school_year, cycle_code, absence_date)` and `students (school_year, cycle_code, section)`. No new index until `EXPLAIN` shows a sequential scan on a synthetic year of daily rows.

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT d.id, d.student_code, d.absence_date, d.hours
FROM absence_days d
WHERE d.deleted_at IS NULL
  AND d.school_year = '2025/2026'
  AND d.cycle_code = 'college'
  AND d.absence_date BETWEEN DATE '2025-10-01' AND DATE '2025-10-31'
  AND d.student_code IN (
    SELECT s.code FROM students s
    WHERE s.deleted_at IS NULL
      AND s.school_year = d.school_year
      AND s.cycle_code = d.cycle_code
      AND s.section = '1APIC-1'
  )
ORDER BY d.absence_date, d.student_code;
```

10. **Distinct absence keys for an import.** `DistinctKeysByYearAsync` (`445–453`) scans the cycle. The covering index for this projection is the partial unique key leading with `student_code`, which does not lead with `school_year`. The existing `(school_year, cycle_code)` index is the one the planner should pick. Add a covering index only if `EXPLAIN` shows a heap fetch that dominates on a synthetic multi-year set.

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT DISTINCT student_code, month, absence_type
FROM absences
WHERE deleted_at IS NULL
  AND school_year = '2025/2026'
  AND cycle_code = 'college';
```

Index notes from the model, without `pg_stat_user_indexes` (that catalog was not queried):

- Foreign keys in the baseline `Up()` method use `ReferentialAction.Restrict`. A search for `ReferentialAction.Cascade` in that file found none. EF's foreign-key index convention is visible as `CreateIndex` calls alongside those keys (the file contains on the order of two hundred `CreateIndex` calls). This review did not prove every foreign key has a leading index; no counterexample turned up in the absence, grade, student, work-certificate, or login-attempt definitions.
- Redundant-looking student indexes are different leading columns: `(school_year, cycle_code, section)`, `(section, cycle_code, school_year)` for the section foreign key, and `(code, school_year)` partial unique. Keep them.
- `work_certificates (school_year, number, language)` is unique with no `deleted_at` predicate (DB-10).

## ADR revisit candidates

These are deferred by ADR-0003 on purpose. They are not defects in `0001_PostgreSqlBaseline`.

**`timestamptz` and `xmin`.** Academic instants that go through `UtcTextValueConverter` use `yyyy-MM-ddTHH:mm:ss.fffZ` (`UtcTextValueConverter.cs` 9–20), which is fixed width and lexicographically ordered under `LC_COLLATE = 'C'`. `ConfigureConventions` maps `DateTime` to that converter and column type `TEXT` (`Pencil2DbContext.cs` 95–100). A later migration, after cutover is stable, can:

1. Add nullable `timestamptz` sibling columns.
2. Backfill with `to_timestamp(text_col, 'YYYY-MM-DD"T"HH24:MI:SS.MS"Z"')` and a `CHECK` that the text still matches the sibling.
3. Dual-write from the converter.
4. Switch reads, then drop the text columns in a second migration so each step stays short.
5. Only after that, consider `xmin` as the EF concurrency token instead of `updated_at`. Doing both in the baseline would create two meanings of "updated" during cutover, which is the risk ADR-0003 refused.

Operational tables are a different writer. `DbConfigVersionService.FormatUtc` and the session store use `DateTimeOffset` round-trip format `"O"` (`DbConfigVersionService.cs` 106–107), which is also fixed width when the offset is `+00:00`. The migrator writes `CURRENT_TIMESTAMP::text` into `server_config_state.updated_at_utc` (`SqliteToPostgresMigrator.cs` 438–439). That value is not the `fffZ` form. The column is a version stamp beside a `bigint` version, not an academic range. Align it when the `timestamptz` migration happens.

`login_attempts.updated_at_ms` is `bigint` milliseconds (baseline 1211–1217). Leave it. It is not a text timestamp.

**Backup RPO.** `deploy/postgresql/README.md` section 6 already states daily `pg_dump` (up to 24 hours) versus `pgBackRest` or `wal-g` (minutes). DB-05 is "the daily dump is not scheduled and the restore check is weak". Moving to WAL archiving is an ADR revisit, and the archive must stay in Morocco (`af-casablanca-1` or the school LAN). `pg_dump` remains the right base backup for a schema of this size once it actually runs.

**PostgreSQL 18 features present in 19, checked against the release notes.** [PostgreSQL 18 release notes](https://www.postgresql.org/docs/18/release-18.html): btree skip scan, `uuidv7()`, virtual generated columns (now the default for generated columns), and `RETURNING` with `old` and `new`. [PostgreSQL 19 release notes](https://www.postgresql.org/docs/19/release-19.html): extended statistics on virtual generated columns, `INSERT … ON CONFLICT DO SELECT … RETURNING`, and `COPY FROM … ON_ERROR SET_NULL`.

Worth knowing, not worth a schema change before cutover:

- Skip scan can use a multicolumn btree when a predicate omits a leading column. It does not replace the missing SQL predicates in DB-07. Confirm with `EXPLAIN` on synthetic data before adding indexes.
- `uuidv7()` is a poor fit for the existing `integer` / `bigint` identity keys. Adopting it would rewrite every foreign key.
- Virtual generated columns could later hold a normalized section or name. They are not required for the `C` collation roster sort.
- `RETURNING old, new` could shrink the grade-import audit round-trip. That is a backend change (@gpt-sol), after DB-03.
- `COPY … ON_ERROR SET_NULL` is a possible import tool. The Massar path is EF and ClosedXML today, so this stays unused until an import redesign.

**Volume upgrade.** ADR-0003 and `deploy/postgresql/README.md` already separate `pencil2_pgdata` (17) from `pencil2_pg19_data` mounted at `/var/lib/postgresql`, with the 19 image storing data under `/var/lib/postgresql/19/docker`. Do not point a 19 container at a 17 data directory. Logical restore from `backup.sh` is the documented path.

**`school_years` as a real parent.** The lookup configuration still refuses a foreign key from academic `school_year` text columns. Revisit only when that table is the master the lookup matrix expected.

## Hypotheses (unverified)

- Same-session `pg_advisory_xact_lock` followed by `pg_advisory_xact_lock_shared` on the same bigint key might wait. `DeleteByYearAsync` takes the exclusive year lock and `SaveChangesAsync` then takes the shared year lock in that transaction (`EfAbsenceRepository.cs` 376–381, then `Pencil2DbContext.cs` 300–303). The 19 function documentation describes the conflict as another session holding the lock, and says session-level requests stack. It does not say what a second mode does inside the same transaction. This was not executed. DB-04's container job should include it, with a timeout, so a self-wait fails the test instead of hanging production.
- SQLite source timestamps copied by `SqliteToPostgresMigrator` are assumed to already be `yyyy-MM-ddTHH:mm:ss.fffZ`. A row in another shape would sort incorrectly under `C` and would throw in `UtcTextValueConverter.FromText`. No source database was inspected.
- `users.name` uses non-deterministic ICU collation `pencil2_nocase` (`und-u-ks-level2`, baseline annotation line 16 and column line 503) while the database collation is `C`. The two dry runs cited by ADR-0003 completed, so PostgreSQL 19 accepted the unique index. Pattern-matching and `ORDER BY name` can still differ from byte-order `C`. Not measured.
- `absence_days` is unique on `(student_code, absence_date, school_year) WHERE deleted_at IS NULL` (`AbsenceDayEntityConfiguration.cs` 30–32), so two absence types on the same date cannot both be stored. That matches a single day row. It was not checked against a product rule that would require two types on one date.
- Default `autovacuum` is enough at 13,463 rows. Hot updates of `absences` and `grades` during a national exam week were not measured. No `pg_stat` view was queried. Revisit `autovacuum_vacuum_scale_factor` only after synthetic `EXPLAIN` and a write-heavy staging run.
- `ALTER DEFAULT PRIVILEGES` in `01-create-app-role.sh` should grant DML on tables that `POSTGRES_USER` creates afterwards, including the EF baseline. Script order supports that. A cluster bootstrap was not run, so `pg_class.relacl` was not observed.
- `SchoolCalendar` starts as an empty snapshot until `RefreshAsync`. This review did not trace whether the server refuses writes or allows them while that cache is still empty. DB-01 stands either way once a refresh has populated an open year that a later close invalidates.

## Handoffs

- DB-01 -> @gpt-sol (teacher and orientation repository methods are synchronous ports on the server write path) and @astra (trace teacher update against a school-year close).
- DB-02 -> @gpt-sol (transaction boundary on the school-identity and school-file endpoints) and @hydrogen (conflict response is already Arabic on identity; school-file dispatch needs the same if the second writer loses).
- DB-03 -> @gpt-sol (grade save and the Arabic `409` contract) and @hydrogen (reload or merge when the token conflicts).
- DB-04 -> @astra (CI does not exercise the PostgreSQL behaviours the skeptic will be asked to trust).
- DB-06 -> @gpt-sol (mark and absence-hour rounding once the column type is chosen).
- DB-08 -> @gpt-sol (`ExecuteAsync` versus `ExecuteImmediateAsync`).
- DB-09 -> @neon (app-role `DELETE` on `audit_log`, and confirmation that migration credentials stay off the server process).
- DB-05 -> coordinator (backup timer and restore gate are cutover tasks, not an application patch).

## Quick wins

- DB-02. One transaction around the existing lock and the write. Effort S, severity P1.
- DB-05. Raise the default `MIN_TABLES`, require the `.sha256` manifest, and add the timer the runbook already describes. Effort S, severity P1. Does not require a schema change.
- DB-09. `REVOKE DELETE ON audit_log FROM` the app role, re-applied at the end of migration. Effort S, severity P2.
- DB-01, smallest safe slice: when `IsNpgsql()` and a snapshot accessor is installed, `SaveChanges` throws instead of writing. Effort S, severity P0, and it fails closed until the teacher repository moves to `SaveChangesAsync` (that move is M, so it is not listed here as the whole fix).
- DB-10. A one-line comment, or a partial index, once the number-reuse rule is confirmed. Effort S, severity P3.

## Limitations

- No connection to PostgreSQL, SQLite, or a real school database. No `EXPLAIN`, no `pg_stat_user_indexes`, no lock reproduction, no backup restore.
- The coordinator's warnings-as-errors build is recorded in `docs/reviews/2026-12-recon.md`. This review did not rebuild or retest.
- Foreign-key index coverage was sampled, not proven for all 61 tables.
- PostgreSQL behaviour that is not quoted from the 19 docs (same-session shared-after-exclusive, imported timestamp shapes, privilege ACLs after bootstrap) is under Hypotheses.
- Security of TLS, session tokens, and PII logging belongs to @neon. This report only touches the database role and the backup path.
