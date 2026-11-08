### Implementation Worker W3 Final Report

#### 1. Exact Modified Files
- `dotnet/src/Pencil2.Domain/Teachers/StaffOperations.cs`: Updated [`CompensationSession`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Teachers/StaffOperations.cs#L56) declaration to implement `ICycleScoped` alongside `AuditableEntity` and `IAudited`.
- `dotnet/src/Pencil2.Application/Staff/DailyReportService.cs`:
  - Added import `using Pencil2.Application.Teachers;`.
  - Added public constant [`DailyReportService.MissingTeacherNameLabel`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Staff/DailyReportService.cs#L34) (`"أستاذ بدون اسم"`).
  - Injected optional [`ITeacherRepository? teachers = null`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Staff/DailyReportService.cs#L63) into [`DailyReportService`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Staff/DailyReportService.cs#L51) constructor, preserving backward compatibility for existing callers and allowing DI container instantiation via `ActivatorUtilities`.
  - In `BuildAsync`, updated absence teacher resolution to:
    1. Prefer a non-empty name from records within the same teacher ID group.
    2. For ID-only groups (`first.TeacherId is > 0`), query `ITeacherRepository.Find` by ID, validating that the teacher is not soft-deleted, `teacher.SchoolYear` matches the active data school year, and `FullName` is non-whitespace.
    3. If resolution is unavailable or mismatched, retain the absence row with the honest Arabic label `DailyReportService.MissingTeacherNameLabel` and use the ID for timetable resolution and dedupe (`id:{teacherId}|{section}|{slot}`), avoiding inventing names or leaking internal storage keys.
    4. Group-resolve `subject` across records in the same group.
- `dotnet/tests/Pencil2.Application.Tests/Staff/DailyReportServiceTests.cs`:
  - Added `using Pencil2.Application.Teachers;`.
  - Added `FakeTeacherRepository : ITeacherRepository` fixture.
  - Updated `CreateService` helper to accept `ITeacherRepository? teachers = null`.
  - Added regression test scenarios for C03.
- `dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceAndCompensationIntegrationTests.cs`:
  - Added imports `using System.Globalization;` and `using Pencil2.Infrastructure.Audit;`.
  - Added regression test `CompensationSessionAuditRetainsKnownCycleAndNullForUnknownCycle` testing real database audit persistence.

---

#### 2. Behavior Changes
- **C03 (Daily report teacher-ID absence retention & resolution)**:
  - An absence record carrying a valid `TeacherId` whose stored `TeacherName` was blank/whitespace is no longer dropped by `DailyReportService`.
  - When multiple records exist in the group and a later record carries a valid name, that non-empty name is preferred.
  - When no record has a name, `DailyReportService` looks up the teacher by ID in `ITeacherRepository` for the matching active data school year. If found, the canonical full name is applied.
  - If the teacher cannot be resolved (unknown ID, deleted, or from a different school year), the absence is preserved with `MissingTeacherNameLabel` (`"أستاذ بدون اسم"`). Its lessons, affected sections, lost hours, and compensation sessions are still populated via timetable lookup by `TeacherId`, and session keys dedupe via `id:{TeacherId}|...`.
  - No database mutation occurs during daily report generation (preserving read-only administrative semantics).
- **C06 (Compensation session cycle metadata in audit log)**:
  - `CompensationSession` now implements `ICycleScoped`.
  - When saving changes, `AuditSaveChangesInterceptor` recognizes `ICycleScoped` on `CompensationSession` and persists the session's known `CycleCode` (e.g. `CycleCodes.Collegial`) into `AuditLogEntry.CycleCode`, while keeping unknown or legacy rows as `null`.

---

#### 3. Added Regression Scenarios and Expected Commands

##### A. In [`DailyReportServiceTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Application.Tests/Staff/DailyReportServiceTests.cs):
1. `IdOnlyAbsenceWithResolvableSameYearTeacherRetainsRowLessonsAndLostHours`:
   - *Why it catches a distinct bug*: Verifies that a valid `TeacherId` absence with empty name resolves the canonical teacher name from `ITeacherRepository` when `SchoolYear` matches, keeping the row, timetable lessons, and lost hours intact rather than dropping them.
2. `FirstGroupNameBlankButLaterNamePresentDoesNotDisappear`:
   - *Why it catches a distinct bug*: Verifies intra-group preference when multiple attendance records exist for the same teacher on that day and the first has a blank name while another has a non-empty name.
3. `UnknownOrMismatchedYearTeacherIsNotSubstitutedAndAbsenceRemains(string scenario)` [Theory with `mismatched_year`, `unknown_id`, `null_teachers_repo`]:
   - *Why it catches a distinct bug*: Verifies that a different-year teacher record is rejected (preventing cross-year identity substitution), an unknown ID does not invent a name, and the absence remains represented with `DailyReportService.MissingTeacherNameLabel` and its timetable lessons resolved by ID.

##### B. In [`StaffAttendanceAndCompensationIntegrationTests.cs`](file:///D:/Projects/dotnetschool/dotnet/tests/Pencil2.Infrastructure.Tests/Repositories/StaffAttendanceAndCompensationIntegrationTests.cs):
1. `CompensationSessionAuditRetainsKnownCycleAndNullForUnknownCycle`:
   - *Why it catches a distinct bug*: Uses real temporary encrypted SQLite/SQLCipher database fixtures to verify that inserting and updating a `CompensationSession` with a known `CycleCode` records that cycle in `AuditLog.CycleCode`, whereas a session with `null` `CycleCode` stores `null`, validating the end-to-end `ICycleScoped` interceptor contract.

##### Expected Test Execution Commands (for parent review):
```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~DailyReportServiceTests" --no-restore --nologo -v minimal
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~StaffAttendanceAndCompensationIntegrationTests" --no-restore --nologo -v minimal
```

---

#### 4. Pending Integration or Remaining Risk
- `dotnet/src/Pencil2.App/Services/AppComposition.cs`: Already configures `DailyReportService` using `ActivatorUtilities.CreateInstance<DailyReportService>(sp, reportSeedFailure)`. Because `ITeacherRepository` is registered in `AddPencil2Data` as `EfTeacherRepository`, `ActivatorUtilities` automatically injects `ITeacherRepository` without modifying `AppComposition.cs`. No out-of-scope integration changes were required.
- No existing tests or guards were weakened or removed.

---

#### 5. Confirmation
- **No builds, test runs, project restores, generators, app executions, dependency installations, git mutations, PRs, worktrees, or subagents were launched or executed.** Testing and build verification are deferred entirely to the parent agent.
