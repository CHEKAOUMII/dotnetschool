# Implementation handoff · Pencil2 user management

## Assignment for the implementing agent

Implement tickets 01–05 in the existing Pencil2 workspace, including migrations, server, WPF and verification. Prepare evidence for ticket 06. Leave production deployment, data changes and release approval to the operator. Work through the stages below without stopping at a design proposal. If a gate cannot run, complete independent work and report the precise gap.

| Read first | Purpose |
|---|---|
| [ADR 0004](../../docs/adr/0004-four-school-roles.md) and [spec](spec.md) | Approved behavior and account mapping |
| [Expected permissions](expected-permissions.json) | Fixed page and capability sets for independent tests |
| [01](issues/01-role-catalog-and-matrix.md) · [02](issues/02-data-migration.md) · [03](issues/03-server-and-contracts.md) · [04](issues/04-desktop-user-management.md) · [05](issues/05-test-suite.md) | Implementation and acceptance criteria |
| [06](issues/06-deploy.md) | Human-operated rollout and recovery |

The role, account and migration decisions are settled. The proposed API shapes, field names and implementation sequence below can follow equivalent project conventions if all acceptance criteria hold. The earlier design review predates this decision. Do not reintroduce cycle assignments or an additional staff administrator.

## 0. Verify the workspace before editing

Use Windows PowerShell from `D:\Projects\dotnetschool` or the equivalent workspace root. Follow `AGENTS.md`. Read `docs/agents/domain.md`, `GLOSSARY.md`, ADR 0003 and ADR 0004 before code exploration. Read `docs/agents/issue-tracker.md` before using the local tracker. Preserve unrelated edits. Do not reset, clean, stash or stage the entire tree.

**Important checkout dependency.** The source reviewed on 2026-12-12 was a dirty working tree based on `cc74555667480d27fdd36683ebdcfa1a15fd8296`. PostgreSQL migrations 0003–0006, migrator files and these planning documents were untracked. A separate checkout of that commit alone is incomplete. The handoff archive contains planning material only. Verify the actual working files before generating migrations. If prerequisites are missing, obtain the matching source changes before doing schema work. Never regenerate or renumber someone else's migrations to bridge a missing checkout.

```powershell
git rev-parse HEAD
git status --short --untracked-files=all
Get-ChildItem dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations -Name
Get-ChildItem dotnet/src/Pencil2.Migrator -Name
Set-Location dotnet
dotnet --version
dotnet restore Pencil2.sln
dotnet build Pencil2.sln -c Release --no-restore
dotnet test Pencil2.sln -c Release --no-build --logger "trx;LogFileName=roles-before.trx"
```

Check for `20261212003639_0006_ServerOperationalSchema.cs`, its designer, the updated snapshot, `SchemaCatalog.cs`, `SqlMigrationCatalog.cs` and `PostgresSchemaApplicator.cs`. Review current edits in these files and in `AppComposition.cs`, `AppHostFactory.cs`, resources and pilot adapters. Record the starting failures and test skips. Use only isolated test connection settings for any test run. Run later commands from `dotnet` unless indicated otherwise.

Use the .NET 10 SDK selected by `global.json`. Keep `ServerPilot.Enabled = true`. SQLite is limited to automated tests. Never connect test code to production or copy real school data into staging. Keep credentials out of reports. Avoid additional frozen desktop builds. The canonical Debug build must be refreshed after desktop changes.

## 1. Freeze permissions, then change the shared policy

Create characterization tests before removing old names. All paths below start at `dotnet/src` unless prefixed with `tests/`. Keep each change buildable by updating direct callers and fixtures as signatures change. Complete the final integration pass in step 5.

| Role and label | Pages | Fixed actions | Required behavior |
|---|---:|---:|---|
| `directeur` · مدير المؤسسة | 59 | 22 | All catalog entries. Sole holder of `UserAdmin`. |
| `censeur` · الناظر | 47 | 17 | Former supervisor. Can approve class council decisions and orientation. |
| `surveillant` · الحارس العام | 47 | 15 | Former external guardian. Can review councils, no approval. |
| `specialiste` · المختص | 16 | 5 | Home, تدبير التلاميذ and تدبير الغياب including student access codes and parent letters. |

These are counts for the reviewed catalog including the new `AbsenceLettersWrite`. Compare sets, not just counts. Censeur has `timetable-redistribution` while Surveillant has `settings-school`. Neither gets `SchoolSettingsWrite`. Page permissions and server-supported pages are distinct. A client displays only supported, permitted pages. Keep test expectations independent from the production matrix. Copy the JSON into an appropriate test fixture or use equivalent literal sets. Do not load files from `.scratch` at runtime or regenerate expected results from the new implementation.

1. In `Pencil2.Application/Auth` change `Roles.cs`, `RoleCapabilities.cs`, `Capability.cs`, `CycleAccess.cs` and `PageAccess.cs`. Reconcile `AccessPolicy`, `SettingsMin/UserAdmin.cs` and `WellKnownRoles`. Keep one authoritative matrix. Reject unknown, blank, retired and internal role values at account boundaries. Check both sign-in paths and live identity refresh. Remove old runtime aliases. Preserve historical evidence, migration inputs and negative tests. Add the four domain terms to the root glossary.
2. Replace the old cycle-assignment checks and DTO fields. All four roles can select every supported education cycle without rows. Keep the chosen cycle and session school year on requests, academic guards, closed-year restrictions and confirmed corrections. Never use missing assignments to authorize an invalid role.
3. Add `AbsenceLettersWrite` to the fixed capability catalog and all roles retaining parent letters. Use it in `Pencil2.Application/Absences/CorrespondenceService.cs`, `Pencil2.Server/Endpoints/CorrespondenceEndpoints.cs` including operation metadata, `DailyAbsencesEndpoints.cs` capability decoding and `Pencil2.App/Correspondence/CorrespondenceViewModel.cs`. Cover single, batch and print-status actions. Keep `Students/SchoolFileCorrespondence.cs`, `SchoolFileEndpoints.cs` and `PilotSchoolFileWorkflows.cs` on `CorrespondenceWrite`. Verify Spécialiste cannot use school-file endpoints.
4. Remove legacy grants and denials from `ServerPageAccessGuard.cs`, `ClassCouncilOverviewEndpoints.cs`, `CalendarAndSettingsEndpoints.cs` bootstrap, `Pencil2.App/Navigation/Navigation.cs`, `Services/Pilot/PilotAccessAndIdentityAdapters.cs` and any cached access lists. Search for `PageRoleAccess`, `GetPageRolesAsync`, `UserCycleAccess`, bypass checks and role comparisons. Neither historical table controls live access. Preserve unrelated meanings of names such as teacher records, admin routes and user names.

**Exit check** · Compare every role against every catalog page and fixed action, including denied combinations. Exercise direct server calls with deliberately conflicting legacy rows. Verify Censeur and Surveillant before removing old matrix fixtures.

## 2. Migrate identities safely

Work in `Pencil2.Domain/Identity/IdentityRecords.cs`, `Pencil2.Infrastructure/Data/IdentityEntityConfigurations.cs`, `Repositories/EfIdentityStores.cs` and both migration assemblies.

| Legacy input | Stored role | State after upgrade |
|---|---|---|
| `admin`, `principal`, `director`, `staff` | `directeur` | Preserve disabled flag. Flag all gains of administrative authority for preflight review. |
| `supervisor` | `censeur` | Preserve |
| `external-guardian`, `internal-guardian` | `surveillant` | Preserve. Report expanded rights for internal guardians. |
| `educational-specialist`, `social-specialist` | `specialiste` | Preserve |
| `teacher`, `admin-assistant`, `viewer` | `specialiste` | Force disabled. The placeholder never authorizes automatic reactivation. |

1. Keep `users.name` as username. Add full name, initially backfilled from the username, and an account revision for optimistic concurrency. Full names need no unique index. Email stays nullable. Trim identifiers, convert blank email to null, preserve existing login semantics and reserve names and emails across all accounts, including disabled accounts. Never trim passwords. Reject missing roles at creation. Add a four-value stored-role check after rewriting data.
2. Provide a read-only account preflight reporting aggregate counts for every mapping, unknown values, sign-in collisions across both identifiers, affected overrides and cycles, and active Directeurs after mapping. Include existing case and whitespace variants in tests. Preserve known legacy alias handling during migration only. Block ambiguous identifiers, unknown roles and populated upgrades with zero active Directeurs. Distinguish a genuinely empty users table from a populated all-disabled table. An empty schema must migrate before trusted seeding. Do not provide a public first-user endpoint or default password.
3. Add `0007_FourSchoolRoles` after 0006 if that is still the head. Use the actual next number if subsequent migrations landed. Generate the matching SQLite test migration with its own next sequence. Inspect the generated SQL, designer files and both model snapshots. Order nullable additions, preflight, backfill, role rewrite, constraints and session invalidation safely within the migration. Preserve IDs, hashes, password-change flags and history. Keep `page_role_access` and `user_cycle_access` inert. Leave stage-rule packages unchanged.
4. Register the specific new SQL operations and constraints in `Pencil2.Migrator/SchemaCatalog.cs` and `SqlMigrationCatalog.cs`. Keep the unsupported-operation rejection for unrelated SQL. Verify the actual `apply-schema` command as well as EF. Its schema dry run alone does not validate user data. Ensure the operator has a separate documented way to run the account preflight. Check legacy import and copy paths for assumptions about required columns and role defaults. Never let a post-migration import reintroduce retired roles.
5. Invalidate old sessions in the PostgreSQL upgrade using the existing session generation rules. Avoid depending on server-only operational tables in the SQLite test migration. Document recovery via verified backup because merged rows cannot be split reliably.

**Exit check** · Test a fresh database and a seeded 0006 upgrade separately. Include every mapping, disabled variants, a failed preflight and repeated schema application. Compare retained data and verify that old sessions fail. A rejected upgrade must leave the prior schema history and users intact.

## 3. Implement the server and contracts

### Suggested request and response changes

Update `Pencil2.Application/SettingsMin/UserAdmin.cs`, `Pencil2.Contracts/AdminAndCalendarContracts.cs`, `Client/Pencil2HttpPilotClient.cs` and `Pencil2.Server/Endpoints/CalendarAndSettingsEndpoints.cs` together. Update interfaces, DI and test doubles. Maintain the current `/api/v1/admin/users` base path. Require Directeur on every route, including reads and cached responses.

| Method and suffix | Input and behavior |
|---|---|
| GET collection | Return stable ID, username, full name, nullable email, role, disabled flag, must-change flag, last login and revision. |
| POST collection | Require full name, username, role and temporary password. Accept optional email. Return the created ID. |
| PUT `/{id}/profile` | Update full name, username and optional email using the expected revision. Keep ID, role, password and state unchanged. |
| PUT `/{id}/role` | Require a canonical role and expected revision. Guard the last Directeur. Revoke target sessions. |
| PUT `/{id}/disabled` | Require expected revision. On enable require an explicitly chosen role in the same request. Reject legacy boolean-only enable. On disable reject self-disablement, guard the last Directeur and revoke sessions. |
| POST `/{id}/reset-password` | Require new temporary password and expected revision. Set must-change and revoke sessions. |
| POST `/{id}/revoke-sessions` | Reuse the existing route. Add typed-client support, audit and safe retries. |
| GET `/{id}/history` | Return bounded, paged, redacted changes for that account only, newest first. |
| PUT `/{id}/cycles` | Remove this operation from server, typed client, UI and tests of successful writes. Verify no mutation. |

Return the four role slugs and Arabic labels from settings bootstrap. Keep supported pages separate from allowed pages. Use existing validation conventions with stable error codes. Distinguish unauthenticated, forbidden, missing target, invalid input and stale revision. A stale save returns a conflict and never overwrites newer data. Do not expose password hashes, raw snapshots or session material in responses or logs.

### Transaction and session boundaries

1. Use the application service for validation and `EfUserAdminStore` for persistence. Check `EfUnitOfWork.cs`, `AmbientDbScope.cs` and `PostgresAdvisoryLocks.cs` first. Take a common transaction-level lock for operations affecting the active Directeur count. Re-read actor and target and count active Directeurs within the protected transaction. Serialize identifier uniqueness checks using a consistent lock order or a database-enforced shared identifier registry. Account for serializable snapshot semantics and whole-transaction retries. A process-local semaphore cannot coordinate two hosts.
2. Check the expected revision on write and advance it for account edits. Treat sign-in timestamps separately so an ordinary login does not inadvertently overwrite a pending role change. Detect same-field and cross-field collisions between different users, including parallel create/edit requests. Never select the first of multiple ambiguous matches.
3. Current `DbOpaqueSessionStore.RevokeAllForUserAsync` opens its own `ServerOperationalDbContext` and transaction. Make revocation participate in the account transaction through a shared connection and transaction or equivalent enlisted operation. Preserve generation invalidation and session removal. Test rollback and a concurrent login against reset or disablement. Do not rely on calling the existing method after the account commits.
4. Check `Reliability/IdempotencyEndpointFilter.cs` and the desktop operation runner. Existing user commands use `AfterHandler`. Select the appropriate atomic mode and verify that business changes, audit and retry outcomes are consistent. Require a stable operation ID for an identical retry. Never record raw request credentials or echo them in replay bodies. Avoid duplicate users, audit events and resets. Invalidate cached configuration only for committed changes.
5. Reuse `Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs` and `AuditReader.cs`. Filter history by account entity type and target ID, distinct from actor ID. Project only permitted fields. Check existing password and status events before adding new ones. Add an explicit session-revocation event for the sign-out action.
6. In `Auth/LoginService.cs`, `Endpoints/AuthEndpoints.cs` and `Security/ServerContextMiddleware.cs` enforce canonical roles, enabled state and eligible cycles. Persist `MustChangePassword = true` on create and reset. Maintain the existing challenge flow without a normal session or last-login stamp before success. Return one usable session on completion. Reject outdated desktop builds using `Server:MinClientVersion` and `X-App-Version`. Coordinate with `Directory.Build.props` and `ServerPilotOptions.ResolveClientAppVersion`, which reads the first three assembly version components. Check typed-client version fallbacks as well.

**Exit check** · Exercise every endpoint as each role. Verify denial even if a page override grants access. Use two independent server hosts against one disposable database. Simulate racing demotions, duplicate identifiers, stale edits, failed session revocation and operation replay. Assert final persisted state and history.

## 4. Implement the Arabic WPF workflow

Use `Pencil2.App/Settings/UsersAdminViewModel.cs`, `Settings/Views/UsersAdminView.xaml` and its code-behind. Wire `Services/Pilot/PilotUserAdminDirectory.cs`, `PilotSessionState.cs`, `Services/PilotIdempotentOperationRunner.cs`, `Startup/LoginViewModel.cs`, navigation and localization resources. Keep all daily account work on the server.

1. Show **إدارة المستخدمين** to Directeur only. Provide a searchable directory by full name, username and email. Show Arabic role label, status, temporary-password flag and last login. Bind selection by stable ID. Disable actions without a valid selection or while a save is in progress.
2. Require الاسم الكامل, اسم المستخدم, الدور and كلمة المرور المؤقتة. Mark البريد الإلكتروني optional. Start with no role selected. Remove old default roles, assignment controls and hidden assignment payloads. Clear password controls after submission and cancellation. Do not persist credentials in remembered settings.
3. Provide visible actions for إضافة مستخدم, تعديل المعلومات, تغيير الدور, إعادة تعيين كلمة المرور, تعطيل الحساب, تفعيل الحساب, إنهاء جميع الجلسات and سجل العمليات. Name the selected user in confirmations. Require explicit role choice for reactivation. Refresh after success, keep selection when possible, and show a reload prompt on stale edits. On self-revocation clear the session and return to sign-in.
4. Refactor the pilot password-change path to pass the returned `LoginResponse` into the normal session initialization logic. Today `ChangePilotPasswordAsync` parses the response and `LoginViewModel` then signs in again. Share the existing host validation, session setup, bootstrap and error handling. Remove the second login request.
5. Verify direct navigation, page actions, session expiry, switching accounts and supported cycle selection. Reset cached grants when identity changes. Show an Arabic update message for incompatible versions. Rebuild the canonical desktop after changes.

**WPF smoke test** · Use a synthetic PostgreSQL-backed test host and a test-only configuration that leaves production settings intact. Submit the actual form as Directeur with no email. Reload, sign in as the new Spécialiste and change the password. Check one resulting session. Exercise student edits and a parent letter, including batch and print status. Check that school-file correspondence, grades and user administration are unavailable. Return as Directeur, exercise all account actions, inspect redacted history and verify old sessions are rejected. Test cancellation, invalid input, conflict refresh and explicit reactivation. Capture outcomes without credentials or personal data.

## 5. Verify and report

Use existing suites as starting points. Add focused tests beside each behavior. Preserve negative cases and historical fixtures. Avoid blanket string replacement or deleting a failing authorization assertion.

| Project under `tests/` | Starting points |
|---|---|
| `Pencil2.Application.Tests` | `CapabilityMatrixTests`, `PageVisibilityParityTests`, `CycleAccessTests`, `LoginServiceTests`, `UserAdminGuardTests`, `UserAdminPasswordResetTests`, `CorrespondenceServiceClosedYearTests`, `PermissionsParityTests` |
| `Pencil2.Infrastructure.Tests` | `IdentityAuditTests`, `AuditReaderTests`, `PostgresMigrationTests`, `PostgresLiveIntegrationTests` |
| `Pencil2.Migrator.Tests` | `SchemaUpgradeGateTests` and `PostgresSchemaUpgradeTests` |
| `Pencil2.Server.Tests` | `AuthAndSessionIsolationTests`, `AuthDefenseTests`, `CorrespondenceReadSliceTests` and `Phase2PostgreSqlAcceptanceTests` |
| `Pencil2.App.Tests` | `LoginViewModelTests`, `ServerPilotIntegrationTests` and new users-page tests covering the real command bindings |

### Commands from the dotnet directory

Use an isolated disposable PostgreSQL 19 instance provisioned for synthetic tests. The infrastructure and migrator fixtures read `PENCIL2_TEST_POSTGRES_CS`. The server acceptance fixture reads `PENCIL2_TEST_POSTGRES19_CS`. Set both privately to test maintenance connections with permission to create disposable databases. Confirm their destinations independently before running. Never print connection strings. Leave `PENCIL2_TEST_POSTGRES_DISPOSABLE` unset unless its separate copy/reconciliation target is explicitly disposable. Follow `.github/workflows/dotnet.yml` for CI conventions.

```powershell
dotnet build Pencil2.sln -c Release
dotnet test tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Auth|FullyQualifiedName~UserAdmin|FullyQualifiedName~Correspondence"
dotnet test tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~LoginViewModel|FullyQualifiedName~ServerPilotIntegration|FullyQualifiedName~UsersAdmin"
dotnet build src/Pencil2.App/Pencil2.App.csproj -c Debug
```

Check each exit code and test discovery count. Run the live gates in a dedicated test shell once both connection settings are verified.

```powershell
if (-not $env:PENCIL2_TEST_POSTGRES_CS -or -not $env:PENCIL2_TEST_POSTGRES19_CS) {
    throw "Both isolated PostgreSQL test connections are required."
}
$env:PENCIL2_REQUIRE_POSTGRES_TESTS = '1'
dotnet test tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~PostgreSql"
dotnet test tests/Pencil2.Migrator.Tests/Pencil2.Migrator.Tests.csproj -c Release --no-build
dotnet test tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Phase2PostgreSqlAcceptanceTests"
dotnet test Pencil2.sln -c Release --no-build --logger "trx;LogFileName=roles-after.trx"
git diff --check
git status --short --untracked-files=all
```

Verify the shortcut target `src/Pencil2.App/bin/Debug/net10.0-windows/Pencil2.App.exe` was rebuilt. Confirm `ServerPilot.Enabled` remains true. Review the diff including new migration files, run the WPF smoke test and compare baseline failures. If live PostgreSQL or WPF execution is unavailable, report those gates as unverified and keep release pending.

### Required completion report

- List changed files by ticket, migration IDs, release version and minimum compatible client version.
- Give exact build/test outcomes with pass, fail and skip counts, baseline differences and the WPF checklist. Distinguish observed results from remaining work.
- Include aggregate synthetic migration counts, stale-edit and concurrent-Directeur results, session invalidation and rollback evidence. Supply the operator with the account preflight invocation and any unresolved risks.
- Confirm no production changes. State that `Pencil2.Server` at https://nibras.flashhub.net/ must be rebuilt and redeployed with the matching desktop and schema. Hand off [ticket 06](issues/06-deploy.md) for verified backup, maintenance window, coordinated release and recovery. Do not perform that deployment under this assignment.
