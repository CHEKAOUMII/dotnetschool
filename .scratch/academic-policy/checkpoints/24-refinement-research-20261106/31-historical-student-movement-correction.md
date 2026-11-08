# Confirm a bounded historical student movement correction

Status: needs-triage
Delivery: Research specification formulated for parent review and triage; defines bounded StudentMovement correction semantics, traces atomic linked side-effects on Student.Section and Student.Status, establishes strict refusal boundaries against cascading timeline replays, and presents unresolved business decisions with source-backed alternatives; ALL TESTS PROPOSED NOT RUN; parent owns triage, policy decisions, shared-hook integration, and test execution.
Owner: AGY-CHEKAOUMI-PRO / gemini-3.8-flash / thinking_level high; Sol review and build/test runner
Related: 01, 05, 07, 19, 24

---

## 1. Concrete Problem & Before/After Behavior

### Current Behavior
In `StudentMovementsViewModel` ([`StudentMovementsViewModel.cs#L13-L120`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs#L13-L120)) and `StudentMovementsView.xaml` ([`StudentMovementsView.xaml#L1-L160`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentMovementsView.xaml#L1-L160)), student movements (arrivals, departures, section transfers, dropouts) are recorded via `StudentCommandService.AddMovementAsync` ([`StudentCommands.cs#L340-L395`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L340-L395)). 

In current-year operations, adding a movement performs atomic side-effects on the student's active enrollment record:
1. `Internal` with `ToSection != null` updates `Student.Section` to `ToSection` (ensuring target section exists in `sections`).
2. `Departure` or `Dropout` updates `Student.Status` to `StudentStatus.Inactive`.
3. `Arrival` updates `Student.Status` to `StudentStatus.Active`.
4. Other types (`Expulsion`, `NotEnrolled`, `TransferredIn`) update only the movement record.

When viewing a historical school year (`year < currentYear`), the movements surface is strictly read-only. No method exists in the codebase to edit or delete a movement (`UpdateMovement` and `DeleteMovement` do not exist). If a historical movement was entered with an incorrect date, typo in notes, wrong destination section, or incorrect movement type, there is currently **no reachable correction seam**.

### Target After Behavior
An authorized administrator or supervisor possessing `Capability.StudentsWrite` and `Capability.YearReopen` can select a historical `StudentMovement` record. Bounded by strict safety rules that prevent cascade timeline replays:
- **Event Metadata Correction**: Corrects `MovementDate` or `Notes` on any historical movement. Exactly one `StudentMovement` row is updated.
- **Terminal Movement Structural Correction**: If the selected movement is the student's **latest (terminal)** movement for that school year, the user may correct `ToSection` or `MovementType`. This updates `StudentMovement` and atomically synchronizes `Student.Section` and/or `Student.Status` in the same unit of work.
- **Refused Cases**: Modifying `MovementType` or `ToSection` on an *intermediate* (non-terminal) movement is strictly refused (`REFUSED_NON_TERMINAL_MOVEMENT`), as replaying the state machine across subsequent movements would require a cascade replay engine. Deletions are likewise refused.

---

## 2. Call Chain & Production Seams (Exact Source Evidence)

- **UI Seam**:
  - `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs` lines 101–115 (`AddAsync`), lines 85–97 (`LoadAsync`).
  - `dotnet/src/Pencil2.App/Students/Views/StudentMovementsView.xaml` lines 140–165 (`DataGrid` with `Rows` of `StudentMovementRow`).
  - Registered transient in `AppComposition.cs` line 141.
- **Application Seam**:
  - `dotnet/src/Pencil2.Application/Students/StudentCommands.cs` lines 340–395 (`AddMovementAsync`).
  - Gate: `string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, year));`.
  - Atomicity: Wrapped inside `_unit.ExecuteAsync` to commit `StudentMovement` insert and `Student` section/status update together.
- **Infrastructure Seam**:
  - `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs`:
    - `InsertMovementAsync` (lines 725–735).
    - `UpdateSectionAsync` (lines 737–750, calling `EnsureSectionsAsync`).
    - `UpdateStatusAsync` (lines 752–760).
    - `ListMovementsAsync` (lines 681–705, ordered by `MovementDate DESC, Id DESC`).
- **Domain Entity & Configuration**:
  - `dotnet/src/Pencil2.Domain/Students/StudentMovement.cs` lines 64–73 (`StudentMovement : AuditableEntity, IAudited`).
  - `dotnet/src/Pencil2.Infrastructure/Data/StudentMovementEntityConfiguration.cs` lines 9–25 (`student_movements` table, foreign key to `Student.Id`, index on `(SchoolYear, CycleCode)`).

---

## 3. Atomic Effects & Cascade Replay Boundary

### 3.1 Why Movements Are Not Strictly Single-Row
Unlike a student profile tab or a file checklist cell, a student movement is an event that historically transitioned the student's enrollment state:
- If `Internal`: sets `Student.Section`.
- If `Departure` / `Dropout`: sets `Student.Status = Inactive`.
- If `Arrival`: sets `Student.Status = Active`.

### 3.2 Chronological Invariant: Terminal vs Non-Terminal Movements
Movements are ordered chronologically: `m.MovementDate DESC, m.Id DESC` ([`EfStudentRepository.cs#L688`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L688)).
- **Terminal Movement**: The latest movement recorded for a student within the data school year. Modifying this movement's `ToSection` or `MovementType` has a direct, deterministic effect on the student's final section and status for that year.
- **Non-Terminal (Intermediate) Movement**: A movement that was followed by subsequent movements for the same student (e.g., student moved Section A -> B in October, then B -> C in January).
  - If the user attempts to change October's `ToSection` to Section D, does January's `FromSection` change? What should the student's final section be?
  - Recomputing this would require an automated replay engine that cascades recalculations across the timeline.
  - **Normative Refusal**: `spec.md` §3 explicitly forbids generic calculation engines or speculative replays. Therefore, **structural changes (`MovementType`, `ToSection`) to non-terminal movements MUST BE REFUSED** with error code `REFUSED_NON_TERMINAL_MOVEMENT`.

### 3.3 Deletion Refusal
There is NO deletion mechanism for movements in current production code. Soft deleting a movement leaves the student's resulting section and status indeterminate. Physical and soft deletions of historical movements are **strictly refused**.

---

## 4. Operation Contract, Target Key, and Fingerprint

### 4.1 Operation & Target
- **Operation Name**: `student_movement.update`
- **Required Capabilities**: `Capability.StudentsWrite` + `Capability.YearReopen`.
- **Target Key**: `CorrectionTarget(EntityType="StudentMovement", EntityId="{MovementId}")`.
- **Annual School Year Authority**: `request.SchoolYear < SchoolYearCalendar.FromTimeProvider(clock)`.

### 4.2 Fingerprint & Staleness Verification
Mapped scalars of `StudentMovement` ([`StudentMovement.cs#L64-L73`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Students/StudentMovement.cs#L64-L73)):
- `Id`: int
- `StudentId`: int
- `MovementType`: MovementType
- `FromSection`: string?
- `ToSection`: string?
- `MovementDate`: DateOnly
- `Notes`: string?
- `SchoolYear`: string
- `CycleCode`: string
- `CreatedAt`: DateTime?
- `UpdatedAt`: DateTime?
- `DeletedAt`: DateTime?

When structural changes are proposed on a terminal movement, the fingerprint also binds the target student's existing `Section` and `Status`.

```csharp
public static class StudentMovementCorrection
{
    public const string Operation = "student_movement.update";

    public static string Fingerprint(StudentMovement row, Student student)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.Id,
            row.StudentId,
            MovementType = MovementTypeCodes.ToCode(row.MovementType),
            row.FromSection,
            row.ToSection,
            MovementDate = row.MovementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            row.Notes,
            row.SchoolYear,
            row.CycleCode,
            row.CreatedAt,
            row.UpdatedAt,
            row.DeletedAt,
            StudentSection = student.Section,
            StudentStatus = StudentStatusCodes.ToCode(student.Status),
            StudentUpdatedAt = student.UpdatedAt,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}
```

---

## 5. Exact Allowed Effects & Invariants (Closed)

In one atomic `SaveChangesAsync`:
- **Subcase A (Metadata Only — Terminal or Non-Terminal)**:
  - Exactly ONE `StudentMovement` row: `EntityState.Modified`.
  - Allowed modified fields: `MovementDate`, `Notes`, system `UpdatedAt`.
  - Invariant fields: `Id`, `StudentId`, `MovementType`, `FromSection`, `ToSection`, `SchoolYear`, `CycleCode`, `CreatedAt`, `DeletedAt`.
  - `Student` row: Unchanged.
- **Subcase B (Structural Edit — Terminal Movement Only)**:
  - Exactly ONE `StudentMovement` row: `EntityState.Modified`.
    - Allowed modified fields: `MovementType`, `FromSection`, `ToSection`, `MovementDate`, `Notes`, system `UpdatedAt`.
  - Exactly ONE `Student` row: `EntityState.Modified`.
    - If `MovementType == Internal`: `Student.Section = request.ProposedToSection` (ensures `Section` exists in `sections`).
    - If `MovementType is Departure or Dropout`: `Student.Status = StudentStatus.Inactive`.
    - If `MovementType == Arrival`: `Student.Status = StudentStatus.Active`.
    - System `UpdatedAt` stamped on `Student`.
  - Any other student property (e.g. `Code`, `FullName`, `BirthDate`, `CycleCode`, `SchoolYear`) MUST remain identical to before-state.
- **Zero other entity changes**: Any pending change to other students, grades, absences, or rules is rejected.

---

## 6. Audit Minimization & Interceptor Behavior

- **Entity IS `IAudited`**: `StudentMovement` and `Student` both implement `IAudited`.
- **Automatic Interceptor Diff**:
  - `AuditSaveChangesInterceptor.cs` lines 230–275 automatically captures audited entities.
  - `DiffSnapshot` records only the changed fields:
    - For `StudentMovement`: changed date, notes, or section/type.
    - For `Student` (if terminal movement): changed `section` and/or `status`.
  - `Reason` carries the confirmed correction reason automatically.
  - Both entity and audit saves occur in one atomic database transaction (`SaveWithAuditAsync`).
- **No Manual Audit Required**: No custom audit creation or interceptor skip is needed.

---

## 7. Honest Unresolved Business Decisions for Triage

The following policy decisions cannot be inferred with certainty from existing code and are submitted for maintainer triage:

### Decision 1: Scope of Allowed Movement Corrections
- **Alternative 1A (Strict Event Metadata Only)**:
  - Restrict historical correction exclusively to `MovementDate` and `Notes`.
  - *Pros*: Completely guarantees 100% single-row isolation; eliminates any possibility of corrupting student enrollment history.
  - *Cons*: Cannot fix an accidental section transfer or wrongful dropout recorded in a past year.
- **Alternative 1B (Metadata Everywhere + Structural on Terminal Movement)** *(Recommended)*:
  - Allow `MovementDate` and `Notes` on all movements.
  - Allow `ToSection` and `MovementType` only if the movement is the student's latest movement in that school year, refusing non-terminal edits with `REFUSED_NON_TERMINAL_MOVEMENT`.
  - *Pros*: Addresses real administrative errors while preventing cascade replay risks.

### Decision 2: Handling of Erroneous Historical Movements (Accidental Entries)
- If an operator accidentally registered a `Departure` for the wrong student in a past year:
  - **Alternative 2A (In-place Correction)**: The operator corrects the movement type in-place to `Arrival` or `Internal`, resetting `Student.Status` to `Active`.
  - **Alternative 2B (Compensating Event)**: Keep the erroneous movement immutable and allow adding a retroactive compensating `Arrival` movement.

---

## 8. Shared Hooks Required for Parent Merge (Documentation Only)

### 8.1 `AcademicWriteGuard.cs`
```csharp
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

### 8.2 `ClosedYearBackstop.cs`
```csharp
if (operation.Name == StudentMovementCorrection.Operation)
{
    return StudentMovementCorrectionPlan.IsConfirmed(context, entry, correction);
}
```

---

## 9. Proposed Tests (PROPOSED NOT RUN — Parent Runs All Gates)

- **Unit Tests (`Pencil2.Application.Tests/Students/StudentMovementCorrectionTests.cs`)**:
  - Validates non-terminal structural correction throws `REFUSED_NON_TERMINAL_MOVEMENT`.
  - Validates terminal movement allows `ToSection` update with student synchronization.
  - Rejects foreign-cycle or future-year requests.
- **Integration Tests (`Pencil2.Infrastructure.Tests/Data/StudentMovementCorrectionIntegrationTests.cs`)**:
  - Updating metadata on intermediate movement updates only `StudentMovement` and emits 1 audit row.
  - Updating terminal movement type atomically updates `StudentMovement` and `Student.Status` in one transaction.
  - Stale fingerprint throws `CONCURRENT_CHANGE`.
  - Backstop rejects any attempt to mutate non-target students or unrelated entities.
- **UI Tests (`Pencil2.App.Tests/Students/StudentMovementsCorrectionUiTests.cs`)**:
  - Historical grid keeps ordinary add form disabled.
  - Dedicated correction modal presents warning, human-readable previous/proposed values, and enforces nonblank reason.

```powershell
# Proposed test commands (PROPOSED NOT RUN):
dotnet build dotnet/Pencil2.sln -c Release -m:1 -warnaserror
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StudentMovementCorrection"
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StudentMovementCorrection"
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StudentMovements"
```
