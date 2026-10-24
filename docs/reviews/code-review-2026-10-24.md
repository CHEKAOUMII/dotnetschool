# Pencil2 .NET — Code & System Design Review

**Date:** 2026-10-24 · **Scope:** `dotnet/` working tree (branch `code-review-2026-10-19-fixes`) · **Builds on:** `docs/reviews/architecture-review.md`
**Implementation plan:** `docs/dotnet-migration/review-fixes-plan.md`

This review has two parts:

1. It re-verifies every finding in the existing architecture review against the current code.
2. It reports new defects and design issues that the existing review does not cover.

## 1. Verification

| Check | Result |
|---|---|
| `dotnet build Pencil2.sln` | 0 warnings, 0 errors |
| `dotnet test Pencil2.sln` | **1,641 / 1,641 passed** (Domain 32, Application 763, Infrastructure 364, App 482) |
| Probe A: year clear through `StudentCommandService` with production DI wiring | **Fails.** It throws `SqliteException: database is locked` after about 36 s, and the unit rolls back |
| Probe B: cost of re-applying the SQLCipher key on each query | 3.2 ms per pooled query encrypted vs 0.9 ms plaintext. This is overhead, not a per-query KDF |

Notes:

- Both probes were temporary tests and have been deleted.
- The flaky debounce test (existing review P2.5) passed on this run, but it still depends on wall-clock timing.
- Infrastructure.Tests and App.Tests take about 5 minutes each, mostly creating real encrypted databases.

Findings are tagged by how they were checked:

- **[verified]**: confirmed by reading the code, or reproduced by a probe.
- **[read]**: from parallel code reading, not executed.

---

## 2. Status of the existing review

All findings still hold. Corrections:

| ID | Status | Correction |
|---|---|---|
| P0.1 | Confirmed | Probably **9** dead pages, not 10. `ProctorsViewModel` takes no unavailable port. `IOrientationRepository` and `IStageTransitionRepository` back no registered page. |
| P1.1 | Confirmed, **worse than stated** | The students-register, students-movement and students-status pages allow 4 roles, but `StudentCommandService` only requires `Permission.Write`. A `teacher` can therefore make those writes through the service. `settings-school` has the same mismatch as `settings-users`: the page allows principal and external-guardian, but saving requires admin. The two alias tables also disagree: `PageRegistry` is case-insensitive and does not trim, while `Roles` is ordinal and trims. |
| P1.3 | Confirmed | A `Pending` slot exists, but it only makes the rekey crash-safe. `Rotate()` promotes the new recovery slot before the user confirms. |
| P1.4 | Confirmed | The two code sets also use different comparers: the any-cycle set is `Ordinal`, the current-cycle set is `OrdinalIgnoreCase`. |
| P2.1 | Overstated | The `long`→`int` cast in `ByIdAsync` is range-guarded. The real issue is systemic (N17). |
| P2.3 | Latent only | No `Task.WhenAll` or `Parallel.*` exists in `src`. |
| P2.6 | Minor | `PageRegistry` holds 47 ids, not "50+". The shell intersects them with registered pages, so a typo hides a page instead of crashing. |

---

## 3. New findings

### P1 — fix before production

#### N1. Clearing a school year through the Application layer deadlocks SQLite [verified, reproduced]

How it happens:

1. `StudentCommandService.DeleteByYearAsync` (`StudentCommands.cs:180-190`) wraps `SoftDeleteByYearAsync` in `IUnitOfWork`.
2. The repository saves on the unit's connection, which then holds the write lock.
3. It then calls `_unresolved.WithdrawForOwnerAsync` once per student (`EfStudentRepository.cs:489-495`).
4. `EfUnresolvedReferenceStore.WithdrawForOwnerAsync` (`UnresolvedReferenceStore.cs:114-123`) opens **its own** context and runs an `UPDATE` on a second connection.
5. SQLite allows only one writer, so that `UPDATE` blocks until the busy timeout and the unit rolls back.

Why the tests miss it:

- The existing atomicity test (`StudentCommandAtomicityTests.YearClearCommitsWhenEveryCascadeSucceeds`) builds the repository without the sink.
- Production DI injects the sink (`ServiceCollectionExtensions.cs:53-54`).

The UI avoids the deadlock only because `ImportCenterViewModel.cs:751` calls `_studentRepo.SoftDeleteByYearAsync` directly. That path bypasses the service's `AccessPolicy` check and the unit, so the cascade is not atomic.

#### N2. Closing the window silently discards unsaved edits [verified]

`ShellWindow.OnClosing` (`ShellWindow.xaml.cs:47-58`) goes straight to the exit backup. The `IDirtyAware` guard exists only in `NavigationService.NavigateAsync`.

Edits are lost on these pages: StudentEditor, TeacherEditor, SchoolIdentity and StageRules.

#### N3. Cycle/year switch changes the session before the unsaved-changes prompt [verified]

`SwitchCycleAsync` and `SwitchSchoolYearAsync` (`ShellViewModel.cs:300-372`) call `SetActiveAsync` first, then `RefreshCurrentPageAsync`, which contains the dirty prompt.

If the user cancels:

- The session is already on the new cycle or year.
- The dirty page still holds the old one, so its next save runs under the new actor cycle.
- For an admin, the year has already been persisted to school identity, and the activation handlers have already run (`Session.cs`).

#### N4. No logout, lock or idle timeout [verified]

- `SessionContext.SignOut()` (`LoginService.cs:30`) has no callers.
- `DatabaseKeySource.Clear()` is never called from the App.
- The shell captures the role string once (`App.xaml.cs`).

The decrypted DB key and the signed-in session therefore live as long as the process. On a shared school workstation, anyone at the keyboard can reach student PII.

#### N5. `MustChangePassword` is written but never enforced [verified]

`ResetPasswordAsync` stores `mustChange: true` (`UserAdmin.cs:233`). `UserCredential`, `SessionUser` and `LoginResult` carry no such flag (`LoginService.cs:41-49`). An admin-issued temporary password therefore becomes permanent.

#### N6. Password reset can desynchronise the DB-key slot and the login hash [verified]

`UserAdmin.cs:221-234` rewraps the key slot first, then updates the login hash. There is no unit and no compensation.

If the hash update fails or is cancelled, the key slot opens with the new password while login expects the old one. For the key owner, only the recovery path remains.

#### N7. Deleting one student leaves its children live [verified]

`SoftDeleteByIdAsync` (`EfStudentRepository.cs:445-462`) only removes the student. `SoftDeleteByYearAsync` (`:465-488`) also soft-deletes files, movements, absences and letters.

Absences and letters are keyed by `StudentCode`. They keep counting in stats and reattach to a re-imported student with the same code.

#### N8. Accepting a worklist suggestion writes student data with no audit [verified]

`EfUnresolvedEntityWriter.ApplyAsync` (`:33-39`) runs a raw `UPDATE "students" SET …`. As a result:

- It bypasses `AuditSaveChangesInterceptor`. `Student` is `IAudited`, so a write to it should produce an audit row.
- It does not set `updated_at`.
- It has no `deleted_at IS NULL` predicate.
- It is not atomic with `MarkReviewedAsync`.

---

### P2 — architecture and robustness

| # | Finding | Evidence |
|---|---|---|
| N9 | Authorization failures use `UnauthorizedAccessException`, which is the BCL IO type. They bypass `AuthorizationException` triage and IO catch filters swallow them. | `StudentCommands.cs:247-249`, `Session.cs SetActiveAsync` [verified] |
| N10 | Grade reads are not cycle-scoped, and the audit actor is a free string parameter. This is latent until the `IGradeStore` adapter lands. | `GradeStore.cs:64-91` [verified] |
| N11 | Unknown users return before hashing, so response time reveals which usernames exist. The lockout counter is also a non-atomic read-modify-write. | `LoginService.cs:83-108` [verified] |
| N12 | Navigation never cancels the previous page's load. `ActivatePageCommand` allows concurrent executions, and its token is never cancelled. | `ShellViewModel.cs` ctor and `OnNavigated` [verified] |
| N13 | UI-thread affinity is not enforced in three places: `WpfMessageService.Toast` raises on the caller's thread; `PageRegistry._overrideCache` is written after `ConfigureAwait(false)`; `AppSession` state is written the same way. | `Messaging.cs:90-105`, `Navigation.cs`, `Session.cs` [verified] |
| N14 | Exit, backup and restore lifecycle gaps: (a) `BackupAttempted` is set only after the backup completes; (b) `VACUUM INTO` writes the final name directly; (c) the manifest write is not atomic; (d) pre-restore copies are never pruned; (e) restore re-reads the source after validation; (f) `SessionEnding` is not handled. | `ShutdownCoordinator.cs:44-66`, `EncryptedBackupService.cs:48-108, 230-247` [verified / read] |
| N15 | `ImportCenterViewModel` calls `IStudentRepository` and `IAuditReader` directly, bypassing Application authorization and the unit. | `ImportCenterViewModel.cs:671-711, 751` [verified] |
| N16 | DI is not validated in production: `ValidateOnBuild` and `ValidateScopes` are off. Singletons capture transient repositories. `SqliteImportTarget` is a transient `IAsyncDisposable` held by the root provider. | `AppHostFactory.cs:49-71`, `AppComposition.cs:41-67`, `ServiceCollectionExtensions.cs:78` [read] |
| N17 | IDs mix `int` and `long`: `AuditableEntity.Id` is `int`, while the service contracts, `Absence.StudentId` and `ActorContext` use `long`. | `AuditableEntity.cs:27`, `Absence.cs:13` [read] |
| N18 | Import commit trusts caller-held `validRows`. There is no staged token, no re-validation, and committing twice runs the commit twice. | `ImportPipeline.cs:63-69, 351-397` [read] |
| N19 | `ReplaceByYearAsync` checks coverage and resolves owners outside the unit, one query per row. It also mutates the caller's `Absence` objects. | `AbsenceService.cs:237-264, 316-322` [verified] |
| N20 | The Electron importer flushes the worklist after commit, so it is lost on failure. Each row also gets an unprepared command and a natural-key probe. | `ElectronDbImporter.cs`, `SqliteImportTarget.cs:199-256, 501-545` [verified / read] |

### P3 — hygiene

**Rounding and import parsing**

- There are three `Round2` implementations, and the comment in `StudentRiskEngine.cs:4` is wrong for negative numbers.
- `ImportNormalizer` has these issues:
  - `"1,234"` parses as 1.234.
  - Only Excel serials between 20000 and 60000 are accepted as dates.
  - Each cell runs about 8 uncompiled regexes.
  - `NormalizeKey` duplicates `FoldArabic`.

**Validation**

- User-admin and settings code throw `StudentValidationException`.
- `SettingsMinService.SetAsync` stores any value without validation.
- The CorrespondenceService id fallback ignores the school year.

**UI**

- Hardcoded Arabic in XAML and VMs goes well beyond `UiText.cs`.
- `StudentProfileViewModel` never calls `MarkDirty()` and saves with `UpdatedBy: null`.
- The single-instance mutex is `Global\` and the second instance exits silently.

**Data access**

- `UpsertBulkAsync` loads every year's rows for the codes it receives.
- The Electron source DB is opened with a shared cache.

**Tests**

- More tests rely on timing: `StudentsListViewModelTests:196`, `ShutdownCoordinatorTests:31,86`, `ShellViewModelTests:382` and `DebouncerTests:62,88`.

**Performance**

- The key and pragmas are re-applied on every logical open, about 2.3 ms per query. That is acceptable.

### Areas that looked clean

- Domain and Application have no `DateTime.Now`, no sync-over-async, no `async void`, no culture-sensitive string operations and no EF leakage.
- Raw SQL quotes identifiers and passes values as parameters.
- FKs are `Restrict`, and the partial unique indexes respect soft delete.
- Key buffers are zeroed, and `keys.json` is written atomically.
- RTL and `AutomationProperties.Name` coverage is good.
- `PageViewModel` guarded commands are correct.

---

## 4. System design assessment

The layering is sound: Domain ← Application ← Infrastructure, with App as the composition root and ports and adapters at the boundaries. The existing review identifies multiple sources of truth as the main structural risk. Four component-level seams add to it:

1. **The transaction boundary is opt-in per component.** Some Infrastructure stores open their own contexts, and the App can call write ports directly. SQLite has a single writer, so this produces a deadlock rather than just a loss of atomicity (N1).
   - **Rule:** one write connection per unit, and no write ports in `Pencil2.App`.
2. **Session context is mutable global state with no change protocol** (N3, N4).
   - **Rule:** every context change follows *can leave → change → rebuild*. Logout is the same operation with an empty context.
3. **Database lifecycle has no owner.** Unlock, rotate, backup, restore and exit are spread across five classes with no shared gate (N14, P2.4).
   - **Rule:** one `DatabaseLifecycle` component with a process-wide gate.
4. **The audit guarantee is enforced by convention.** Raw SQL paths escape it (N8).
   - **Rule:** audited tables are written only through tracked entities, enforced by a source scan.

## 5. Recommended order

`docs/dotnet-migration/review-fixes-plan.md` turns these findings into ordered, test-first tasks.
