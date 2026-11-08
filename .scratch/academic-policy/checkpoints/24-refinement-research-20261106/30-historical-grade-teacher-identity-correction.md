# Confirm an exact historical grade teacher identity correction

Status: needs-triage
Delivery: Research specification formulated for parent review and triage; defines bounded single-row GradeRecord teacher identity correction contract, immutable digest and 22-scalar fingerprint, target annual canonical teacher validation, additive GradeTeacher correction store and plan, UI seam selection, and parent hook hunks; ALL TESTS PROPOSED NOT RUN; parent owns triage, dispatch, shared-hook integration, and test execution.
Owner: AGY-CHEKAOUMI-PRO / gemini-3.8-flash / thinking_level high; Sol review and build/test runner
Related: 01, 05, 19, 21, 24, 25, 27

---

## 1. Concrete Problem & Before/After Behavior

### Current Behavior
In `GradeRecord` ([`StageRuleEntities.cs#L92-L126`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Grading/StageRuleEntities.cs#L92-L126)), teacher identity is represented by three columns:
- `TeacherId` (int? foreign key to annual `Teacher.Id`),
- `TeacherName` (string? canonical or raw import teacher name),
- `TeacherResolution` (string?, `"resolved"` when mapped by a manager, or `null` for unreviewed raw imports).

Two delivered adapters touch adjacent areas, but neither addresses single-row grade teacher identity:
1. Delivered `grade.update` (Ticket 21 / 25): Strictly scoped to `Grade` (numeric mark) and `Absence`. Its fingerprint covers all 22 scalars and its plan explicitly refuses any modification to `TeacherId`, `TeacherName`, or `TeacherResolution`.
2. Delivered `teacher_assignment.review` (Ticket 27b): Scoped to `TeacherTeachingAssignment` decision fields (`Confidence`, `CycleCode`, etc.) in the teacher drawer; it updates zero `GradeRecord` rows.
3. Existing `AssignmentReviewService.ResolveGradesAsync` ([`AssignmentReview.cs#L250-L317`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs#L250-L317)): A bulk operation grouping unresolved grades by `(teacherName, subject, section)` across the active session year, creating assignment suggestions and bulk-updating all matching rows. Bulk operations are intentionally refused for historical years (`spec.md` §1).

When an individual grade row in a historical year has an erroneous teacher mapping (e.g. from an incorrect bulk match, a typo in a raw import file, or an incorrect teacher assignment), there is currently **no reachable, bounded mechanism** to correct that single row's teacher identity.

### Target After Behavior
An authorized manager possessing `Capability.GradesWrite`, `Capability.TeachersWrite`, and `Capability.YearReopen` can select an individual `GradeRecord` in a historical school year. Through an explicit correction workflow, the user can review the current teacher identity (`TeacherName`, `TeacherResolution`), select an independently validated canonical teacher belonging to the same school year and cycle, and confirm the correction with a mandatory Arabic reason. The operation modifies **only** `TeacherId`, `TeacherName`, and `TeacherResolution`, while strictly freezing all numeric marks, justified absence markers, assessment metadata, student identity, and import batch provenance.

---

## 2. Call Chain & Production Seams (Exact Source Evidence)

- **Domain Model**:
  - `dotnet/src/Pencil2.Domain/Grading/StageRuleEntities.cs` lines 92–126 (`GradeRecord : IAudited, ISoftDeletable, ICycleScoped`).
  - Columns: `Id`, `SchoolYear`, `CycleCode`, `StudentId`, `StudentCode`, `Section`, `Subject`, `Grade`, `Semester`, `SubjectCode`, `Assessment`, `Absence`, `MassarStudentId`, `SourceFileName`, `SourceSha256`, `ImportBatchId`, `TeacherId`, `TeacherName`, `TeacherResolution`, `CreatedAt`, `UpdatedAt`, `DeletedAt`.
- **Application Services**:
  - `dotnet/src/Pencil2.Application/Grades/GradeService.cs` (ordinary grade commands; lines 206–245).
  - Additive Seam: `GradeService.CorrectHistoricalGradeTeacherAsync(GradeTeacherCorrectionRequest request, CancellationToken ct)`.
  - Additive Store & Plan: `IGradeTeacherCorrectionStore` in `dotnet/src/Pencil2.Application/Grades/GradeTeacherCorrection.cs`.
- **Infrastructure Persistence**:
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs` lines 215–235 (`ResolveTeacherAsync`), lines 240–305 (`ReassignTeacherAsync`), lines 755–765 (`keepResolvedTeacher` invariant).
  - Additive Store: `EfGradeTeacherCorrectionStore` with `GradeTeacherCorrectionPlan` in `dotnet/src/Pencil2.Infrastructure/Data/GradeTeacherCorrectionPlan.cs`.
- **Teacher Validation**:
  - `dotnet/src/Pencil2.Application/Teachers/TeacherService.cs` lines 147–170 (`Find` / `GetByIdAsync`).
  - Verified Annual Boundary: Target `Teacher.SchoolYear` must equal `GradeRecord.SchoolYear`.
  - Cycle Access: Verified via `CycleAccess.RequireActorCycle` against the grade's `CycleCode`.

---

## 3. UI Seam Identification

Two potential UI seams were investigated:
1. **Seam A (`GradesSheetsViewModel` / `GradesSheetsView.xaml`)**:
   - In [`GradesSheetsViewModel.cs`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/GradesViewModels.cs#L161-L235) and [`GradesSheetsView.xaml`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml#L30-L55), the sheet presents individual student grades.
   - `SelectedRow` selects a single `GradeRowViewModel` with an exact database `Id`.
   - `GradesSheetsViewModel.Correction.cs` already encapsulates one-row historical selection (`BeginCorrectionCommand`). Adding a sibling command `BeginTeacherCorrectionCommand` and editor `GradeTeacherCorrectionEditorViewModel` allows the user to view the existing teacher, select a replacement teacher from a filtered canonical teacher dropdown, and confirm.
2. **Seam B (`TeachersViewModel` / `TeachersView.xaml`)**:
   - In [`TeachersView.xaml#L160-L210`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml#L160-L210), `UnresolvedGroups` displays aggregated tuples of `(TeacherName, Subject, Section, Count)`.
   - `TeachersViewModel` does not expose individual grade record rows, only bulk counts. Selecting an individual row from this surface would require a new drill-down dialog.
- **Seam Conclusion**: The canonical primary seam is `GradesSheetsViewModel` (or a dedicated single-row drill-down editor), which operates directly on individual `GradeRecord` entities.

---

## 4. Operation Contract, Target Key, and Fingerprint

### 4.1 Operation & Target
- **Operation Name**: `grade.teacher.update`
- **Required Capabilities**: `Capability.GradesWrite` + `Capability.TeachersWrite` + `Capability.YearReopen`.
- **Role Requirement**: Manager role (`Roles.Admin`, `Roles.Principal`, `Roles.Director`).
- **Target Key**: `CorrectionTarget(EntityType="GradeRecord", EntityId="{GradeId}")`.
- **Annual School Year Authority**: `request.SchoolYear < SchoolYearCalendar.FromTimeProvider(clock)`.

### 4.2 Resolution Status Semantics
- Grounded values from source code (`EfGradeStore.cs#L229, L292`):
  - `null`: Default / unreviewed import name / unlinked.
  - `"resolved"`: Successfully linked to a canonical `Teacher`.
- **Invariants**: Do NOT invent status strings like `"rejected"`, `"manual"`, or `"pending"`. When a canonical teacher is linked, `TeacherResolution` is set to `"resolved"`. If unlinked, it reverts to `null`.

### 4.3 Fingerprint & Staleness Verification
The fingerprint covers ALL 22 mapped properties of `GradeRecord` ([`GradeCorrection.cs#L120-L135`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Grades/GradeCorrection.cs#L120-L135)):
```csharp
public static class GradeTeacherCorrection
{
    public const string Operation = "grade.teacher.update";

    public static string Fingerprint(GradeRecord row)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.Id, row.SchoolYear, row.CycleCode, row.StudentId, row.StudentCode, row.Section,
            row.Subject, row.SubjectCode, row.Assessment, row.Semester, row.Grade, row.Absence,
            row.MassarStudentId, row.SourceFileName, row.SourceSha256, row.ImportBatchId,
            row.TeacherId, row.TeacherName, row.TeacherResolution,
            row.CreatedAt, row.UpdatedAt, row.DeletedAt,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static CorrectionOperation For(GradeTeacherCorrectionRequest request, string actorCycle)
    {
        byte[] digestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.GradeId,
            request.SchoolYear,
            request.CycleCode,
            request.StudentCode,
            request.Subject,
            request.Semester,
            request.ExpectedTeacherId,
            request.ExpectedTeacherName,
            request.ExpectedTeacherResolution,
            request.ExpectedStateHash,
            request.ExpectedUpdatedAt,
            request.ProposedTeacherId,
            request.ProposedTeacherName,
            request.ProposedTeacherResolution,
        });

        return new CorrectionOperation(
            Operation,
            request.SchoolYear,
            actorCycle,
            Capability.GradesWrite,
            new CorrectionTarget(
                "GradeRecord",
                request.GradeId.ToString(CultureInfo.InvariantCulture),
                RelatedSection: request.Section,
                InputDigest: Convert.ToHexString(SHA256.HashData(digestBytes))));
    }
}
```

---

## 5. Exact Allowed Effects & Invariants (Closed)

In one atomic `SaveChangesAsync`:
- **Allowed Modified Fields on `GradeRecord`**:
  - `TeacherId = request.ProposedTeacherId`
  - `TeacherName = request.ProposedTeacherName`
  - `TeacherResolution = request.ProposedTeacherResolution` (either `"resolved"` or `null`)
  - `UpdatedAt = system timestamp`
- **Strict Invariants (Byte-identical to trusted database values)**:
  - Numeric Mark: `Grade`
  - Absence Marker: `Absence`
  - Student Identity: `StudentId`, `StudentCode`, `Section`
  - Assessment Scope: `Subject`, `SubjectCode`, `Assessment`, `Semester`
  - Import Provenance: `MassarStudentId`, `SourceFileName`, `SourceSha256`, `ImportBatchId`
  - Entity Metadata: `Id`, `SchoolYear`, `CycleCode`, `CreatedAt`, `DeletedAt` (null)
- **Zero Additional Entity Changes**:
  - Does NOT create `TeacherTeachingAssignment` suggestions (distinguishing it from current-year `ResolveGradesAsync`).
  - Does NOT alter `Teacher` records.
  - Zero other grade records touched (strictly one row).

---

## 6. Audit Minimization

- **Compact Audit Log**:
  - Created by `GradeTeacherCorrectionPlan` in the same save.
  - `EntityType = "GradeRecord"`, `EntityId = "{GradeId}"`, `CycleCode = request.CycleCode`, `Action = AuditAction.Updated`.
  - `BeforeJson`: `{ operation, schoolYear, cycleCode, gradeId, studentCode, subject, semester, teacherId = oldId, teacherName = oldName, teacherResolution = oldRes, stateHash }`.
  - `AfterJson`: `{ operation, schoolYear, cycleCode, gradeId, studentCode, subject, semester, teacherId = newId, teacherName = newName, teacherResolution = newRes, stateHash }`.
  - Sensitive student data or raw import notes never appear.
- **Interceptor Skip**:
  - In `AuditSaveChangesInterceptor.cs` line 222, add skip for `GradeTeacherCorrection.Operation` to prevent duplicate automatic auditing of `GradeRecord`.

---

## 7. Shared Hooks Required for Parent Merge (Documentation Only)

### 7.1 `AcademicWriteGuard.cs`
```csharp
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
```

### 7.2 `ClosedYearBackstop.cs`
```csharp
if (operation.Name == GradeTeacherCorrection.Operation)
{
    return GradeTeacherCorrectionPlan.IsConfirmed(context, entry, correction);
}
```

### 7.3 `AuditSaveChangesInterceptor.cs`
```csharp
if (entry.Entity is Pencil2.Domain.Grading.GradeRecord
    && correction?.Operation.Name == GradeTeacherCorrection.Operation)
{
    continue;
}
```

---

## 8. Proposed Tests (PROPOSED NOT RUN — Parent Runs All Gates)

- **Unit Tests (`Pencil2.Application.Tests/Grades/GradeTeacherCorrectionTests.cs`)**:
  - Target teacher validation: rejects foreign-year teacher (`teacher.SchoolYear != grade.SchoolYear`).
  - Target teacher validation: rejects negative or nonexistent teacher ID.
  - Rejects unauthorized roles (non-managers refused).
  - Validates `TeacherResolution` is strictly `"resolved"` or `null`.
- **Integration Tests (`Pencil2.Infrastructure.Tests/Data/GradeTeacherCorrectionIntegrationTests.cs`)**:
  - Updating teacher on an existing grade row succeeds inside `ConfirmedCorrection.ExecuteAsync`.
  - Verifies that marks (`Grade`), absence (`Absence`), and import provenance (`ImportBatchId`, `SourceFileName`) remain untouched.
  - Interceptor skip functions properly; plan emits exact compact audit row.
  - Stale fingerprint / stale `UpdatedAt` throws `CONCURRENT_CHANGE`.
  - Forged modifications (e.g. attempting to change grade mark during teacher correction) throw backstop violation.
- **UI Tests (`Pencil2.App.Tests/Grades/GradeTeacherCorrectionUiTests.cs`)**:
  - Manager role enables `BeginTeacherCorrectionCommand`; viewer / teacher role disables it.
  - Destination switch or cancellation invalidates pending correction.

```powershell
# Proposed test commands (PROPOSED NOT RUN):
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~GradeTeacherCorrection"
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~GradeTeacherCorrection"
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~GradesSheets"
```
