# Pencil2 .NET Architecture & Code Review

**Date:** 2026-10-24
**Scope:** `dotnet/` solution (Domain, Application, Infrastructure, UI, App, tests)
**Baseline:** current working tree (207 changed files, ~6.7k insertions), not `HEAD`
**Code changes:** none — review only

---

## 1. Verification

| Check | Command | Result |
|---|---|---|
| Build | `dotnet build dotnet/Pencil2.sln -v minimal --nologo` | 0 warnings, 0 errors |
| Tests | `dotnet test dotnet/Pencil2.sln --no-build` | 1,640 passed, 1 failed of 1,641 |
| Isolated failing test | `--filter "FullyQualifiedName~TeachersViewModelListTests.SearchAppliesAfterDebounce"` | passed in isolation |

The failing test is `TeachersViewModelListTests.SearchAppliesAfterDebounce`. It waits 400 ms for a 150 ms debounce and fails under the parallel full-suite load, then passes in isolation. The documented “1,641 green” baseline is therefore not reproducible as written.

### Severity definitions

- **P0** — blocks a release or makes the product misrepresent its capabilities.
- **P1** — correctness, security, or policy defect that should be fixed before production.
- **P2** — architectural or operational weakness that will cause regressions or scaling pain.
- **P3** — hygiene and maintainability.

---

## 2. Executive summary

This is a well-engineered migration with unusually strong build discipline, security work, and documentation. The main risk is no longer code quality — it is **product completeness and policy consistency**.

The application exposes 25 navigable pages, but 10 of them are backed entirely by fail-closed placeholders. The docs admit this, but the runtime UI does not. A user can open Teachers, Grades, Exams, Timetable, Reports, Profile, or Staff and hit “module not available” on the first data call.

The second-order issue is that several cross-cutting concerns have more than one source of truth:

- **Authorization:** page matrix vs. operation policy.
- **Localization:** resx vs. hardcoded Arabic vs. English.
- **Error handling:** central policy vs. import pipeline.
- **Page identity:** four separate catalogs.

Those are the places where future regressions will concentrate.

---

## 3. What is genuinely strong

- **Clean dependency direction:** Domain ← Application ← Infrastructure; UI has no project references; App is the composition root.
- **Build hygiene:** nullable enabled, warnings-as-errors, analyzers, deterministic builds, central package management, pinned transitive CVE fixes.
- **Security foundation:** SQLCipher with `sqlite3_key`/`sqlite3_rekey` spans (keys never in command text), DPAPI + PBKDF2-SHA256 600k + 160-bit recovery key, crash-safe pending DB-key rotation, scrypt legacy verification with rehash-on-login, lockout, password-hash redaction in audit.
- **Backup mechanics:** encrypted `VACUUM INTO`, manifest SHA-256, staged restore, pre-restore safety copy, post-swap validation and rollback.
- **Persistence discipline:** explicit `IUnitOfWork` + ambient scope, audit rows joining the transaction, soft-delete conversion, partial unique indexes, real SQLCipher integration tests.
- **MVVM foundation:** `PageViewModel` with guarded commands, busy state, centralized `ICommandErrorSink`, `ExceptionTriage`, and source-scan architecture tests.
- **Documentation:** extensive ADRs, threat model, status matrix, and design-system rules. It is more honest than most migration docs, though now partly stale.

---

## 4. Findings

### P0 — Release readiness

#### P0.1 Ten of 25 pages are dead on arrival

`dotnet/src/Pencil2.App/Services/AppComposition.cs:130-142` registers 12 ports as `UnavailablePort<T>`:

`ITeacherRepository`, `IAffiliationRepository`, `IStaffRecordsRepository`, `ISmallDomainRepository`, `IProfileRepository`, `IOrientationRepository`, `IStageTransitionRepository`, `IGradeStore`, `ITimetableQuery`, `IExamScheduleService`, `IReportRenderer`, `IStudentStatusExcelExporter`.

`dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs:17-44` registers all 25 pages. The dead pages are:

- student profile
- grades-sheets, grades-results
- exams-schedule, exams-rooms, exams-proctors
- teachers-list
- staff-attendance
- timetable
- reports-forms

The student-status Excel export is also unavailable.

**Impact:** the shell advertises capabilities that the composition root cannot honor. Users see normal-looking pages that fail on first data access.

**Fix:** make module availability a first-class capability and hide or badge unavailable pages, or land the adapters before release. Do not let navigation advertise unimplemented modules.

---

### P1 — Correctness, security, and policy

#### P1.1 Authorization has two matrices that disagree

`PageRegistry` decides page access by a single role string (`dotnet/src/Pencil2.App/Navigation/Navigation.cs:166-223`). `AccessPolicy` decides operations (`dotnet/src/Pencil2.Application/Auth/AccessPolicy.cs:62-100`).

Concrete mismatch: `settings-users` allows `principal` (`Navigation.cs:217`), but every `UserAdminService` operation requires `admin` (`dotnet/src/Pencil2.Application/SettingsMin/UserAdmin.cs:102-218`). A principal therefore sees a fully interactive user-administration page whose every action fails.

`HasWriteRole` also treats any unknown/non-viewer role as writable (`AccessPolicy.cs:90-100`) — fail-open if legacy or corrupt role data appears. Page access fails closed; write access fails open. The two policies should not have opposite default postures.

**Fix:** one capability model (role → capabilities) used by both navigation and services. Derive page visibility from the same capabilities. Fail closed on unknown roles. Add a role × page × operation matrix test.

#### P1.2 Backups are machine-bound, so they are not disaster recovery

`dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs:401-455` writes a sidecar containing only the DPAPI-wrapped key. Restore only tries the live key or that sidecar (`:249-262`).

A backup copied to another PC or Windows user cannot be opened even with the correct password or recovery key. If the Windows profile dies, the backup and its key die together. This may be a deliberate anti-exfiltration choice, but it creates false confidence in the backup feature.

**Fix:** decide the threat model explicitly. Either include password/recovery-wrapped slots in the sidecar (portable but still encrypted), or add an explicit “export for off-device recovery” flow and document that ordinary backups are machine-bound.

#### P1.3 Recovery-key regeneration is committed before the user confirms

`dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs:336-365` replaces the recovery slot and rotates the DB key, then returns the new key to the UI. `ConfirmRecoveryKeySavedAsync` only clears memory.

A crash or closed window before the user writes the key down leaves the old recovery key invalid and the new one never saved. Password/DPAPI still work, but the recovery path is lost.

**Fix:** stage the new recovery slot as pending and promote it only after explicit confirmation, matching the existing crash-safe DB-key rotation pattern.

#### P1.4 Import validation breaks clear-then-reimport

`ListCodesAnyCycleAsync` uses `IgnoreQueryFilters()` (`dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:136-145`), while `ListCodeIndexAsync` (`:124-134`) respects the soft-delete filter.

`StudentsValidator` (`dotnet/src/Pencil2.Application/ImportCenter/StudentsValidator.cs:33-70`) treats a code present in “any cycle” but absent from “current cycle” as `CYCLE_MISMATCH`. After `SoftDeleteByYearAsync` (`dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs:751`), every soft-deleted student in the same year looks like a student in another cycle, so re-importing the same roster is rejected.

**Fix:** make both queries use the same soft-delete semantics; compare cycle codes explicitly rather than relying on set membership. Add a clear → re-import test.

#### P1.5 The import security context is caller-supplied

`ImportPipeline.CommitAsync` authorizes `_actor.Current` for `ImportWrite` (`dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs:358`), but then uses `context.CycleCode` for validation and `context.ActorUserId` for audit (`:340-345`; `dotnet/src/Pencil2.Infrastructure/Audit/EfImportAuditSink.cs:51-55`).

The WPF caller currently populates both from the session (`ImportCenterViewModel.cs:399-402`), so this is a boundary weakness rather than a live exploit — but a buggy or alternate caller can import into another cycle or attribute the run to another user.

**Fix:** bind `ImportContext` to `IActorProvider` inside the pipeline and reject mismatches; never trust caller-supplied identity/cycle for security decisions.

#### P1.6 The error and localization boundary is porous

Three message systems coexist:

1. `AccessPolicy.Require` throws English messages (`AccessPolicy.cs:79-81`) that `ErrorPresenter` displays verbatim for `UserFacingException` (`dotnet/src/Pencil2.App/Common/Errors/ErrorPresenter.cs:28-39`).
2. Application services hardcode Arabic user-facing rejects (`dotnet/src/Pencil2.Application/ImportCenter/ImportPreflight.cs:218`, `StudentsValidator.cs:56-70`, `StudentsCommitter.cs:102`) instead of using `ILocalizer`.
3. `ImportPipeline` catches all exceptions and returns `ex.Message` in `ImportFailure.Details` (`:232-236`, `:391-395`); `ImportCenterViewModel` appends those details to the status/toast (`:577-579`, `:645-648`).

The architecture test `NoRawExceptionMessagesInTheUi` scans only `src/Pencil2.App` (`dotnet/tests/Pencil2.App.Tests/Architecture/MvvmArchitectureTests.cs:200-225`), so the Application-layer leak passes. Arabic-only users see a mix; French users see Arabic; everyone sees English authorization errors.

**Fix:** make user-facing text a key/code contract from Application (no raw strings), resolve in App. Never put exception text in `Details`; log it with a correlation id instead. Extend the architecture scan to Application/Infrastructure and to `ImportFailure.Details`.

---

### P2 — Architecture and operability

#### P2.1 The student persistence port is a ~30-method god interface, and patch semantics live in the repository

`dotnet/src/Pencil2.Application/Students/StudentPorts.cs` mixes paging, search, bulk upsert, status, files, movements, stats, and export.

`UpdateFieldsAsync` takes `IReadOnlyDictionary<string, object?>`; `ApplyField` (`EfStudentRepository.cs:865-948`) silently ignores unknown keys, wrong CLR types, invalid dates, and invalid statuses. `ByIdAsync` narrows `long` to `int` (`:860`). This moves validation into Infrastructure and makes the Application contract untyped.

**Fix:** split into read/write/file/movement/stats ports; replace the dictionary with a typed `StudentPatch` validated in Application; remove the narrowing cast.

#### P2.2 Audit volume has no retention story

`AuditSaveChangesInterceptor.Capture` creates one full before/after JSON row per changed entity (`dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs:199-277`). A 5,000-row import is 5,000 audit rows in one transaction, in addition to the one `Imported` summary row.

There is no purge/retention implementation, only a `systemLogsRetentionDays` setting key.

**Fix:** define retention and compaction; for bulk imports, write a summary audit plus a sampling/diff policy; avoid full JSON for unchanged fields.

#### P2.3 The ambient unit of work shares a non-thread-safe `DbContext` with no concurrency guard

`AmbientDbScope` stores the context/transaction in `AsyncLocal` (`dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs:13-53`); `EfUnitOfWork` publishes it for the flow (`EfUnitOfWork.cs:22-55`). Any `Task.WhenAll` or fire-and-forget child inside a unit inherits the same `DbContext`. EF Core forbids concurrent operations on one context.

**Fix:** enforce sequential use with a debug re-entrancy/thread check, or use per-operation contexts with a shared transaction.

#### P2.4 Restore relies on `GC.Collect()`/`ClearAllPools()` and has no application-wide gate

`EncryptedBackupService.RestoreBackupAsync` (`:224-228`, `:247`, `:303`) forces GC and clears pools to release file locks, but an in-flight background query can still race the swap. This is a heuristic, not a lock.

**Fix:** add a process-wide restore/read-write gate; quiesce background work; restart the host after restore instead of continuing on the swapped file.

#### P2.5 The test suite is timing-flaky and the status doc is stale

The full run produced 1,640/1,641. `SearchAppliesAfterDebounce` waits 400 ms for a 150 ms debounce and fails under parallel load.

Separately, `docs/dotnet-migration/status.md` still lists `IDashboardQuery` and `IStageRuleSetStore` as unavailable, but both are wired in `AppComposition` (`:94`, `:138`), and test counts differ between sections.

**Fix:** replace wall-clock waits with a deterministic debouncer hook or virtual time; serialize timing-sensitive test projects in CI; make `status.md` generated or update it with composition changes.

#### P2.6 Page identity is duplicated across four catalogs

`PageRegistry` (50+ IDs and roles), `SidebarMenu` (sections), `PageRegistrations` (25 VM/view pairs), and shell page-ID strings repeat the same identifiers. `PageRegistry` also has its own role aliases (`Navigation.cs:49-78`) alongside `Roles.Aliases` (`dotnet/src/Pencil2.Application/Auth/Roles.cs:45-50`).

A typo silently hides a page or makes it unreachable.

**Fix:** one declarative page catalog (id, title key, roles/capabilities, section, cycle scope, VM, view, availability). Derive registry, sidebar, and DI registrations from it; assert consistency at startup.

#### P2.7 `SearchAsync` uses SQL Server bracket escaping on SQLite

`EscapeLike` (`EfStudentRepository.cs:951-954`) emits `[%]`, `[_]`, `[[]`; SQLite `LIKE` does not support bracket classes. The correct backslash form is already used in `GetByStatusAsync` (`:543-550`).

Search terms containing `%`, `_`, or `[` will not match literally.

**Fix:** use one `ESCAPE '\'` helper everywhere; add wildcard-character tests.

#### P2.8 Import swallows unexpected exceptions

`ImportPipeline.CommitAsync` catches every exception and turns it into a rollback failure with `ex.Message` (`:386-396`). This bypasses `ExceptionTriage`, fatal handling, and structured logging; a bug or OOM becomes a toast.

**Fix:** catch only known import/DB exceptions; let unexpected exceptions propagate or log and wrap them as unexpected errors; keep `OperationCanceledException` as-is.

---

### P3 — Hygiene

- **No root `README.md` or runbook.** Build/run/test knowledge is spread across `docs/dotnet-migration/*` and `dotnet/docs/ui/*`. Add a one-page entry point.
- **Dead code:** `dotnet/src/Pencil2.Infrastructure/AttadbirImport/AttadbirImportService.cs` has no consumer; `FetXmlParser` is only referenced in a comment. Remove or mark as migration-only.
- **`Pencil2.UI/Gallery`** is DEBUG-only reachable but still compiled into the shipping UI assembly; consider a separate dev project.
- **`UiText.cs`** hardcodes 10 Arabic strings pending decision L2; documented, but it should be resolved before adding a second UI language.
- **No `ILogger` in Application services.** Structured logging is at the App boundary only, so import/background failures are hard to diagnose in production.
- **Deployment model is implicit.** SQLCipher + DPAPI + local backups + dropped cloud sync (`docs/dotnet-migration/future-sync.md`) means a single Windows workstation/profile. If the school expects multiple secretaries on multiple PCs, this architecture cannot support it; make that explicit.

---

## 5. System-design assessment

The architecture is a layered desktop monolith with transaction-script application services and ports/adapters. That is a reasonable fit for a single-workstation v1: it is simpler than full DDD and keeps EF Core at the edge.

The design optimizes for **auditability and security** more than for domain modeling. SQLCipher, the key hierarchy, the unit of work, and the audit interceptor are all stronger than typical for this class of application. The trade-off is that business rules are spread across Application services and, in one case, an EF repository (`ApplyField`).

The most important structural weakness is not any single class — it is **multiple sources of truth**:

- page identity in four catalogs;
- authorization in two policies;
- user-facing text in three mechanisms;
- implementation status in docs that drift from the composition root.

Each of those will keep producing small, hard-to-see regressions until consolidated.

---

## 6. Recommendations, in priority order

1. **Make completeness explicit.** Add a capability/availability catalog that drives navigation and page state. This is the highest-leverage change for perceived quality.
2. **Unify authorization.** One role → capability model, consumed by both `PageRegistry` and `AccessPolicy`, with a matrix test. Fail closed on unknown roles.
3. **Define a localization contract.** Application returns codes/keys; App resolves them. No raw exception text in any user-facing payload. Extend the source scan to all layers.
4. **Type the application boundary.** Replace `Dictionary<string, object?>` patches with validated DTOs; split the student port.
5. **Decide backup/recovery semantics.** Portable vs. machine-bound is a product decision with security and disaster-recovery consequences. Also make recovery-key replacement confirm-before-commit.
6. **Harden operational paths.** Restore gate, audit retention, deterministic tests, and a single page catalog.

---

## 7. Suggested sequence

### Before calling this production-ready

- Hide unavailable pages or finish the 12 adapters.
- Fix P1.1 (authorization), P1.4 (clear-then-reimport), P1.6 (error/localization).
- Make an explicit decision on P1.2 (backup portability) and P1.3 (recovery-key confirmation).

### Next

- Split `IStudentRepository`; add typed patches.
- Add audit retention and a restore gate.
- Replace timing-based debounce tests with deterministic hooks.

### Then

- Unify the page catalog.
- Add a README/runbook.
- Remove dead migration code.
- Reconcile `status.md` with the composition root.

---

## Appendix — Key evidence

| Area | File |
|---|---|
| Composition root / placeholders | `dotnet/src/Pencil2.App/Services/AppComposition.cs` |
| Page registration | `dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs` |
| Page role matrix | `dotnet/src/Pencil2.App/Navigation/Navigation.cs` |
| Operation policy | `dotnet/src/Pencil2.Application/Auth/AccessPolicy.cs` |
| Error presentation | `dotnet/src/Pencil2.App/Common/Errors/ErrorPresenter.cs` |
| Import pipeline | `dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs` |
| Import audit sink | `dotnet/src/Pencil2.Infrastructure/Audit/EfImportAuditSink.cs` |
| Student repository | `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs` |
| Unit of work / ambient scope | `dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs`, `AmbientDbScope.cs` |
| Audit interceptor | `dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs` |
| Backup / restore | `dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs` |
| Key management | `dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs` |
| Recovery-key UX | `dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs` |
| Test baseline | `docs/dotnet-migration/status.md`, `docs/error-handling-review.md` |
