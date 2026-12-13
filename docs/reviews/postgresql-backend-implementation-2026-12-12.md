# PostgreSQL backend implementation and review

12 December 2026 · Local changes on top of `cc745556` · [Original plan](postgresql-backend-remediation-plan-2026-12-12.md)

The operator approved local migration and test work on the seven operational tables and the academic constraints. A corrected student code follows the same student's linked grades and attendance. Issued calculation snapshots stay frozen. No production connection or deployment was used. This record covers the work for this review in a checkout with other changes.

## Upgrade decision

**Require a successful preflight and a maintenance window.** Test with a protected restore at school scale before authorizing a release. The local database used synthetic rows. It cannot establish live data quality, DDL duration or available lock time.

1. Confirm PostgreSQL 19, UTF-8, C ordering and the migration owner's access to the existing database, public schema and temporary tables. Configure the connection outside source control in `PENCIL2_TARGET_POSTGRES_CS`. Preserve a tested backup and stop concurrent writers before the final checks.
2. Run `Pencil2.Migrator apply-schema --dry-run`. Confirm the expected prefix of EF history, required objects and pending IDs. This inspects metadata. Existing row conflicts require a separate [read-only preflight](../../deploy/postgresql/scripts/academic-integrity-preflight.sql) on a copy at 0002 or later. Stop on any nonzero count. Confirm the authoritative source with the school before repairing data. There is no automatic deduplication, deletion, owner inference or backfill.
3. After release approval run `Pencil2.Migrator apply-schema` and repeat the dry run. Verify six applied IDs through 0006, zero pending at this version, and all expected constraints. Use a dedicated migration owner. The schema command does not import data or clear sessions. Transfer flags are separate.
4. Rebuild and redeploy **Pencil2.Server** on [nibras.flashhub.net](https://nibras.flashhub.net/) before reopening writes. Smoke-test assignments, code correction, historical reprints, monthly and weekly attendance, rule publication and roster paging. Keep the desktop in PostgreSQL server mode.

## SQL and rollback

| Migration | Key operations | Exposure and rollback |
| --- | --- | --- |
| 0003 TeachingAssignmentUniqueness | Unique B-tree on teacher, data school year, cycle, level, section and subject with `NULLS NOT DISTINCT`. Inactive decisions retain the key. | Scans assignments and can block writes. Down removes the index. |
| 0004 AcademicIntegrityChecks | Unique school year where `status = 'active' AND deleted_at IS NULL`. Enforce nonblank subject and assessment when a subject code exists. Require finite nonnegative attendance amounts and justified or unjustified classification. | Validation scans existing rows. Down removes the checks and partial index. The publisher saves the predecessor within the same transaction before activating the replacement. |
| 0005 StudentRecordOwnership | Unique index on students `(id, school_year, cycle_code, code)`. Composite foreign keys from grades, absences and absence_days use `ON UPDATE CASCADE ON DELETE RESTRICT`. A trigger advances the grade edit stamp on a cascaded change. | Validates three tables and locks the parent too. Unresolved null IDs stay unlinked. The cascade covers the composite key, so continue using the existing student workflow for code-only corrections. Down removes the trigger, function, three keys and supporting index. Already corrected codes remain corrected. |
| 0006 ServerOperationalSchema | Create missing operational tables and indexes, then check existing column types, nullability, defaults, primary keys and index shapes against the bootstrap definitions. | Existing rows and grants survive adoption. Incompatibility stops the migration. Down deliberately keeps the tables and indexes as they may predate EF. |

For failed upgrades keep writers stopped. Check history and actual objects before retry. An earlier migration can have committed even when a later one fails. Resolve the specific conflict, repeat preflight and rerun the command. For a version rollback review a generated down script and reconcile intervening writes before using it. Application rollback by itself leaves constraints in force. A restore needs separate approval.

## Review evidence

- Three Muse Ember and three Grok assignments covered lock ownership, migration fixtures, the CLI, suggestions and the two query paths. Integration review added live PostgreSQL coverage and corrected sequence inspection, bootstrap compatibility, SQL-created object checks, extreme page offsets and query materialization.
- Provisioned a disposable loopback PostgreSQL 19.0 instance with UTF-8 and C locale. A blank CLI dry run listed six pending IDs. Apply created the schema. Repeat applied zero changes. The generated 0006 to 0002 downgrade and upgrade preserved the existing configuration sentinel. The read-only preflight returned eight zero counts on the clean fixture. A duplicate assignment and incompatible operational schema each stopped expansion and were retried after fixture repair.
- The populated upgrade checks grade undo links, identity sequences and subsequent inserts. Other tests cover stale grade edits after code correction, unchanged issuance JSON and hash, concurrent suggestions, annual publication, scoped attendance and mixed normalized-name paging.
- Measured equivalent SQL with `EXPLAIN (ANALYZE, BUFFERS)` on synthetic rows. The weekly query returned 40 marks in 0.981 ms for 50 sections with 40 students and ten monthly rows per student. Roster page two with 40 rows, active status and a literal substring took 4.132 ms on 2,000 students and 20.444 ms on 20,000. Counts took 3.215 and 26.796 ms respectively. Both pages used a 42 kB top-N sort. These single local statement measurements exclude HTTP, EF and network costs.
- For missing normalized names the store streams IDs and full names in scope, retains matching IDs and pages the combined matches in SQL. A large unstamped roster still has a linear fallback cost. No text index or blanket foreign-key indexing was added. The separate roster search endpoint remains outside this list optimization.
- The migration gate checks presence, validity and selected properties. It is not a full comparison of every definition. New SQL-only migrations need explicit catalog expectations. Legacy operational bootstrap paths remain compatible. The production restore drill, lock measurements, usage evidence for optional indexes and release acceptance are outstanding.

## Commands and results

Commands below use the repository root. The test processes used `PENCIL2_REQUIRE_POSTGRES_TESTS=1` and local fixture connections. The Migrator suite alone also used `PENCIL2_TEST_POSTGRES_DISPOSABLE=1` with a dedicated disposable database provisioned by the CLI. This permits the transfer test to truncate its target. Never enable it for school data. Infrastructure and Migrator had separate temporary artifact paths. Builds and tests used `-m:2 -p:NuGetAudit=false`.

| Command | Final result |
| --- | --- |
| `dotnet build dotnet/src/Pencil2.Infrastructure.PostgreSql` | 0 warnings, 0 errors |
| `dotnet build dotnet/src/Pencil2.Migrator` | 0 warnings, 0 errors |
| `dotnet build dotnet/src/Pencil2.Server` | 0 warnings, 0 errors |
| `dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj` | Canonical desktop output, 0 warnings, 0 errors |
| `dotnet test dotnet/tests/Pencil2.Application.Tests` | 2,718 passed |
| `dotnet test dotnet/tests/Pencil2.Server.Tests` | 150 passed |
| `dotnet test dotnet/tests/Pencil2.Migrator.Tests` | 46 passed |
| `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests --filter "$infra"` | 264 passed |
| `dotnet test dotnet/tests/Pencil2.App.Tests --filter "$app"` | 67 passed |

All listed final runs had zero failures and zero skips. The Infrastructure and desktop runs are targeted. A previous attempt at the full Infrastructure suite was stopped. No Domain source changed. Earlier test failures exposed an overflowing page offset, a stale sequence query, a locked SQLite test fixture, an unprovisioned transfer target and an incorrect exception expectation. The final tests include all those cases.

```powershell
$infra = 'FullyQualifiedName~Postgres|FullyQualifiedName~PostgreSql|FullyQualifiedName~WeeklyLegacyAbsenceRepositoryTests|FullyQualifiedName~AbsenceServiceAtomicityTests|FullyQualifiedName~ModelMigrationParityTests|FullyQualifiedName~RosterListPageStoreTests|FullyQualifiedName~AssignmentSuggestionBatchTests|FullyQualifiedName~RuleRevision|FullyQualifiedName~StudentListPage|FullyQualifiedName~AbsencePersistenceTests|FullyQualifiedName~AbsenceAnalyticsRepositoryTests|FullyQualifiedName~StageRules'
$app = 'FullyQualifiedName~TeacherDetailEditTests|FullyQualifiedName~TeacherRelationshipCorrectionUiTests|FullyQualifiedName~TeachersViewModelListTests'
$pg = 'dotnet/src/Pencil2.Infrastructure.PostgreSql'
$from = '20261209214628_0002_GradeRecordConcurrencyToken'
$to = '20261212003639_0006_ServerOperationalSchema'
dotnet ef migrations has-pending-model-changes --project $pg --no-build
dotnet ef migrations script --project $pg --no-build -o "$env:TEMP/blank.sql"
dotnet ef migrations script $from $to --project $pg --no-build -o "$env:TEMP/upgrade.sql"
dotnet ef migrations script $to $from --project $pg --no-build -o "$env:TEMP/down.sql"
```

EF reported no pending model changes. The CLI was 10.0.12 and warned that the runtime was 10.0.15. Regenerating the incremental script produced an identical hash. The deliberately inconsistent 0002 fixture returned one match per preflight check before and after the CLI refused migration 0003 with SQLSTATE 23505. The report correctly retained two applied IDs and four pending IDs.

## Changed files

The entries below describe this task's changes. Other edits in the shared checkout are outside this inventory.

| File | Purpose |
| --- | --- |
| [docs/reviews/postgresql-backend-remediation-plan-2026-12-12.md](../../docs/reviews/postgresql-backend-remediation-plan-2026-12-12.md) | Detailed remediation order, acceptance criteria and release checklist. |
| [docs/reviews/postgresql-backend-implementation-2026-12-12.md](../../docs/reviews/postgresql-backend-implementation-2026-12-12.md) | Implementation decisions, verification and file inventory. |
| [deploy/postgresql/phase4-readiness.md](../../deploy/postgresql/phase4-readiness.md) | Document upgrade modes and the independent staging helper. |
| [deploy/postgresql/scripts/academic-integrity-preflight.sql](../../deploy/postgresql/scripts/academic-integrity-preflight.sql) | Count eight classes of existing data conflicts without returning individual records. |
| [dotnet/src/Pencil2.Application/Absences/AbsenceService.cs](../../dotnet/src/Pencil2.Application/Absences/AbsenceService.cs) | Guard and order monthly locks before stored totals are read. |
| [dotnet/src/Pencil2.Application/Absences/IAbsenceRepository.cs](../../dotnet/src/Pencil2.Application/Absences/IAbsenceRepository.cs) | Expose a narrow weekly mark projection and compatibility fallback. |
| [dotnet/src/Pencil2.Application/Students/StudentListPage.cs](../../dotnet/src/Pencil2.Application/Students/StudentListPage.cs) | Carry roster filters and share the fallback matching rule. |
| [dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs](../../dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs) | Validate scope and stamp a manager suggestion batch. |
| [dotnet/src/Pencil2.Application/Teachers/TeachingAssignmentIdentity.cs](../../dotnet/src/Pencil2.Application/Teachers/TeachingAssignmentIdentity.cs) | Deduplicate exact nullable identities and define the lookup batch size. |
| [dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs) | Enable the additional configurations only for PostgreSQL. |
| [dotnet/src/Pencil2.Infrastructure/Data/PostgreSqlIntegrityConfigurations.cs](../../dotnet/src/Pencil2.Infrastructure/Data/PostgreSqlIntegrityConfigurations.cs) | Map the PostgreSQL indexes and checks. |
| [dotnet/src/Pencil2.Infrastructure/Data/PostgresAdvisoryLocks.cs](../../dotnet/src/Pencil2.Infrastructure/Data/PostgresAdvisoryLocks.cs) | Add a school-year lock for rule publication. |
| [dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs) | Serialize revision allocation and retire the predecessor atomically. |
| [dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs) | Batch month locks and restrict weekly mark reads in SQL. |
| [dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentReviewRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentReviewRepository.cs) | Move suggestion writes out of the per-row path. |
| [dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentReviewRepository.Suggestions.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentReviewRepository.Suggestions.cs) | Batch scope and key lookups and handle unique races inside savepoints. |
| [dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentListPageStore.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentListPageStore.cs) | Count and page filtered rows with safe offsets and a narrow legacy-name lookup. |
| [dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentListPageStore.Search.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentListPageStore.Search.cs) | Use parameterized literal patterns with PostgreSQL Unicode case matching. |
| [dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003323_0003_TeachingAssignmentUniqueness.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003323_0003_TeachingAssignmentUniqueness.cs) | Enforce exact six-part identity including nulls. |
| [dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003323_0003_TeachingAssignmentUniqueness.Designer.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003323_0003_TeachingAssignmentUniqueness.Designer.cs) | Generated EF target model for 0003. |
| [dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003411_0004_AcademicIntegrityChecks.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003411_0004_AcademicIntegrityChecks.cs) | Validate grade and attendance values and active annual revisions. |
| [dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003411_0004_AcademicIntegrityChecks.Designer.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003411_0004_AcademicIntegrityChecks.Designer.cs) | Generated EF target model for 0004. |
| [dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003545_0005_StudentRecordOwnership.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003545_0005_StudentRecordOwnership.cs) | Enforce annual student ownership and propagate code corrections. |
| [dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003545_0005_StudentRecordOwnership.Designer.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003545_0005_StudentRecordOwnership.Designer.cs) | Generated EF target model for 0005. |
| [dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003639_0006_ServerOperationalSchema.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003639_0006_ServerOperationalSchema.cs) | Adopt or create seven operational tables and three indexes. |
| [dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003639_0006_ServerOperationalSchema.Designer.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212003639_0006_ServerOperationalSchema.Designer.cs) | Generated EF target model for 0006. |
| [dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/Pencil2DbContextModelSnapshot.cs](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/Pencil2DbContextModelSnapshot.cs) | Generated PostgreSQL model snapshot after scaffolding. |
| [dotnet/src/Pencil2.Migrator/ApplySchemaArguments.cs](../../dotnet/src/Pencil2.Migrator/ApplySchemaArguments.cs) | Parse schema-only flags and reject transfer options. |
| [dotnet/src/Pencil2.Migrator/MigrationModels.cs](../../dotnet/src/Pencil2.Migrator/MigrationModels.cs) | Return aggregate schema status and migration IDs. |
| [dotnet/src/Pencil2.Migrator/Pencil2.Migrator.csproj](../../dotnet/src/Pencil2.Migrator/Pencil2.Migrator.csproj) | Expose internal migration helpers to the test assembly. |
| [dotnet/src/Pencil2.Migrator/PostgresSchemaApplicator.cs](../../dotnet/src/Pencil2.Migrator/PostgresSchemaApplicator.cs) | Compare applied history, run pending migrations and verify the catalog. |
| [dotnet/src/Pencil2.Migrator/Program.cs](../../dotnet/src/Pencil2.Migrator/Program.cs) | Dispatch apply-schema and emit its result. |
| [dotnet/src/Pencil2.Migrator/SchemaCatalog.cs](../../dotnet/src/Pencil2.Migrator/SchemaCatalog.cs) | Read migration operations and PostgreSQL metadata. |
| [dotnet/src/Pencil2.Migrator/SchemaHistoryGate.cs](../../dotnet/src/Pencil2.Migrator/SchemaHistoryGate.cs) | Refuse incompatible histories and unknown pre-existing tables. |
| [dotnet/src/Pencil2.Migrator/SqlMigrationCatalog.cs](../../dotnet/src/Pencil2.Migrator/SqlMigrationCatalog.cs) | Declare the expected objects created by SQL in 0005 and 0006. |
| [dotnet/src/Pencil2.Migrator/SqliteToPostgresMigrator.cs](../../dotnet/src/Pencil2.Migrator/SqliteToPostgresMigrator.cs) | Apply requested migrations even if every transfer table exists. |
| [dotnet/src/Pencil2.Server/Endpoints/RosterEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/RosterEndpoints.cs) | Route filtered lists to the page store. |
| [dotnet/src/Pencil2.Server/Endpoints/StaffAttendanceAndTeachersEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/StaffAttendanceAndTeachersEndpoints.cs) | Use the guarded suggestion batch. |
| [dotnet/src/Pencil2.Server/Endpoints/WeeklyAbsenceEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/WeeklyAbsenceEndpoints.cs) | Read just the week of legacy marks. |
| [dotnet/src/Pencil2.App/Services/Pilot/PilotStaffAttendanceAndTeachersAdapters.cs](../../dotnet/src/Pencil2.App/Services/Pilot/PilotStaffAttendanceAndTeachersAdapters.cs) | Keep direct affiliation checks server-side and send batches via HTTP. |
| [dotnet/tests/Pencil2.Application.Tests/Absences/AbsenceServiceMonthLockTests.cs](../../dotnet/tests/Pencil2.Application.Tests/Absences/AbsenceServiceMonthLockTests.cs) | Exercise guards, ordering, retry and cancellation. |
| [dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesCommitterTests.cs](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesCommitterTests.cs) | Verify reentrant service locks after the importer locks. |
| [dotnet/tests/Pencil2.Application.Tests/Teachers/AssignmentReviewServiceTests.cs](../../dotnet/tests/Pencil2.Application.Tests/Teachers/AssignmentReviewServiceTests.cs) | Cover batch validation, stamping, deduplication and historical-year refusal. |
| [dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj](../../dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj) | Make the real migrations assembly available. |
| [dotnet/tests/Pencil2.Infrastructure.Tests/PostgreSql/PostgresTestEnvironment.cs](../../dotnet/tests/Pencil2.Infrastructure.Tests/PostgreSql/PostgresTestEnvironment.cs) | Provision independent databases at a selected migration. |
| [dotnet/tests/Pencil2.Infrastructure.Tests/PostgreSql/PostgresMigrationTests.cs](../../dotnet/tests/Pencil2.Infrastructure.Tests/PostgreSql/PostgresMigrationTests.cs) | Exercise upgrades, retries, catalog checks, concurrent writes and query parity. |
| [dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/AssignmentSuggestionBatchTests.cs](../../dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/AssignmentSuggestionBatchTests.cs) | Measure batched reads and test unique conflicts and decision retention. |
| [dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/WeeklyLegacyAbsenceRepositoryTests.cs](../../dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/WeeklyLegacyAbsenceRepositoryTests.cs) | Test owner fallback, section scope and week boundaries. |
| [dotnet/tests/Pencil2.Infrastructure.Tests/Students/RosterListPageStoreTests.cs](../../dotnet/tests/Pencil2.Infrastructure.Tests/Students/RosterListPageStoreTests.cs) | Compare pages with the original predicate and check SQL limits. |
| [dotnet/tests/Pencil2.Migrator.Tests/PostgresSchemaUpgradeTests.cs](../../dotnet/tests/Pencil2.Migrator.Tests/PostgresSchemaUpgradeTests.cs) | Exercise real schema application, refusal, drift, retry and transfer. |
| [dotnet/tests/Pencil2.Migrator.Tests/SchemaUpgradeGateTests.cs](../../dotnet/tests/Pencil2.Migrator.Tests/SchemaUpgradeGateTests.cs) | Test CLI options, operation discovery and history decisions. |
| [dotnet/tests/Pencil2.Server.Tests/Phase2PostgreSqlAcceptanceTests.cs](../../dotnet/tests/Pencil2.Server.Tests/Phase2PostgreSqlAcceptanceTests.cs) | Run server acceptance against migrations. |
| [dotnet/tests/Pencil2.Server.Tests/RosterListPagingTests.cs](../../dotnet/tests/Pencil2.Server.Tests/RosterListPagingTests.cs) | Verify paged HTTP responses, filtering and choices. |
| [dotnet/tests/Pencil2.Server.Tests/TeacherAssignmentScopeAuthorizationTests.cs](../../dotnet/tests/Pencil2.Server.Tests/TeacherAssignmentScopeAuthorizationTests.cs) | Verify batch authorization and destination scope. |
| [dotnet/tests/Pencil2.App.Tests/Teachers/TeacherDetailEditTests.cs](../../dotnet/tests/Pencil2.App.Tests/Teachers/TeacherDetailEditTests.cs) | Update the teacher edit repository double for scope lookup. |
| [dotnet/tests/Pencil2.App.Tests/Teachers/TeacherRelationshipCorrectionUiTests.cs](../../dotnet/tests/Pencil2.App.Tests/Teachers/TeacherRelationshipCorrectionUiTests.cs) | Update the correction repository double for scope lookup. |
| [dotnet/tests/Pencil2.App.Tests/Teachers/TeachersViewModelListTests.cs](../../dotnet/tests/Pencil2.App.Tests/Teachers/TeachersViewModelListTests.cs) | Update the list repository double for scope lookup. |
