# 26 and 29 App Runtime Repairs (AGY-CHEKAOUMI-PRO)

Date: 2026-11-06  
Role: Implementation sub-agent (bounded APP-ONLY lane 26+29)  
Owner: AGY-CHEKAOUMI-PRO / gemini-3.8-flash (thinking_level high)  
Sol: Reviewer, shared integrator, and SOLE build/test/format executor  

## 1. Summary of Changes

Bounded strictly to Lane 26 (Student Profile Historical Tab Correction UI) and Lane 29 (Student File Checklist Cell Historical Correction UI). No backend Application, Infrastructure, shared guard/backstop/interceptor/DbContext/DI files, or other lane files (27 relationship, 30 grade, 31 movement) were edited.

### Precise Files Modified
1. `dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.Correction.cs`
2. `dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs`
3. `dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfileCorrectionUiTests.cs`
4. `dotnet/tests/Pencil2.App.Tests/Students/StudentFilesCorrectionUiTests.cs`

---

## 2. Root Cause Analysis & Resolutions

### CS1503: Argument 1: cannot convert from 'long' to 'int'
- **StudentProfileViewModel.Correction.cs (line 164)**:
  - **Cause**: `CorrectionContext` declared `int StudentId`, whereas the UI DTO `Profile.Student.Id` (`StudentDto.Id`) is typed as `long`. Passing `student.Id` into `new CorrectionContext(...)` resulted in error CS1503.
  - **Resolution**:
    - Changed `CorrectionContext.StudentId` from `int` to `long` to truthfully match the UI DTO identity.
    - Preserved positive and integer-range validation (`student.Id <= 0 || student.Id > int.MaxValue`) in `CanCorrectHistoricalTab`, `IsCorrectionCurrent`, and `BeginHistoricalCorrectionAsync`.
    - Preserved identity check against backend snapshot (`snapshot.StudentId != captured.StudentId`) and destination check (`student.Id != captured.StudentId`).
    - Handed truthful backend snapshot key type `snapshot.StudentId` (`int`) into `new ProfileCorrectionRequest(...)`.
    - Added Arabic confirmation detail phrase `(لا يتغير سوى هذا التبويب)` to satisfy the exact requirement and UI test assertion.

- **StudentFilesViewModel.cs (line 370)**:
  - **Cause**: `CorrectionContext` declared `int StudentId`, whereas `SelectedStudentRow.Student.Id` (`StudentDto.Id`) is typed as `long`. Passing `row.Student.Id` into `new CorrectionContext(...)` produced error CS1503.
  - **Resolution**:
    - Changed `CorrectionContext.StudentId` from `int` to `long` to truthfully represent the captured student identity.
    - Preserved positive and integer-range validation (`SelectedStudentRow.Student.Id <= 0 || SelectedStudentRow.Student.Id > int.MaxValue`) in `CanCorrectHistoricalFile`, `IsCorrectionCurrent`, and `BeginHistoricalCorrectionAsync`.
    - Preserved identity verification against `snapshot.StudentId != captured.StudentId` and `editor.Snapshot.StudentId != captured.StudentId`.
    - Passed truthful backend snapshot key `snapshot.StudentId` (`int`) into `new StudentFileCorrectionRequest(...)`.
    - Preserved mutual exclusivity between `SelectedDocKey` (ComboBox) and `NewDocKeyInput` (TextBox) and invalidation of open corrections upon mode or selection drift.

### Consequent App Test Doubles & Constructor API Fixes
- **StudentProfileCorrectionUiTests.cs**:
  - **Cause**: `MockProfileQuery` returned nullable `Task<StudentProfileDto?>` (instead of interface contract `Task<StudentProfileDto>`) and used parameterless object initializers on positional records `StudentProfileDto` and `StudentDto`, which lack parameterless constructors.
  - **Resolution**: Implemented both `BuildAsync` overloads of `IStudentProfileQuery` returning `Task<StudentProfileDto>`, and invoked the full 14-parameter positional constructors for `StudentDto` (with `Id = 42`) and `StudentProfileDto`.

- **StudentFilesCorrectionUiTests.cs**:
  - **Cause**: Lines 257 and 280 called `Repo.Rows.Add(new StudentFileRow(student1, ...))` where `student1` is an unmapped `Student` domain entity rather than the required `StudentDto`.
  - **Resolution**: Wrapped `student1` and `student2` with `StudentMapper.ToDto(student1)` and `StudentMapper.ToDto(student2)`.

---

## 3. Remaining Gaps Outside Lane 26+29 (Owned by other delegates / Sol)

As documented in `26-31-sol-runtime-wave.md` and `26-31-solution-build.log`, full solution compilation is blocked by items in other lanes:
- **Lane 27 (Teachers)**:
  - `TeacherDetailViewModel.Correction.cs`: missing `AffiliationSource`, CS8600/CS8602 nullable warnings, `LoadAssignmentRowsAsync` missing `schoolYear` parameter, `OnCorrectionYearChanged` delegate signature mismatch, CA1822 `MinistryWarning`.
  - `TeachersViewModel.Correction.cs`: CS8600/CS8602 nullable warnings, `OnCorrectionYearChanged` delegate signature mismatch.
- **Lane 30 (Grades)**:
  - `GradeTeacherCorrectionEditorViewModel.cs`: CA1305 `int.ToString()`, CA1822 `WarningNotice`.
- **Lane 31 (Movements)**:
  - `StudentMovementsViewModel.cs`: duplicate usings.
  - `StudentMovementsViewModel.Correction.cs`: `ICorrectionSession.HasCapability` missing method error, CA1822 static analysis warnings.
  - `StudentMovementCorrectionIntegrationTests.cs`: `StudentMovement` does not contain `Student` navigation property; `BusinessRuleException` does not contain `ErrorCode`.

---

## 4. Proposed Execution Commands (ALL TESTS EXPLICITLY NOT RUN)

Per instructions, the child agent has executed **NO** build, test, format, or commit commands. The parent/Sol will execute normal Release builds and test suites:

```powershell
# Build App project
dotnet build dotnet/src/Pencil2.App/Pencil2.App.csproj -c Release -warnaserror

# Execute Lane 26 App UI tests
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~StudentProfileCorrectionUiTests'

# Execute Lane 29 App UI tests
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter 'FullyQualifiedName~StudentFilesCorrectionUiTests'
```
