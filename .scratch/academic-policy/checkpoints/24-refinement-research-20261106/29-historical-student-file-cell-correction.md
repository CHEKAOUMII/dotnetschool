# Confirm an exact historical student file checklist cell correction

Status: needs-triage
Delivery: Research specification formulated for parent review and triage; defines bounded single-cell StudentFile correction contract, immutable digest and full-scalar fingerprint, additive StudentFiles correction store, plan, typed UI editor, and parent hook hunks; ALL TESTS PROPOSED NOT RUN; parent owns triage, dispatch, shared-hook integration, and test execution.
Owner: AGY-CHEKAOUMI-PRO / gemini-3.8-flash / thinking_level high; Sol review and build/test runner
Related: 01, 05, 19, 24

---

## 1. Concrete Problem & Before/After Behavior

### Current Behavior
In `StudentFilesViewModel` ([`StudentFilesViewModel.cs#L64-L75`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs#L64-L75)) and `StudentFilesView.xaml` ([`StudentFilesView.xaml#L43-L65`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentFilesView.xaml#L43-L65)), the student administrative filing checklist is displayed per school year. Ordinary checklist cell toggles execute `StudentCommandService.SetDocumentStatusAsync` ([`StudentCommands.cs#L398-L417`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L398-L417)), requiring `Capability.StudentFilesWrite` for the selected year. When the active school year is in the past (`year < currentYear`), both `AcademicWriteGuard` and EF Core's `ClosedYearBackstop` refuse the write with `NON_CURRENT_SCHOOL_YEAR`. Consequently, the historical checklist grid is strictly read-only, and no authorized exceptional correction route exists to fix an administrative filing error (such as a wrongly marked missing birth certificate or unrecorded mandatory document).

### Target After Behavior
An authorized administrator or supervisor possessing `Capability.StudentFilesWrite` and `Capability.YearReopen` can select an individual student document cell in a historical school year. Clicking a dedicated "تصحيح وثيقة تلميذ" (Correct Student Document) action opens an explicit one-cell correction editor. The editor displays the target student's name, code, school year, cycle, and document key, compares the current status (Present, Absent, or Unrecorded) with the proposed status, warns about historical document records impact, requires a nonblank Arabic reason, and prepares a one-shot `ConfirmedCorrection`. Upon confirmation, the cell is updated atomically in the database with an automatic, minimized audit log entry. The ordinary historic grid remains read-only; future years and unauthorized actors remain strictly refused.

---

## 2. Call Chain & Production Seams (Exact Source Evidence)

- **UI Seam**:
  - `dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs` lines 64–75 (`ToggleDocumentAsync`), lines 56–62 (`LoadAsync`).
  - `dotnet/src/Pencil2.App/Students/Views/StudentFilesView.xaml` lines 43–65 (`DataGrid` with `Rows` of `StudentFileRow`).
  - Registered transient in `AppComposition.cs` line 141.
- **Application Seam**:
  - `dotnet/src/Pencil2.Application/Students/StudentCommands.cs` lines 398–417 (`SetDocumentStatusAsync`).
  - Gate: `string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentFilesWrite, year));`.
  - Additive correction method: `StudentCommandService.CorrectHistoricalDocumentStatusAsync(StudentFileCorrectionRequest request, CancellationToken ct)`.
- **Infrastructure Seam**:
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs` lines 790–826 (`SetDocumentStatusAsync`).
  - Additive store: `IStudentFileCorrectionStore` implemented by `EfStudentFileCorrectionStore` with `StudentFileCorrectionPlan`.
- **Domain Entity & Configuration**:
  - `dotnet/src/Pencil2.Domain/Students/StudentFile.cs` lines 17–24 (`StudentFile : AuditableEntity, IAudited`).
  - `dotnet/src/Pencil2.Infrastructure/Data/StudentFileEntityConfiguration.cs` lines 12–25 (`student_files` table, unique index on `(StudentId, DocKey, SchoolYear)` filtered by `deleted_at IS NULL`).

---

## 3. Operation Contract, Target Key, and Fingerprint

### 3.1 Operation & Target
- **Operation Name**: `student_file.update`
- **Required Capabilities**: `Capability.StudentFilesWrite` + `Capability.YearReopen` (verified via `AccessPolicy.Require`).
- **Target Key**: `CorrectionTarget(EntityType="StudentFile", EntityId="{StudentId}:{DocKey}")`.
- **Annual Identity**: `StudentId` is the annual student record primary key for `SchoolYear` and `CycleCode`. `DocKey` is the well-known document identifier (e.g. `birth_certificate`, `photo`, `vaccination_record`).

### 3.2 Fingerprint & Staleness Verification
Mapped scalars of `StudentFile` ([`StudentFile.cs#L17-L24`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Students/StudentFile.cs#L17-L24)):
- `Id`: int
- `StudentId`: int
- `DocKey`: string
- `IsPresent`: bool
- `SchoolYear`: string
- `CycleCode`: string
- `CreatedAt`: DateTime?
- `UpdatedAt`: DateTime?
- `DeletedAt`: DateTime?

```csharp
public static class StudentFileCorrection
{
    public const string Operation = "student_file.update";

    public static string Fingerprint(StudentFile? row, int studentId, string docKey, string year, string cycle)
    {
        if (row is null)
        {
            byte[] absentBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                present = false,
                StudentId = studentId,
                DocKey = docKey,
                SchoolYear = year,
                CycleCode = cycle,
            });
            return Convert.ToHexString(SHA256.HashData(absentBytes));
        }

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.Id,
            row.StudentId,
            row.DocKey,
            row.IsPresent,
            row.SchoolYear,
            row.CycleCode,
            row.CreatedAt,
            row.UpdatedAt,
            row.DeletedAt,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static CorrectionOperation For(StudentFileCorrectionRequest request, string actorCycle)
    {
        byte[] digestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.StudentId,
            request.StudentCode,
            request.SchoolYear,
            request.CycleCode,
            request.DocKey,
            request.ExpectedStateHash,
            request.ExpectedUpdatedAt,
            request.ProposedIsPresent,
        });

        return new CorrectionOperation(
            Operation,
            request.SchoolYear,
            actorCycle,
            Capability.StudentFilesWrite,
            new CorrectionTarget(
                "StudentFile",
                $"{request.StudentId}:{request.DocKey}",
                InputDigest: Convert.ToHexString(SHA256.HashData(digestBytes))));
    }
}
```

---

## 4. Exact Allowed Effects & Invariants (Closed)

In one atomic `SaveChangesAsync`:
- **If the row previously existed**:
  - `EntityState.Modified` on exactly ONE `StudentFile` entity.
  - Allowed modified property: `IsPresent = request.ProposedIsPresent`, and system-stamped `UpdatedAt`.
  - Plan rejects any change to: `Id`, `StudentId`, `DocKey`, `SchoolYear`, `CycleCode`, `CreatedAt`, `DeletedAt`.
- **If the cell was previously unrecorded (absent in DB)**:
  - `EntityState.Added` on exactly ONE `StudentFile` entity.
  - Initialized strictly with: `StudentId = request.StudentId`, `DocKey = request.DocKey`, `IsPresent = request.ProposedIsPresent`, `SchoolYear = request.SchoolYear`, `CycleCode = request.CycleCode`, `DeletedAt = null`.
- **Zero other entity changes**: Any pending change to `Student`, `StudentProfileData`, `StudentMovement`, or other files is rejected by `plan.RequirePendingEffectsUnchanged()`.
- **No Deletions**: Cell correction never performs physical or soft deletion (`DeletedAt` remains null).

---

## 5. Audit Minimization & Interceptor Behavior

- **Entity IS `IAudited`**: `StudentFile` implements `IAudited` and `AuditableEntity`.
- **Actual Automatic Interceptor Mechanics**:
  - In `AuditSaveChangesInterceptor.cs` lines 230–275, `StudentFile` is automatically captured during `Capture(context)`.
  - For `EntityState.Modified`, `DiffSnapshot` records only the changed properties (`is_present`, `updated_at`, and the primary key `id`).
  - For `EntityState.Added`, `Snapshot` records the initialized checklist scalars.
  - Ambient reason is automatically bound from `ConfirmedCorrection.Current`:
    `$"تصحيح تاريخي {correction.Operation.SchoolYear} ({correction.Operation.Name}): {correction.Reason}"`.
  - Two-save atomicity in `SaveWithAuditAsync` ensures the audit entry captures the generated `Id` of newly added rows, verifies `ConfirmedCorrection.Current?.RequireValid()`, and commits inside one transaction.
- **Architectural Boundary**: No manual `AuditLogEntry` creation is needed in the plan; no speculative interceptor bypass is required. This guarantees exact parity with existing audited entity behavior while eliminating any risk of duplicate audit rows.

---

## 6. UI Workflow & Seam

1. **Location**: `dotnet/src/Pencil2.App/Students/StudentFilesViewModel.Correction.cs` (new partial) and `StudentFileCorrectionEditorViewModel.cs`.
2. **Read-Only Separation**: In `StudentFilesView.xaml`, ordinary check toggles remain disabled for historical years (`year < currentYear`).
3. **Correction Trigger**: A "تصحيح وثيقة" button or row action enables `BeginCorrectionCommand`.
4. **Pre-Dialog Freeze**:
   - Captures loaded context: student code, student ID, data school year, cycle code, document key.
   - Fresh EF read of the `StudentFile` row; computes `ExpectedStateHash` and `ExpectedUpdatedAt`.
   - Refuses immediately with `NO_CHANGES` if proposed `IsPresent` equals existing status.
   - Prepares one-shot `CorrectionExecution.Prepare(StudentFileCorrection.For(request, actorCycle))`.
5. **Confirmation Dialog**:
   - Arabic Warning modal (`ConfirmType.Warning`, `RequireInput: true`).
   - Human-readable detail (no hashes in UX): Student name/code, document key title, data year, previous value (`مقدم` / `غير مقدم` / `غير مسجل`) -> proposed value, consequence warning.
   - Mandatory nonblank reason input.
6. **Execution**:
   - Executes inside `confirmed.ExecuteAsync(...)`.
   - On commit, reloads `LoadAsync` to refresh `Rows` and stats.
   - Any cancellation or session context switch invalidates the one-shot token without database modification.

---

## 7. Shared Hooks Required for Parent Merge (Documentation Only)

### 7.1 `AcademicWriteGuard.cs`
Inside `EvaluateYear` under `string.CompareOrdinal(year, currentYear) < 0`:
```csharp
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
```

### 7.2 `ClosedYearBackstop.cs`
Add allowlist entry and plan dispatch:
```csharp
if (operation.Name == StudentFileCorrection.Operation)
{
    return StudentFileCorrectionPlan.IsConfirmed(context, entry, correction);
}
```

---

## 8. Proposed Tests (PROPOSED NOT RUN — Parent Runs All Gates)

- **Unit Tests (`Pencil2.Application.Tests/Students/StudentFileCorrectionTests.cs`)**:
  - Request validation: positive `StudentId`, nonblank `DocKey`, valid historical year, nonblank reason.
  - Fingerprint stability for present and absent rows.
  - Rejection of future years (`year >= currentYear`) and cycle mismatches.
- **Integration Tests (`Pencil2.Infrastructure.Tests/Data/StudentFileCorrectionIntegrationTests.cs`)**:
  - Modifying existing cell succeeds inside ambient `ConfirmedCorrection.ExecuteAsync`.
  - Adding previously unrecorded cell succeeds with correct generated ID and foreign key.
  - Closed-year calendar state does not block confirmed correction; missing confirmation throws `NON_CURRENT_SCHOOL_YEAR`.
  - Interceptor generates exact single `AuditLogEntry` with diff snapshot and Arabic reason; rollback on audit failure.
  - Stale fingerprint / stale `UpdatedAt` throws `CONCURRENT_CHANGE`.
  - Forged modifications (e.g. attempting to change `StudentId` or mutate `Student`) throw backstop violations.
- **UI Tests (`Pencil2.App.Tests/Students/StudentFilesCorrectionUiTests.cs`)**:
  - Read-only historic grid leaves ordinary commands disabled.
  - Valid confirmation completes and triggers reload; cancellation or blank reason writes nothing.
  - Destination switch invalidates pending correction.

```powershell
# Proposed test commands (PROPOSED NOT RUN):
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StudentFileCorrection"
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StudentFileCorrection"
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StudentFiles"
```
