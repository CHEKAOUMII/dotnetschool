# Code review — school-architecture diff (Tasks 1–9)

**Date:** 2026-10-31 · **Scope:** `git diff 21f103b..HEAD` on branch `school-architecture` (the school-architecture task commits, Task 1 baseline through Task 9 backstop). The full `master...HEAD` diff is 1176 files because the branch carries an earlier WIP snapshot and vendored docs; the review covers the 113 task files (~13.4k insertions, minus the generated `0013` designer, the two blueprint docs, and binaries).

---

## 1. Context

- Commit: `3e1d371` (school-architecture: Task 9 Backstop, close, reopen, and expiry).
- Required reading applied: ground rules 1–11 of `school-architecture-plan.md`; decisions D-SA1, D-SA2, D-SA10–D-SA13; `.editorconfig` / `Directory.Build.props` (warnings-as-errors, recommended analyzers); previous review `docs/code-review-fetchers.md`.
- Build and tests: `pwsh dotnet/build.ps1` — **BUILD GREEN, 0 warnings, 0 errors**; **2,800 tests passed** (Domain 53, Application 1,405, Infrastructure 604, App 738), 0 failed. Note: the run executes the working tree, which contains unrelated uncommitted changes on top of `3e1d371`; all findings below were verified against the committed content (`git show HEAD:`) because several reviewed files are also modified in the working tree.
- Revision note (2026-10-31, second pass): after an external verdict challenged this report, every challenged claim was re-verified against `3e1d371`. F16 was withdrawn (wrong about the foreign-cycle path); F5, F4 and F8 were corrected; F17–F20 were added (one of them, F17, is a real defect the first pass missed). Locations in uncommitted working-tree code are cited only as evidence that the team is aware, never as reviewed behaviour.
- Previous-review overlap: none of the 2026-10-17 findings recur in this diff. The absence-module sync code was resolved by D-HP8, the VM command kit by D-HP11–D-HP14; in-memory teacher/staff paging remains a recorded plan follow-up, not a new finding.

## 2. Summary

Tasks 1–9 implement what they promised with the project's usual discipline — the closed-year rule lives in one gate (`AcademicWriteGuard`), backed by a SaveChanges backstop whose allowlist matches D-SA2 exactly; migration `0013` follows the pattern with a real upgrade test from `0012`; the docs (decisions, status, legal) were updated. One committed behaviour contradicts D-SA1 and needs a fix before this branch is trusted for year-end: an explicit close cannot end an active reopen window (`CloseYearAsync` early-returns because `closed_at` is set), so a reopened year stays writable until the window expires. Around the rules, the weaknesses are: the guard is injected as an optional parameter with a permissive fallback copied into 13 constructors (a fail-open default for a fail-closed rule), school-year format validation exists in five places with divergent rules, one new sync-over-async call was added in `StaffRecordsService.DeleteAbsence`, and the committed UI surfaces the read-only reason as a message while leaving the grade grid editable. Nothing found is a data-loss, privacy, or capability-authorization hole.

## 3. Findings

| ID | Severity | Confidence | Category | Location | Description |
|---|---|---|---|---|---|
| F1 | Medium | confirmed | practice | `dotnet/src/Pencil2.Application/Teachers/StaffService.cs:79` | `GetAwaiter().GetResult()` sync-over-async added in `DeleteAbsence` |
| F2 | Medium | confirmed | quality | `dotnet/src/Pencil2.Application/Teachers/StaffService.cs:75-91` | Closed-year check silently degrades to capability-only when the year cannot be resolved |
| F3 | Medium | confirmed | repetition | 13 constructors, see cluster C1 | Optional-guard + permissive fallback repeated 13×, with 3 redundant permissive snapshot types; fail-open default |
| F4 | Medium | confirmed | repetition | `dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs:488-497` and cluster C2 | School-year format validation duplicated in 5 places with divergent rules; non-stored malformed years surface as `YEAR_CLOSED`, stored malformed years bypass validation entirely |
| F5 | Medium | confirmed | practice | `dotnet/src/Pencil2.App/Grades/GradesViewModels.cs:119-137` | Read-only decision reaches the user only as a status message; the grid and Save button stay editable/enabled for a closed year |
| F17 | Medium | confirmed | quality | `dotnet/src/Pencil2.Application/Calendar/SchoolCalendarService.cs:76-79` | Explicit re-close of a reopened year is a no-op: `CloseYearAsync` early-returns because `closed_at` is set, so the reopen window stays open and the year stays writable, contradicting D-SA1 |
| F6 | Low | confirmed | quality | `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs:164` | `Evaluate` catches every non-OOM exception from `IActorProvider.Current` and maps it to `AUTH_REQUIRED`; `Require` propagates |
| F7 | Low | confirmed | quality | `dotnet/src/Pencil2.Infrastructure/Data/EfSchoolYearCalendarRepository.cs:184` | `state` column and `PersistedState` are write-only bookkeeping; the evaluator never reads them |
| F8 | Low | possible | quality | `dotnet/src/Pencil2.Domain/Calendar/SchoolYearStateEvaluator.cs:20` | Date-only overload substitutes local midnight *as UTC* for the reopen-window comparison — up to ~25 h off the actual instant; no production caller found |
| F18 | Low | confirmed | quality | `dotnet/src/Pencil2.Infrastructure/Data/SchoolCalendar.cs:29-52` | Natural close and reopen expiry persist only at refresh points (startup, sign-in, year switch, calendar changes); first evaluation does not persist, so a clock rollback inside a long-lived session can make a naturally closed year writable again |
| F19 | Low | possible | quality | `dotnet/src/Pencil2.Infrastructure/Data/SchoolCalendar.cs:21` | Before the first refresh the snapshot is a non-null empty snapshot whose default-date evaluation permits writes to the current year, so the D-SA2 "not loaded → refuse" state never occurs through this accessor |
| F9 | Low | confirmed | quality | `dotnet/src/Pencil2.Application/Calendar/SchoolCalendarService.cs:66,85` | Null-forgiving `(...)!` hides the upsert contract that makes the lookup non-null |
| F10 | Low | confirmed | quality | `dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs:171,196` | Meaningless `// Capability. delegation` residue comments; duplicate `ISchoolCalendar.CurrentSnapshot` alias |
| F11 | Low | confirmed | quality | `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:386-405` | `StatusMessage` keeps the stale "year closed" reason after the year becomes writable |
| F12 | Low | confirmed | quality | `dotnet/src/Pencil2.Application/Absences/AbsenceService.cs:444,688` | Empty-bulk path still uses the legacy `RequireWriteCycle()` gate while every other path uses the guard |
| F13 | Low | confirmed | quality | `dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs:139-145` | `SCHEMA_UNKNOWN_MIGRATION` code and its Arabic message are inline literals, not a constant or resx entry |
| F14 | Low | possible | practice | `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs:59-66` | Backstop installed on the two parameterless `SaveChanges` overloads only; `SaveChanges(bool)`/`SaveChangesAsync(bool, ct)` would bypass it (no caller today) |
| F15 | Low | confirmed | quality | `dotnet/src/Pencil2.Application/ImportCenter/GradesValidator.cs:156` | New `student!.FullName` null-forgiving relies on an earlier `continue` several blocks up |
| F20 | Low | confirmed | practice | `dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs:278-290` | Grade delete is id-only and never compares the fetched record's cycle with the actor's — pre-existing weakness made more visible by the new fetch, no current grade-page caller found |
| F16 | — | — | — | withdrawn | Originally claimed `StudentCommandService.UpdateAsync`/`DeleteAsync` proceed on foreign-cycle rows up to the backstop. Wrong: `EfStudentRepository.UpdateFieldsAsync`/`SoftDeleteByIdAsync` resolve through the cycle-scoped `ByIdAsync` (`EfStudentRepository.cs:433-441,464-473,877-886`) and return 0 — a foreign-cycle id is a no-op, nothing reaches the backstop. What remains is a service-level consistency note: the guard is skipped when the row cannot be resolved in the actor's cycle. |

### F17 — Explicit re-close does not close a reopened year (Medium, confirmed)

`SchoolCalendarService.cs:76-79` (at `3e1d371`): `CloseYearAsync` returns as soon as `existing?.ClosedAt.HasValue == true`. But `EfSchoolYearCalendarRepository.ReopenAsync` sets the reopen fields **without clearing `ClosedAt`** (`EfSchoolYearCalendarRepository.cs:169-176`), so every reopened year carries a `ClosedAt`. Re-closing it therefore hits the early return: `closed_at` stays, the reopen fields are not cleared, and `SchoolYearStateEvaluator` keeps the year `Reopened` (writable) until `reopen_until` passes. D-SA1 says "on an explicit close, the year is Closed again and the reopen fields are cleared" and decisions.md D-SA1 records "close is idempotent and clears reopen fields". The principal cannot end a reopen window early — the exact scenario the reopen feature exists for ("correct one grade, then it closes again"). The guard condition should treat an active reopen window (`ReopenUntil` in the future) as not-yet-closed; the working tree already contains an uncommitted fix of exactly this shape (`&& !existing.ReopenUntil.HasValue`), confirming the diagnosis — it needs to be committed with a test (the committed `CloseIsIdempotentWhenAlreadyClosed`, `SchoolCalendarServiceTests.cs:246`, seeds a closed year without a reopen window and cannot catch this).

### F5 — Committed UI keeps the closed-year grade sheet editable (Medium, confirmed)

At `3e1d371`, `GradesSheetsViewModel` evaluates the guard on load and puts the refusal into `StatusMessage` (`GradesViewModels.cs:119-137`), and the committed view binds that message to an InfoBar (`GradesSheetsView.xaml:114-115`) — so the reason *is* visible without clicking Save (the first version of this report wrongly said it needed a click). But the DataGrid stays editable and the Save button stays enabled: the committed XAML has no `IsReadOnly` binding and the save command has no predicate — a user can type into a closed year's cells and only learn at Save that nothing will persist (SaveAsync short-circuits with the reason). `DailyAbsencesView.xaml:25` binds `CanSave`, so its button does disable. Ground rule 11 wants read-only state and tooltips to come from the decision; the grade sheet half-does. The working tree contains uncommitted XAML completing this; land it (R5).

### F4 — Five school-year validators, divergent rules (Medium, confirmed)

See cluster C2. Two concrete consequences, both traced at `3e1d371`: (a) `ImportPipeline.cs:488-497` accepts a file-year like `2026/2029` (format-only check via `StudentValidation.RequireSchoolYear`), then the guard evaluates it — `SchoolYearCalendarSnapshot.GetState` calls `SchoolYearCalendar.CreateDefault`, `ParseYears` throws on the span, the snapshot reports Closed, and the user sees `YEAR_CLOSED` for what is a malformed year. (b) The refusal is *not* universal: `SchoolCalendarService.UpdateYearDatesAsync` (`SchoolCalendarService.cs:88-110`) never validates the year's format or span, so an admin can persist a `2026/2029` row, after which the snapshot reads the stored row (`ISchoolYearCalendarSnapshot` → `FindYear` hits before `CreateDefault`) and the guard allows writes to it like any open year. Single home in Domain `SchoolYearCalendar` (R3), applied at both entry points.

### F18 — Closure/expiry persist only at refresh points (Low, confirmed)

`SchoolCalendar.RefreshAsync` (`SchoolCalendar.cs:29-52`) is the only place natural close (`closed_at` write) and reopen-expiry settle; `SchoolYearCalendarSnapshot.GetState` (`ISchoolYearCalendarSnapshot.cs:66-84`) is pure. Consequence: in one long-lived session, a year that crosses its `end_date` evaluates Closed at the guard (writes refused), but `closed_at` is not persisted until the next refresh; if the system clock then moves back before any refresh, the year evaluates writable again. The recorded D-SA1 wording ("Expiry and natural close persist on every snapshot load and at sign-in") matches the implementation, while the plan's earlier "written the first time the year is evaluated" is stricter — worth one clarifying sentence in decisions.md. Note D-SA2 explicitly declares the system clock outside the threat model ("The lock prevents mistakes; it is not a security boundary against someone who controls … the system clock"), so this is a mistake-prevention gap, not a security one.

### F19 — The pre-refresh snapshot is permissive by default dates (Low, possible)

`SchoolCalendar.cs:21` initializes `_snapshot` to a non-null empty `SchoolYearCalendarSnapshot`. The backstop's fail-closed branch fires only when the accessor returns *null* (`ClosedYearBackstop.cs:60-65`), which never happens through this accessor; instead, `IsClosed` on the empty snapshot falls back to default dates for any well-formed year name — permissive for the current year before the first refresh. No production write path before startup refresh was established (migrations are DDL, seeding runs after refresh at `StartupCoordinator.cs:375-376`), so this stays Low: the empty state should either refuse or the decision line should say the pre-refresh window is permissive. The missing-accessor skip itself (`ClosedYearBackstop.cs:51`, tests/design-time) is recorded D-SA2 design and is not a finding.

### F20 — Grade delete never checks the record's cycle (Low, confirmed, pre-existing)

`GradeService.DeleteAsync` fetches the record to evaluate the closed-year rule but never compares `record.CycleCode` with the actor's cycle, and `EfGradeStore.DeleteAsync` deletes by id alone (`EfGradeStore.cs:278-290`, hard delete — `GradeRecord` is not `IAudited`). `SaveAsync` refuses a foreign-cycle record with `FORBIDDEN` (D-RF21) but the delete path does not, so a crafted id could delete another cycle's grade where the save would be refused. The shape predates this diff (the old `DeleteAsync` had no fetch at all), and no grade-page caller was found in `src/Pencil2.App` today — track it separately from this branch, but close the gap when the delete path is next touched.

### F1 — Sync-over-async in `StaffRecordsService.DeleteAbsence` (Medium, confirmed)

`dotnet/src/Pencil2.Application/Teachers/StaffService.cs:79` resolves the active year with
`_schoolYears?.GetActiveAsync(ct).GetAwaiter().GetResult()` — the exact pattern the stack rules ban on the UI path. No production code calls `StaffRecordsService` today (only tests), so nothing freezes now, but the next consumer inherits a thread-blocking call inside a service that the staff pages will call. Fix: make `DeleteAbsence` async and await `GetActiveAsync` (the repository call after it can become async too, matching D-HP8's shape), or give the service a synchronous year port. The existing `StaffRecordsServiceClosedYearTests` cover the year paths and will need `await` only.

### F2 — Fail-open year resolution in the same method (Medium, confirmed)

Same method, lines 75–91: when no `schoolYear` argument is passed and `_schoolYears` is null or returns nothing, the method falls back to `AccessPolicy.Require(_actor.Current, Capability.StaffWrite)` — no closed-year check, silently. The plan's follow-up list tolerates *id-only writes that cannot resolve a year* until the backstop, and the backstop does catch the soft delete at `SaveChanges`, but a guard that quietly downgrades is the opposite of D-SA2's fail-closed direction and of how the other Task 8 services behave. Fix: require the year (make the parameter mandatory once a caller exists) or throw when it cannot be resolved.

### F3 — Permissive-guard fallback duplicated 13× (Medium, confirmed)

See cluster C1. Beyond duplication, the pattern `IAcademicWriteGuard? guard = null` + `_guard = guard ?? new AcademicWriteGuard(actor, () => Permissive…)` means that if a service is ever constructed without DI (or the registration is dropped), the closed-year rule silently disappears instead of failing. The validators use the opposite convention (`_guard is not null` → skip the check entirely, `GradesValidator.cs:127`, `AbsencesValidator.cs:164-168`). Two fail-open conventions for the same business rule. Fix in R1.

### F6 — `AcademicWriteGuard.Evaluate` swallows too much (Low, confirmed)

`dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs:164`: `catch (Exception ex) when (ex is not OutOfMemoryException)` around `_actorProvider.Current` maps every failure — including genuine bugs such as `ObjectDisposedException` — to an `AUTH_REQUIRED` refusal, while `Require` (line ~196) lets the same call propagate. Catch only the expected signed-out exception; an unexpected provider failure should surface as an unexpected failure, per the D-EH classification.

### F7 — `state` column is write-only (Low, confirmed)

`SchoolYearRow.State` is written (`EfSchoolYearCalendarRepository.cs:72,85-87,123,175`), parsed back into `PersistedState` (:184), and never read by any decision — the evaluator always recomputes from dates, which is correct behaviour but makes the column and the `PersistedState` round-trip dead weight with drift potential for a future reader who trusts it. D-SA1 as recorded does list `state`, so this is a decision note, not a defect: either document the column as informational-only or drop it from the mapping and the decision.

### F8 — Reopen-window comparison can be evaluated at a synthetic instant (Low, possible)

`SchoolYearStateEvaluator.EvaluateState(calendar, today, utcNow: null)` (`SchoolYearStateEvaluator.cs:20`) substitutes `today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)` — local midnight *labelled* UTC — for the reopen-window comparison, which can differ from an actual-instant evaluation by the time of day plus the UTC offset (up to ~25 h). The production callers found (`SchoolCalendar.RefreshAsync`, `SchoolCalendarService`, the snapshot's `GetState`) all pass real instants through the `DateTimeOffset`/`DateTime`-UTC paths; no caller of the date-only default was found outside tests, hence "possible". Remove the implicit default (require the instant) or document it as test-only, so a future caller cannot get a shifted window by accident (R9).

### F9 — Null-forgiving returns in `SchoolCalendarService` (Low, confirmed)

`SchoolCalendarService.cs:66` and `:85` end with `(await _repo.GetByYearAsync(year, ct))!`. This is safe only because `CloseAsync`/`ReopenAsync` upsert a default row when the year is missing (`EfSchoolYearCalendarRepository.cs:100-110,155-165`) — a contract the `!` hides. Have the repository return the saved/mapped row from `CloseAsync`/`ReopenAsync` and drop both round-trips.

### F10 — Residue comments and API duplication (Low, confirmed)

`AcademicWriteGuard.cs:171` and `:196` carry `// Capability. delegation` — a meaningless leftover. `ISchoolCalendar.CurrentSnapshot` (`ISchoolCalendar.cs:10-11`) is a DIM alias "matching Task 9 blueprint specification" of the same `Snapshot` property; keep one name. Also note the snapshot DIM defaults (`ISchoolYearCalendarSnapshot.cs:12-27`): an implementor relying on them gets `Active` for a Preparing year — both shipped implementations override everything, but the defaults are a trap; consider making them abstract or documenting them as permissive-fallback-only.

### F11 — Stale read-only reason in `DailyAbsencesViewModel` (Low, confirmed)

`UpdateReadOnlyState` (`DailyAbsencesViewModel.cs:386-405`) writes the refusal reason into `StatusMessage` when the year is closed but never clears it when the year becomes writable; the InfoBar keeps showing «الموسم الدراسي مغلق…» until the next load overwrites it. Clear `StatusMessage` on the writable branch.

### F12 — Two gates in `AbsenceService` (Low, confirmed)

The empty-batch path of `SaveBulkAsync` (`AbsenceService.cs:444`) still calls the legacy private `RequireWriteCycle()` (`:688`) while every other path now routes through `_guard.Require`. D-SA11 says no rule is copied into a caller; fold the last call into the guard (the guard duplicate is also what the scanner's helper allowlist now carries).

### F13 — Inline startup error literals (Low, confirmed)

`StartupCoordinator.cs:139-145`: code `"SCHEMA_UNKNOWN_MIGRATION"` and its Arabic message are inline. Ground rule 10 puts user-facing text in resx (D-RF28 did this for `AUTH_REQUIRED`/`FORBIDDEN`/`CYCLE_REQUIRED`/`YEAR_CLOSED`). Add an `Errors.SCHEMA_UNKNOWN_MIGRATION` pair and a constant.

### F14 — Backstop missing on the `acceptAllChangesOnSuccess` overloads (Low, possible)

`Pencil2DbContext.cs:59-66` overrides `SaveChanges()` and `SaveChangesAsync(ct)` only. `SaveChanges(bool)` and `SaveChangesAsync(bool, ct)` would save without the backstop. A grep found no callers of those overloads in src or tests, so this is latent — add the overrides or a comment documenting the constraint.

### F15 — `student!` in `GradesValidator` (Low, confirmed)

`GradesValidator.cs:156` adds `student!.FullName`. The row is skipped at `:113` when the student is missing, so the value is non-null, but the `!` sits ~40 lines below the guarantee with the new guard block in between — easy to break with an inserted early return. Prefer restructuring so the compiler sees the guarantee, or a local non-null.

## 4. Repetition clusters

**C1 — Permissive guard fallback (13 sites + 3 redundant types).** `_guard = guard ?? new AcademicWriteGuard(actor, () => Permissive…)` at `AbsenceService.cs:68`, `CorrespondenceService.cs:38`, `GradeStore.cs:164`, `GradeImportUndoService.cs:64`, `ImportPipeline.cs:270`, `OrientationService.cs:251` and `:383`, `ProfileService.cs:166`, `StudentCommands.cs:41`, `TeacherService.cs:96`, `StaffService.cs:42`, `CompensationService.cs:61`, `StaffAttendanceService.cs:68`. Redundant file-scoped types duplicating the shared `PermissiveSchoolYearCalendarSnapshot`: `PermissiveAbsenceCalendarSnapshot` (`AbsenceService.cs:775-778`), `PermissiveCalendarSnapshot` (`GradeStore.cs:272-275`), `PermissiveUndoCalendarSnapshot` (`GradeImportUndoService.cs:212-215`). Single home: `PermissiveSchoolYearCalendarSnapshot.Instance` as an explicit test composition choice, with the guard a **required** constructor dependency in production types (R1).

**C2 — School-year format validation (5 sites, divergent).** `SchoolYearCalendar.ParseYears` (Domain — format *and* `endYear = startYear + 1`), `StudentValidation.RequireSchoolYear` (`StudentValidation.cs:36` — format only), `OrientationImportValidator.IsValidSchoolYear` (`OrientationService.cs:280-282` — format only), `AbsenceService.RequireSchoolYear` (`AbsenceService.cs:755` — non-empty only), `AppSession.IsValidSchoolYear` (`Session.cs:128` — delegates to StudentValidation). Single home: `SchoolYearCalendar` in Domain (a `TryParse` plus thin `Require` adapters per exception type); the pre-existing copies predate this diff, but the diff added a stricter rule without consolidating, and F4 shows the drift biting at both entry points.

**C3 — Read-only decision state in view models (2 sites).** The `IsReadOnly` + `ReadOnlyReason` + evaluate-and-apply trio: `DailyAbsencesViewModel.cs:375-405`, `GradesSheetsViewModel.cs:47-58` and `:119-137` (plus the save-guard at `:153`). Task 12 will add a calendar page and Tasks 15/17 make more pages read-only — a `PageViewModel` helper (e.g. `ApplyWriteDecision(intent)` maintaining both properties) keeps the third copy from being written by hand.

**C4 — `YEAR_CLOSED` pipeline refusals (3 sites).** `ImportPipeline.cs:354-365` (destination year), `:480-507` (file-metadata year), `:700-710` (commit re-check) repeat the same evaluate → `Failed(new ImportFailure(YearClosed, …))` shape. One private `FailedYearClosed(decision, fileName)` helper.

## 5. Refactoring plan

Ordered so each step is safe on its own; **R0–R4 are the five to do first.**

- **R0 (S) — Fix explicit re-close of a reopened year.** Change the `CloseYearAsync` early-return to treat an active reopen window as open (`existing?.ClosedAt.HasValue == true && !existing.ReopenUntil.HasValue`, as the working tree already sketches), add a re-close-after-reopen test asserting the fields clear and the state evaluates Closed. Behaviour change aligns the code with the already-recorded D-SA1, so no new decision line is needed. Fixes F17.
- **R1 (M) — Require the guard; one permissive instance for tests.** Make `IAcademicWriteGuard` a required constructor parameter on the 13 production services (DI already registers it, `AppComposition.cs:82`); tests that need the permissive behaviour pass `PermissiveSchoolYearCalendarSnapshot.Instance` (or a factory) explicitly. Deleting the fallback — not merely testing the DI registration — is what removes the fail-open path. Touches the 13 constructors and their test call sites. Fixes F3/C1.
- **R2 (S) — Async, fail-closed `DeleteAbsence`.** Await the year resolution; refuse when unresolvable. Touches `StaffService.cs` and `StaffRecordsServiceClosedYearTests`. Fixes F1, F2.
- **R3 (S) — One school-year validator.** Expose `SchoolYearCalendar.TryParse`; re-point `ImportPipeline.cs:488-497` at it (removes the try/catch-bool and the mislabeled `YEAR_CLOSED`) and add format/span validation to `UpdateYearDatesAsync` (F4b); leave the legacy copies' public signatures as thin wrappers for a later task. Fixes F4, part of C2.
- **R4 (S) — Guard hygiene.** Narrow the `Evaluate` catch to the expected signed-out exception; delete the residue comments; drop or adopt the `CurrentSnapshot` alias; abstract the snapshot DIM defaults. Touches `AcademicWriteGuard.cs`, `ISchoolCalendar.cs`, `ISchoolYearCalendarSnapshot.cs`. `AcademicWriteGuardTests` cover both paths. Fixes F6, F10.
- **R5 (S) — Commit the read-only XAML and clear the stale reason.** Land the already-written view changes (grade sheet `IsReadOnly`, reason tooltips) and clear `StatusMessage` on the writable branch (`DailyAbsencesViewModel.cs:386-405`). Fixes F5, F11. *(Note: the XAML edits already exist uncommitted in the working tree; they belong to their owner to commit.)*
- **R6 (M) — `PageViewModel` read-only helper.** Extract C3's trio; migrate the two VMs; Task 12's calendar page adopts it from birth. Needs the `DailyAbsencesViewModelClosedYearTests`/`GradesSheetsViewModelClosedYearTests` equivalents as a harness. Fixes C3.
- **R7 (S) — Deduplicate the pipeline's `YEAR_CLOSED` blocks.** Pure extraction; `ImportPipelineClosedYearTests` cover all three sites. Fixes C4.
- **R8 (S) — Backstop coverage or documented constraint for the remaining `SaveChanges` overloads.** Add the two overrides plus one backstop test. Fixes F14.
- **R9 (S) — One clock convention for the evaluator.** Remove or document the date-only default instant; route reopen-window comparisons through UTC only; add a boundary test at the offset edge. Fixes F8.
- **R10 (S) — Decide the `state` column's fate.** Either drop it (with a D-SA1 amendment) or document it as informational and remove the `PersistedState` round-trip. Fixes F7.
- **R11 (S) — Persistence-timing note and/or first-evaluation persist.** Cheapest: one clarifying sentence in D-SA1 recording that persistence happens at snapshot loads (matching F18). Stronger: persist natural close at first evaluation from the snapshot path, accepting an extra write on read paths. Fixes F18.
- **R12 (S) — Empty-snapshot refusal or decision note.** Either make the pre-refresh empty snapshot refuse year-scoped writes (true fail-closed) or record in D-SA2 that the pre-refresh window evaluates default dates. Fixes F19.
- **R13 (backlog) — Cycle check on grade delete.** Compare the fetched record's cycle with the actor's and refuse with `FORBIDDEN`, mirroring D-RF21's save rule; separate ticket since the shape predates this branch. Fixes F20.

## 6. Good as is

- `ClosedYearBackstop` (`ClosedYearBackstop.cs`): checks original *and* current `SchoolYear` on Modified entries, fails closed with no snapshot, runs before timestamp stamping, and `ClosedYearBackstopTests.EveryYearScopedEntityIsCoveredOrAllowlisted` reflects over the EF model so a new year-scoped entity cannot sneak in.
- Migration `0013_SchoolYears` follows the `yyyyMMddHHmmss_NNNN_PascalName` pattern with a genuine upgrade test from `0012` (`SchoolYearsMigrationTests.cs:19`).
- The Task 4 scanner (`ApplicationAuthorizationArchitectureTests.cs`): write-by-default with read prefixes + `[ReadOnlyOperation]`, scanner-fails-on-sample tests, and allowlist entries that each carry a reason. Its heuristic nature is a plan-accepted limitation (Roslyn listed as an optional follow-up).
- `SingleInstanceService` matches Task 3 exactly: SHA-256 of the normalized folder path, invariant upper-casing, `UnauthorizedAccessException` as "already running", and a constructor seam for tests.
- `AppSession.InitializeAfterLoginAsync` implements the D-SA1 default-year rule faithfully and is tested for the August-rollover and empty-calendar cases (`AppSessionTests.cs:360,398`).
- Snapshot refresh discipline: the calendar snapshot is loaded right after migrations before seeding (`StartupCoordinator.cs:144-149`, seeding at `:375-376`) and refreshed inside the same call that changes it (`SchoolCalendarService`), per ground rule 9.
- Test quality across the ~20 new test files: behaviour-asserting, no underscores, real-SQLCipher backstop tests, `FakeTimeProvider`-style clocks.
- Docs discipline: D-SA1/D-SA2/D-SA10–13 recorded, status.md per-task counts, release note for the closed-year behaviour, QuestPDF license record.

## 7. Not verified

- UI rendering: neither theme, RTL layout, nor the read-only tooltips were exercised visually (the committed diff contains no XAML changes; the working tree's uncommitted XAML was not reviewed).
- The single-instance mutex under real multi-user Windows sessions (unit-tested names and the access-denied path only).
- QuestPDF print sharpness and the spike page — gated on the owner's visual sign-off per D-SA10; `legal.md` records the pending state.
- Close/reopen/expiry end-to-end through the running app against a real SQLCipher database (covered by service/infrastructure tests, not a manual run); in particular no manual run of a session left open across 31 July (F18's scenario).
- A production write path that executes before the startup snapshot refresh (F19 is therefore rated possible, not confirmed).
- Behaviour of the working tree's uncommitted changes (excluded from the review; the build/test run necessarily included them).
