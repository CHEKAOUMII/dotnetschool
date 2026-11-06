# Comprehensive Academic Write Entry Point Inventory & Remaining Acceptance Scope

**Date:** 2026-11-05  
**Investigator:** AGY-CHEKAOUMI-PRO (`gemini-3.8-flash`, `thinking_level: high`)  
**Lane:** Ticket 19 (`.scratch/academic-policy/issues/19-academic-write-inventory.md`)  
**Status:** Read-only production investigation; no production, test, schema, or guard source files modified.  
**Related Tickets:** 01, 05, 06, 07, 08, 09, 11, 12, 13, 14, 15, 16, 17 (in-progress), 18 (in-progress).

---

## Executive Summary

This investigation establishes an exhaustive, reviewable inventory of **every real academic write entry point** across `Pencil2.App`, `Pencil2.Application`, and `Pencil2.Infrastructure`. Every entry point was verified by inspecting actual production composition roots (`AppHostFactory.cs`, `AppComposition.cs`, `ReferenceDataComposition.cs`, `TeacherCorrectionComposition.cs`, and `ServiceCollectionExtensions.cs`), actual Application command/service implementations, UI caller view models, and the database persistence/guard backstops (`AcademicWriteGuard.cs`, `ClosedYearBackstop.cs`, `PublishedRuleRowGuard.cs`, `RulePolicyWriteGuard.cs`, `CalculationIssuanceGuard.cs`).

### Key Findings
1. **Current Year Authority**:
   - The current school year is strictly date-derived via `SchoolYearCalendar.FromTimeProvider(clock)` (on 2026-11-05, it resolves to `2026/2027`).
   - The session school year (`AppSession.ActiveSchoolYear`) is user-selected in the UI top bar; it is strictly independent of current school year authority. Switching the session year increments `Session.CorrectionStamp.ContextGeneration`, immediately invalidating any active correction stamp.
   - School calendar reopening (`SchoolCalendarService.ReopenYearAsync`) sets `reopen_until` in `school_years` and clears `snapshot.IsClosed(year)`, but **does not grant global write permission**. `AcademicWriteGuard` and `ClosedYearBackstop` continue to refuse historical writes with `NON_CURRENT_SCHOOL_YEAR` unless a specific, one-shot `ConfirmedCorrection` operation is active.
2. **Delivered & Integrated Exceptional Corrections**:
   - **Student Single Record**: `StudentCommandService.CorrectHistoricalStudentAsync` via `StudentEditorViewModel.CorrectCommand` (Ticket 07).
   - **Teacher Single Record**: `TeacherService.CorrectHistoricalTeacherAsync` via `TeacherEditorViewModel.CorrectCommand` (Ticket 09).
   - **Six Stage Rule Edit/Reset Paths**: `EfReferenceDataService.CorrectAsync` via `HistoricalRuleEditor` / `StageRulesViewModel` (Ticket 11).
3. **In-Progress Work (Unverified / Non-Accepted)**:
   - **FET Timetable Mapping Corrections**: Ticket 15 was rejected in parent review (unused plan, permissive fallback); Ticket 18 is currently repairing exact plan binding and fail-closed guards.
   - **Durable Profile Calculation Issuance**: Ticket 17 owns `CalculationIssuanceRecord`, schema `0023`, and printer boundary integration. Its appends are immutable document metadata for print/read provenance, not permission to modify academic data.
4. **Concrete Remaining Gaps for 01/05 Acceptance**:
   - **Manual Grades**: `GradesSheetsViewModel` / `GradeService` has no historical correction route; historical cells are strictly read-only.
   - **Manual Daily Absences**: `DailyAbsencesViewModel` / `AbsenceService` has no historical correction route; historical dates are strictly read-only.
   - **Student Profile Tabs**: `ProfileTabService.SaveTabAsync` / `StudentProfileData` has no historical correction route.
   - **Teacher Affiliations & Teaching Assignments**: `AffiliationService` and `AssignmentReviewService` have no historical correction route.
   - **Offline Rule Package Publication**: `EfRulePackageService.PublishAsync` hardcodes an unconditional refusal for `year != currentYear`.
   - **ImportPipeline Boundary Verification**: `ImportPipeline` checks `destinationYearDecision.Code == YearClosed` but fails to check `NonCurrentYear`, allowing historical imports to reach the committer before failing in EF `ClosedYearBackstop`.
5. **Inherited Unavailable Ports & Intentionally Refused Workflows**:
   - `IStageTransitionRepository`: Registered as `UnavailablePort.Create<IStageTransitionRepository>()` in `AppComposition.cs#L248`. Inherited architectural limitation; no rollover subsystem exists to replace it.
   - Bulk imports (`students:addBulk`, `students:updateStatusBulk`, NotesCC grade import, Massar monthly absence import, and full timetable clearing/replacement) are **intentionally refused** for historical years. Preserving historical data integrity requires that bulk wipes/imports remain blocked.

---

## 1. Architectural Guard and Backstop Foundation

### 1.1 Dual-Gate Enforcement Architecture
The system enforces school-year write protection at two distinct layers:
```mermaid
flowchart TD
    UI["User Interaction (ViewModel)"] --> PreCheck["Guard.Evaluate(intent) -> Sets IsReadOnly / CanSave"]
    UI --> AppService["Application Service Method"]
    AppService --> GuardRequire["AcademicWriteGuard.Require(intent)"]
    GuardRequire --> Decision{"year == currentYear?"}
    Decision -- Yes --> CheckClosed{"snapshot.IsClosed(year)?"}
    CheckClosed -- Closed --> RefuseClosed["Throw YearClosed"]
    CheckClosed -- Open --> AllowWrite["Allow Current Year Write"]
    Decision -- No (Past) --> CheckCorrection{"ConfirmedCorrection.Current matches?"}
    CheckCorrection -- Matches --> AllowCorrection["Allow Historical Write"]
    CheckCorrection -- No / Mismatch --> RefuseNonCurrent["Throw NonCurrentYear"]
    Decision -- No (Future) --> RefuseFuture["Throw NonCurrentYear"]
    AllowWrite --> UnitOfWork["IUnitOfWork / Pencil2DbContext"]
    AllowCorrection --> UnitOfWork
    UnitOfWork --> Backstop["ClosedYearBackstop.ThrowIfBlocked(DbContext)"]
    Backstop --> BackstopCheck{"Entity has SchoolYear?"}
    BackstopCheck -- No / Allowlisted --> Save["SaveChanges / Disk Write"]
    BackstopCheck -- Yes --> BackstopYear{"year == currentYear?"}
    BackstopYear -- Yes --> Save
    BackstopYear -- No --> BackstopPlan{"IsConfirmedEffect(entry, correction)?"}
    BackstopPlan -- Confirmed --> Save
    BackstopPlan -- Denied --> ThrowBackstop["Throw NonCurrentYear"]
```

### 1.2 `AcademicWriteGuard` (`dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs`)
- **Registration**: Registered as `services.AddTransient<IAcademicWriteGuard, AcademicWriteGuard>()` in `AppComposition.cs#L91`.
- **Clock**: Consistently injected `TimeProvider` (resolving current year via `SchoolYearCalendar.FromTimeProvider(_clock)`).
- **Evaluation Logic** (`EvaluateYear`, lines 180–264):
  - If `year != currentYear`:
    - Checks four recognized `Operation` strings against `ConfirmedCorrection.Current`:
      1. `RuleCorrection.Operation` (`"ruleset.update"`), `Capability.RuleEdit`, entity `"RuleSet"`.
      2. `TeacherCorrection.Operation` (`"teacher.update"`), `Capability.TeachersWrite`, entity `"Teacher"`.
      3. `StudentCommandService.CorrectStudentOperation` (`"student.update"`), `Capability.StudentsWrite`, entity `"Student"`.
      4. `FetMappingCorrection.IsMappingOperation` (`"fet.teacher_mapping"` or `"fet.section_mapping"`), `Capability.ImportWrite`.
    - If no correction matches: returns `Refused(YearClosed)` if calendar snapshot is closed, else `Refused(NonCurrentYear, "لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به.")`.
    - Future years (`year > currentYear`): cannot match any correction (since `CorrectionExecution.Prepare` rejects `year >= currentYear`), so future writes unconditionally return `Refused`.

### 1.3 `ClosedYearBackstop` (`dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`)
- **Hook**: Invoked inside `Pencil2DbContext.SaveChanges` and `SaveChangesAsync` before timestamps are stamped.
- **Allowlisted Entity Types**:
  - `SchoolYearRow` (`school_years`): Enables calendar close, reopen, date changes.
  - `ImportBatch` (`import_batches`): General import-attempt metadata tracking.
  - Entities without `SchoolYear` property (e.g. `AuditLogEntry`, `UserAccount`, `SettingRow`).
- **Inspected Entities**:
  - Any entity possessing a `SchoolYear` property in EF metadata.
  - Indirect rule rows (`CoefficientRule`, `ExamCountRule`, `SubjectWeightRule`) resolved via `RuleSetId -> RuleSet.SchoolYear`.
- **Validation**:
  - If `ConfirmedCorrection.Current` is active: every modified/added/deleted entity must satisfy `IsConfirmedEffect(context, entry, correction)`. If any entity exceeds the plan, it throws `BusinessRuleException("يتجاوز التعديل نطاق التصحيح المؤكد.", NonCurrentYear)`.
  - For non-current years: requires `year < currentYear` AND `ConfirmedCorrection.Current is not null` AND `IsConfirmedEffect == true`. Otherwise fails closed with `NonCurrentYear` or `YearClosed`.

### 1.4 Confirmed Writes Retention & UnitOfWork Validation
- In `Pencil2DbContext.cs` lines 23, 92–108:
  - `DbContext.ConfirmedWrites`: Retains all `ConfirmedCorrection` instances that authorized successful saves.
  - `RequireValidCorrections()`: Called by `GatedUnitOfWork` / `EfUnitOfWork` prior to transaction commit to ensure the ambient or captured confirmation was not invalidated (e.g. by session switch or logout) between `SaveChanges` and the final commit.

---

## 2. Exhaustive Matrix of Real Production Academic Write Entry Points

The table below catalogs every callable production write operation across the entire codebase.

| # | Domain / Module | Method & Route | Source Location | Production Caller & Registration | Capability & Cycle Scope | Entity & Year Authority | Guard & Backstop Enforcement | Historical Default Behavior | Reachable Correction Route / Status |
|---|---|---|---|---|---|---|---|---|---|
| **1** | Students | `StudentCommandService.CreateAsync` | [StudentCommands.cs#L45](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L45) | `StudentEditorViewModel.SaveAsync` (new); `AppComposition.cs#L141` | `Capability.StudentsWrite`; Actor Cycle | `Student`; Year from request | `_guard.Require` checks year; `ClosedYearBackstop` checks `Student.SchoolYear` | Refused (`NonCurrentYear` / `YearClosed`) | None (Creations restricted to current year; intentional) |
| **2** | Students | `StudentCommandService.UpdateAsync` | [StudentCommands.cs#L173](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L173) | `StudentEditorViewModel.SaveAsync` (edit); `AppComposition.cs#L141` | `Capability.StudentsWrite`; Actor Cycle | `Student`; Existing row year | `_guard.Require` checks existing and new year; `ClosedYearBackstop` checks `Student` | Refused (`NonCurrentYear` / `YearClosed`) | **Reachable**: `CorrectHistoricalStudentAsync` via `StudentEditorViewModel.CorrectCommand` (Ticket 07) |
| **3** | Students | `StudentCommandService.DeleteAsync` | [StudentCommands.cs#L273](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L273) | `StudentsListViewModel.DeleteAsync`; `AppComposition.cs#L141` | `Capability.StudentsWrite`; Actor Cycle | `Student` (soft delete); Existing row year | `_guard.Require` checks year; `ClosedYearBackstop` checks `Student` | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical deletions refused; intentional) |
| **4** | Students | `StudentCommandService.DeleteByYearAsync` | [StudentCommands.cs#L301](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L301) | `ImportCenterViewModel` via `IStudentYearClear`; `AppComposition.cs#L142` | `Capability.StudentsWrite`; Actor Cycle | `Student` bulk soft delete; Parameter year | `_guard.Require` checks year; `ClosedYearBackstop` checks `Student` | Refused (`NonCurrentYear` / `YearClosed`) | None (Bulk clear refused for historical years; intentional) |
| **5** | Students | `StudentCommandService.BulkUpsertAsync` | [StudentCommands.cs#L104](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L104) | `StudentsCommitter.CommitAsync` (Massar import); `AppComposition.cs#L205` | `Capability.StudentsWrite` + `ImportWrite`; Actor Cycle | `Student` bulk roster; Item year | `_guard.Require` per row; `ClosedYearBackstop` | Refused (`NonCurrentYear` / `YearClosed`) | None (Bulk roster import refused for historical years; intentional) |
| **6** | Students | `StudentCommandService.UpdateStatusBulkAsync` | [StudentCommands.cs#L313](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L313) | `StudentStatusCommitter.CommitAsync`; `StudentsStatusViewModel`; `AppComposition.cs#L141` | `Capability.StudentsWrite`; Actor Cycle | `Student.Status` bulk; Entity year | `_guard.Require` per student; `ClosedYearBackstop` | Refused (`NonCurrentYear` / `YearClosed`) | None (Bulk status update refused for historical years; intentional) |
| **7** | Students | `StudentCommandService.AddMovementAsync` | [StudentCommands.cs#L338](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L338) | `StudentMovementsViewModel.AddMovementAsync`; `AppComposition.cs#L141` | `Capability.StudentsWrite`; Actor Cycle | `StudentMovement` + `Student` side-effect; Request year | `_guard.Require` checks year; `ClosedYearBackstop` checks movement and student | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical movements have no correction route; gap) |
| **8** | Students | `StudentCommandService.SetDocumentStatusAsync` | [StudentCommands.cs#L393](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L393) | `StudentFilesViewModel`; `AppComposition.cs#L141` | `Capability.StudentFilesWrite`; Actor Cycle | `StudentFile`; Request year | `_guard.Require` checks year; `ClosedYearBackstop` checks `StudentFile` | Refused (`NonCurrentYear` / `YearClosed`) | None (Document checklist modification refused; minor gap) |
| **9** | Student Profile | `ProfileTabService.SaveTabAsync` | [ProfileService.cs#L173](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Profile/ProfileService.cs#L173) | `ProfileTabViewModel.SaveAsync`; `AppComposition.cs#L191` | `Capability.ProfileWrite`; Actor Cycle | `StudentProfileData`; Request year | `_guard.Require` checks year; `ClosedYearBackstop` checks `StudentProfileData` | Refused (`NonCurrentYear` / `YearClosed`) | **Missing**: No historical correction route exists for profile observations |
| **10** | Student Profile | `ProfileTabService.SaveRiskSnapshotAsync` | [ProfileService.cs#L197](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Profile/ProfileService.cs#L197) | `StudentProfileViewModel`, `AbsenceAnalyticsViewModel`; `AppComposition.cs#L191` | `Capability.ProfileWrite`; Actor Cycle | `StudentRiskSnapshot`; Request year | `_guard.Require` checks year; `ClosedYearBackstop` checks `StudentRiskSnapshot` | Refused (`NonCurrentYear` / `YearClosed`) | None (Point-in-time analytical calculation snapshot) |
| **11** | Teachers | `TeacherService.Add` / `AddAsync` | [TeacherService.cs#L162](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L162) | `TeacherEditorViewModel.SaveAsync` (new); `AppComposition.cs#L187` | `Capability.TeachersWrite`; Unscoped/cycle-independent | `Teacher` annual row; Upsert year | `_guard.Require` checks year; `ClosedYearBackstop` checks `Teacher` | Refused (`NonCurrentYear` / `YearClosed`) | None (Creation restricted to current year) |
| **12** | Teachers | `TeacherService.Update` / `UpdateAsync` | [TeacherService.cs#L187](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L187) | `TeacherEditorViewModel.SaveAsync` (edit); `AppComposition.cs#L187` | `Capability.TeachersWrite`; Unscoped/cycle-independent | `Teacher` annual row; Existing row year | `_guard.Require` checks year; `ClosedYearBackstop` checks `Teacher` | Refused (`NonCurrentYear` / `YearClosed`) | **Reachable**: `CorrectHistoricalTeacherAsync` via `TeacherEditorViewModel.CorrectCommand` (Ticket 09) |
| **13** | Teachers | `TeacherService.Delete` / `DeleteAsync` | [TeacherService.cs#L215](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L215) | `TeacherDetailViewModel._deleteCommand`; `AppComposition.cs#L187` | `Capability.TeachersDelete`; Unscoped | `Teacher` (soft delete); Existing row year | `_guard.Require` checks year; `ClosedYearBackstop` checks `Teacher` | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical deletions refused; intentional) |
| **14** | Teachers | `AffiliationService.AddManualAsync` | [AffiliationService.cs#L73](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Teachers/AffiliationService.cs#L73) | `TeacherDetailViewModel._addAffiliationCommand`; `AppComposition.cs#L188` | `Capability.TeachersWrite`; Target cycle | `TeacherCycleAffiliation`; Parameter year | `_guard.Require` checks year; `ClosedYearBackstop` checks affiliation | Refused (`NonCurrentYear` / `YearClosed`) | **Missing**: No historical correction route for teacher cycle affiliations |
| **15** | Teachers | `AffiliationService.DeleteManualAsync` | [AffiliationService.cs#L107](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Teachers/AffiliationService.cs#L107) | `TeacherDetailViewModel._removeAffiliationCommand`; `AppComposition.cs#L188` | `Capability.TeachersWrite`; Target cycle | `TeacherCycleAffiliation`; Parameter year | `_guard.Require` checks year; `ClosedYearBackstop` checks affiliation | Refused (`NonCurrentYear` / `YearClosed`) | **Missing**: No historical removal route for manual affiliations |
| **16** | Teachers | `AssignmentReviewService.ReviewAsync` | [AssignmentReview.cs#L129](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs#L129) | `TeacherDetailViewModel` assignment buttons; `AppComposition.cs#L189` | Manager Roles + `Capability.TeachersWrite` | `TeacherTeachingAssignment`; Existing row year | `_guard.Require` checks year; `ClosedYearBackstop` checks assignment | Refused (`NonCurrentYear` / `YearClosed`) | **Missing**: No historical decision route for teaching assignments |
| **17** | Teachers | `AssignmentReviewService.ResolveGradesAsync` | [AssignmentReview.cs#L225](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs#L225) | Manager resolution queue; `AppComposition.cs#L189` | Manager Roles + `Capability.GradesWrite` + `TeachersWrite` | `GradeRecord` + `TeacherTeachingAssignment`; Target year | `_guard.Require` checks year for both capabilities; `ClosedYearBackstop` | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical grade-teacher resolution refused) |
| **18** | Grades | `GradeService.SaveAsync` / `SaveManyAsync` | [GradeStore.cs#L206](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L206) | `GradesSheetsViewModel.SaveAsync`; `AppComposition.cs#L193` | `Capability.GradesWrite`; Stamped actor cycle | `GradeRecord` annual row; Record year | `_guard.Require(AcademicWriteIntent.ForGrade)`; `ClosedYearBackstop` checks `GradeRecord` | Refused (`NonCurrentYear` / `YearClosed`; `GradesSheetsViewModel` read-only) | **Missing**: CRITICAL GAP. No historical grade correction route exists |
| **19** | Grades | `GradeService.DeleteAsync` | [GradeStore.cs#L239](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L239) | Grade entry grid / Admin; `AppComposition.cs#L193` | `Capability.GradesWrite`; Stamped actor cycle | `GradeRecord`; Record year | `_guard.Require(AcademicWriteIntent.ForGrade)`; `ClosedYearBackstop` | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical deletion refused; scalar correction needed instead) |
| **20** | Grades | `GradeService.ReassignTeacherAsync` | [GradeStore.cs#L273](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L273) | `TimetableSaveService` (redistribution sync); `AppComposition.cs#L193` | `Capability.GradesWrite`; Bound actor cycle | `GradeRecord` teacher metadata; Request year | `_guard.Require` per semester; `ClosedYearBackstop` | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical timetable redistribution grade sync refused) |
| **21** | Grades | `GradesCommitter.CommitAsync` | `GradesCommitter.cs` | `ImportPipeline.CommitAsync` (NotesCC import); `AppComposition.cs#L207` | `Capability.ImportWrite` / `GradesWrite`; Actor cycle | `GradeRecord`, `GradeImportBatch`, `GradeImportChange`; Context year | Enforced via `ImportPipeline` and `ClosedYearBackstop` | Refused (`NonCurrentYear` / `YearClosed`) | None (Bulk grade import refused for historical years; intentional) |
| **22** | Grades | `GradeImportUndoService.UndoLatestAsync` | [GradeImportUndoService.cs#L66](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/GradeImportUndoService.cs#L66) | `ImportCenterViewModel.UndoLatestAsync`; `AppComposition.cs#L211` | `Capability.GradesWrite`; Actor cycle | `GradeRecord` restore/delete + `GradeImportBatch`; Batch year | `_guard.Require` checks year; `ClosedYearBackstop` checks `GradeRecord` | Refused (`NonCurrentYear` / `YearClosed`) | None (Import batch undo refused for historical years; intentional) |
| **23** | Absences | `AbsenceService.SaveDailyAbsencesAsync` / `RecordDailySaveAsync` | [AbsenceService.cs#L228](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Absences/AbsenceService.cs#L228) | `DailyAbsencesViewModel.SaveAsync`; `AppComposition.cs#L145` | `Capability.AbsencesWrite`; Section / date scope | `AbsenceDay` + `ClassSessionStatus`; Parameter year | `_guard.Require(AcademicWriteIntent.ForAbsenceDate)`; `ValidateDailyDate`; `ClosedYearBackstop` | Refused (`NonCurrentYear` / `YearClosed`; `DailyAbsencesViewModel` read-only) | **Missing**: CRITICAL GAP. No historical daily absence correction route exists |
| **24** | Absences | `AbsenceService.ImportMonthlyAsync` | [AbsenceService.cs#L71](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Absences/AbsenceService.cs#L71) | `AbsencesCommitter.CommitAsync` (Massar monthly import); `AppComposition.cs#L209` | `Capability.AbsencesWrite`; Actor cycle | `Absence` monthly aggregate; Parameter year | `_guard.Require` checks year; `ClosedYearBackstop` checks `Absence` | Refused (`NonCurrentYear` / `YearClosed`) | None (Bulk monthly import refused for historical years; intentional) |
| **25** | Absences | `AbsenceService.DeleteByIdAsync` / `DeleteByYearAsync` | [AbsenceService.cs#L156](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Absences/AbsenceService.cs#L156) | Absence grid / Admin; `AppComposition.cs#L145` | `Capability.AbsencesWrite`; Actor cycle | `Absence`; Entity / parameter year | `_guard.Require` checks year; `ClosedYearBackstop` checks `Absence` | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical absence deletions refused; intentional) |
| **26** | Absences | `CorrespondenceService.SaveAsync` | [CorrespondenceService.cs#L59](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Absences/CorrespondenceService.cs#L59) | Correspondence letter management; `AppComposition.cs#L146` | `Capability.CorrespondenceWrite`; Actor cycle | `CorrespondenceLetter`; Letter year | `_guard.Require` checks year; `ClosedYearBackstop` checks letter | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical correspondence letters refused) |
| **27** | Staff | `StaffAttendanceService.SaveAsync` / `UpdateAsync` | [StaffAttendanceService.cs#L75](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs#L75) | Staff attendance page; `AppComposition.cs#L150` | `Capability.StaffWrite`; Actor cycle | `StaffAttendanceRecord`; Active session year | `_guard.Require` checks year; `ClosedYearBackstop` checks record | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical staff attendance modifications refused) |
| **28** | Staff | `CompensationService.SaveSessionAsync` | `CompensationService.cs` | Compensation tracking; `AppComposition.cs#L151` | `Capability.StaffWrite`; Actor cycle | `CompensationSession`; Active session year | `_guard.Require` checks year; `ClosedYearBackstop` checks session | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical compensation changes refused) |
| **29** | Staff | `TagNoteService.SaveNoteAsync` | `TagNoteService.cs` | Daily report @mentions/tags; `AppComposition.cs#L154` | `Capability.StaffWrite`; Actor cycle | `SystemTag`; Active session year | `_guard.Require` checks year; `ClosedYearBackstop` checks tag | Refused (`NonCurrentYear` / `YearClosed`) | None (Historical log notes refused) |
| **30** | Timetable | `TimetableSaveService.SaveAsync` | [TimetableSaveService.cs#L50](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Timetable/TimetableSaveService.cs#L50) | `TimetableViewModel.SaveAsync`, `TimetableRedistributionViewModel`; `AppComposition.cs#L226` | `Capability.TimetableWrite` (+ `RuleEdit` if policy); Actor cycle | `TimetableDataRow`; Request year | `_writeGuard.EnsureWritableAsync`; `ClosedYearBackstop` checks row | Refused (`NonCurrentYear` / `YearClosed`) | None (Manual timetable redesign refused in historical years; intentional) |
| **31** | Timetable | `FetTimetableCommitter.CommitAsync` | [FetTimetableCommitter.cs#L75](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs#L75) | `ImportPipeline.CommitAsync` (FET import); `AppComposition.cs#L208` | `Capability.ImportWrite` / `TimetableWrite`; Actor cycle | `TimetableDataRow`, `TeacherAlias`, `FetSectionMapping`; Context year | Enforced via `ImportPipeline` and `ClosedYearBackstop` | Refused (`NonCurrentYear` / `YearClosed`) | None (Full FET import refused in historical years; intentional) |
| **32** | Timetable | `FetTeacherMappingService` / `FetSectionMappingService` | [FetMappingCorrection.cs#L1](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/ImportCenter/Fet/FetMappingCorrection.cs#L1) | `ImportCenterViewModel.Fet.cs`; `AppComposition.cs#L210` | `Capability.YearReopen` + `ImportWrite`; Actor cycle | `TeacherAlias` (year only), `FetSectionMapping` (annual + cycle), `TimetableDataRow.DataJson` | Handled in `AcademicWriteGuard` and `ClosedYearBackstop.IsConfirmedEffect` | Refused without confirmed correction | **In-Progress Repair (Ticket 18)**: Hardening exact plan binding and fail-closed tests |
| **33** | Stage Rules | `EfReferenceDataService` (6 Edit/Reset Methods) | [EfReferenceDataService.Correction.cs#L10](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfReferenceDataService.Correction.cs#L10) | `HistoricalRuleEditor` / `StageRulesViewModel`; `ReferenceDataComposition.cs#L17` | `Capability.RuleEdit`; Target cycle | `RuleSet`, `CoefficientRule`, `ExamCountRule`, `SubjectWeightRule`; RuleSet year | `PublishedRuleRowGuard`; `ClosedYearBackstop.IsConfirmedEffect` via `RuleCorrectionPlan` | Refused (`NonCurrentYear` / `YearClosed`) | **Reachable**: Delivered for all 6 edit/reset routes via `HistoricalRuleEditor` (Ticket 11) |
| **34** | Stage Rules | `EfRulePackageService.PublishAsync` | [EfRulePackageService.cs#L75](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfRulePackageService.cs#L75) | `RulePackagePanelViewModel.PublishAsync`; `ReferenceDataComposition.cs#L24` | `Capability.RuleEdit`; Target cycle | Cloned `RuleSet`, all rule rows, `RuleCyclePolicy`; Package year | Unconditionally throws `InvalidOperationException` if `year != currentYear` | Refused (`InvalidOperationException`) | **Missing**: Historical rule package publication/rollback correction route |
| **35** | Stage Rules | `StartupCoordinator.EnsureYearRulesAsync` | [StartupCoordinator.cs#L286](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs#L286) | App startup / session year switch; `AppComposition.cs#L93` | System startup hook | Official seed rules for year | Skips if `year != currentYear` | No-op (never seeds historical years; preserves history) | N/A (Preserves legacy data; intentional) |
| **36** | Calendar | `SchoolCalendarService.ReopenYearAsync` | [SchoolCalendarService.cs#L30](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Calendar/SchoolCalendarService.cs#L30) | Calendar management UI; `AppComposition.cs#L92` | `Capability.YearReopen` | `SchoolYearRow`; Target year | Allowlisted in `ClosedYearBackstop`; Sets `reopen_until` | Allowed for privileged actors | N/A (Calendar metadata operation, not an academic data bypass) |
| **37** | Calendar | `SchoolCalendarService.CloseYearAsync` | [SchoolCalendarService.cs#L64](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Calendar/SchoolCalendarService.cs#L64) | Calendar management UI; `AppComposition.cs#L92` | `Capability.YearReopen` | `SchoolYearRow`; Target year | Allowlisted in `ClosedYearBackstop`; Sets `closed_at` | Allowed for privileged actors | N/A (Calendar metadata operation) |
| **38** | Calendar | `SchoolCalendarService.UpdateYearDatesAsync` | [SchoolCalendarService.cs#L79](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Calendar/SchoolCalendarService.cs#L79) | Calendar management UI; `AppComposition.cs#L92` | `Capability.SchoolSettingsWrite` | `SchoolYearRow`; Target year | Allowlisted in `ClosedYearBackstop` | Allowed for privileged actors | N/A (Calendar metadata operation) |
| **39** | Stage Transition | `StageTransitionService.Apply` | [OrientationService.cs#L386](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Profile/OrientationService.cs#L386) | Unavailable port; `AppComposition.cs#L195`, `L248` | `Capability.StudentsWrite`; From/To cycles | `Student` (inter-year copy or intra-year reclassify) | `_guard.Require` for `FromYear` and `ToYear` | **Unavailable Port**: Throws `UnavailablePortException` in production | Inherited limitation; no production rollover repository exists |
| **40** | Document Issuance | `EfCalculationIssuanceStore.SaveAsync` | `EfCalculationIssuanceStore.cs` (Ticket 17) | `StudentProfilePrintService` (Ticket 17); `AppComposition.cs#L107` | `Capability.PageView("student-profile-prototype")` / Print | `CalculationIssuanceRecord` (`DocumentSchoolYear`, `DataSchoolYear`) | Guarded by `CalculationIssuanceGuard`; bypasses `ClosedYearBackstop` | Allowed on print (append-only evidence) | **In-Progress (Ticket 17)**: Durable metadata append for official profile prints |

---

## 3. Deep Dive into Entity Schemas, Identity Scope, and Warning Gaps

### 3.1 Annual vs Shared Schema Analysis
```mermaid
classDiagram
    class Teacher {
        +int Id
        +string SchoolYear
        +string FullName
        +string Ppr
        +string Subject
        +string FunctionCode
        +string Phone
        +string Email
    }
    class TeacherCycleAffiliation {
        +int Id
        +int TeacherId
        +string SchoolYear
        +string CycleCode
        +AffiliationSource Source
    }
    class TeacherAlias {
        +int TeacherId
        +string AliasName
        +string AliasNormalized
        +string SchoolYear
    }
    class Section {
        +string SectionCode
        +string CycleCode
        +string SchoolYear
        +string LevelCode
    }
    class SectionAlias {
        +string CycleCode
        +string NormalizedAlias
        +string SectionCode
    }
    class FetSectionMapping {
        +string SchoolYear
        +string CycleCode
        +string SourceName
        +string SectionCode
    }
    Teacher "1" -- "*" TeacherCycleAffiliation : links across cycles in same year
    Teacher "1" -- "*" TeacherAlias : maps FET name in year (no cycle)
    Section "1" -- "0..1" FetSectionMapping : maps FET class in year + cycle
    Section "1" -- "0..1" SectionAlias : year-less alias across years
```

1. **Teacher Identity & Scope**:
   - `Teacher` rows are **annual**: they contain `SchoolYear` and store personal details (`FullName`, `Ppr`, `Phone`, `Email`).
   - `TeacherCycleAffiliation` rows link a `Teacher.Id` to a `CycleCode` within a specific `SchoolYear`. A teacher teaching in both Middle School (Collegial) and High School (Qualifiant) has two affiliation rows in that year.
   - `TeacherAlias` has `SchoolYear`, but **NO `CycleCode`**! Thus, an alias mapped for a teacher applies to that teacher across all cycles in that school year.
   - **Warning Requirement**: When correcting a historical `Teacher` record, `TeacherCorrection.CycleScope` correctly reads all active cycles (`TeacherCorrectionEffects.Cycles`) and warns the user about the cross-cycle scope of the annual teacher row.
2. **Section Identity & FET Mapping**:
   - `Section` rows are **annual**: natural key is `(SectionCode, CycleCode, SchoolYear)`.
   - `SectionAlias` is **year-less**: natural unique key is `(CycleCode, NormalizedAlias)` without `SchoolYear`.
   - `FetSectionMapping` is **annual**: stores `(SchoolYear, CycleCode, SourceName, SectionCode)`.
   - **Crucial Invariant**: FET section matching must bind to `FetSectionMapping` (annual + cycle), NOT create a year-less `SectionAlias`. Otherwise, mapping an 8th-grade FET section in 2024 would corrupt section resolution across all future years.
3. **Student Identity**:
   - `Student` rows are **annual**: natural key is `(Code, SchoolYear, CycleCode)`.
   - Student movements (`StudentMovement`) link students to arrival/departure/internal section changes within a school year.
   - Correcting a student's spelling in 2024 does not alter their 2025 or 2026 record, correctly isolating historical corrections.

### 3.2 Evidence-Backed Bypasses & Warning Gaps
1. **`ImportPipeline` Premature Commit & Unhandled Backstop Crash**:
   - *Evidence*: In `ImportPipeline.cs` lines 386–395 and 777–797:
     ```csharp
     AcademicWriteDecision commitDecision = _guard.Evaluate(
         AcademicWriteIntent.ForYear(Capability.ImportWrite, stage.Context.SchoolYear));
     if (commitDecision.IsRefused && commitDecision.Code == AcademicWriteGuardErrorCodes.YearClosed)
     {
         return (null, new ImportFailure(AcademicWriteGuardErrorCodes.YearClosed, ...));
     }
     ```
   - *Behavior*: When a user is in a historical year (e.g. `2024/2025`) and attempts to import a file in `ImportCenter`, `commitDecision.Code` is `NON_CURRENT_SCHOOL_YEAR`. Because `ImportPipeline` only checks `YearClosed`, it does not block the import at the pipeline gate!
   - *Result*: The pipeline proceeds into `committer.CommitAsync`, where EF Core's `ClosedYearBackstop` throws `BusinessRuleException(NonCurrentYear)`. Because `ImportPipeline.CommitAsync` only catches `CommitRefusedException`, `AuthorizationException`, `OperationCanceledException`, and `ImportCommitException`, the `BusinessRuleException` bubbles unhandled to the top-level error sink.
   - *Remediation*: `ImportPipeline` must check `if (commitDecision.IsRefused)` and return a structured `ImportFailure` for any refusal code (`YearClosed` or `NonCurrentYear`).
2. **Document Issuance Metadata vs Academic Mutation (Ticket 17)**:
   - *Evidence*: `CalculationIssuanceRecord` stores `DocumentSchoolYear`, `DataSchoolYear`, `StudentCode`, `RuleSetId`, `RuleRevision`, `Algorithm`, `GradingSnapshotJson`, `GradingSnapshotHash`.
   - *Behavior*: Because it does not declare a property named `SchoolYear`, `ClosedYearBackstop` ignores it.
   - *Integrity*: `CalculationIssuanceGuard` prevents deletion and prevents modifying submitted records. This allows print issuance evidence to be recorded for historical documents without modifying student grades or stage rules.

---

## 4. Prioritized Bounded Implementation Breakdown for Remaining 01/05 Acceptance

To complete 01/05 acceptance without inventing speculative generic engines or unnecessary permissions, the remaining work is broken down into five prioritized, bounded tasks.

```mermaid
flowchart TD
    subgraph Wave1["Immediate Priority (Scalar Academic Corrections)"]
        T1["Task A: Historical Grade Correction (GradesSheetsViewModel + GradeService)"]
        T2["Task B: Historical Absence Correction (DailyAbsencesViewModel + AbsenceService)"]
    end
    subgraph Wave2["Secondary Priority (Rules & In-Progress Lanes)"]
        T3["Task C: Historical Rule Package Correction (EfRulePackageService.PublishAsync)"]
        T4["Task D: Finalize Active Lanes 18 (FET Mapping) & 17 (Calculation Issuance)"]
    end
    subgraph Wave3["Hardening & Cleanup"]
        T5["Task E: ImportPipeline Boundary Guard & Documentation Alignment"]
    end
    T1 --> T3
    T2 --> T3
    T3 --> T4
    T4 --> T5
```

### Task A: Historical Manual Grade Correction (Scalar Maintenance Route)
- **Goal**: Enable an authorized administrator or teacher with `Capability.YearReopen` + `Capability.GradesWrite` to correct an individual grade cell in a historical year after confirmation.
- **Affected API & Rows**:
  - `GradeRecord`: updates only `Grade` (nullable double) and `Absence` (justified absence marker).
  - Persistence: `IGradeStore.SaveAsync` / new `CorrectGradeAsync(GradeCorrectionRequest request)`.
- **Contract**:
  ```csharp
  public sealed record GradeCorrectionRequest(
      int GradeId,
      string SchoolYear,
      string CycleCode,
      double? NewGrade,
      string? NewAbsence,
      double? ExpectedGrade,
      string? ExpectedAbsence,
      string Reason);
  ```
- **Guard & Backstop Integration**:
  - Register `GradeCorrection.Operation = "grade.update"`.
  - Update `AcademicWriteGuard.EvaluateYear`: recognize `"grade.update"`, checking actor, cycle, year, and target `GradeId`.
  - Update `ClosedYearBackstop.IsConfirmedEffect`: verify that the modified entity is `GradeRecord`, that only `Grade`, `Absence`, and `UpdatedAt` were altered, and that `Id`, `SchoolYear`, `CycleCode` match the confirmed operation.
- **UI Insertion Point**:
  - In `GradesSheetsViewModel`, when `IsReadOnly` is true (historical year), show a "تصحيح نقطة" (Correct Grade) button next to dirty cells.
  - Clicking triggers `HistoricalGradeEditor` (following `StudentEditorViewModel` / `HistoricalRuleEditor` pattern):
    - Validates session year matches grade year.
    - Prompts with warning dialog: target school year, student code, student name, subject, semester, old grade -> new grade.
    - Requires nonblank reason.
    - Executes via `CorrectionExecution.Prepare(...) -> pending.Confirm(reason) -> confirmed.ExecuteAsync(...)`.
    - Concurrency check verifies `ExpectedGrade` and `ExpectedAbsence`.
    - Stamped confirmed write retained in `DbContext` and validated at commit.
    - Creates atomic `AuditLogEntry`.

### Task B: Historical Manual Daily Absence Correction (Scalar Maintenance Route)
- **Goal**: Allow recording or updating a student's daily absence (or justified medical certificate) for a historical date.
- **Affected API & Rows**:
  - `AbsenceDay`: updates presence/absence session bits, justification status, reason.
  - Persistence: `IAbsenceRepository.ApplyDailyCorrectionAsync`.
- **Contract**:
  ```csharp
  public sealed record DailyAbsenceCorrectionRequest(
      string StudentCode,
      string SchoolYear,
      string CycleCode,
      string Section,
      DateOnly AbsenceDate,
      AbsenceDay NewDayRow,
      string Reason);
  ```
- **Guard & Backstop Integration**:
  - Register `AbsenceCorrection.Operation = "absence.update"`.
  - In `AcademicWriteGuard.EvaluateYear`, allow `"absence.update"` for `Capability.AbsencesWrite`.
  - In `ClosedYearBackstop.IsConfirmedEffect`, permit `AbsenceDay` where `StudentCode`, `SchoolYear`, `CycleCode`, and `AbsenceDate` match confirmed operation.
- **UI Insertion Point**:
  - In `DailyAbsencesViewModel`, when `IsReadOnly` is true (historical year), expose a "تصحيح غياب" (Correct Absence) action for an authorized actor (`YearReopen` + `AbsencesWrite`).
  - Displays confirmation dialog showing date, student name, section, old status -> new status.
  - Collects reason, checks `ExpectedUpdatedAt`, stamps session, executes inside `ConfirmedCorrection`.

### Task C: Historical Rule Package Publication / Rollback Correction
- **Goal**: Allow publishing an offline-validated rule package or restoring a historical rule package revision for a previous school year.
- **Affected API & Rows**:
  - `EfRulePackageService.PublishAsync`, `RuleSet`, `CoefficientRule`, `ExamCountRule`, `SubjectWeightRule`, `RuleCyclePolicy`.
- **Contract & Fix**:
  - Modify `EfRulePackageService.RequireWrite`: replace unconditional `year != currentYear` check with verification that if `year < currentYear`, a valid `ConfirmedCorrection` for `RulePackage.Operation = "rule_package.publish"` is present.
  - In `StageRulesViewModel` / `RulePackagePanelViewModel`, add historical package correction workflow:
    - Displays package preview diff against historical active revision.
    - Shows warning that published historical documents were calculated with the prior revision and will gain a new issuance on reprint.
    - Collects nonblank reason, prepares `CorrectionExecution`, executes publication in transaction, emits audit log.

### Task D: Finalize Active Concurrent Lanes (18 and 17)
- **Ticket 18 (Active In-Progress)**:
  - Fix unused plan and permissive fallback in FET section/teacher mapping correction.
  - Ensure `FetMappingCorrectionPlan.IsConfirmed` strictly verifies modified entities.
  - Pass guarded tests proving no unmapped timetable tampering.
- **Ticket 17 (Active In-Progress)**:
  - Complete `CalculationIssuanceRecord` integration at the `StudentProfilePrintService` boundary.
  - Verify migration `0023`, snapshot alignment, and `CalculationIssuanceGuard` immutability.

### Task E: ImportPipeline Boundary Hardening
- **Goal**: Prevent unhandled `BusinessRuleException` crashes when users attempt imports in historical years.
- **Fix**:
  - In `ImportPipeline.PreviewWithRowsAsync` and `ImportPipeline.CommitAsync`:
    ```csharp
    AcademicWriteDecision decision = _guard.Evaluate(
        AcademicWriteIntent.ForYear(Capability.ImportWrite, effectiveContext.SchoolYear));
    if (decision.IsRefused)
    {
        return (null, new ImportFailure(
            decision.Code ?? ImportErrorCodes.Forbidden,
            ImportSaveState.NoneSaved,
            stage.FileName,
            [decision.Reason ?? "Import is refused for non-current school years."]));
    }
    ```

---

## 5. Acceptance Scenario Verification Status (Spec Section 5)

| # | Acceptance Scenario | Status | Verified Evidence & Source Citations | Unfulfilled Scope & Gaps |
|---|---|---|---|---|
| **1** | Current-year save succeeds; historical save without correction refused despite session selector or calendar reopen. | **Evidenced** | `AcademicWriteGuardTests.cs`, `CurrentYearWritePolicyTests.cs`, `StudentCommandServiceClosedYearTests.cs`, `ClosedYearBackstop.cs`. | None. Fully verified. |
| **2** | Authorized historical correction warns, requires reason, records audit, limits effects, invalidates on destination switch. | **Evidenced for Students, Teachers, Rules** | Student: `StudentEditorViewModel.cs#L309`, `StudentCommands.cs#L225`; Teacher: `TeacherEditorViewModel.cs`, `TeacherService.cs#L261`; Rules: `HistoricalRuleEditor.cs`, `EfReferenceDataService.Correction.cs#L10`. | **Unfulfilled for Grades, Absences, and Rule Packages**. (Covered by Tasks A, B, C above). |
| **3** | Read-only users can browse/print history; future/malformed years refused as ordinary writable years. | **Evidenced** | `AccessPolicy.Require(actor, Capability.YearReopen)` guards all corrections. `AcademicWriteGuard.EvaluateYear` and `CorrectionExecution.Prepare` reject future years (`year >= currentYear`). | None. Fully verified. |
| **4** | Correcting shared identifying data accurately describes affected records, preserves other annual data, avoids renaming persons. | **Evidenced** | `TeacherCorrection.CycleScope` inspects all cycles across year; `TeacherCorrectionEffects.Cycles`; `TeacherAlias` updates links without renaming canonical teacher. | None. Fully verified. |
| **5** | Published rule revision remains byte/value stable; new computations use effective revision; prior issuance explainable. | **Evidenced for Rules; Issuance In-Progress** | `PublishedRuleRowGuard.cs`, `RuleRevisionPublisher.cs`, `EfStageRuleSetStoreTests.cs`. Ticket 17 implements durable calculation issuance records. | Ticket 17 pending final completion. |
| **6** | Historical year with no rules shows unavailable; browsing does not seed today's rules. | **Evidenced** | `StartupCoordinator.EnsureYearRulesAsync` in `StartupCoordinator.cs#L288` explicitly verifies `year == currentYear` before provisioning. | None. Fully verified. |
| **7** | Offline supported package preview/publish works without rebuilding; invalid keys/bands publish nothing. | **Evidenced for Current Year** | 127 `StageRules.Packages` codec tests + 108 `RulePackagePublicationTests` pass in Release. | Historical package publication refused (Task C). |
| **8** | Golden grading behavior and rounding unchanged with default parameters; incomplete official results blocked. | **Evidenced** | 43 focused tests in `CalculationPolicy` / `StudentProfile` pass after parent review fixes. | None. Fully verified. |
| **9** | Different teacher/section spelling maps to existing identity, keeps source evidence, avoids duplicate identity. | **Evidenced for Current Year** | 184 Application timetable tests pass; `FetTeacherMappingService.cs`, `FetSectionMappingService.cs`. | Historical mapping correction repair in progress (Ticket 18). |
| **10** | Stale destination mapping refused; FET subgroups keep distinct membership/conflicts before/after matching and export. | **Evidenced for Current Year; In-Progress Repair for History** | `FetSectionMappingIntegrationTests.cs`, `FetTimetableCommitIntegrationTests.cs`. | Ticket 18 hardening exact plan binding. |

---

## 6. Proposed Implementation Tickets (Prose for Parent to Issue)

These bounded implementation ticket proposals are documented here for the parent/orchestrator to issue as discrete work packages:

1. **Proposed Ticket 20: Historical Grade Correction Adapter & Grid UI**
   - *Scope*: Add `GradeCorrectionRequest` and `GradeCorrectionPlan` to `Pencil2.Application.Grades` and `Pencil2.Infrastructure.Data`. Hook `AcademicWriteGuard` and `ClosedYearBackstop.IsConfirmedEffect` for `"grade.update"`. Add "طلب تصحيح نقطة" button and confirmation dialog in `GradesSheetsViewModel` with nonblank reason, one-shot session confirmation, and audit logging.
2. **Proposed Ticket 21: Historical Daily Absence Correction Adapter & UI**
   - *Scope*: Add `DailyAbsenceCorrectionRequest` to `Pencil2.Application.Absences`. Update `AcademicWriteGuard` and `ClosedYearBackstop` for `"absence.update"`. Add correction command in `DailyAbsencesViewModel` for historical dates, requiring `YearReopen` + `AbsencesWrite`, capturing reason, and executing atomically with audit.
3. **Proposed Ticket 22: Historical Rule Package Publication & Rollback Adapter**
   - *Scope*: Enable `EfRulePackageService.PublishAsync` to execute historical publication when authorized by `ConfirmedCorrection` for `"rule_package.publish"`. Update `RulePackagePanelViewModel` to support historical package review, warning of recalculation impact, and executing one-shot confirmed publication.
4. **Proposed Ticket 23: ImportPipeline Fail-Closed Boundary Hardening**
   - *Scope*: Update `ImportPipeline.PreviewWithRowsAsync` and `CommitAsync` to return structured `ImportFailure` on any refused `_guard.Evaluate` outcome (including `NonCurrentYear`), eliminating unhandled `BusinessRuleException` crashes.

---

## 7. Conclusion & Next Steps

This inventory provides the exhaustive, reviewable baseline of all 40 production write entry points and establishes clear boundaries between delivered corrections (student, teacher, 6 stage rules), in-progress lanes (17 durable issuance, 18 FET mapping hardening), intentionally refused bulk workflows, and the remaining 3 concrete scalar correction paths (manual grades, manual absences, historical rule packages).

**Immediate Next Steps**:
1. Conclude Ticket 19 by updating its Delivery metadata and comments (keeping canonical Status: `ready-for-agent`).
2. Await parent review and completion of in-progress Tickets 17 and 18.
3. Dispatch remaining bounded implementation lanes (Proposed Tickets 20–22) based on the prioritized breakdown above.

## Parent acceptance limits — 2026-11-05

This report is accepted as a useful source inventory, not complete behavior or test acceptance. Its proposed20-23 numbering is superseded by canonical21-24 tickets (20 already owns issuance hardening). Earlier108 Infrastructure tests were a combined correction/backend selection, not108 RulePackagePublicationTests. References to17 being in-progress are now superseded by20's substantive review hardening. Fully verified table labels describe the investigator's assessment and do not establish parent final acceptance, especially for broad scenario4/shared identity and scenario8/arithmetic. Grades, daily absences, packages and the additional profile/teaching-relationship gaps remain tracked. Parent confirmed the ImportPipeline finding and changed only destination checks; source file school year mismatch must preserve preflight semantics. Final normal focused validation of that fix awaits18's in-progress FET compilation.
