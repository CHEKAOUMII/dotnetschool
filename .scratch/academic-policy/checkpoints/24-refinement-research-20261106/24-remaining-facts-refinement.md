# Ticket 24 — Remaining Historical Facts Refinement & Concrete Specification
**Scope:** StudentFile checklist cell (29), GradeRecord teacher identity (30), StudentMovement & linked Student effects (31)  
**Date:** 2026-11-06  
**Investigator:** AGY-CHEKAOUMI-PRO (`gemini-3.8-flash`, `thinking_level: high`)  
**Lane:** Ticket 24 (`.scratch/academic-policy/issues/24-other-historical-maintenance.md`)  
**Authoritative Review Reference:** `validation/24-sol-scope-review.md`  
**Status:** Read-only production source investigation & concrete local specification; no production, test, schema, config, DI, or build-output files modified; no git commits/push/PR/revert; all test commands **PROPOSED NOT RUN**.

---

## Executive Summary

Following Sol's scope review (`validation/24-sol-scope-review.md`), tickets 26 (StudentProfileData single-tab) and 27 (Teacher relationships: manual affiliation & assignment review) have been dispatched to implementation lanes. Three genuine, source-backed historical maintenance gaps remained under Ticket 24:
1. **StudentFile checklist cell** (`29-historical-student-file-cell-correction.md`): Bounded single-cell toggle for student administrative filing.
2. **GradeRecord teacher identity** (`30-historical-grade-teacher-identity-correction.md`): Single-row teacher link correction (`TeacherId`, `TeacherName`, `TeacherResolution`), distinct from `grade.update` (which freezes teacher columns) and `teacher_assignment.review` (which mutates assignments, not grades).
3. **StudentMovement & linked Student effects** (`31-historical-student-movement-correction.md`): Smallest reachable student movement correction, tracing atomic side-effects on `Student.Section` and `Student.Status`, bounding unsafe cascade replay, and identifying unresolved business decisions for triage.

Every entry point, domain entity, capability requirement, interceptor interaction, and UI seam has been verified directly against production source code in `dotnet/src/`. No speculative generic correction engines, stage-transition repositories, or unauthorized bulk imports are introduced.

---

## 1. StudentFile Checklist Cell Correction (Ticket 29)

### 1.1 Source Call Chain & Verified Files
- **Entity**: `Pencil2.Domain.Students.StudentFile` in [`dotnet/src/Pencil2.Domain/Students/StudentFile.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Students/StudentFile.cs#L17-L24).
  - Implements `AuditableEntity, IAudited`.
  - Properties: `int Id`, `int StudentId`, `string DocKey`, `bool IsPresent`, `string SchoolYear`, `string CycleCode`, `DateTime? CreatedAt`, `DateTime? UpdatedAt`, `DateTime? DeletedAt`.
- **Entity Configuration**: [`dotnet/src/Pencil2.Infrastructure/Data/StudentFileEntityConfiguration.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StudentFileEntityConfiguration.cs#L12-L25).
  - Table: `student_files`.
  - Foreign Key: `HasOne<Student>().WithMany().HasForeignKey(e => e.StudentId).OnDelete(DeleteBehavior.Restrict)`.
  - Filtered Unique Index: `(StudentId, DocKey, SchoolYear)` with filter `deleted_at IS NULL`.
- **UI Seam**: [`dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs#L64-L75) (`ToggleDocumentAsync`), and [`Views/StudentFilesView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentFilesView.xaml#L43-L65) (`DataGrid` bound to `Rows` of `StudentFileRow`).
- **Application Command**: [`dotnet/src/Pencil2.Application/Students/StudentCommands.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L398-L417) (`SetDocumentStatusAsync`).
  - Required Capability: `Capability.StudentFilesWrite` (NOT generic `StudentsWrite`!).
  - Verified Guard Gate: `string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentFilesWrite, year));`.
- **Infrastructure Persistence**: [`dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L790-L826) (`SetDocumentStatusAsync`).
  - Annual Student Verification: Resolves `Student` by `(studentCode, schoolYear, cycleCode)`.
  - Upsert semantics: Finds row by `(f.StudentId == student.Id && f.DocKey == docKey && f.SchoolYear == schoolYear)`. If absent, inserts `new StudentFile { ... }`; if present, sets `row.IsPresent = isPresent`.

### 1.2 Interceptor Behavior & Audit Minimization
- Unlike `StudentProfileData` (which is not `IAudited`), `StudentFile` **explicitly implements `IAudited`** (`StudentFile.cs#L17`).
- In [`AuditSaveChangesInterceptor.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L230-L245):
  - Any entity implementing `IAudited` is captured by `Capture(context)`.
  - Stamping: `StampTimestamps(entry, now)` stamps `CreatedAt` / `UpdatedAt`.
  - Classification: `EntityState.Added` -> `AuditAction.Created`; `EntityState.Modified` -> `AuditAction.Updated`.
  - Snapshot Minimization: For `EntityState.Modified`, `DiffSnapshot(entry, original)` records **only changed columns plus primary key columns**. For `StudentFile`, only `is_present`, `updated_at`, and `id` are recorded in `BeforeJson` / `AfterJson`.
  - Reason Propagation: When `ConfirmedCorrection.Current` is present, `AuditSaveChangesInterceptor.Capture` sets:
    `$"تصحيح تاريخي {correction.Operation.SchoolYear} ({correction.Operation.Name}): {correction.Reason}"`.
  - Two-Step Save Transaction: `SaveWithAuditAsync` executes the entity save, retrieves the real generated database ID for `Added` rows, appends `AuditLogEntry`, executes the audit save, verifies `ConfirmedCorrection.Current?.RequireValid()`, and commits the transaction.
- **Architectural Decision**: No manual audit creation or speculative interceptor bypass is required. `StudentFile` contains no sensitive health/social notes or bulk payloads; the existing automatic interceptor diff audit is atomic, minimized, and guarantees rollback consistency.

### 1.3 Operation Contract, Target Key & Fingerprint
- **Operation Name**: `student_file.update`
- **Required Capabilities**: `Capability.StudentFilesWrite` + `Capability.YearReopen`.
- **Target Key**: `CorrectionTarget("StudentFile", $"{StudentId}:{DocKey}")`.
- **Data School Year Authority**: `request.SchoolYear < SchoolYearCalendar.FromTimeProvider(clock)`.
- **Scalars for Full Fingerprint**:
  - Present Row: `{ Id, StudentId, DocKey, IsPresent, SchoolYear, CycleCode, CreatedAt, UpdatedAt, DeletedAt }`.
  - Absent Cell: `{ present: false, StudentId, DocKey, SchoolYear, CycleCode }`, `ExpectedUpdatedAt = null`.
- **Allowed Effects (Closed)**:
  - Exactly one `StudentFile` row (`Modified` if previously existing, `Added` if cell was never recorded).
  - Allowed modified property: `IsPresent` (and system `UpdatedAt`).
  - Invariant properties: `Id`, `StudentId`, `DocKey`, `SchoolYear`, `CycleCode`, `CreatedAt`, `DeletedAt` (null).
  - Zero other entity entries allowed in the unit of work.

---

## 2. GradeRecord Teacher Identity Correction (Ticket 30)

### 2.1 The Concrete Problem & Boundary with Delivered Adapters
- Delivered `grade.update` (Ticket 21 / 25, `GradeCorrection.cs` / `GradeCorrectionPlan.cs`):
  - Strictly limited to `Grade` (numeric mark) and `Absence` (justified absence marker).
  - Explicitly freezes `TeacherId`, `TeacherName`, `TeacherResolution` in `GradeCorrection.Fingerprint` and `GradeCorrectionPlan.Expected`, refusing any save where teacher columns are modified.
- Delivered `teacher_assignment.review` (Ticket 27b, `AssignmentCorrection.cs`):
  - Strictly limited to `TeacherTeachingAssignment` decision columns (`Confidence`, `CycleCode`, `DecisionSource`, etc.).
  - Touches NO `GradeRecord` rows.
- Existing `AssignmentReviewService.ResolveGradesAsync` ([`AssignmentReview.cs#L250-L317`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs#L250-L317)):
  - Bulk operation grouping unresolved grades by `(teacherName, subject, section)` across the active session year.
  - Automatically creates assignment suggestions and calls `_grades.ResolveTeacherAsync`.
  - Unsuitable for historical maintenance: bulk modifications in historical years are intentionally refused.
- **The Gap**: An individual historical `GradeRecord` mapped to an incorrect teacher or possessing an unresolved raw import name cannot be corrected under existing delivered routes.

### 2.2 Domain Realities: TeacherResolution & Teacher Access
- **`TeacherResolution` Column**:
  - In `GradeRecord` ([`StageRuleEntities.cs#L125`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Grading/StageRuleEntities.cs#L125)):
    `public string? TeacherResolution { get; set; }`
  - Grounded values from code:
    - `null`: Default unreviewed row / raw import name.
    - `"resolved"`: Set by `EfGradeStore.cs#L229` and `EfGradeStore.cs#L292` once a teacher identity is linked.
    - Protected by `EfGradeStore.cs#L756-764`: `keepResolvedTeacher = current.TeacherResolution == "resolved" && current.TeacherId is > 0 ...`.
    - **No other status strings exist in code** (do NOT invent domain strings like `"rejected"`, `"manual"`, `"pending"`).
- **Target Teacher Scope**:
  - Teacher rows are **annual**: `Teacher.SchoolYear == grade.SchoolYear`.
  - Target teacher must be an existing canonical `Teacher` in the destination data school year.
  - Cross-cycle access: Verified via `CycleAccess.RequireActorCycle` against the grade's `CycleCode` (managers have full cycle access).

### 2.3 UI Seams Comparison
1. **Seam A (`GradesSheetsViewModel` / `GradesSheetsView.xaml`)**:
   - `GradesSheetsViewModel` displays individual student grades filtered by `SchoolYear`, `CycleCode`, `ClassName`, `Subject`, `Semester`.
   - `SelectedRow` selects a single `GradeRowViewModel` by its exact database `Id`.
   - Adding a "تصحيح أستاذ النقطة" (Correct Grade Teacher) button in `GradesSheetsView.xaml` alongside "تصحيح النقطة المحددة" allows direct one-row selection with full grade context.
2. **Seam B (`TeachersViewModel` / `TeachersView.xaml`)**:
   - `TeachersView.xaml#L160-L210` displays `UnresolvedGroups` (`UnresolvedGradeGroup`).
   - However, `UnresolvedGradeGroup` is an aggregate tuple `(TeacherName, Subject, Section, Count)`. It does NOT expose single `GradeRecord` IDs.
- **Seam Conclusion**: The canonical UI seam for selecting and reviewing **ONE** `GradeRecord` is `GradesSheetsViewModel` (or a dedicated single-row drill-down editor), maintaining parity with `GradeCorrectionEditorViewModel`.

### 2.4 Operation Contract, Target Key & Fingerprint
- **Operation Name**: `grade.teacher.update`
- **Required Capabilities**: `Capability.GradesWrite` + `Capability.TeachersWrite` + `Capability.YearReopen`.
- **Role Requirement**: Manager role (`Roles.Admin`, `Roles.Principal`, `Roles.Director`).
- **Target Key**: `CorrectionTarget("GradeRecord", request.GradeId.ToString())`.
- **Scalars for Full Fingerprint**:
  - All 22 `GradeRecord` mapped properties: `{ Id, SchoolYear, CycleCode, StudentId, StudentCode, Section, Subject, SubjectCode, Assessment, Semester, Grade, Absence, MassarStudentId, SourceFileName, SourceSha256, ImportBatchId, TeacherId, TeacherName, TeacherResolution, CreatedAt, UpdatedAt, DeletedAt }`.
- **Allowed Modified Fields**:
  - `TeacherId` (int? canonical teacher id > 0, or null if unlinking).
  - `TeacherName` (string? canonical teacher full name, or null if unlinking).
  - `TeacherResolution` (`"resolved"` when linking, or null when unlinking).
  - `UpdatedAt` (system timestamp).
- **Strict Invariants**:
  - `Grade`, `Absence`, `Subject`, `SubjectCode`, `Assessment`, `Semester`, `StudentId`, `StudentCode`, `Section`, `MassarStudentId`, `SourceFileName`, `SourceSha256`, `ImportBatchId`, `SchoolYear`, `CycleCode`, `CreatedAt`, `DeletedAt` MUST remain byte-identical to trusted database values.
- **Audit**:
  - Single compact `AuditLogEntry` created in the same save with SHA-256 state hashes and teacher IDs.
  - Interceptor skip: Add `grade.teacher.update` to `AuditSaveChangesInterceptor.Capture` skips to prevent duplicate automatic audit.

---

## 3. StudentMovement & Linked Student Effects (Ticket 31)

### 3.1 Source Call Chain & Domain Mechanics
- **Entity**: `Pencil2.Domain.Students.StudentMovement` in [`dotnet/src/Pencil2.Domain/Students/StudentMovement.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Students/StudentMovement.cs#L64-L73).
  - Implements `AuditableEntity, IAudited`.
  - Properties: `int Id`, `int StudentId`, `MovementType MovementType`, `string? FromSection`, `string? ToSection`, `DateOnly MovementDate`, `string? Notes`, `string SchoolYear`, `string CycleCode`.
  - Movement types ([`StudentMovement.cs#L10-L18`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Students/StudentMovement.cs#L10-L18)): `Arrival`, `Departure`, `Internal`, `Dropout`, `Expulsion`, `NotEnrolled`, `TransferredIn`.
- **Creation Seam**: [`StudentCommands.cs#L340-L395`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L340-L395) (`AddMovementAsync`).
  - In a single `_unit.ExecuteAsync` transaction:
    1. Resolves `Student` by `(code, year, cycle)`.
    2. Inserts `StudentMovement`.
    3. Linked Side-Effects:
       - `Internal` with `ToSection != null` -> `_repo.UpdateSectionAsync(student.Id, student.CycleCode, movement.ToSection)`.
       - `Departure` or `Dropout` -> `_repo.UpdateStatusAsync(student.Id, student.CycleCode, StudentStatus.Inactive)`.
       - `Arrival` -> `_repo.UpdateStatusAsync(student.Id, student.CycleCode, StudentStatus.Active)`.
       - `Expulsion`, `NotEnrolled`, `TransferredIn` -> **No student side-effect**!
- **Ordering & Read Behavior**: [`EfStudentRepository.cs#L685-L705`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L685-L705) (`ListMovementsAsync`):
  - Ordered by: `OrderByDescending(m => m.MovementDate).ThenByDescending(m => m.Id)`.
  - Newest movement is considered authoritative for student state.

### 3.2 Atomic Effects & Refusal Boundaries (Avoiding Cascade Replay)
A historical movement correction cannot simply mutate a past movement without considering chronological sequence:
1. **Safe Correction Boundary 1: Event Metadata Only**
   - Correcting `MovementDate` or `Notes` on any `StudentMovement` record.
   - Atomic Effects: Exactly 1 row (`StudentMovement`) updated.
   - Linked Student Effects: None.
2. **Safe Correction Boundary 2: Terminal Movement Only**
   - If a student has multiple movements in the school year, changing `MovementType` or `ToSection` on an *intermediate* movement would invalidate subsequent movements and require replaying the state machine across the year timeline.
   - Because no replay engine exists and cascade recomputations are forbidden by `spec.md`, **structural changes (`MovementType`, `ToSection`) to non-terminal movements MUST BE REFUSED** (`REFUSED_NON_TERMINAL_MOVEMENT`).
   - If the movement is the **terminal (latest) movement** for that student in that school year:
     - Atomic Effects: Exactly 1 `StudentMovement` row updated + exactly 1 `Student` row updated (`Section` and/or `Status`).
     - If `ToSection` is updated: `Student.Section = ToSection` (and target `Section` ensured in `sections` table).
     - If `MovementType` changes between active/inactive types: `Student.Status` is synchronized.
3. **Refusal Boundary 3: Historical Deletions**
   - There is NO deletion method for `StudentMovement` in current production code (`UpdateMovement` and `DeleteMovement` do not exist).
   - Deleting a movement would leave the student's resulting section and status indeterminate (e.g. if `FromSection` was null or inaccurate). Historical movement deletions must be refused.

### 3.3 Unresolved Business Decisions for Triage
The maintainer/parent must make explicit policy choices before Ticket 31 can be triaged as `ready-for-agent`:
- **Uncertainty 1 (Permitted Correction Scope)**:
  - *Option A (Conservative)*: Allow historical correction of `MovementDate` and `Notes` only. Structural errors require current-year administrative reconciliation.
  - *Option B (Terminal-Only)*: Allow metadata corrections on all movements; allow structural corrections (`ToSection`, `MovementType`) ONLY when the target movement is the latest movement for that student in that school year.
- **Uncertainty 2 (FromSection Mutability)**:
  - `FromSection` is stored as free text and does not trigger FK or student side-effects. Should it be freely editable, or strictly validated against known sections?
- **Uncertainty 3 (Erroneous Movement Remedy)**:
  - If an erroneous movement was entered (e.g. student falsely marked `Departure`), should the remedy be:
    - *Alternative 3a*: In-place update of `MovementType` from `Departure` to `Internal`/`Arrival` with `Student.Status` set to `Active`.
    - *Alternative 3b*: Addition of an explicit compensating historical movement (e.g. retroactive `Arrival`).

---

## 4. Classification of Bulk, Import, and Unavailable Matrix Entries

In accordance with `spec.md` §1 and `validation/24-sol-scope-review.md`:
1. **Bulk Operations Refused by Policy**:
   - `StudentCommandService.BulkUpsertAsync` (Massar roster import).
   - `StudentCommandService.UpdateStatusBulkAsync` (Bulk status updates).
   - `StudentCommandService.DeleteByYearAsync` (Annual student wipe).
   - `GradesCommitter.CommitAsync` (NotesCC bulk import) & `GradeImportUndoService.UndoLatestAsync` (Batch undo).
   - `AbsenceService.ImportMonthlyAsync` (Massar monthly absence import).
   - `TimetableSaveService.SaveAsync` (Full timetable redesign).
   - **Rationale**: Wholesale historical bulk replacement or clearing destroys historical integrity and is intentionally refused.
2. **Unavailable Ports & Inherited Limitations**:
   - `IStageTransitionRepository` & `IOrientationRepository`: Registered as `UnavailablePort.Create<...>()` in `AppComposition.cs#L247-L248`.
   - **Rationale**: No production EF Core adapter or database tables exist. These are inherited architectural limits; no rollover subsystem will be invented.

---

## 5. Proposed Shared Hook Hunks (Documentation Only)

The following minimal, additive hunks represent the hooks needed by the parent for `AcademicWriteGuard.cs`, `ClosedYearBackstop.cs`, and `AuditSaveChangesInterceptor.cs`. **NO shared files were modified.**

### 5.1 Proposed Hunks for `AcademicWriteGuard.cs`
```csharp
// --- PROPOSED HUNK: AcademicWriteGuard.cs (Inside EvaluateYear, string.CompareOrdinal(year, currentYear) < 0) ---

// 1. StudentFile Checklist Cell Correction (Ticket 29)
if (string.CompareOrdinal(year, currentYear) < 0
    && intent.Operation == StudentFileCorrection.Operation
    && intent.Capability == Capability.StudentFilesWrite
    && intent.StudentId is long fileStudentId
    && ConfirmedCorrection.Current is { } fileCorrection
    && fileCorrection.Operation.Name == intent.Operation
    && fileCorrection.Operation.Capability == intent.Capability
    && fileCorrection.Operation.SchoolYear == year
    && fileCorrection.ActorId == actor.UserId
    && fileCorrection.Operation.CycleCode == actor.CycleCode
    && fileCorrection.Operation.Target.EntityType == "StudentFile"
    && fileCorrection.Operation.Target.EntityId.StartsWith(fileStudentId.ToString(CultureInfo.InvariantCulture) + ":", StringComparison.Ordinal)
    && fileCorrection.Matches(fileCorrection.Operation))
{
    return AcademicWriteDecision.Allowed;
}

// 2. GradeRecord Teacher Identity Correction (Ticket 30)
if (string.CompareOrdinal(year, currentYear) < 0
    && intent.Operation == GradeTeacherCorrection.Operation
    && (intent.Capability == Capability.GradesWrite || intent.Capability == Capability.TeachersWrite)
    && intent.GradeId is int gradeId
    && ConfirmedCorrection.Current is { } gradeTeacherCorrection
    && gradeTeacherCorrection.Operation.Name == intent.Operation
    && gradeTeacherCorrection.Operation.SchoolYear == year
    && gradeTeacherCorrection.ActorId == actor.UserId
    && gradeTeacherCorrection.Operation.CycleCode == actor.CycleCode
    && gradeTeacherCorrection.Operation.Target.EntityType == "GradeRecord"
    && gradeTeacherCorrection.Operation.Target.EntityId == gradeId.ToString(CultureInfo.InvariantCulture)
    && gradeTeacherCorrection.Matches(gradeTeacherCorrection.Operation))
{
    return AcademicWriteDecision.Allowed;
}

// 3. StudentMovement Correction (Ticket 31)
if (string.CompareOrdinal(year, currentYear) < 0
    && intent.Operation == StudentMovementCorrection.Operation
    && intent.Capability == Capability.StudentsWrite
    && intent.StudentId is long movementStudentId
    && ConfirmedCorrection.Current is { } movementCorrection
    && movementCorrection.Operation.Name == intent.Operation
    && movementCorrection.Operation.Capability == intent.Capability
    && movementCorrection.Operation.SchoolYear == year
    && movementCorrection.ActorId == actor.UserId
    && movementCorrection.Operation.CycleCode == actor.CycleCode
    && movementCorrection.Operation.Target.EntityType == "StudentMovement"
    && movementCorrection.Matches(movementCorrection.Operation))
{
    return AcademicWriteDecision.Allowed;
}
```

### 5.2 Proposed Hunks for `ClosedYearBackstop.cs`
```csharp
// --- PROPOSED HUNK: ClosedYearBackstop.cs (Inside IsConfirmedEffect dispatch) ---
if (operation.Name == StudentFileCorrection.Operation)
{
    return StudentFileCorrectionPlan.IsConfirmed(context, entry, correction);
}

if (operation.Name == GradeTeacherCorrection.Operation)
{
    return GradeTeacherCorrectionPlan.IsConfirmed(context, entry, correction);
}

if (operation.Name == StudentMovementCorrection.Operation)
{
    return StudentMovementCorrectionPlan.IsConfirmed(context, entry, correction);
}
```

### 5.3 Proposed Hunks for `AuditSaveChangesInterceptor.cs`
```csharp
// --- PROPOSED HUNK: AuditSaveChangesInterceptor.cs (Inside Capture skips) ---
// GradeTeacherCorrection provides its own compact audit in the same save
if (entry.Entity is Pencil2.Domain.Grading.GradeRecord
    && correction?.Operation.Name == GradeTeacherCorrection.Operation)
{
    continue;
}
// Note: StudentFile and StudentMovement do NOT skip the interceptor; they rely on
// the interceptor's built-in DiffSnapshot audit for IAudited entities.
```

---

## 6. Proposed Verification Tests (PROPOSED NOT RUN)

Tests are formulated to target real components against migrated SQLite test databases, exercising ambient `ConfirmedCorrection.ExecuteAsync`, strict schema constraints, and transaction rollbacks.

```powershell
# Proposed test commands (PROPOSED NOT RUN - Parent owns execution):
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StudentFileCorrection|FullyQualifiedName~GradeTeacherCorrection|FullyQualifiedName~StudentMovementCorrection"
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StudentFileCorrection|FullyQualifiedName~GradeTeacherCorrection|FullyQualifiedName~StudentMovementCorrection"
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StudentFiles|FullyQualifiedName~GradesSheets|FullyQualifiedName~StudentMovements"
```

---

## 7. Touched Documents Summary

1. `.scratch/academic-policy/validation/24-remaining-facts-refinement.md` (this report).
2. `.scratch/academic-policy/issues/29-historical-student-file-cell-correction.md` (new ticket, `Status: needs-triage`).
3. `.scratch/academic-policy/issues/30-historical-grade-teacher-identity-correction.md` (new ticket, `Status: needs-triage`).
4. `.scratch/academic-policy/issues/31-historical-student-movement-correction.md` (new ticket, `Status: needs-triage`).
5. `.scratch/academic-policy/issues/24-other-historical-maintenance.md` (Delivery & Comments updated, `Status: needs-triage` preserved).
