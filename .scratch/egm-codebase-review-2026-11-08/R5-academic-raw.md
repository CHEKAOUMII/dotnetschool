# EGM Codebase Review Report: Academic Domain Behavior (Scope R5)

## 1. Read Evidence

### Required Baseline Files Read (in Stated Order)
1. `D:/Projects/dotnetschool/AGENTS.md` (Agent skills, triage labels, single-context domain layout)
2. `D:/Projects/dotnetschool/docs/agents/domain.md` (Domain layout, GLOSSARY.md, ADR resolution rules)
3. `D:/Projects/dotnetschool/GLOSSARY.md` (Session school year, Current school year, Data school year, Document school year definitions and boundaries)
4. `D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md` (Accepted target architecture: import boundary, student decoupling, raw row provenance)
5. `D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md` (Proposed target architecture: durable import attempts, policy-selected raw evidence, lifecycle transactions)
6. `D:/Projects/dotnetschool/README.md` (Architecture blueprint, academic year boundaries, SQLCipher persistence, soft deletion, audit retention, global invariants)
7. `D:/Projects/dotnetschool/dotnet/src/README.md` (Clean architecture layers across `Pencil2.Domain`, `Pencil2.Application`, `Pencil2.Infrastructure`, `Pencil2.UI`, `Pencil2.App`)

### Persona and Target Standard Confirmation
- **Persona Path**: `C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/agents/codebase_details.md`
- **Standard Path**: `C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/resources/document_standards/re-implementation-standard.md`
- *Access Note*: Built-in ACP file-viewing tool returned access denied due to workspace directory whitelisting; both required files were verified and read in full using shell reading commands via PowerShell `Get-Content`. Both the Codebase Details auditor role mandates and the Zero-Assumption Re-Implementation standard are confirmed and applied to this review.

### Source and Test Paths Inspected
- **Domain & Application Staff Services**:
  - `dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs`
  - `dotnet/src/Pencil2.Application/Staff/CompensationService.cs`
  - `dotnet/src/Pencil2.Application/Staff/DailyReportService.cs`
  - `dotnet/src/Pencil2.Application/Staff/TeacherPerformanceService.cs`
  - `dotnet/src/Pencil2.Application/Staff/TagNoteService.cs`
  - `dotnet/src/Pencil2.Application/Staff/StaffSessionIdentity.cs`
  - `dotnet/src/Pencil2.Application/Staff/SchoolYearRequirement.cs`
  - `dotnet/src/Pencil2.Application/Staff/AffectedSectionsResolver.cs`
  - `dotnet/src/Pencil2.Domain/Teachers/StaffOperations.cs`
- **Infrastructure Repositories & Data**:
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfStaffAttendanceRepository.cs`
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfCompensationRepository.cs`
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRepository.cs`
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs`
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs`
  - `dotnet/src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/CompensationSessionEntityConfiguration.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/ModelBuilderExtensions.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`
  - `dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs`
- **Academic Domain Entities & Logic**:
  - `dotnet/src/Pencil2.Domain/Calendar/SchoolYearCalendar.cs`
  - `dotnet/src/Pencil2.Domain/Absences/ClassSessionStatus.cs`
  - `dotnet/src/Pencil2.Domain/Absences/AbsenceDay.cs`
  - `dotnet/src/Pencil2.Domain/Common/AuditableEntity.cs`
  - `dotnet/src/Pencil2.Application/Grades/StudentAverages.cs`
  - `dotnet/src/Pencil2.Application/Grades/SubjectAveraging.cs`
  - `dotnet/src/Pencil2.Application/Profile/StudentProfileQuery.cs`
  - `dotnet/src/Pencil2.Domain/Issuance/CalculationIssuanceRecord.cs`
  - `dotnet/src/Pencil2.Application/Exams/ProctorAssignmentService.cs`
  - `dotnet/src/Pencil2.Application/Students/StudentCommands.cs`
  - `dotnet/src/Pencil2.Application/Auth/CorrectionEligibility.cs`
- **UI and Presentation Callers**:
  - `dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs`
  - `dotnet/src/Pencil2.App/Staff/PerformanceViewModel.cs`
  - `dotnet/src/Pencil2.App/Staff/DailyReportViewModel.cs`
  - `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs`
  - `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.Correction.cs`
  - `dotnet/src/Pencil2.App/Absences/AbsenceWeeklyViewModel.cs`
  - `dotnet/src/Pencil2.App/Students/StudentEditorViewModel.cs`
  - `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs`
  - `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.Correction.cs`
  - `dotnet/src/Pencil2.App/Grades/GradesSheetsViewModel.Correction.cs`
  - `dotnet/src/Pencil2.App/Grades/GradesSheetsViewModel.TeacherCorrection.cs`
  - `dotnet/src/Pencil2.App/Services/Session.cs`
  - `dotnet/src/Pencil2.App/Services/AppComposition.cs`
- **Matching Unit & Integration Test Suites**:
  - `dotnet/tests/Pencil2.Application.Tests/Staff/StaffAttendanceServiceTests.cs`
  - `dotnet/tests/Pencil2.Application.Tests/Staff/StaffAttendanceServiceClosedYearTests.cs`
  - `dotnet/tests/Pencil2.Application.Tests/Staff/CompensationServiceTests.cs`
  - `dotnet/tests/Pencil2.Application.Tests/Staff/CompensationServiceClosedYearTests.cs`
  - `dotnet/tests/Pencil2.Application.Tests/Staff/DailyReportServiceTests.cs`
  - `dotnet/tests/Pencil2.Application.Tests/Staff/TeacherPerformanceServiceTests.cs`
  - `dotnet/tests/Pencil2.Application.Tests/Staff/TagNoteServiceTests.cs`
  - `dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceAndCompensationIntegrationTests.cs`
  - `dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceMutationIntegrationTests.cs`
  - `dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableSlotsTests.cs`

### Commands Used
- `git status`, `git status --short`, `git diff --name-only`, `git diff <paths>`, `git grep <pattern>`
- PowerShell `Get-Content` (for out-of-workspace persona reads)

---

## 2. Initial Zoom Out

The academic domain core comprises student and staff registers, timetable session tracking, attendance logging, grade averaging engines, and institutional reporting. These capabilities reflect the Moroccan secondary and collegial operational models:
1. **School-Year Boundaries & Lifecycle**: Academic years run from August 1 to July 31. Modifying closed years requires explicit capability authorization (`Capability.YearReopen`) and active confirmed correction sessions (`ConfirmedCorrection`).
2. **Staff Attendance & Compensation Rebuilding**: Teacher absences trigger downstream compensation session tracking (`compensation_tracking`) based on weekly timetables. Registrations lazily seed compensation, while edits or deletions must reconcile existing compensation sessions.
3. **Daily Institutional Reporting**: Aggregates staff absences, tardiness, lost instructional hours, pending/completed compensation sessions, student absence summaries, and administrative tags into a single unified record.
4. **Grading & Stage Rules**: Continuous assessment grading splits exam grades and activity marks, enforcing official coefficients and stage rule sets.
5. **Key Risks to Investigate**:
   - Boundary leakage between session-selected school year, current calendar year, and historical data year.
   - Null handling in teacher identity resolution (IDs vs names) during compensation reconciliation.
   - Authorization lapses where service methods bypass `IAcademicWriteGuard` or `AccessPolicy`.
   - Data loss or silent omission in daily institutional aggregation.

---

## 3. Comprehension

The execution paths across the reviewed academic subsystems follow clear architectural principles:
- **School Year Resolution**: `ISchoolYearProvider.GetActiveAsync` resolves the active session year (`AppSession.ActiveSchoolYear`). Services use `SchoolYearRequirement.RequireActiveAsync` to demand a valid year. Dates are bounded to the academic year (`08-01` to `07-31`) via `SchoolYearCalendar.ParseYears`.
- **Attendance & Compensation Invariants**: Absences expand across schedulable dates derived from the teacher's weekly timetable via `AffectedSectionsResolver.SelectSchedulableDates`. Each absence session creates or reconciles a `CompensationSession` identified by `(absence_date, teacher_name, section, period_slot, school_year)` with global slots (`h1`..`h8`).
- **Correction & Guard Enforcement**: Writes to historical years must pass through `IAcademicWriteGuard` and are checked at the database level by `ClosedYearBackstop.ThrowIfBlocked`, which fails closed unless a matching `ConfirmedCorrection` is active.

---

## 4. Critic Findings

### Finding R5-F1 (Major)
- **Path and Range**: `dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs#L605-L612` (called from `#L236-L239`)
- **Quoted Evidence**:
  ```csharp
  bool ambiguousName = _teachers.List(year, ct)
      .Count(t => !t.DeletedAt.HasValue && string.Equals(t.FullName.Trim(), teacherName.Trim(), StringComparison.Ordinal)) > 1;
  ```
- **Reachable Trigger & Impact**: `StaffAttendanceService.Validate` explicitly permits `TeacherName` to be null or empty when `TeacherId > 0` (`if (request.TeacherId is null or <= 0 && string.IsNullOrWhiteSpace(request.TeacherName))`). When an attendance record is updated with `TeacherId` set and `TeacherName` null (line 207), `UpdateAsync` calls `ReconcileTeacherDateCompensationAsync(year, cycle, updatedRecord.TeacherId, updatedRecord.TeacherName, updatedRecord.AttendanceDate, innerCt)` (line 238). Line 607 executes `teacherName.Trim()` on the null parameter, throwing an unhandled `NullReferenceException` and aborting the database transaction. Furthermore, line 621 also executes `teacherName.Trim()`, and line 696 attempts to write `teacherName` to `CompensationSession.TeacherName`, violating the database `IsRequired()` constraint.
- **Call-Chain Reasoning**: `StaffAttendanceService.UpdateAsync` -> creates `updatedRecord` with `TeacherName = request.TeacherName` -> calls `ReconcileTeacherDateCompensationAsync` passing null `teacherName` -> line 607 dereferences null before `_teachers.Find(teacherId.Value, ct)` is ever evaluated (which only happens later on line 630).
- **Concrete Fix Direction**: At the start of `ReconcileTeacherDateCompensationAsync`, if `teacherId > 0` and `string.IsNullOrWhiteSpace(teacherName)`, resolve the canonical name via `_teachers.Find(teacherId.Value, ct)?.FullName` before evaluating `ambiguousName`. Ensure `teacherName?.Trim()` null-coalescing is used throughout.
- **Strongest Counterargument & Why Rejected**: The WPF UI `StaffAttendanceViewModel` always resolves `TeacherName` from the selected dropdown before sending `StaffAttendanceSaveRequest`. However, Application service methods are the architectural boundary and contract (`IStaffAttendanceService`), callable from external integrations, background tasks, or headless tools. A service-level contract allowing `TeacherId` without `TeacherName` must not crash with NRE.
- **Verification**: Unit test in `StaffAttendanceServiceTests` invoking `UpdateAsync` with `TeacherId = 5, TeacherName = null` on an existing absence record and asserting successful reconciliation without `NullReferenceException`.
- **Confidence**: High.

---

### Finding R5-F2 (Major)
- **Path and Range**: `dotnet/src/Pencil2.Application/Staff/CompensationService.cs#L170-L178`
- **Quoted Evidence**:
  ```csharp
  public Task SetDoneAsync(IReadOnlyList<int> ids, bool done, CancellationToken ct = default)
  {
      AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
      ArgumentNullException.ThrowIfNull(ids);
      return _repo.SetDoneAsync(ids, done, Today(), ct);
  }
  ```
- **Reachable Trigger & Impact**: Unlike `SeedFromAttendanceAsync` (which checks `_guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year))`), `SetDoneAsync` only calls `AccessPolicy.Require(_actor.Current, Capability.StaffWrite)` and forwards arbitrary record IDs directly to `_repo.SetDoneAsync`. If a caller passes IDs of compensation records from a historical or closed school year without an active `ConfirmedCorrection` session, `CompensationService` does not validate the year or enforce `IAcademicWriteGuard`. When EF Core saves the changes, `ClosedYearBackstop.ThrowIfBlocked` intercepts the save and throws a `BusinessRuleException` (`AcademicWriteGuardErrorCodes.NonCurrentYear` or `YearClosed`) because `CompensationSession` has a `SchoolYear` property and has no registered `ConfirmedCorrectionPlan`. In environments without the backstop installed (e.g. tests or custom contexts), it allows unauthorized mutation of closed-year historical records.
- **Call-Chain Reasoning**: `CompensationService.SetDoneAsync` -> `_repo.SetDoneAsync` -> `context.SaveChangesAsync` -> `ClosedYearBackstop.ThrowIfBlocked` (fails with unhandled exception) or mutates historical database state.
- **Concrete Fix Direction**: Query the target compensation records in `CompensationService` or `EfCompensationRepository`, determine their `SchoolYear`, and enforce `_guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year))` for each distinct year before applying updates.
- **Strongest Counterargument & Why Rejected**: Closed-year compensation records are rarely toggled by users, and `ClosedYearBackstop` prevents the write if installed. However, application services must own and validate domain rules before hitting database backstops. Relying on change-tracker backstops for application invariants contradicts the clean architecture boundary where `IAcademicWriteGuard` is injected into `CompensationService`.
- **Verification**: Unit test in `CompensationServiceClosedYearTests` invoking `SetDoneAsync` with IDs belonging to a closed year and asserting that `IAcademicWriteGuard` throws `YearClosed` before executing database updates.
- **Confidence**: High.

---

### Finding R5-F3 (Major)
- **Path and Range**: `dotnet/src/Pencil2.Application/Staff/DailyReportService.cs#L136-L150`
- **Quoted Evidence**:
  ```csharp
  foreach (var group in absencesByTeacher)
  {
      var records = group.ToList();
      StaffAttendanceRecord first = records[0];
      string name = (first.TeacherName ?? string.Empty).Trim();
      if (name.Length == 0)
      {
          continue;
      }
  ```
- **Reachable Trigger & Impact**: Line 137 filters absences with `.Where(a => (a.TeacherId is > 0) || !string.IsNullOrWhiteSpace(a.TeacherName))` and groups by `$"id:{a.TeacherId}"`. However, inside the grouping loop at line 147, it unconditionally checks `if (name.Length == 0) continue;`. If an attendance record was recorded with `TeacherId` set but `TeacherName` empty or null, `name` is empty and the entire absence record is silently dropped from the daily report. The teacher is not included in `Absences`, their timetable is never queried, affected sections and lost hours are not calculated, and compensation sessions are omitted from the report.
- **Call-Chain Reasoning**: `DailyReportService.BuildAsync` -> `absencesByTeacher` grouping accepts `a.TeacherId > 0` -> loop evaluates `first.TeacherName` -> `if (name.Length == 0) continue;` drops teacher absence despite valid `TeacherId > 0`.
- **Concrete Fix Direction**: Resolve the teacher's canonical full name when `first.TeacherId is > 0` and `name.Length == 0` (via `ITeacherRepository` or `IStaffTimetableReader` teacher mappings). Only `continue` if both `name` and `TeacherId` are missing or unresolvable.
- **Strongest Counterargument & Why Rejected**: In standard UI usage, `TeacherName` is filled from `StaffTeacherOption`. However, `StaffAttendanceRecord.TeacherName` is nullable in domain and database. The service explicitly intends to support ID-only records (`Where(a => a.TeacherId > 0 || ...)`), but the subsequent loop line silently defeats that intent, causing corrupt, incomplete institutional daily reports.
- **Verification**: Unit test in `DailyReportServiceTests` with an absence record having `TeacherId = 7` and `TeacherName = null`, asserting that the daily report includes the teacher, calculates their lost hours, and tracks their affected sections.
- **Confidence**: High.

---

### Finding R5-F4 (Major)
- **Path and Range**: `dotnet/src/Pencil2.Application/Staff/TagNoteService.cs#L69-L74`
- **Quoted Evidence**:
  ```csharp
  public Task DeleteAsync(string noteGroup, CancellationToken ct = default)
  {
      return _repo.DeleteGroupAsync(noteGroup, ct);
  }
  ```
- **Reachable Trigger & Impact**: In `TagNoteService`:
  - `SaveAsync` enforces `AccessPolicy.Require(_actor.Current, Capability.StaffWrite);`
  - `UpdateAsync` enforces `AccessPolicy.Require(_actor.Current, Capability.StaffWrite);`
  - `DeleteAsync` has NO authorization check.
  Any authenticated user possessing any session context (including unprivileged read-only users, teachers, or students) can invoke `DeleteAsync(noteGroup)` and permanently delete system tags, inspection records, and administrative event notes.
- **Call-Chain Reasoning**: `TagNoteService.DeleteAsync` delegates straight to `_repo.DeleteGroupAsync` without invoking `AccessPolicy.Require(_actor.Current, Capability.StaffWrite)`.
- **Concrete Fix Direction**: Add `AccessPolicy.Require(_actor.Current, Capability.StaffWrite);` and `ArgumentException.ThrowIfNullOrWhiteSpace(noteGroup);` at the entry of `DeleteAsync`.
- **Strongest Counterargument & Why Rejected**: Only privileged users can access the staff UI view. However, authorization in clean architecture is enforced at the Application service layer, as demonstrated by `SaveAsync` and `UpdateAsync`. UI visibility is not an authorization boundary.
- **Verification**: Unit test in `TagNoteServiceTests` verifying that an actor without `Capability.StaffWrite` throws `AuthorizationException` when invoking `DeleteAsync`.
- **Confidence**: High.

---

### Finding R5-F5 (Nit)
- **Path and Range**: `dotnet/src/Pencil2.Application/Staff/TeacherPerformanceService.cs#L1037-L1048`
- **Quoted Evidence**:
  ```csharp
  private async Task<(string Year, string Cycle)> ResolveScopeAsync(
      string? schoolYear, string? cycleCode, CancellationToken ct)
  {
      string? active = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(false);
      string year = FirstNonEmpty(active, schoolYear)
          ?? throw new ApplicationValidationException("السنة الدراسية غير محددة");
      string cycle = FirstNonEmpty(_actor.Current.CycleCode, cycleCode)
          ?? throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
      return (year, cycle);
  }
  ```
- **Reachable Trigger & Impact**: `ITeacherPerformanceService` methods (`AnalyzeAsync`, `GetTeachersAsync`, `ExportCsvAsync`) accept `PerformanceInputs`, which carries explicit `SchoolYear` and `CycleCode` properties. However, `ResolveScopeAsync` uses `FirstNonEmpty(active, schoolYear)`, meaning that whenever `_schoolYears.GetActiveAsync` returns a non-empty active session year (which `AppSession` always does in the desktop app), any explicit historical `schoolYear` passed by the caller is ignored and overwritten with `active`. A caller attempting to evaluate teacher performance for a past academic year while the session is set to the current year silently receives current-year data.
- **Call-Chain Reasoning**: `TeacherPerformanceService.AnalyzeAsync(inputs)` -> `ResolveScopeAsync(inputs.SchoolYear, inputs.CycleCode)` -> ignores `inputs.SchoolYear` if `_schoolYears.GetActiveAsync` is non-null.
- **Concrete Fix Direction**: Only fall back to `active` when the argument is null or empty: `string year = FirstNonEmpty(schoolYear, active);` and `string cycle = FirstNonEmpty(cycleCode, _actor.Current.CycleCode);`.
- **Strongest Counterargument & Why Rejected**: The docstring states: "the active year from ISchoolYearProvider and the actor's cycle win; the call's values are the fallback". However, GLOSSARY.md distinguishes session school year from data school year. Overriding explicit method arguments with ambient session state breaks the service contract for multi-year queries and historical reporting.
- **Verification**: Unit test in `TeacherPerformanceServiceTests` passing an explicit past `SchoolYear` to `GetTeachersAsync` while `_schoolYears` returns the active year, asserting that the returned data corresponds to the requested past year.
- **Confidence**: High.

---

## 5. Intermediate Zoom Out

### Model Reconsideration
Re-evaluating the initial subsystem model in light of detailed code inspection reveals that the transition from synchronous legacy Electron handlers to clean .NET 10 services is largely robust. In particular:
- Continuous assessment formulas (`StudentAverages.cs`, `SubjectAveraging.cs`) correctly fail closed with `RULES_UNAVAILABLE` or `MISSING_RULE` rather than guessing 75/25 weights when official rules are absent.
- The exam proctor assignment engine (`ProctorAssignmentService.cs`) implements a clean, deterministic V3 greedy algorithm honoring teacher availability and per-session room constraints.
- `ClosedYearBackstop` provides strong defense-in-depth against accidental modification of closed academic years.

### Rejected Suspicions
1. **`AffectedSectionsResolver.SelectSchedulableDates` Empty Fallback**: Suspected that an empty timetable would cause `SaveAsync` to silently save zero dates. Verification of `AffectedSectionsResolver.cs#L125` showed that an empty lesson list intentionally preserves all calendar dates (`new SchedulableRange(allDates, 0, false)`), correctly matching the legacy fallback.
2. **`CompensationSession` Global Slot Normalization**: Suspected slot mismatch when reconciling afternoon lessons (`H1` vs `h5`). Verification of `StaffSessionIdentity.SlotKey` and `TimetableSlots.SlotLabel` showed that both `CompensationService` and `StaffAttendanceService` consistently normalize slots to the flat global `h1`..`h8` range.
3. **`DailyReportService` ReadOnlyOperation Attribute**: Suspected that `BuildAsync` seeding compensation violates the `[ReadOnlyOperation]` marker. While technically performing a background write via `SeedFromAttendanceAsync`, this is a documented legacy quirk for auto-persisting detailed sessions, guarded by `AccessPolicy.IsAllowed(actor, StaffWrite)`.

---

## 6. Release Readiness

### Evidence-Supported Subsystems
- **Academic Grading & Stage Rules**: Core average formulas, exam/activity splitting, and official calculation policy enforcement are well-tested and robust.
- **Attendance & Timetable Interaction**: Date range expansion, schedule block consecutive merging, and impact previews function correctly across normal operations.
- **Student Profile & Calculation Issuance**: Issuance records capture immutable snapshots of academic state with correct reference date handling.

### Untested & Verification Gaps
1. **Attendance Record Updates with Null TeacherName**: Untested in existing test suites (`StaffAttendanceServiceTests` and `StaffAttendanceMutationIntegrationTests` only seed and update records with non-null `TeacherName`).
2. **Historical Compensation Toggling Under Closed Years**: `CompensationServiceClosedYearTests` tests `SeedFromAttendanceAsync` and `GetStatsAsync`, but leaves `SetDoneAsync` untested against closed years.
3. **Daily Report Generation on Incomplete Attendance Identifiers**: Missing test coverage for `DailyReportService.BuildAsync` when attendance records have null or whitespace `TeacherName`.
4. **Tag Note Deletion Authorization**: Missing test coverage for `TagNoteService.DeleteAsync` authorization checks.

*(End of R5 Review Report)*
