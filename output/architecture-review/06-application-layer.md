# 06 — Application Layer & Concurrency

## Verdict

The application layer is **well-engineered but heterogeneous**. Transaction ownership, the database lifecycle gate, and authorization are genuinely strong; the import re-commit path is a good example of atomic design. The main risks are not classic CQRS mistakes but **partial-failure seams** (key rotation, password promotion), pervasive **thread-pool offloading of already-async work**, several **swallowed/broad exceptions**, and an **ad-hoc mix of exception- and Result-style contracts**. No P0 (deadlock/data race) was found: the turnstile is correct and tested. Most findings are P1–P3.

## Use-case architecture summary

- **No mediator/CQRS dispatcher.** ~246 files in `Pencil2.Application` use a mix of: use-case services (`StudentCommandService`, `GradeService`, `TeacherService`), port interfaces + transitive adapters (`IStudentRepository`, `IGradeStore`, `IImportCommitter`), static helpers (`IssuanceEntitlement`, `StudentValidation`, `AcademicWriteGuard`), and fat orchestrators. Several services are 700–1500 LOC (`ImportCenter/Fet/FetTeacherMappingService.cs:1` = 1478; `ImportCenter/ImportPipeline.cs:1` = 1157; `Timetable/TimetableValidator.cs:1` = 992; `Staff/TeacherPerformanceService.cs:1` = 938).
- **Transactions:** most writes own a UoW (`Students/StudentCommands.cs:38,109`; `Timetable/TimetableSaveService.cs:18,129`; `ImportCenter/ImportPipeline.cs:866`). `EfUnitOfWork` opens context + transaction per unit, publishes via `AmbientDbScope` (AsyncLocal) so nested units join (`Infrastructure/Data/EfUnitOfWork.cs:22-57`; `AmbientDbScope.cs:16,31-52`). Repositories lease the ambient context, else a short-lived one.
- **Gate:** `DatabaseLifecycle` is a writer-preferring turnstile (`turnstile`/`roomEmpty`/`readersMutex`) with async-flow re-entrancy (`AsyncLocal<int>` depths) and an explicit self-deadlock guard (`App/Services/DatabaseLifecycle.cs:42-48,101-259,271-278`). UoW and backups are wrapped by App-level decorators (`GatedUnitOfWork.cs:13-23`; `GatedBackupService.cs:20-57`).
- **Errors:** exceptions (`BusinessRuleException`+code, `AuthorizationException`, `ApplicationValidationException`) plus ~20 hand-rolled Result records (`SaveTabResult`, `LoginResult`, `ImportCommitResult`, `TimetableSaveResult`, …). No unified `Result<T>`.

## Findings

| ID | Sev | Finding | Evidence | Recommendation |
|----|-----|---------|----------|----------------|
| A1 | P1 | **Rekey is not atomic across disk and memory.** Key rotation writes the new key to disk, then swaps the in-memory source; a failure in `Provision` leaves disk/memory keys divergent, with no rollback, restart, or second-chance path. | `App/Startup/StartupCoordinator.cs:463-476` | Treat as one transaction with compensating action: on failure restore prior key slot and force restart; never continue with a stale in-memory key. |
| A2 | P1 | **Password/key-slot promotion failure is invisible to the user.** `ChangePasswordAsync` logs the failed DB-key promotion via a callback and still returns success; the new login password will not unlock the DB on restart. | `Auth/LoginService.cs:271-282`; `SettingsMin/UserAdmin.cs:~314-322`; `App/Services/AppComposition.cs:135-140` | Surface as a distinct user-facing result ("password changed but key update failed — use recovery key"), or roll back the password change. |
| A3 | P2 | **Sync-over-async on the UI thread at shutdown.** Three `.GetAwaiter().GetResult()` calls block the dispatcher; safety currently depends on downstream libraries never capturing the context. | `App/App.xaml.cs:304-305,317,350-352`; `App/Shell/ShutdownCoordinator.cs:113-156` | Move final backup/host stop to a single awaited async shutdown path or a background service with explicit timeout; avoid blocking the dispatcher. |
| A4 | P2 | **Task.Run wrapping already-async I/O is pervasive** (thread-pool hop for no benefit, extra SynchronizationContext round-trip with `ConfigureAwait(true)`), including inside an application service that then enters a UoW. | `Dashboard/DashboardViewModel.cs:511`; `ImportCenter/ImportCenterViewModel.cs:787,868,950`; `Teachers/TeacherService.cs:341-363` | Await the async APIs directly; reserve `Task.Run` for genuinely CPU-bound work (PDF/XML parsing). |
| A5 | P2 | **Any exception from the actor provider is reported as "User is not authenticated."** Broad `catch (Exception)` hides configuration/DI failures as an authorization result. | `Timetable/TimetableSaveService.cs:58-66` | Catch only the specific auth exceptions; let unexpected failures propagate to the error sink. |
| A6 | P2 | **Swallowed diagnostics in read models.** Empty catch silently drops the rule set and degrades averages to "incomplete"; several other broad catches return partial data without logging. | `Profile/StudentProfileQuery.cs:62,74,101-105,129,151` | Log with a correlation/ErrorId at minimum; make degraded data explicit in the returned metadata (already partly done at `:109-112`). |
| A7 | P2 | **Sync-over-async in final commit verification** of correction plans (`GetAwaiter().GetResult()` on async EF queries with `CancellationToken.None`); correctness relies on inner `ConfigureAwait(false)`. | `Infrastructure/Data/GradeTeacherCorrectionPlan.cs:604-607`; `StudentFileCorrectionPlan.cs:818`; `StudentMovementCorrectionPlan.cs:865` | Make the verification hook async and await it in the commit pipeline. |
| A8 | P2 | **Fire-and-forget purge.** Untracked `Task.Run` with no cancellation token or shutdown coordination; app can exit mid-purge. | `App/App.xaml.cs:151-169` | Register an `IHostedService`/tracked task and cancel it in `OnExit`; purge is idempotent so this is recoverable. |
| A9 | P2 | **Migrations run outside the lifecycle gate.** `MarkOpen()` is called before `db.Database.MigrateAsync`, so shared work is legally admissible against a half-migrated schema. Safe only because startup awaits this before any page loads. | `App/Startup/StartupCoordinator.cs:130-155` (cf. `:136,150`) | Run the migration on the exclusive side (or keep state Locked until migration completes) and document the invariant. |
| A10 | P2 | **Inconsistent failure contracts.** Exceptions with codes coexist with bespoke `bool/Error/ErrorCode` records; some `BusinessRuleException`s carry no code. Error messages are Arabic user-facing strings inside domain/app exceptions, mixing presentation with logic. | `Profile/ProfileService.cs:36`; `Auth/LoginService.cs:83`; `Staff/StaffAttendanceService.cs:147-727`; `Common/ApplicationValidationException.cs:9-16` | Adopt one `Result`/error-code envelope at the application boundary; localize at the UI using codes, not embedded strings. |
| A11 | P3 | **DI hygiene nits.** Transient `AuditRetentionService` is captured for app lifetime by a background closure; `ModuleAvailability` uses the service locator; `FirstRunSetupService` is a singleton with mutable recovery-key state; `IUnitOfWork` is registered twice (last-wins decorator). | `App/App.xaml.cs:154-159`; `App/Services/ModuleAvailability.cs:14-20`; `App/Services/AppComposition.cs:98`; `App/Services/AppHostFactory.cs:159-161`; `Infrastructure/Data/ServiceCollectionExtensions.cs:57` | Use explicit option/config injection, a typed `IAuditRetention` singleton, and a named/decorator registration to avoid last-wins ambiguity. |
| A12 | P3 | **Validation split across layers.** Application (`StudentValidation`, `TeacherService.Validate`) and UI (`TeacherFormValidation`, editor VMs) both validate; student editing correctly reuses `StudentValidation.RequireFields`, teacher/staff paths do not. | `Students/StudentValidation.cs:103`; `App/Students/StudentEditorViewModel.cs:187-204`; `Teachers/TeacherService.cs:366-370`; `App/Teachers/TeacherFormValidation.cs:1` | Make application validators the single source; UI validators should only mirror for immediate feedback. |

## Strengths

- **Correct, tested concurrency gate.** Writer preference, post-wait state recheck, ordered lock acquisition (turnstile → roomEmpty → readersMutex), `ConfigureAwait(false)` throughout, explicit exclusive-from-shared rejection, and dedicated tests for re-entrancy/starvation (`DatabaseLifecycle.cs:101-259`; `tests/Pencil2.App.Tests/Services/DatabaseLifecycleTests.cs:32-90`).
- **Atomic UoW with nested-join semantics and mandatory correction verification** before commit (`EfUnitOfWork.cs:31-37,49-55`).
- **Import commit is genuinely atomic with its audit/batch ledger on success** (audit + `CompleteAsync` inside the same unit; re-validation at commit time) and claims stages via a thread-safe singleton (`ImportPipeline.cs:857-878,992-1099`; `ImportStageStore.cs:42,83,112`).
- **Centralized authorization** (`AccessPolicy`, `AcademicWriteGuard`) enforced in Application, with closed-year/authorization test coverage.
- **Composition root is explicit and validated** (`ValidateOnBuild`/`ValidateScopes`), with gate decorators kept in the App layer (`AppHostFactory.cs:90-96,151-161`).
- **No EF entity leakage to UI found** — App references domain/snapshot types and DTOs, never `Infrastructure.Data.Entities`.
- **Cleanup paths deliberately decouple caller cancellation** (`CancellationToken.None` + short cleanup CTS) so rollback/ledger finalization still runs.

## Top recommendations

1. Fix A1/A2: make rekey and password-slot promotion transactional and user-visible — these can silently lock a user out of encrypted data.
2. Remove `Task.Run` around async I/O (A4) and blocking `.GetResult()` on the UI thread (A3/A7).
3. Replace broad/empty catches (A5/A6) with typed exceptions + logged error IDs; unify result contracts (A10).
4. Gate migrations and track the background purge (A8/A9) so startup invariants do not rely on call ordering alone.
5. Consolidate validation (A12) and tidy DI registrations/lifetimes (A11).

## Open questions

- Is `_keySource.Provision` failure after on-disk rotation reachable in practice, and is there a recovery UI for a stale in-memory key?
- Does any `Task.Run` get spawned *inside* an active shared gate flow, inheriting `_sharedDepth` via ExecutionContext and bypassing the turnstile?
- Are the broad `catch (Exception)` read-model paths (A6) intentionally degraded-mode, and is the missing telemetry acceptable?
- Are the `GetAwaiter().GetResult()` verification hooks (A7) ever invoked with a captured WPF `SynchronizationContext`?
