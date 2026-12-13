# Four school roles implementation review

Reviewed against [ADR 0004](../adr/0004-four-school-roles.md) on 12 December 2026. The desktop and server must move together to **0.2.0**. No production database, deployment or school data was used for this review.

## Access rules

The fixed matrix grants the following pages and capabilities. Individual deployments may support a subset of the pages.

| Stored role | Arabic label | Pages | Capabilities | Manages accounts |
| --- | --- | ---: | ---: | --- |
| directeur | مدير المؤسسة | 59 | 22 | Yes |
| censeur | الناظر | 47 | 17 | No |
| surveillant | الحارس العام | 47 | 15 | No |
| specialiste | المختص | 16 | 5 | No |

Every role can select the supported cycles. Academic writes must still match the selected cycle and school year. The Spécialiste has home, student management and absence management, including parent absence letters. School-file correspondence, imports, grades and account administration remain unavailable.

## Implementation and review findings

| Ticket | Files to inspect | What changed |
| --- | --- | --- |
| 01 | [Roles](../../dotnet/src/Pencil2.Application/Auth/Roles.cs), [role matrix](../../dotnet/src/Pencil2.Application/Auth/RoleCapabilities.cs), [cycle guard](../../dotnet/src/Pencil2.Application/Auth/CycleAccess.cs) | Canonical roles and labels, fixed grants, separate absence-letter permission and active-cycle checks. |
| 02 | [PostgreSQL 0007](../../dotnet/src/Pencil2.Infrastructure.PostgreSql/Migrations/20261212031322_0007_FourSchoolRoles.cs), [SQLite 0037 for tests](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261212031336_0037_FourSchoolRoles.cs), [account preflight](../../dotnet/src/Pencil2.Migrator/AccountPreflight.cs) | Backfill full names, preserve IDs and credentials, add revisions and role constraint, invalidate old sessions and keep historical grants inert. |
| 03 | [Service](../../dotnet/src/Pencil2.Application/SettingsMin/UserAdmin.cs), [transactional store](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfUserAdminStore.cs), [endpoints](../../dotnet/src/Pencil2.Server/Endpoints/CalendarAndSettingsEndpoints.cs), [sign-in](../../dotnet/src/Pencil2.Server/Endpoints/AuthEndpoints.cs) | Re-read actor and target under a PostgreSQL transaction lock. Reject stale changes, self-disablement and loss of the last active Directeur. Keep audit, account updates and session revocation together. |
| 04 | [WPF form](../../dotnet/src/Pencil2.App/Settings/Views/UsersAdminView.xaml), [view model](../../dotnet/src/Pencil2.App/Settings/UsersAdminViewModel.cs), [typed adapter](../../dotnet/src/Pencil2.App/Services/Pilot/PilotUserAdminDirectory.cs), [navigation](../../dotnet/src/Pencil2.App/Navigation/Navigation.cs) | Search, profile edits, explicit role selection, reset, disable, reactivate, sign-out and Arabic history. A server page grant can only narrow the fixed matrix. |
| 05 | [Lifecycle tests](../../dotnet/tests/Pencil2.Server.Tests/UserAccountLifecycleEndpointsTests.cs), [PostgreSQL workflow](../../dotnet/tests/Pencil2.Server.Tests/AccountPhase2PostgreSqlAcceptanceTests.cs), [multi-host races](../../dotnet/tests/Pencil2.Server.Tests/Phase2PostgreSqlAcceptanceTests.cs), [transaction tests](../../dotnet/tests/Pencil2.Infrastructure.Tests/PostgreSql/AccountTransactionTests.cs) | Exercise direct HTTP denials, real database transactions, stale edits, retries, rollback, concurrent writers and history redaction. |

Review found missing session-revocation wiring, stale cycle and page checks, incorrect history pagination and old/new values, and a WPF checkbox binding that crashed when account rows loaded. The integrated changes address these defects. The pilot client version follows the assembly version. The server rejects the previous client version with HTTP 426.

The [legacy Electron importer](../../dotnet/src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs) and the preflight now share the [role conversion table](../../dotnet/src/Pencil2.Infrastructure/Importer/LegacyAccountRole.cs). Import restores a full name from a trimmed username and preserves the password hash. A test signs in with the original credentials. PostgreSQL identifier checks use the same case-insensitive comparison for sign-in, preflight and writes, including equivalent Unicode spellings.

The [teacher correction check](../../dotnet/src/Pencil2.Application/Teachers/TeacherService.cs) requires membership in the active cycle and rechecks the reviewed affiliations when saving. A second affiliation no longer blocks correction of the shared record. Ordinary affiliation changes remain cycle-specific. The [PPR ministry roster](../../dotnet/src/Pencil2.Application/Teachers/AffiliationService.cs) can reconcile multiple institution cycles only when the importer has teacher, import and school settings write permissions. Only the Directeur has all three. The roster never grants access to another cycle's students or grades.

## Verification

An isolated PostgreSQL 19 instance on loopback hosted disposable synthetic databases. Required mode used both test connection settings and `PENCIL2_REQUIRE_POSTGRES_TESTS=1`. The desktop configuration retained `ServerPilot.Enabled = true`.

- The synthetic 0006 upgrade had 13 accounts, 4 resulting active Directeurs, 3 disabled placeholders, 2 retained page grant rows and 1 session to invalidate. Tests checked all role mappings, preserved account identifiers, credentials and flags, rejected unsafe data, and repeated the schema application safely.
- Two server instances raced on the last two Directeurs and on a shared username/email. One change succeeded in each race. A stale writer was rejected. A simulated revocation failure rolled back the role change, revision and audit.
- The [request middleware](../../dotnet/src/Pencil2.Server/Security/ServerContextMiddleware.cs) rejects a session whose issued role differs from the current account. A regression test bypassed the normal revocation path to simulate a role change between token validation and the live lookup. The old token was rejected and a fresh sign-in succeeded.
- A temporary WPF harness loaded the real users view and application resources against an in-process test server on PostgreSQL 19. It submitted the bound creation form without email, completed the temporary-password flow through HTTP, then used the view model to edit, change role, disable, reactivate, reset, revoke and read history. It checked that an old session failed after a role change.
- API tests separately exercised Spécialiste registration, edits, movement, absence recording, single and batch letters and print status. They verified rejection of grades, imports and school-file correspondence. No physical printing was performed.
- A history regression test inserts 2,001 login events ahead of an older account edit. The older edit remains visible. The desktop captures the role shown in the confirmation before waiting for a response.
- Both upgrade tests trim tabs and nonbreaking spaces from the legacy username and role. The PostgreSQL preflight uses the same whitespace rules.

### Test evidence

The solution run used `dotnet test Pencil2.sln -c Release --no-build -m:3 --logger "trx;LogFileName=roles-final.trx"` from `dotnet/`. Its binaries were compiled before the final review fixes. The rechecks rebuilt the affected projects and included every class with a new failure. Results from overlapping runs are listed separately.

| Run | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Domain, full Release | 292 | 0 | 0 |
| Application, full Release | 2,811 | 0 | 0 |
| Server, final full Release, including PostgreSQL | 173 | 0 | 0 |
| Migrator, full Release, including PostgreSQL | 91 | 0 | 0 |
| Desktop, earlier full Release | 2,171 | 39 | 0 |
| Infrastructure, earlier full Release | 1,516 | 50 | 0 |
| Desktop, later full Debug | 2,211 | 4 | 0 |
| Desktop, teacher PDF tests in isolation | 7 | 0 | 0 |
| Desktop, final exam-tracking and account view tests | 22 | 0 | 0 |
| Desktop, affected classes and architecture recheck | 201 | 2 | 0 |
| Desktop, account, sign-in and session checks | 58 | 0 | 0 |
| Infrastructure, affected classes and architecture recheck, Debug | 158 | 1 | 0 |

The saved `roles-before.trx` baseline had four desktop failures and one infrastructure failure. The remaining desktop checks flag direct trace calls in [LeasedImportBatchStore](../../dotnet/src/Pencil2.Server/Imports/LeasedImportBatchStore.cs) and fixed delays in [AbsenceMonthlyImportConcurrencyPostgresTests](../../dotnet/tests/Pencil2.Infrastructure.Tests/PostgreSql/AbsenceMonthlyImportConcurrencyPostgresTests.cs) and [ImportCenterEndpointsTests](../../dotnet/tests/Pencil2.Server.Tests/ImportCenterEndpointsTests.cs). The infrastructure check flags a raw SQL call in [EfAbsenceRepository](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs). The baseline command-construction check and holiday timeout passed on recheck. The independent desktop Debug run also hit a timeout in `TeachersViewModelListTests` that passed on recheck.

Of the 89 failures in the earlier solution run, four were baseline failures. Comparing `roles-final.trx` with `roles-rechecked.trx` showed 82 of the remaining 85 passing under the same test name. Two exam-tracking cases now exercise the four-role rules explicitly. A teacher correction case now tests changes to both the session affiliation and a second affiliation. All three replacements passed. The later full desktop run had two file-lock failures in the teacher PDF tests alongside the two baseline checks. Both passed in isolation. These are targeted rechecks. The entire solution was not rerun after the fixes.

Both `dotnet build Pencil2.sln -c Release --no-restore -m:2` and `dotnet build src/Pencil2.App/Pencil2.App.csproj -c Debug --no-restore` succeeded with zero warnings and errors. The canonical Debug executable was rebuilt at [Pencil2.App.exe](../../dotnet/src/Pencil2.App/bin/Debug/net10.0-windows/Pencil2.App.exe) with file version `0.2.0.0`. The configured minimum client version is `0.2.0`.

## Operator handoff

Before rollout, provision the connection through the operator's environment. Run the read-only check from the repository root with the matching release build.

```powershell
dotnet run --project dotnet/src/Pencil2.Migrator -c Release --no-build -- account-preflight --postgres-env PENCIL2_TARGET_POSTGRES_CS --report-out account-preflight.json
```

Review aggregate warnings and the affected accounts locally. Legacy staff gain Directeur rights and internal guardians gain Surveillant rights. Teacher, assistant and viewer placeholders are disabled and require a new explicit role on reactivation. Legacy page and cycle restrictions stop applying. Resolve sign-in collisions, blank usernames, unknown roles and a missing active Directeur before upgrading a populated database. An empty database needs a separately provisioned first Directeur.

Pause writes, stop old instances, repeat preflight and independently verify a backup restore. Apply the approved schema with the migration owner. Rebuild and redeploy Pencil2.Server at https://nibras.flashhub.net/ and activate the matching desktop release. Check the minimum client version, previous session rejection, account counts and role-specific access before reopening writes. Merged roles cannot be reconstructed by a schema downgrade. Recovery requires the verified backup, matching previous binaries and invalidation of restored sessions.
