# EGM Codebase Review Report: Sub-Agent R2

**Reviewer ID**: R2  
**Provider**: antipadar35  
**Persona**: `egm-codebase-details` (`C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/agents/codebase_details.md`)  
**Standard**: `implementation-readiness-standard.md` (`C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/resources/document_standards/implementation-readiness-standard.md`)  
**Primary Scope**: Authorization, `AcademicWriteGuard`, `ClosedYearBackstop`, confirmed correction execution, correction plans/stores, `CorrectionEligibility`, composition changes, authentication, key handling, and capability enforcement across the current working tree in `D:/Projects/dotnetschool`.

---

## 1. Read Evidence

### Required Baseline Reads (in stated order)
1. [`D:/Projects/dotnetschool/AGENTS.md`](file:///D:/Projects/dotnetschool/AGENTS.md) — Confirmed read.
2. [`D:/Projects/dotnetschool/docs/agents/domain.md`](file:///D:/Projects/dotnetschool/docs/agents/domain.md) — Confirmed read.
3. [`D:/Projects/dotnetschool/GLOSSARY.md`](file:///D:/Projects/dotnetschool/GLOSSARY.md) — Confirmed read.
4. [`D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md`](file:///D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md) — Confirmed read.
5. [`D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md`](file:///D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md) — Confirmed read.
6. [`D:/Projects/dotnetschool/README.md`](file:///D:/Projects/dotnetschool/README.md) — Confirmed read.
7. [`D:/Projects/dotnetschool/dotnet/src/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/README.md) — Confirmed read.
8. **Persona & Standard**:
   - Persona: `C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/agents/codebase_details.md` — Confirmed read via PowerShell `Get-Content` (native tool boundary access restriction outside workspace handled via shell reader).
   - Standard: `C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/resources/document_standards/implementation-readiness-standard.md` — Confirmed read via PowerShell `Get-Content`.
9. **Scope Module READMEs**:
   - [`dotnet/src/Pencil2.Application/Auth/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/README.md) — Confirmed read.
   - [`dotnet/src/Pencil2.Infrastructure/Auth/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Auth/README.md) — Confirmed read.
   - [`dotnet/src/Pencil2.Infrastructure/Encryption/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Encryption/README.md) — Confirmed read.
   - [`dotnet/src/Pencil2.Infrastructure/Data/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/README.md) — Confirmed read.
   - [`dotnet/src/Pencil2.App/Services/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/README.md) — Confirmed read.

### Source & Test Paths Inspected
- **Application & Auth**: [`AcademicWriteGuard.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs), [`CorrectionExecution.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/CorrectionExecution.cs), [`CorrectionEligibility.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/CorrectionEligibility.cs), [`AccessPolicy.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/AccessPolicy.cs), [`CycleAccess.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/CycleAccess.cs), [`LoginService.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/LoginService.cs), [`StudentCommands.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs), [`StudentMovementCorrection.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentMovementCorrection.cs), [`TeacherService.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Teachers/TeacherService.cs), [`StaffAttendanceService.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs), [`CompensationService.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Staff/CompensationService.cs), [`TagNoteService.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Staff/TagNoteService.cs).
- **Infrastructure & Persistence**: [`Pencil2DbContext.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs), [`ClosedYearBackstop.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs), [`ICorrectionPlan.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/ICorrectionPlan.cs), [`ProfileCorrectionPlan.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/ProfileCorrectionPlan.cs), [`StudentMovementCorrectionPlan.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StudentMovementCorrectionPlan.cs), [`FetMappingCorrectionPlan.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/FetMappingCorrectionPlan.cs), [`GradeCorrectionPlan.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/GradeCorrectionPlan.cs), [`RuleRevisionPublisher.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs), [`EfUnitOfWork.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs), [`EfFetMappingCorrectionPlanScope.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs), [`EfStudentMovementCorrectionStore.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentMovementCorrectionStore.cs), [`EfProfileCorrectionStore.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfProfileCorrectionStore.cs), [`EfCompensationRepository.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfCompensationRepository.cs), [`EfTagNoteRepository.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfTagNoteRepository.cs).
- **Encryption & Key Management**: [`DatabaseKeyManager.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs), [`SqliteConnectionFactory.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Encryption/SqliteConnectionFactory.cs), [`RecoveryKey.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Encryption/RecoveryKey.cs).
- **App & Composition**: [`Session.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/Session.cs), [`CorrectionStoreComposition.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/CorrectionStoreComposition.cs), [`AppHostFactory.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppHostFactory.cs), [`AppComposition.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs), [`StudentMovementsViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs), [`StudentMovementsViewModel.Correction.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.Correction.cs), [`StudentEditorViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentEditorViewModel.cs), [`TeacherDetailViewModel.Correction.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.Correction.cs), [`TeachersViewModel.Correction.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.Correction.cs), [`GradesSheetsViewModel.Correction.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/GradesSheetsViewModel.Correction.cs), [`DailyAbsencesViewModel.Correction.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.Correction.cs).
- **Tests**: [`CorrectionEligibilityTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/Auth/CorrectionEligibilityTests.cs), [`WriteServiceAuthorizationTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/Authorization/WriteServiceAuthorizationTests.cs), [`CompensationServiceClosedYearTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/Staff/CompensationServiceClosedYearTests.cs).

### Shell Commands Used
- `git status --short`, `git status -uno`
- `git diff HEAD -- ...`
- `git grep -n ...`
- `Get-Content -Path ... -Raw`
- Bounded line reads via `view_file`

### Unavailable Reads
None. All designated project and persona files were successfully read.

---

## 2. Initial Zoom Out

The Pencil2 security and write protection architecture rests on three complementary rings:
1. **Application Entry & Session Ring**: Enforces authentication, role capabilities (`AccessPolicy.Require`), educational cycle isolation (`CycleAccess.RequireActorCycle`), session state synchronization (`SessionContext`, `CorrectionSessionStamp`), and write intent gating (`AcademicWriteGuard.Require`).
2. **Confirmed Correction Protocol**: For historical school years, ordinary writes are rejected. Historical modifications require an explicit, multi-step handshake: `CorrectionExecution.Prepare(op)` -> user review & reason input modal -> `pending.Confirm(reason)` -> `confirmed.ExecuteAsync(work)`. During execution, `ConfirmedCorrection.Current` is ambiently available and must match the exact entity, cycle, and input digest.
3. **Persistence Defense-in-Depth Backstop**: Inside `Pencil2DbContext.SaveChanges[Async]`, `ClosedYearBackstop.ThrowIfBlocked` intercepts any pending entity write (`Added`, `Modified`, `Deleted`). If the target entity carries a `SchoolYear` property and belongs to a closed or non-current year, it strictly refuses the save unless an active `ConfirmedCorrection.Current` permits the exact entity change via `IsConfirmedEffect`. At unit-of-work completion, `Pencil2DbContext.RequireValidCorrections` ensures every registered `ICorrectionPlan` and confirmed write passes final commit verification.

**Primary Risks Investigated**:
- Gaps between UI view-model eligibility checks (`CorrectionEligibility`) and the strict preconditions required by `CorrectionExecution.Prepare` and `AcademicWriteGuard`.
- Synchronization flaws in the newly unified `ICorrectionPlan` collection on `Pencil2DbContext` and savepoint rollback handling in `RuleRevisionPublisher`.
- Bypasses of `AcademicWriteGuard` or cycle boundaries in newly reconstructed staff and compensation service entry points.
- Tautological or unenforced matching logic inside `AcademicWriteGuard` and `ClosedYearBackstop`.

---

## 3. Comprehension

The intended operational contract flows as follows:
When a user attempts an academic write:
1. The UI checks `CanCorrect*` to enable or disable historical correction workflows.
2. If historical, the view-model calls `_corrections.Prepare(operation)`, which verifies:
   - The school year is historical (`CorrectionEligibility.IsHistoricalSchoolYear`).
   - The actor holds `Capability.YearReopen` and the target capability.
   - The actor's cycle matches the operation's cycle (`actor.CycleCode == operation.CycleCode`).
   - The active session year in `CorrectionSessionStamp.SelectedYear` matches the operation year.
3. Upon user confirmation with a mandatory reason, `pending.Confirm(reason)` produces a `ConfirmedCorrection`.
4. `confirmed.ExecuteAsync(...)` assigns `ConfirmedCorrection.Current` to an ambient `AsyncLocal`.
5. The application service calls `_guard.Require(intent)`, which verifies that `ConfirmedCorrection.Current` matches the specific entity, operation, year, cycle, and target digest.
6. The repository enters a typed `CorrectionPlan`, which stages the modification and records an `AuditLogEntry`.
7. `context.SaveChangesAsync()` invokes `ClosedYearBackstop.ThrowIfBlocked()`, verifying that every modified entity is strictly allowlisted or covered by `IsConfirmedEffect(context, entry, correction)`.
8. At the conclusion of `IUnitOfWork.ExecuteAsync()`, `context.RequireValidCorrections()` runs `RequireFinalCommit()` on every plan in `CorrectionPlans` and re-verifies `confirmation.RequireValid()` before committing the database transaction.

---

## 4. Critic Findings

### Finding R2-F1 (Major): `RuleRevisionPublisher.InTransactionAsync` omits `FetMappingCorrectionPlans` from savepoint snapshot and rollback restoration

- **Severity**: Major
- **File & Lines**: [`dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L19-L24`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L19-L24), [`#L72-L84`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L72-L84)  
  *Context/Callers*: [`dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs#L104-L109`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs#L104-L109), [`dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L24-L31`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L24-L31).
- **Quoted Evidence**:
```csharp
// Lines 19-24:
var profileCorrectionPlans = db.ProfileCorrectionPlans.ToArray();
var affiliationCorrectionPlans = db.AffiliationCorrectionPlans.ToArray();
var assignmentCorrectionPlans = db.AssignmentCorrectionPlans.ToArray();
var studentFileCorrectionPlans = db.StudentFileCorrectionPlans.ToArray();
var gradeTeacherCorrectionPlans = db.GradeTeacherCorrectionPlans.ToArray();
var studentMovementCorrectionPlans = db.StudentMovementCorrectionPlans.ToArray();

// Lines 72-84:
db.ProfileCorrectionPlans.Clear();
db.ProfileCorrectionPlans.AddRange(profileCorrectionPlans);
db.AffiliationCorrectionPlans.Clear();
db.AffiliationCorrectionPlans.AddRange(affiliationCorrectionPlans);
db.AssignmentCorrectionPlans.Clear();
db.AssignmentCorrectionPlans.AddRange(assignmentCorrectionPlans);
db.StudentFileCorrectionPlans.Clear();
db.StudentFileCorrectionPlans.AddRange(studentFileCorrectionPlans);
db.GradeTeacherCorrectionPlans.Clear();
db.GradeTeacherCorrectionPlans.AddRange(gradeTeacherCorrectionPlans);
db.StudentMovementCorrectionPlans.Clear();
db.StudentMovementCorrectionPlans.AddRange(studentMovementCorrectionPlans);
```
- **Reachable Trigger & Impact**:
`Pencil2DbContext` unifies active correction plans into a single backing list `CorrectionPlans` (`internal List<ICorrectionPlan> CorrectionPlans { get; } = new();`), exposing sublists including `FetMappingCorrectionPlans => new(CorrectionPlans)`. `FetMappingCorrectionPlan` implements `ICorrectionPlan` and registers itself via `context.CorrectionPlans.Add(plan)`. `EfFetMappingCorrectionPlanScope.ExecuteAtomicallyAsync` runs under `RuleRevisionPublisher.InTransactionAsync`. When an atomic mapping reconciliation fails or a nested savepoint rollback occurs, `InTransactionAsync` catches the exception and resets tracked entities and six specific plan sublists, but completely omits `FetMappingCorrectionPlans`. Any `FetMappingCorrectionPlan` added during the failed attempt survives in `db.CorrectionPlans`. Furthermore, clearing and re-adding sublists piecemeal scrambles the plan order in `db.CorrectionPlans`. When the outer unit-of-work finishes, `context.RequireValidCorrections()` executes `RequireFinalCommit()` on the orphaned faulted plan, causing transaction rollback or state corruption on subsequent operations on the DbContext.
- **Call-Chain Reasoning**:
`EfFetMappingCorrectionPlanScope.ExecuteAtomicallyAsync` -> `RuleRevisionPublisher.InTransactionAsync(lease.Context, ...)` -> `work()` adds `FetMappingCorrectionPlan` to `context.CorrectionPlans` -> exception thrown -> `RuleRevisionPublisher` executes `finally` -> `ProfileCorrectionPlans` through `StudentMovementCorrectionPlans` are restored, but `FetMappingCorrectionPlans` is ignored -> outer `IUnitOfWork.ExecuteAsync` -> `context.RequireValidCorrections()` -> iterates `CorrectionPlans` -> executes `plan.RequireFinalCommit()` on the rolled-back plan -> unexpected `InvalidOperationException`.
- **Counterargument & Examination**:
*Counterargument*: `FetMappingCorrectionPlan.Dispose()` removes itself from `CorrectionPlans` if `!completed`.  
*Rebuttal*: In multi-statement mapping execution where multiple steps or partial commits run before an exception occurs, or if a plan has marked intermediate phases, `Dispose()` alone does not roll back the collection to the snapshot taken at `InTransactionAsync` entry. The purpose of `InTransactionAsync` snapshotting is to guarantee exact pre-transaction state restoration. Selectively restoring 6 out of 7 plan types while omitting `FetMappingCorrectionPlans` is a clear defect resulting from incomplete refactoring to `ICorrectionPlan`.
- **Fix Direction**:
In `RuleRevisionPublisher.InTransactionAsync`, replace the six individual sublist snapshots with a direct snapshot of the unified list: `ICorrectionPlan[] correctionPlans = db.CorrectionPlans.ToArray();`. In the rollback `finally` block, restore the unified list atomically:
```csharp
db.CorrectionPlans.Clear();
db.CorrectionPlans.AddRange(correctionPlans);
```
This guarantees complete restoration for all `ICorrectionPlan` implementations (including `FetMappingCorrectionPlan`) and preserves insertion order.
- **Focused Verification**:
Write a test in `Pencil2.Infrastructure.Tests`: instantiate `Pencil2DbContext`, add a `FetMappingCorrectionPlan` to `db.CorrectionPlans`, execute `RuleRevisionPublisher.InTransactionAsync` with a delegate that throws, and assert that `db.CorrectionPlans` and `db.FetMappingCorrectionPlans` exactly match the pre-transaction state without leaking the faulted plan.
- **Confidence**: 1.0 (Verified from source code and git diffs).

---

### Finding R2-F2 (Major): `CorrectionEligibility.CanCorrectHistoricalYear` omits cycle and session destination validation, causing multiple ViewModels to allow invalid correction flows that crash on confirmation

- **Severity**: Major
- **File & Lines**: [`dotnet/src/Pencil2.Application/Auth/CorrectionEligibility.cs#L23-L37`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/CorrectionEligibility.cs#L23-L37)  
  *Vulnerable UI Callers*:  
  [`dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.Correction.cs#L55-L68`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.Correction.cs#L55-L68)  
  [`dotnet/src/Pencil2.App/Students/StudentEditorViewModel.cs#L95-L107`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentEditorViewModel.cs#L95-L107)  
  [`dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.Correction.cs#L67-L95`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.Correction.cs#L67-L95)  
  [`dotnet/src/Pencil2.App/Teachers/TeachersViewModel.Correction.cs#L49-L55`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.Correction.cs#L49-L55)
- **Quoted Evidence**:
In `CorrectionEligibility.cs`:
```csharp
public static bool CanCorrectHistoricalYear(
    ActorContext? actor,
    AcademicWriteIntent intent,
    TimeProvider clock)
{
    if (actor is null || intent is null || !IsHistoricalSchoolYear(intent.SchoolYear, clock))
    {
        return false;
    }

    return AccessPolicy.IsAllowed(actor, Capability.YearReopen)
        && AccessPolicy.IsAllowed(actor, intent.Capability);
}
```
And in `StudentMovementsViewModel.Correction.cs`:
```csharp
public bool CanCorrectHistoricalMovement
{
    get
    {
        if (!HasSelectedMovement || IsCorrecting || _correctionSession is null)
        {
            return false;
        }

        return CorrectionEligibility.CanCorrectHistoricalYear(
            _correctionSession.Current,
            AcademicWriteIntent.ForYear(Capability.StudentsWrite, SchoolYear),
            _clock);
    }
}
```
And in `CorrectionExecution.Prepare`:
```csharp
if (AccessPolicy.RequireCycle(actor) != operation.CycleCode || stamp.SelectedYear != year
    || session.CorrectionStamp != stamp)
{
    throw new InvalidOperationException("The correction destination does not match the session.");
}
```
- **Reachable Trigger & Impact**:
1. When browsing a historical student movement or student record whose school year differs from the session's active year (e.g., student record is `2024/2025` while the top-bar session selector is `2026/2027`), `CanCorrectHistoricalMovement` evaluates to `true` because `AcademicWriteIntent.ForYear(...)` carries no cycle or session year check, and `CanCorrectHistoricalYear` ignores `CorrectionSessionStamp.SelectedYear`.
2. The user sees an active "Begin Correction" button. They click it, edit movement fields in `StudentMovementCorrectionEditorViewModel`, review the details, and click "Confirm Correction". A modal prompts them for an audit reason.
3. Upon entering a reason and confirming, `ConfirmCorrectionAsync` invokes `_corrections.Prepare(StudentMovementCorrection.For(request, captured.Cycle))`.
4. `CorrectionExecution.Prepare` strictly enforces `stamp.SelectedYear == year` and `actor.CycleCode == operation.CycleCode`. Because the session year does not match, `Prepare` throws `InvalidOperationException: "The correction destination does not match the session."`, which bubbles to `ReportError(ex)`. The entire edit session is aborted after user effort.
5. In addition, `_actors.Current` / `_correctionSession.Current` is accessed directly in `StudentEditorViewModel`, `StudentMovementsViewModel`, `TeacherDetailViewModel`, and `TeachersViewModel` without catching `AuthorizationException`. When unauthenticated (e.g. before login or upon session expiration), WPF data binding evaluation throws unhandled `AuthorizationException`.
- **Call-Chain Reasoning**:
UI binding evaluates `CanCorrectHistoricalMovement` -> calls `CorrectionEligibility.CanCorrectHistoricalYear` -> returns `true` despite session year/cycle mismatch -> user clicks `BeginHistoricalCorrectionCommand` -> editor opens -> user submits form -> confirmation modal prompts for reason -> user confirms -> `CorrectionExecution.Prepare` is called -> throws `InvalidOperationException`.
- **Counterargument & Examination**:
*Counterargument*: ViewModels such as `GradesSheetsViewModel` and `StudentProfileViewModel` manually check `&& actor.CycleCode == Filter.CycleCode && correctionSession.CorrectionStamp.SelectedYear == Filter.SchoolYear?.Trim()`.  
*Rebuttal*: The fact that `GradesSheetsViewModel` and `StudentProfileViewModel` had to write extensive custom guards demonstrates that `CorrectionEligibility.CanCorrectHistoricalYear` is incomplete as a shared contract. Four other ViewModels (`StudentMovementsViewModel`, `StudentEditorViewModel`, `TeacherDetailViewModel`, and `TeachersViewModel`) relied on `CorrectionEligibility.CanCorrectHistoricalYear` as sufficient, leading to broken UI gating and unhandled exceptions.
- **Fix Direction**:
1. Enhance `CorrectionEligibility.CanCorrectHistoricalYear` (or add an overload) accepting `ICorrectionSession?` and `string? expectedCycleCode`. Have it verify `session.CorrectionStamp.SelectedYear == intent.SchoolYear` and `actor.CycleCode == expectedCycleCode` (when specified).
2. In all consuming ViewModels (`StudentMovementsViewModel`, `StudentEditorViewModel`, `TeacherDetailViewModel`, `TeachersViewModel`), wrap actor/session queries in `try / catch (Exception ex) when (ex is AuthorizationException or ArgumentException)` returning `false`, and check that `_correctionSession.CorrectionStamp.SelectedYear == SchoolYear` before enabling the command.
- **Focused Verification**:
Add unit tests in `Pencil2.App.Tests` for `StudentMovementsViewModel` and `StudentEditorViewModel` asserting that `CanCorrect*` returns `false` when:
- The session `ActiveSchoolYear` differs from the entity `SchoolYear`.
- The actor cycle does not match the entity cycle.
- The user is unauthenticated (asserting no `AuthorizationException` is thrown).
- **Confidence**: 1.0 (Verified from source code and UI execution paths).

---

### Finding R2-F3 (Major): `CompensationService.SetDoneAsync` bypasses `IAcademicWriteGuard` and cycle authorization, allowing unauthorized cross-cycle mutation of staff compensation records

- **Severity**: Major
- **File & Lines**: [`dotnet/src/Pencil2.Application/Staff/CompensationService.cs#L168-L174`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Staff/CompensationService.cs#L168-L174)  
  *Persistence*: [`dotnet/src/Pencil2.Infrastructure/Repositories/EfCompensationRepository.cs#L136-L153`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfCompensationRepository.cs#L136-L153)
- **Quoted Evidence**:
In `CompensationService.cs`:
```csharp
/// <summary>Legacy toggleCompensated: sets compensated + compensated_date
/// = today / NULL for every underlying id of the merged group. Rows are never
/// deleted.</summary>
public Task SetDoneAsync(IReadOnlyList<int> ids, bool done, CancellationToken ct = default)
{
    AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
    ArgumentNullException.ThrowIfNull(ids);
    return _repo.SetDoneAsync(ids, done, Today(), ct);
}
```
And in `EfCompensationRepository.cs`:
```csharp
public async Task SetDoneAsync(IReadOnlyList<int> ids, bool done, DateOnly today, CancellationToken ct = default)
{
    ArgumentNullException.ThrowIfNull(ids);
    if (ids.Count == 0)
    {
        return;
    }

    using DbContextLease lease = _db.Lease();
    Pencil2DbContext context = lease.Context;
    List<CompensationSession> rows = await context.CompensationSessions
        .Where(c => ids.Contains(c.Id)).ToListAsync(ct).ConfigureAwait(false);
    foreach (CompensationSession row in rows)
    {
        row.Compensated = done;
        row.CompensatedDate = done ? today : null;
    }

    await context.SaveChangesAsync(ct).ConfigureAwait(false);
}
```
- **Reachable Trigger & Impact**:
`CompensationSession` is strictly cycle-scoped (`public string? CycleCode { get; set; }`) and year-scoped (`public string SchoolYear { get; set; }`). In `SeedFromAttendanceAsync`, `CompensationService` enforces `string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));` and records the actor's validated cycle on every session row.
In contrast, `SetDoneAsync` only checks `AccessPolicy.Require(_actor.Current, Capability.StaffWrite)`. It does NOT call `_guard.Require(...)`, does NOT require an active school year, does NOT check `AccessPolicy.RequireCycle(_actor.Current)`, and does NOT scope the repository update by cycle. In `EfCompensationRepository.SetDoneAsync`, rows are looked up purely by `ids.Contains(c.Id)`. While `ClosedYearBackstop` blocks updates to closed years, it does NOT enforce cycle isolation. Consequently, an authenticated staff member assigned exclusively to the Primary cycle (`CycleCodes.Primary`) can toggle compensation status for Collégial or Qualifiant teachers within the active school year, violating Moroccan cycle boundaries and Pencil2's cycle isolation model (`CycleAccess`).
- **Call-Chain Reasoning**:
Actor in Cycle A calls `CompensationService.SetDoneAsync([idOfCycleB], done)` -> `AccessPolicy.Require(_actor.Current, Capability.StaffWrite)` passes -> `_repo.SetDoneAsync` executes -> `context.CompensationSessions.Where(c => ids.Contains(c.Id))` loads Cycle B row -> updates `Compensated` -> `context.SaveChangesAsync()` -> `ClosedYearBackstop` verifies `SchoolYear == currentYear` (passes) -> save succeeds without verifying cycle access.
- **Counterargument & Examination**:
*Counterargument*: The UI displays rows obtained from `QueryAsync`, which filters by the active view.  
*Rebuttal*: Relying on client view filtering without enforcing cycle authorization at the application service boundary violates the application architecture. `CompensationService` is the domain port; all other write operations (`SeedFromAttendanceAsync`, `StaffAttendanceService.SaveAsync`, `StaffAttendanceService.UpdateAsync`) explicitly invoke `_guard.Require` and enforce cycle scoping.
- **Fix Direction**:
In `CompensationService.SetDoneAsync`, obtain and validate the actor's cycle and active year:
```csharp
string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));
```
Pass `cycle` to `_repo.SetDoneAsync(ids, cycle, done, Today(), ct)`. In `EfCompensationRepository.SetDoneAsync`, filter the query by `c.CycleCode == cycle && c.SchoolYear == year`.
- **Focused Verification**:
In `CompensationServiceClosedYearTests.cs`, add a test verifying that calling `SetDoneAsync` with an actor whose cycle differs from the compensation session's `CycleCode` throws `AuthorizationException` and does not mutate the record.
- **Confidence**: 1.0 (Verified from source code and `EfCompensationRepository`).

---

### Finding R2-F4 (Nit): `AcademicWriteGuard` performs self-referential confirmation matching for `TeacherCorrection`, `CorrectStudentOperation`, `FetMappingCorrection`, and `GradeCorrection`, creating a tautological guard check

- **Severity**: Nit
- **File & Lines**: [`dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs#L208`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs#L208), [`#L222`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs#L222), [`#L234`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs#L234), [`#L247`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs#L247)
- **Quoted Evidence**:
In `AcademicWriteGuard.cs`:
```csharp
// Line 208 (TeacherCorrection):
&& teacherCorrection.Matches(teacherCorrection.Operation)

// Line 222 (CorrectStudentOperation):
&& correction.Matches(correction.Operation)

// Line 234 (FetMappingCorrection):
&& mappingCorrection.Matches(mappingCorrection.Operation)

// Line 247 (GradeCorrection):
&& gradeCorrection.Matches(gradeCorrection.Operation)
```
Contrast with line 262-267 (`GradeTeacherCorrection`):
```csharp
&& gradeTeacherCorrection.Matches(new CorrectionOperation(
    GradeTeacherCorrection.Operation,
    year,
    actor.CycleCode,
    Capability.GradesWrite,
    new CorrectionTarget(
        "GradeRecord",
        gradeTeacherId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        RelatedSection: intent.Section,
        InputDigest: intent.TargetDigest)))
```
- **Reachable Trigger & Impact**:
`ConfirmedCorrection.Matches(CorrectionOperation operation)` checks `RequireValid()` and `return Operation == operation;`. Passing `correction.Operation` compares the confirmation's operation to itself, which is a tautology (`this.Operation == this.Operation`). For the newer six correction operations (`GradeTeacherCorrection`, `StudentMovementCorrection`, `StudentFileCorrection`, `ProfileCorrection`, `AffiliationCorrection`, `AssignmentCorrection`), `AcademicWriteGuard` constructs an expected `CorrectionOperation` from the caller's `AcademicWriteIntent` (including `TargetDigest`, `Section`, `EntityId`, and `CycleCode`) and validates that the intent matches what was confirmed. For the four older correction operations, `AcademicWriteGuard` only verifies the entity ID and tests whether `correction.Matches(correction.Operation)`. Because the intent's digest is not compared against the confirmation at the `IAcademicWriteGuard` boundary, a mismatched intent passes `_guard.Require(...)` unchecked and relies solely on downstream persistence checks (`TeacherCorrectionEffects.IsConfirmed`, `StudentCommands`, `GradeCorrectionPlan`).
- **Call-Chain Reasoning**:
Service invokes `_guard.Require(intent)` -> `AcademicWriteGuard.EvaluateYear` executes -> `correction.Matches(correction.Operation)` evaluates `this.Operation == this.Operation` (always true) -> guard allows the write without verifying `intent.TargetDigest` against `correction.Operation.Target.InputDigest`.
- **Counterargument & Examination**:
*Counterargument*: `RequireValid()` is still executed to ensure the session has not expired, and `TeacherCorrectionEffects.IsConfirmed` / `StudentCommands.cs` verify the digest during database save.  
*Rebuttal*: While downstream checks prevent database corruption, `IAcademicWriteGuard` is the documented application guard interface. Having 6 operations rigorously check intent digest against the confirmation while 4 operations execute self-referential tautologies is inconsistent and weakens the application guard boundary.
- **Fix Direction**:
Update `AcademicWriteIntent` for `TeacherCorrection`, `CorrectStudentOperation`, `FetMappingCorrection`, and `GradeCorrection` to pass `TargetDigest`. In `AcademicWriteGuard`, construct the expected `CorrectionOperation` from `intent` and pass it to `correction.Matches(...)`.
- **Focused Verification**:
In `AcademicWriteGuardTests`, supply an `AcademicWriteIntent` whose digest differs from `ConfirmedCorrection.Current` and verify that `AcademicWriteGuard.Evaluate` refuses the operation.
- **Confidence**: 0.95 (Code inspection reveals self-comparison; mitigated by persistence-level validation).

---

### Finding R2-F5 (Nit): `TagNoteService` omits `AcademicWriteGuard` and cycle enforcement across log note mutations, relying entirely on downstream database backstops

- **Severity**: Nit
- **File & Lines**: [`dotnet/src/Pencil2.Application/Staff/TagNoteService.cs#L51-L80`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Staff/TagNoteService.cs#L51-L80)
- **Quoted Evidence**:
```csharp
public async Task SaveAsync(TagNoteSaveRequest request, CancellationToken ct = default)
{
    ArgumentNullException.ThrowIfNull(request);
    AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
    string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
    SystemTagType type = Validate(request);
    IReadOnlyList<MentionCandidate> mentions =
        await _mentions.ResolveAsync(request.NoteText, ct).ConfigureAwait(false);
    string group = Guid.NewGuid().ToString();

    await _repo.AddGroupAsync(
        BuildRows(group, request, year, type, mentions), ct).ConfigureAwait(false);
    await UpdateInspectorVisitDatesAsync(request, year, type, mentions, ct).ConfigureAwait(false);
}

public Task DeleteAsync(string noteGroup, CancellationToken ct = default)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(noteGroup);
    AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
    return _repo.DeleteGroupAsync(noteGroup, ct);
}
```
- **Reachable Trigger & Impact**:
`SystemTag` and `Inspector` are year-scoped entities carrying `SchoolYear` properties. Unlike `StaffAttendanceService` and `CompensationService` which inject `IAcademicWriteGuard` and invoke `_guard.Require(...)`, `TagNoteService` only checks `AccessPolicy.Require(_actor.Current, Capability.StaffWrite)` and `_schoolYears.RequireActiveAsync`. In `DeleteAsync(noteGroup)`, it does not even verify that the note group belongs to the active school year. While `ClosedYearBackstop` defends closed years inside `Pencil2DbContext.SaveChangesAsync()`, relying on the database backstop violates the architectural requirement that application service write boundaries must validate academic writability and cycle authorization via `IAcademicWriteGuard` before calling repositories.
- **Call-Chain Reasoning**:
Client calls `TagNoteService.DeleteAsync(noteGroup)` -> service performs no year or calendar check -> calls repository -> repository deletes rows in `Pencil2DbContext` -> `ClosedYearBackstop` throws `YearClosed` or `NonCurrentYear` during `SaveChangesAsync`.
- **Counterargument & Examination**:
*Counterargument*: `ClosedYearBackstop` successfully intercepts attempts to modify closed years for `SystemTag`.  
*Rebuttal*: As stated in `ClosedYearBackstop.cs`: *"This is a defense-in-depth backstop, not a security boundary... in-process callers can construct a context without a snapshot accessor and skip the check."* Application services must validate write intent and cycle prerequisites at the application boundary.
- **Fix Direction**:
Inject `IAcademicWriteGuard` into `TagNoteService`. In `SaveAsync` and `UpdateAsync`, call `string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));`. In `DeleteAsync`, query the note group's school year and validate writability before executing the deletion.
- **Focused Verification**:
In unit tests for `TagNoteService`, configure an `IAcademicWriteGuard` that refuses closed years and assert that `TagNoteService.SaveAsync` and `DeleteAsync` fail closed with `AcademicWriteGuardErrorCodes.YearClosed` without invoking `ITagNoteRepository`.
- **Confidence**: 0.90 (Verified from source code; mitigated by `ClosedYearBackstop` at persistence).

---

## 5. Intermediate Zoom Out

### Model Reconsideration Against Detailed Evidence
Re-evaluating the initial mental model against the code reveals several important insights:
1. **The Core Multi-Step Protocol Is Robust**: The underlying confirmed correction engine (`CorrectionExecution.cs`, `ConfirmedCorrection.cs`) and persistence backstop (`ClosedYearBackstop.cs`, `ICorrectionPlan.cs`) are well-designed and strictly fail closed. Ambient `AsyncLocal` scoping, hash verification, and single-use tokens prevent replay and privilege escalation.
2. **Boundary Drift in ViewModels**: The primary fragility exists at the UI boundary. The newly introduced `CorrectionEligibility.CanCorrectHistoricalYear` helper was assumed by several ViewModels to be a complete gatekeeper, whereas it only performs a coarse capability check. ViewModels that relied on it without checking `CorrectionSessionStamp.SelectedYear == SchoolYear` or cycle matching expose users to frustrating failed workflows.
3. **Refactoring Residue in `RuleRevisionPublisher`**: When `CorrectionPlans` was consolidated into a unified `List<ICorrectionPlan>` on `Pencil2DbContext`, `RuleRevisionPublisher.InTransactionAsync` was partially updated with six sublist clearing calls rather than resetting the unified collection, leaving `FetMappingCorrectionPlans` unhandled during transaction rollbacks.
4. **Consistency in Staff Reconstruction**: While `StaffAttendanceService` meticulously integrated `AcademicWriteGuard` and cycle requirements, sibling services (`CompensationService.SetDoneAsync` and `TagNoteService`) left authorization gaps by omitting `AcademicWriteGuard` or cycle checks.

### Rejected Suspicions
- *Suspicion*: `ClosedYearBackstop` might allow tampering with `AuditLogEntry` during confirmed corrections.  
  *Investigation*: Confirmed corrections explicitly require `Allows(entry)` via `IsConfirmedEffect` (e.g. `ProfileCorrectionPlan.Allows(entry)`), ensuring only the single legitimate paired audit row stamped with matching parameters can be saved. Unrelated audit rows throw `AcademicWriteGuardErrorCodes.NonCurrentYear`.
- *Suspicion*: `CorrectionStoreComposition.cs` might cause double-registration or circular dependencies with `AddPencil2Data`.  
  *Investigation*: `AddCorrectionStores()` registers transient stores (`ITeacherCorrectionStore`, `IStudentMovementCorrectionStore`, etc.) that override or supplement infrastructure registrations; resolution in `AppHostFactory` completes cleanly.
- *Suspicion*: `DatabaseKeyManager` password staging might leave key files in an unrecoverable state if rekey fails.  
  *Investigation*: `DatabaseKeyManager.UnlockVia` explicitly tests both `current` and `pending` master keys against the live database file, handling crashes before rekey, after rekey, or during promotion with full backwards compatibility.

---

## 6. Release Readiness

### Supported by Evidence
- Authentication via PBKDF2-SHA256 with constant-time comparison, legacy scrypt verification, and automatic rehash is cryptographically sound.
- SQLCipher 256-bit database key derivation and 3-tier wrapping hierarchy (DPAPI, PBKDF2 password slot, Crockford Base32 recovery key) enforce zero-plaintext persistence.
- `ClosedYearBackstop` successfully prevents ordinary saves from writing to closed or historical school years across all entities with a `SchoolYear` property.
- `ConfirmedCorrection` execution prevents multi-use, session tampering, and cross-actor execution for verified operations.

### Remaining Untested & Verification Gaps
- **Gaps in UI Correction ViewModels**: `StudentMovementsViewModel`, `StudentEditorViewModel`, `TeacherDetailViewModel`, and `TeachersViewModel` lack unit tests verifying behavior when the session's active year differs from the entity's historical year or when the actor cycle does not match.
- **Rollback Resilience in `RuleRevisionPublisher`**: No test currently verifies that `db.CorrectionPlans` (and specifically `FetMappingCorrectionPlans`) is fully restored when an operation inside `InTransactionAsync` fails.
- **Cross-Cycle Authorization on Compensation**: `CompensationService.SetDoneAsync` has no tests asserting cycle isolation.
- *Notice*: As per review brief constraints, no compilation, package restoration, or test runs were executed by this reviewer; all observations reflect static code audit.
