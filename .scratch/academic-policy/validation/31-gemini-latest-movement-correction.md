# Task 31 Delivery Report: Historical Latest Student Movement & Enrollment Correction

**Date:** 2026-11-06  
**Agent:** AGY-CHEKAOUMI-PRO (`gemini-3.8-flash`, `thinking_level: high`)  
**Lane:** Task 31 (`.scratch/academic-policy/issues/31-historical-student-movement-correction.md`)  
**Status:** `ready-for-agent` (Implementation delivered; shared hooks patch supplied; tests **PROPOSED NOT RUN**)  
**Sole Build/Test/Format Runner:** Sol (Parent Orchestrator)  

---

## 1. Explicit Owner Decision & Scope

The institutional maintainer/owner explicitly resolved the policy choice:
> «تصحيح أحدث حركة مع مراجعة واعتماد قسم التلميذ ووضعيته صراحةً، دون إعادة حساب بقية الحركات»
> *(Correct the latest movement with explicit review and confirmation of the student's section and status, without recomputing the remaining movements).*

### Authoritative Policy Invariants:
1. **Target Boundary:** Targets exactly the chronologically **latest LIVE annual `StudentMovement`** by `MovementDate DESC, then Id DESC` for the student in `(SchoolYear, CycleCode)`.
2. **Older Movements Frozen:** All prior movements (and soft-deleted historical movements) remain byte-stable, intact, and immutable; no recomputation, cascade replay, inverse guessing, compensating event insertion, or deletion.
3. **Chronological Retention:** The proposed `MovementDate` must fall within the data school year (`SchoolYearCalendar.FromDate(proposedDate) == request.SchoolYear`) and retain latest rank ordering relative to all other live movements (including tie-breaking on `Id`). Backdating across older events is refused.
4. **Explicit Enrollment Review:** Both `Student.Section` and `Student.Status` must be explicitly reviewed and confirmed (`EnrollmentExplicitlyReviewed = true`), even when retained without changes.
5. **No Fabricated Effects:** If the movement is unchanged, no movement update is performed. If the student enrollment is unchanged, no student update or timestamp modification is performed. If neither changed, validation rejects the operation.
6. **Domain Semantics:**
   - `Arrival` requires `StudentStatus.Active`.
   - `Departure` or `Dropout` require `StudentStatus.Inactive`.
   - `Internal` requires `ToSection` to be non-empty and matching `Student.Section`.
   - Changed student section or internal destination requires an existing canonical section in the database for `(SchoolYear, CycleCode)`.
7. **Audit Privacy & Compactness:** Exactly ONE `AuditLogEntry` is generated. Free-text `Notes` are never dumped into `BeforeJson`/`AfterJson`; instead, deterministic SHA-256 hashes (`NotesSha256`, `FullStateEvidenceSha256`) are recorded.
8. **Independent Bounded Service:** Implemented independently in `StudentMovementCorrectionService` and `EfStudentMovementCorrectionStore`, completely avoiding concurrent edits with active 29 (`StudentCommands.cs`).

---

## 2. Ownership & No-Overlap Integrity

- **Active 29 (`StudentCommands.cs` / student file cells):** Completely untouched. No changes made to `StudentCommands.cs` constructor or methods.
- **Active combined 26/27 (profiles, teacher relationships):** Completely untouched.
- **Returned 30 (grade teacher identity):** Completely untouched.
- **Shared parent files:** Untouched directly. Additive patch supplied in `validation/31-guard-hooks.patch`.

---

## 3. Authored and Modified Production Files

| Project | File Path | Status | Purpose |
| :--- | :--- | :--- | :--- |
| **Application** | `dotnet/src/Pencil2.Application/Students/StudentMovementCorrection.cs` | New | Request/Snapshot models, `IStudentMovementCorrectionStore`, `StudentMovementCorrectionService`, target/digest validation, domain semantic checks, SHA-256 timeline/movement/student hash calculators, compact audit format. |
| **Infrastructure** | `dotnet/src/Pencil2.Infrastructure/Data/StudentMovementCorrectionPlan.cs` | New | Bounded UoW plan, `Allows` filter for planned rows and single audit, timestamp and full mapped DB verification, scope verification, and final-commit assertion. |
| **Infrastructure** | `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentMovementCorrectionStore.cs` | New | Snapshot reader with latest-live verification, canonical sections query, `RuleRevisionPublisher.InTransactionAsync` execution, tracker dirty-state rejection, and plan lifecycle. |
| **App** | `dotnet/src/Pencil2.App/Students/StudentMovementCorrectionEditorViewModel.cs` | New | Editor VM exposing old vs proposed values, canonical section choices, status/movement enums, explicit review acknowledgement, Arabic warning/validation errors. |
| **App** | `dotnet/src/Pencil2.App/Students/Views/StudentMovementCorrectionEditorView.xaml` | New | WPF UserControl presenting student header, warning notice, comparison table, proposed controls, and action buttons. |
| **App** | `dotnet/src/Pencil2.App/Students/Views/StudentMovementCorrectionEditorView.xaml.cs` | New | View code-behind. |
| **App** | `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs` | Modified | Made partial, gated ordinary `AddCommand` based on `CanAddMovement` (`!IsHistoricalYear`), added `SelectedRow` tracking. |
| **App** | `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.Correction.cs` | New | Partial VM handling `BeginHistoricalCorrectionCommand`, context/drift validation, modal reason dialog via `IMessageService`, and `Dispose` cleanup. |
| **App** | `dotnet/src/Pencil2.App/Students/Views/StudentMovementsView.xaml` | Modified | Added SelectedItem to DataGrid, correction action button, embedded editor panel, and historical add form disabling banner. |
| **App** | `dotnet/src/Pencil2.App/Services/StudentMovementCorrectionComposition.cs` | New | DI extension `AddStudentMovementCorrections` registering store and service. |

---

## 4. Authored Test Suites (PROPOSED NOT RUN)

All tests have been authored following `clean-code-guard` and `test-guard` rules, using real production ports, signatures, and SQLite test databases.

| Test Project | Test File Path | Key Test Scenarios Covered |
| :--- | :--- | :--- |
| **Application.Tests** | `dotnet/tests/Pencil2.Application.Tests/Students/StudentMovementCorrectionTests.cs` | `For` operation descriptor and input digest, validation of IDs/year/cycle/hashes, unreviewed enrollment rejection, outside-year date rejection, `Arrival -> Active`, `Departure/Dropout -> Inactive`, `Internal -> Section match`, no-change rejection, deterministic timeline hash detecting reorder/deletion, full scalar movement and student hashes, audit privacy (raw notes omitted, hashes present). |
| **Infrastructure.Tests** | `dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentMovementCorrectionIntegrationTests.cs` | Migrated SQLite integration tests: positive latest correction updating movement + student with 1 compact audit; unchanged student preserving original student timestamp; non-latest movement rejection; proposed date crossing older movement rank rejection; non-existent canonical section rejection; ticking clock verifying timestamps within bounds. |
| **App.Tests** | `dotnet/tests/Pencil2.App.Tests/Students/StudentMovementsCorrectionUiTests.cs` | WPF/VM unit tests: historical year disabling `AddCommand`; enabling correction button when row selected in historical year; editor requiring explicit enrollment review before `CanConfirm`; ViewModel freezing request, preparing pending correction, prompting modal reason, and executing confirmed correction. |

---

## 5. Precise Shared Hooks Patch (`validation/31-guard-hooks.patch`)

The complete additive patch has been written to `.scratch/academic-policy/validation/31-guard-hooks.patch`. It covers:
1. `AcademicWriteGuard.cs`: Adds `student_movement.update` intent check for `Capability.StudentsWrite`, validating `movementStudentId`, `ConfirmedCorrection.Current`, actor, cycle, year, and target digest.
2. `ClosedYearBackstop.cs`: Adds `StudentMovementCorrection.Operation` to allowed closed-year operations and delegates `IsConfirmed` to `StudentMovementCorrectionPlan.IsConfirmed`.
3. `AuditSaveChangesInterceptor.cs`: Skips duplicate automatic interceptor auditing for `StudentMovement` and `Student` rows when managed by `StudentMovementCorrectionPlan.IsManagedCorrectionEffect`.
4. `Pencil2DbContext.cs`: Adds `StudentMovementCorrectionPlans` collection and loops `plan.RequireFinalCommit()` in `SaveChangesAsync`.
5. `RuleRevisionPublisher.cs`: Snapshots and restores `db.StudentMovementCorrectionPlans` across savepoints in `InTransactionAsync`.
6. `ServiceCollectionExtensions.cs`: Registers `IStudentMovementCorrectionStore -> EfStudentMovementCorrectionStore`.
7. `AppHostFactory.cs`: Wires `services.AddStudentMovementCorrections()`.

---

## 6. Honest Gaps & Handoff

1. **Compilation / Execution Status:** In strict accordance with sub-agent boundaries, **NO** dotnet/MSBuild/build/test/format commands were launched. Every test authored remains **PROPOSED NOT RUN**.
2. **Shared Hook Merge:** Shared parent files (`AcademicWriteGuard.cs`, `ClosedYearBackstop.cs`, `AuditSaveChangesInterceptor.cs`, `Pencil2DbContext.cs`, `RuleRevisionPublisher.cs`, `ServiceCollectionExtensions.cs`, `AppHostFactory.cs`) were **not** modified directly. Sol will merge the supplied patch and run the Release build.
3. **Status:** Preserved as `ready-for-agent` in `issues/31-historical-student-movement-correction.md`.
