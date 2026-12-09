# Clean-Code-Guard Remediation Plan

- **Report date**: 2026-11-26
- **Baseline revision**: `master` at `ebbe0599` plus uncommitted working-tree changes (20 modified production files across `Dashboard`, `Teachers`, `Timetable`, and `Pencil2.UI`)
- **Scope**: `dotnet/src` across all five projects (`Pencil2.Domain`, `Pencil2.Application`, `Pencil2.Infrastructure`, `Pencil2.UI`, `Pencil2.App`)
- **Audit basis**: `clean-code-guard` correctness and clean-code audit (Sections A–E: Naming & Functions, Comments & Formatting, SOLID, DRY/KISS/YAGNI, and 14 AI Failure Modes)
- **Domain vocabulary & ADRs**: Canonical terms follow [GLOSSARY.md](../../GLOSSARY.md) and [domain guidance](../agents/domain.md); import boundaries follow [ADR-0001](../adr/0001-import-boundary-and-raw-row-provenance.md) and [ADR-0002](../adr/0002-import-attempt-lifecycle-and-raw-retention.md).

## Execution Principles

1. **Separate behavior changes from refactors (`clean-code-guard` Rule 23).** Batches 0–4 alter observable behavior (fixing security, cycle-isolation, transaction, concurrency, calculation, and WPF defects) and must land in separate commits from Batches 5–6, which are strictly behavior-preserving structural refactors and cleanup.
2. **Preserve pre-existing uncommitted work cleanly.** Batch 0 stabilizes and fixes regressions inside the active working tree before those changes are committed, without discarding intended UI/domain functionality.
3. **Test-first verification per batch.** Every behavior fix requires targeted automated regression tests proving the bug and verifying the fix. Every batch must pass `dotnet build` under `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` and the relevant `dotnet test` suites (full `dotnet test dotnet/Pencil2.sln` for Batches 4–6).
4. **Build-lock workaround.** As documented in [codebase-quality-implementation-2026-11-14.md](codebase-quality-implementation-2026-11-14.md), if a running `Pencil2` instance locks the default App build output directory, build with an alternate `--artifacts-path` and run tests against the copied output without modifying shared test harnesses.

## Decision Gates (Resolve Before Affected Batches)

| ID | Area & File | Question | Options | Blocks Batch |
| --- | --- | --- | --- | --- |
| `DG-1` | `SystemTag` deletion & audit policy ([SmallDomains.cs](../../dotnet/src/Pencil2.Domain/Teachers/SmallDomains.cs#L55-L58), [AuditSaveChangesInterceptor.cs](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L306-L317)) | `SystemTag` comments state notes are hard-deleted by group and audited, yet `SystemTag` inherits `AuditableEntity` (`ISoftDeletable`) and omits `IAudited`. Should `SystemTag` be hard-deleted or soft-deleted? | **Option A:** Remove `AuditableEntity` (`ISoftDeletable`) and add `IAudited` for true audited hard-delete.<br>**Option B:** Keep `AuditableEntity`, add `IAudited`, and update entity/repository comments to reflect soft-delete. | Batch 1 |
| `DG-2` | Dashboard static `55%` progress & milestones ([DashboardViewModel.cs](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L124-L125), [DashboardView.xaml](../../dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml#L791-L794), [StudentDashboardQuery.cs](../../dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs#L384-L411)) | `SeasonProgressPercent` (`55%`) and `BuildMilestones` statuses (`Success`/`Primary`/`Danger`) are static constants rendered live regardless of date or school-year state. Should they be dynamically computed or removed? | **Option A:** Compute season progress and milestone statuses dynamically from `TimeProvider` and the school-year/term calendar.<br>**Option B:** Remove the unbacked progress bar and static milestone statuses until backed by real data. | Batch 3 |
| `DG-3` | Unfinished `Exams/` views ([ExamsRoomsViewModel.cs](../../dotnet/src/Pencil2.App/Exams/ExamsRoomsViewModel.cs#L30-L40), [ProctorsViewModel.cs](../../dotnet/src/Pencil2.App/Exams/ProctorsViewModel.cs#L18-L30)) | `ExamsRoomsView` disables `LoadCommand` permanently (`SelectedSession` has no picker/loader) and `ProctorsViewModel` takes zero data services (`Needs`/`Candidates` always empty). Gate or implement? | **Option A:** Gate/hide both pages via `ModuleAvailability` until backed.<br>**Option B:** Wire session selection and `IExamScheduleService`/data loading now. | Batch 3 |
| `DG-4` | Approved orientation deviation reason ([EfOrientationRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfOrientationRepository.cs#L603)) | `ApproveDecisionAsync` uses identical `true`/`false` branches (`differs ? NormalizeOptional(x) : NormalizeOptional(x)`). Should `DeviationReason` clear when `!differs`? | **Option A:** Clear `DeviationReason = null` when `!differs` (decision matches Choice 1).<br>**Option B:** Intentionally preserve optional approval notes and remove the dead ternary. | Batch 3 |
| `DG-5` | `StageThresholds` upper bound & rounding ([StageThresholds.cs](../../dotnet/src/Pencil2.Domain/Grading/StageThresholds.cs#L49-L50), [GradeBands.cs](../../dotnet/src/Pencil2.Domain/Grading/GradeBands.cs#L25-L49)) | `IsPassingAverage(25.0)` returns `true` (missing `<= 20` check) and unrounded `9.996` disagrees with `GradeBands.Classify` (`Round2` -> `Pass`). Align with `GradeBands` or preserve legacy Electron behavior? | **Option A:** Enforce `IsValidAverage(value) && value >= PassMark` and align rounding with `GradeBands`/`CalculationPolicy`.<br>**Option B:** Add explicit upper bound only (`<= 20`) and document exact Electron rounding parity if required by parity tests. | Batch 3 |
| `DG-6` | Corrupt `StudentOrientation.ExtraChoicesJson` ([StudentOrientation.cs](../../dotnet/src/Pencil2.Domain/Profile/StudentOrientation.cs#L149-L152)) | `GetRankedChoices` silently swallows `JsonException`, dropping choices 4+. Should corrupt JSON fail loudly or degrade with diagnostics? | **Option A:** Surface a corrupt-JSON diagnostic/error from an Application parser.<br>**Option B:** Log a structured warning at the repository/application boundary and explicitly mark extra choices degraded. | Batch 3 |

## Batch 0 — Uncommitted Working-Tree Regressions (Fix Before Commit)

Fix issues introduced or left unfinished in the 20 modified working-tree files before committing:

- [ ] **Recompute `ScopeType`, enforce historical PPR/title parity, and fix guard order in [TeacherService.cs](../../dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L178-L282) (+ [EfTeacherCorrectionStore.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherCorrectionStore.cs#L30-L35))**
  - Recompute `ScopeType` via `MinistryFunctionClassifier.Classify(functionCode)` on `Add`, `Update`, and historical corrections instead of leaving stale `InstitutionWide` on `E003 -> E001` edits.
  - Enforce `HasDuplicatePpr` and `ResolveFunctionTitle` inside `CaptureCorrectionAsync` / `CorrectHistoricalTeacherAsync` (and persist updated `ScopeType` / `FunctionTitle` in `EfTeacherCorrectionStore.UpdateAsync`).
  - Guard `ArgumentNullException.ThrowIfNull(upsert)` and run `Validate(upsert)` before `_guard.Require(..., upsert.SchoolYear)` so `INVALID_SCHOOL_YEAR` validation is reachable.
  - Prefer `TeacherFunctionCatalog.GetDefaultTitle(code)` before falling back to DB rows, and load `_repo.List(schoolYear)` at most once per `Add`/`Update` (or add targeted repository lookups).
- [ ] **Move teacher dropdown repository query off the WPF UI thread and decompose `RefreshDropdownOptions` ([TeacherEditorViewModel.cs](../../dotnet/src/Pencil2.App/Teachers/TeacherEditorViewModel.cs#L347-L351), [TeacherEditorViewModel.cs](../../dotnet/src/Pencil2.App/Teachers/TeacherEditorViewModel.cs#L687-L789))**
  - Convert `BeginNew` to `BeginNewAsync` via `GuardedCommand`, offloading `_repository.List(schoolYear)` via `Task.Run` (matching `BeginEditAsync`) or reusing the loaded teacher list from `TeachersViewModel`.
  - Split the 103-line, 5-parameter `RefreshDropdownOptions` into small pure catalog builders (`BuildSubjectOptions`, `BuildFunctionOptions`).
- [ ] **Eliminate duplicated teacher modal overlay & fix line endings ([TeachersView.xaml](../../dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml#L400-L415), [TeachersView.xaml.cs](../../dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml.cs#L14-L39), [TeacherWorkspaceView.xaml](../../dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml#L618-L634), [TeacherWorkspaceView.xaml.cs](../../dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml.cs#L14-L39), [TeachersViewModel.cs](../../dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs#L127-L185))**
  - Extract a reusable `TeacherEditorModalOverlay` `UserControl` owning scrim click, `Escape` handling, and initial focus.
  - Normalize LF lines introduced in `TeachersViewModel.cs` back to CRLF.
- [ ] **Remove half-deleted subject mode toggle in [DashboardViewModel.cs](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L807-L819)**
  - Delete unreachable `SetSubjectViewMode` (`const string target = "teachers"; if (SubjectViewMode == target) return;`), `SetSubjectViewModeCommand`, `SubjectViewMode`, `IsSubjectModeStudents`, `IsSubjectModeTeachers`, `LastUpdatedText` ([DashboardViewModel.cs](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L119)), and the discarded `viewMode` parameter in `BuildSubjectRatios` ([DashboardViewModel.cs](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L960-L965)).
- [ ] **Fix case-sensitive selection matching and prose-substring conflict attribution in [TimetableRedistributionViewModel.cs](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L525-L532)**
  - Match previous level/subject/teacher options with `StringComparer.OrdinalIgnoreCase` instead of `ObservableCollection<string>.Contains` ([TimetableRedistributionViewModel.cs](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L581-L647)), and extract one shared level/subject filter helper.
  - Replace `c.Contains(targetTeacher.DisplayName)` conflict attribution ([TimetableRedistributionViewModel.cs](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L768-L780)) with structured conflicts keyed by `RowKey`/`ActivityId` returned by `TimetableRedistributionBatchBuilder`.
- [ ] **Harden `DetailDrawer` and `PageScaffold` lifecycle/layout hooks ([DetailDrawer.cs](../../dotnet/src/Pencil2.UI/Controls/DetailDrawer.cs#L98-L150), [PageScaffold.cs](../../dotnet/src/Pencil2.UI/Controls/PageScaffold.cs#L34-L36), [PageScaffold.cs](../../dotnet/src/Pencil2.UI/Controls/PageScaffold.cs#L91-L100))**
  - Guard `if (drawer.IsOpen)` inside `DetailDrawer`'s deferred `Loaded` focus callback and guard `!ReferenceEquals(..., Content)` inside `OnDrawerContentChanged`.
  - Move `PageScaffold.IsCompact` updates out of `MeasureOverride` into `OnRenderSizeChanged` (avoiding layout-pass re-templating) and register `Actions`, `Filters`, `InlineFilters`, and `Footer` as logical children.

**Verification (Batch 0):**
```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~Teachers" --verbosity minimal
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~Teachers|FullyQualifiedName~Dashboard|FullyQualifiedName~Timetable|FullyQualifiedName~Theming" --verbosity minimal
```

## Batch 1 — Critical Security, Cycle Isolation, Authorization & Audit Integrity

### Cross-Cycle Isolation Leaks

- [ ] **Reject `owner.ForeignCycle` in `AbsenceService.SaveOneAsync` ([AbsenceService.cs](../../dotnet/src/Pencil2.Application/Absences/AbsenceService.cs#L504-L509), [AbsenceService.cs](../../dotnet/src/Pencil2.Application/Absences/AbsenceService.cs#L736-L758))**
  - Update `ResolveOrThrowAsync` to reject `owner.ForeignCycle` with `CYCLE_SCOPE_MISMATCH` (matching siblings at `L113, 332, 564, 661`) and stamp `CycleCode = cycle` rather than `owner.CycleCode`.
- [ ] **Eliminate fail-open cycle bypass in [EfOrientationRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfOrientationRepository.cs#L33-L42)**
  - Require explicit `cycleCode` parameters on `IOrientationRepository` (`List`, `BulkUpsert`, `ClearYear`, `Delete`) and remove `TryResolveActorCycle()` ([EfOrientationRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfOrientationRepository.cs#L839-L855)), which currently swallows `AuthorizationException` and deletes/reads across all education cycles when `null`.
- [ ] **Scope student cascade deletes by `education cycle` and guard bulk section creation ([EfStudentRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L346), [EfStudentRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs#L562-L570))**
  - Filter `SoftDeleteCascadeAsync` queries on `Absences`, `AbsenceDays`, and `CorrespondenceLetters` by `(SchoolYear, CycleCode, StudentCode)` in 500-item chunks.
  - Pass only accepted/applied `student records` from `UpsertBulkAsync` into `EnsureSectionsAsync` so skipped foreign-cycle rows never create orphan sections/levels.

### Hardcoded Admin, Authorization & Write-Guard Bypasses

- [ ] **Remove hardcoded `Roles.Admin` fallback ([UnresolvedWorklistService.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedWorklistService.cs#L49-L58), [UnresolvedWorklistService.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedWorklistService.cs#L217-L223))**
  - Require non-null `IActorProvider actor` in the constructor and delete `WorklistDefaultActorProvider`.
- [ ] **Enforce authorization and actor cycle in [TeacherPerformanceService.cs](../../dotnet/src/Pencil2.Application/Staff/TeacherPerformanceService.cs#L1037-L1046)**
  - Require `Capability.PageView("tracking-teachers-performance")` and `AccessPolicy.RequireCycle(_actor.Current)` inside `ResolveScopeAsync`; throw `AuthorizationException` if a non-empty caller `cycleCode` disagrees instead of falling back to caller input.
- [ ] **Remove fail-open default interface bodies on [ICalculationIssuanceStore.cs](../../dotnet/src/Pencil2.Application/Issuance/ICalculationIssuanceStore.cs#L32-L38)**
  - Remove default interface implementations on `AuthorizedPrepareAsync`, `AuthorizedMark*Async`, and cycle-scoped read overloads ([ICalculationIssuanceStore.cs](../../dotnet/src/Pencil2.Application/Issuance/ICalculationIssuanceStore.cs#L82-L126)) so omitting an override never bypasses cycle or entitlement checks.
- [ ] **Add `IAcademicWriteGuard` enforcement to unguarded year-scoped mutations**
  - [CorrespondenceService.cs](../../dotnet/src/Pencil2.Application/Absences/CorrespondenceService.cs#L89-L99): load the letter's `SchoolYear` by `(id, cycle)` inside `IUnitOfWork` and enforce `_guard.Require(AcademicWriteIntent.ForYear(Capability.CorrespondenceWrite, letter.SchoolYear))` in `MarkPrintedAsync`.
  - [CompensationService.cs](../../dotnet/src/Pencil2.Application/Staff/CompensationService.cs#L197-L202): load target rows' `SchoolYear` inside `IUnitOfWork` and enforce `_guard.Require` in `SetDoneAsync`.
  - [InspectorService.cs](../../dotnet/src/Pencil2.Application/Staff/InspectorService.cs#L138-L203) & [TagNoteService.cs](../../dotnet/src/Pencil2.Application/Staff/TagNoteService.cs#L43-L79): inject and enforce `IAcademicWriteGuard` across `AddAsync`/`UpdateAsync`/`DeleteAsync`/`SaveAsync`; enforce `Capability.InspectorsWrite` and wrap `TagNoteService` multi-store mutations inside `IUnitOfWork`.
- [ ] **Fix empty-collection and pre-auth guard bypasses in [GradeStore.cs](../../dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L335-L400)**
  - Enforce `AccessPolicy.Require(_actor.Current, Capability.GradesWrite)` + `_guard.Require` before loops (`BindRecords` at `L600-L612` and `ReassignTeacherAsync`), rejecting empty `request.Semesters`.
  - Authorize `Capability.GradesWrite` + `RequireCycle` before `_store.FindByIdAsync(id)` in `DeleteAsync`.
- [ ] **Complete `confirmed correction` validation in Profile & Student Movements**
  - [ProfileService.cs](../../dotnet/src/Pencil2.Application/Profile/ProfileService.cs#L389-L422): enforce `Capability.YearReopen`, verify `request.Reason.Trim() == ConfirmedCorrection.Current.Reason`, use the trimmed return value of `SchoolYearCalendar.ValidateSchoolYear`, and execute inside `_unitOfWork` (`L190`).
  - [StudentMovementCorrection.cs](../../dotnet/src/Pencil2.Application/Students/StudentMovementCorrection.cs#L97-L141): authorize actor and `education cycle` on `ReadSnapshotAsync` and `ListCanonicalSectionsAsync`, and enforce reason matching on `CorrectHistoricalMovementAsync`.
- [ ] **Close unauthenticated read and non-atomic write gaps in Orientation & Teachers**
  - [OrientationService.cs](../../dotnet/src/Pencil2.Application/Profile/OrientationService.cs#L289-L290): require `IActorProvider` + `AccessPolicy.Require` and cycle scoping on `List`.
  - [TeacherTeachingData.cs](../../dotnet/src/Pencil2.Application/Teachers/TeacherTeachingData.cs#L115-L151): inject `IActorProvider`, enforce authorization + `RequireCycle`, and stop trusting caller-supplied `cycleCode`.
  - [TeacherProfileData.cs](../../dotnet/src/Pencil2.Application/Teachers/TeacherProfileData.cs#L134-L191): authorize `LoadAsync`, run `_guard.Require` before `_teachers.Find` in `SaveAsync`, and preserve `AuthorizationException.Code` instead of flattening to `Forbidden`.
  - [AssignmentReview.cs](../../dotnet/src/Pencil2.Application/Teachers/AssignmentReview.cs#L204-L219) & `#L363-L396`: authorize `GetForTeacherAsync` and wrap `ResolveGradesAsync` (`_grades.ResolveTeacherAsync` + `_repo.AddSuggestionsAsync`) in `IUnitOfWork`.

### Domain Audit & Soft-Delete Markers (Blocked by `DG-1`)

- [ ] **Make `ICycleScoped.CycleCode` read-only and wire core entities ([AuditableEntity.cs](../../dotnet/src/Pencil2.Domain/Common/AuditableEntity.cs#L15-L18), [AuditSaveChangesInterceptor.cs](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L333))**
  - Change `ICycleScoped` to `string? CycleCode { get; }` and implement it on `Student`, `StudentFile`, `StudentMovement`, `CalculationIssuanceRecord`, and `UserCycleAccessRow` so `audit_log.CycleCode` is populated for ordinary mutations.
- [ ] **Align `Inspector` and `SystemTag` markers with audit/delete policy ([SmallDomains.cs](../../dotnet/src/Pencil2.Domain/Teachers/SmallDomains.cs#L18), [SmallDomains.cs](../../dotnet/src/Pencil2.Domain/Teachers/SmallDomains.cs#L55-L58))**
  - Add `IAudited` to `Inspector` and `SystemTag`, and apply `DG-1` to `SystemTag`'s `AuditableEntity`/`ISoftDeletable` inheritance.

### Privacy, Secret Hygiene & Spreadsheet Security

- [ ] **Redact Debug-bridge PII/identifiers with an allowlist ([AgentUiBridge.cs](../../dotnet/src/Pencil2.App/Diagnostics/AgentUiBridge.cs#L514-L525), [AgentUiBridge.cs](../../dotnet/src/Pencil2.App/Diagnostics/AgentUiBridge.cs#L603-L642), [AgentUiBridge.cs](../../dotnet/src/Pencil2.App/Diagnostics/AgentUiBridge.cs#L842-L883))**
  - Switch `ResolveSafeValue` / `ResolveSafeLookupValue` to an opt-in non-PII allowlist so `LookupPicker.SelectedCode`/`SelectedText` and arbitrary `ComboBox` strings are never emitted on unblocked routes.
  - Normalize labels via `ArabicTextMatcher.Normalize`, add `"كلمة المرور"` / `"المرور"` to `SensitiveTerms`, and include all people/auth/grades/absence routes in redaction.
- [ ] **Zero cryptographic key buffers on all error/upgrade paths ([DatabaseKeyManager.cs](../../dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs#L468), [DatabaseKeyManager.cs](../../dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs#L721-L792), [DatabaseKeyManager.cs](../../dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs#L812-L880))**
  - Call `NormalizeV2(current, masterKey)` inside `Rotate` (`L721-725`); wrap `LoadAndVerify` and `UnlockVia` key ownership in `catch { CryptographicOperations.ZeroMemory(...); throw; }`; check `file.Pending?.DataKey is not null` at `L468`.
- [ ] **Clear setup admin password in `finally` ([SetupViewModel.cs](../../dotnet/src/Pencil2.App/Settings/SetupViewModel.cs#L114-L125), [SetupView.xaml.cs](../../dotnet/src/Pencil2.App/Settings/Views/SetupView.xaml.cs))**
  - Clear `AdminPassword = string.Empty;` in a `finally` block (matching `UsersAdminViewModel`) and clear the bound `PasswordBox` in `SetupView.xaml.cs` when `AdminPassword` becomes empty.
- [ ] **Sanitize spreadsheet exports against formula injection ([ClosedXmlPeriodicGradeSheetExporter.cs](../../dotnet/src/Pencil2.Infrastructure/Reporting/ClosedXmlPeriodicGradeSheetExporter.cs#L60-L109), [ClosedXmlOrientationExporter.cs](../../dotnet/src/Pencil2.Infrastructure/Reporting/ClosedXmlOrientationExporter.cs#L84-L120))**
  - Extract a shared `SpreadsheetExportHelper` (`SanitizeFormula` + `WriteAtomicallyAsync`) and apply `SanitizeFormula` to every exported text cell (`schoolName`, `Section`, `TeacherName`, `StudentCode`, `FullName`, and group headers).

**Verification (Batch 1):**
```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~Auth|FullyQualifiedName~Absence|FullyQualifiedName~Grade|FullyQualifiedName~Profile|FullyQualifiedName~Teacher|FullyQualifiedName~Student|FullyQualifiedName~Inspector|FullyQualifiedName~TagNote|FullyQualifiedName~Compensation" --verbosity minimal
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~Orientation|FullyQualifiedName~Student|FullyQualifiedName~DatabaseKeyManager|FullyQualifiedName~Audit|FullyQualifiedName~Exporter|FullyQualifiedName~UnresolvedWorklist" --verbosity minimal
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~AgentUiBridge|FullyQualifiedName~Setup" --verbosity minimal
```

## Batch 2 — Infrastructure Lifetimes, Transactions & Catch-All Error Swallowing

### Resource Lifetime, Transaction & Data-Integrity Fixes

- [ ] **Fix `DbContextLease` use-after-dispose (`ObjectDisposedException`) races ([EfInspectorRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfInspectorRepository.cs#L20-L25), [EfInspectorRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfInspectorRepository.cs#L56-L61), [EfStaffAttendanceRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfStaffAttendanceRepository.cs#L275-L281))**
  - Convert `ListAsync`, `GetAsync`, and `CountAsync` to `async` with `await using DbContextLease lease = _db.Lease();` and `return await ...ConfigureAwait(false);`.
- [ ] **Enlist raw ADO.NET commands in active `EfUnitOfWork` transaction ([AliasMigration.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/AliasMigration.cs#L191-L247))**
  - Set `cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();` on all three `DbCommand` instances in `EfAliasWriter` and add an integration test pairing `EfUnitOfWork` with `EfAliasWriter`.
- [ ] **Restore all `ICorrectionPlan` collections on rule-publication rollback ([RuleRevisionPublisher.cs](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L19-L24), [RuleRevisionPublisher.cs](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L72-L83), [Pencil2DbContext.cs](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L25-L32))**
  - Snapshot and restore `db.CorrectionPlans` polymorphically instead of 6 separate sublist copies (which silently omitted `FetMappingCorrectionPlans`).
- [ ] **Fix soft-delete slot collisions and section enforcement in [EfAbsenceRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs#L704-L755)**
  - In `SaveSessionStatusesAsync` ([EfAbsenceRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs#L834-L875)), order each slot group by `s.DeletedAt != null` then `s.Id` descending before choosing the representative row (tombstoning duplicates cleanly).
  - In `SaveDailyAbsencesAsync`, enforce `owner.Section == section` and filter `deleteStudentCodes` to section students in 500-item chunks.

### Eliminate Broad Catch-All Error Swallowing (AI Failure Mode #1)

- [ ] **Remove silent broad catches in profile and student-card queries ([StudentProfileQuery.cs](../../dotnet/src/Pencil2.Application/Profile/StudentProfileQuery.cs#L67-L159), [StudentCardQuery.cs](../../dotnet/src/Pencil2.Application/Students/StudentCardQuery.cs#L152-L208))**
  - Replace bare `catch (Exception ex) when (ex is not OperationCanceledException)` (including the empty `{ }` catch at `StudentProfileQuery.cs:109`) with explicit unavailable-port/expected-absence-unavailability handling and structured logging; let programming and DB failures propagate.
- [ ] **Fail closed on import hashing errors and surface ledger-finalization failures ([ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L476-L489), [ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L947-L958), [ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L1186-L1218), [ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L1293-L1390))**
  - Fail closed (`FileReadError`/`SourceChanged`) when hashing fails on an existing source file instead of staging `null` (which bypasses commit-time integrity checks at `L1293-1295`) or keeping stale `sourceSha256Before`.
  - Surface failed `FinalizeOutcomeAsync` ledger persistence on `ImportFailure` per [ADR-0002](../adr/0002-import-attempt-lifecycle-and-raw-retention.md#L24), and handle `AuthorizationException` consistently as `ImportErrorCodes.Forbidden`.
- [ ] **Surface staged DB-key promotion failure in [LoginService.cs](../../dotnet/src/Pencil2.Application/Auth/LoginService.cs#L271-L283)**
  - Record key-promotion failure explicitly on `LoginResult` (rather than returning unconditional success when `_reportPromotionFailure` is null) and require an explicit failure reporter.
- [ ] **Stop swallowing backup validation/rotation `SqliteException` & `IOException` ([EncryptedBackupService.cs](../../dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs#L659-L685), [EncryptedBackupService.cs](../../dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs#L886-L912), [EncryptedBackupService.cs](../../dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs#L1048-L1051))**
  - Check explicitly for missing `__EFMigrationsHistory` rather than catching all `SqliteException` in `ReadAppliedMigrations` and fail `ProbeAsync` when migration history is absent/unreadable; preserve `IOException`-locked backup manifests during `Rotate` instead of demoting `PreMigration` backups to deletable `Routine`.
- [ ] **Propagate unexpected failures from [ClassResultsCalculationService.cs](../../dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs#L101-L142)**
  - Align `ComputeGradeGroupedResultsAsync` with `ComputeCohortCouncilResultsAsync` by letting unexpected exceptions propagate instead of returning empty/nameless rows on caught `Exception`.
- [ ] **Narrow bare catches and add structured diagnostics across persistence, printing, and importers**
  - [ThemeManager.cs](../../dotnet/src/Pencil2.UI/Theming/ThemeManager.cs#L193-L222), [RememberedLogin.cs](../../dotnet/src/Pencil2.App/Startup/RememberedLogin.cs#L38-L68), [StudentListFilterStore.cs](../../dotnet/src/Pencil2.App/Students/StudentListFilterStore.cs#L47-L69): catch only `IOException | UnauthorizedAccessException | JsonException`, guard `!string.IsNullOrEmpty(dir)` before `Directory.CreateDirectory`, check `ValueKind` for `"reducedMotion"`, and log warnings.
  - [IProfilePrinterAdapter.cs](../../dotnet/src/Pencil2.App/StudentProfile/IProfilePrinterAdapter.cs#L120-L124) & [App.xaml.cs](../../dotnet/src/Pencil2.App/App.xaml.cs#L54-L57): replace bare `catch` with specific `PrintSystemException | COMException` / bootstrap logger diagnostics.
  - [ElectronDbImporter.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs#L231-L256) (`L456`) & [SqliteImportTarget.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs#L342-L357) (`L431-L434`): preserve/log backfill exception details, check `sqlite_master` before querying `schema_migrations`, and only turn `SqliteErrorCode == 19` (`SQLITE_CONSTRAINT`) into per-row rejects so disk/I/O/corruption errors abort cleanly.

**Verification (Batch 2):**
```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --verbosity minimal
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~ImportPipeline|FullyQualifiedName~LoginService|FullyQualifiedName~StudentProfile|FullyQualifiedName~StudentCard|FullyQualifiedName~ClassResults" --verbosity minimal
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~Theme|FullyQualifiedName~RememberedLogin|FullyQualifiedName~StudentList" --verbosity minimal
```

## Batch 3 — Domain, Calculation, Boundary & WPF Threading/Lifecycle Fixes

### Domain & Application Correctness (Uses `DG-4`, `DG-5`, `DG-6`)

- [ ] **Fix `DateTimeOffset` timezone handling in [SchoolYearStateEvaluator.cs](../../dotnet/src/Pencil2.Domain/Calendar/SchoolYearStateEvaluator.cs#L57-L61)**
  - Replace `now.LocalDateTime` with `now.DateTime` at `L59` and `L190` ([SchoolYearStateEvaluator.cs](../../dotnet/src/Pencil2.Domain/Calendar/SchoolYearStateEvaluator.cs#L184-L192)) so custom `TimeProvider` timezones match `SchoolYearCalendar.FromDateTime` at the August 1 boundary.
- [ ] **Fix Arabic-Indic digit `FormatException` and validator/canonicalizer divergence in [AbsenceMonth.cs](../../dotnet/src/Pencil2.Domain/Absences/AbsenceMonth.cs#L29-L44)**
  - Use ASCII `[0-9]` in regexes ([AbsenceMonth.cs](../../dotnet/src/Pencil2.Domain/Absences/AbsenceMonth.cs#L98-L105)), use `int.TryParse(..., NumberStyles.None, CultureInfo.InvariantCulture, ...)`, and unify `IsValid` and `Canonicalize` onto one parser.
- [ ] **Harden `StudentOrientation` JSON handling & `RiskLevelLabels` mutability ([StudentOrientation.cs](../../dotnet/src/Pencil2.Domain/Profile/StudentOrientation.cs#L133-L186), [Risk.cs](../../dotnet/src/Pencil2.Domain/Profile/Risk.cs#L15-L20))**
  - Filter `extras.Where(e => e is not null)` in `GetRankedChoices`, apply `DG-6` for `JsonException`, and fix or delete unused `HasAnyChoices()`.
  - Make `RiskLevelLabels.Ar` an `IReadOnlyList<string>` (`Array.AsReadOnly(...)`) and convert `Label` to a `switch` expression throwing `ArgumentOutOfRangeException`.
- [ ] **Fix per-student grading context & code grouping in [ClassResultsCalculationService.cs](../../dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs#L88-L95)**
  - Group by trimmed `StringComparer.OrdinalIgnoreCase` `StudentCode` (`L152-156`), look up `student` first to build `branch` and `GradingContextInput` per student, and return both term results from `StudentAverages` so `ComputeCohortCouncilResultsAsync` (`L320-329`) stops double-computing semesters.
- [ ] **Fix case-sensitive receipt matching and scope drift in [ExamPaperTrackingService.cs](../../dotnet/src/Pencil2.Application/Grades/ExamPaperTrackingService.cs#L582-L665)**
  - Use a case-insensitive tuple `IEqualityComparer` for `BuildReceiptMap` and `matchedReceiptGroups` ([ExamPaperTrackingService.cs](../../dotnet/src/Pencil2.Application/Grades/ExamPaperTrackingService.cs#L914-L929)); verify `existing` matches `AssignmentId`/`Section`/`SubjectCode`/`Semester` in `CorrectReceiptAsync`; unify `ResolveExpectedExamCount` with `MinExamCount` check.
- [ ] **Handle all guard refusals and null `Span`/`Subject` in Timetable ([TimetableSaveService.cs](../../dotnet/src/Pencil2.Application/Timetable/TimetableSaveService.cs#L117-L130), [TimetableValidator.cs](../../dotnet/src/Pencil2.Application/Timetable/TimetableValidator.cs#L52))**
  - Map `NonCurrentYear`, `DestinationSwitching`, `InvalidSchoolYear`, and `Forbidden` `BusinessRuleException`s (including `GradeReassignmentSaveParticipant`) to `TimetableSaveResult` instead of throwing out of `SaveAsync`.
  - Null-check `candidate`/`context` in `TimetableValidator.Validate` and guard null `Span`/`Subject`/`Room` at `L221-235, 488, 514, 651, 943`.
- [ ] **Fix orientation batch index matching and deviation-reason ternary ([OrientationService.cs](../../dotnet/src/Pencil2.Application/Profile/OrientationService.cs#L532-L571), [EfOrientationRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfOrientationRepository.cs#L603))**
  - Pair input rows with preview results by list index (`rows.Zip(preview.Items)`) rather than `RowNumber`; apply `DG-4` to `EfOrientationRepository.ApproveDecisionAsync`.
- [ ] **Fix empty normalized-name matches and per-call regex overhead in [NameResolver.cs](../../dotnet/src/Pencil2.Application/Aliases/NameResolver.cs#L81)**
  - Short-circuit `NormalizeName(rawName).Length == 0` in `Resolve` (`L200-213`) and `ResolveWithAliases` (`L302-329`), remove empty-normalized candidates in ctor, and remove per-call `new NameResolver` (`L231-232`) and dynamic regex compilation.
- [ ] **Fix remaining Application/Domain edge & validation bugs**
  - [LegacyAssessmentSuffix.cs](../../dotnet/src/Pencil2.Application/Grading/LegacyAssessmentSuffix.cs#L52-L54): replace `int.Parse` with `int.TryParse` to prevent `OverflowException` on long digit runs.
  - [EducationCycles.cs](../../dotnet/src/Pencil2.Application/Levels/EducationCycles.cs#L23-L24): add `TCT` (confirming parity coverage) and anchor `QualifiantSection` with `$`.
  - [StudentAverages.cs](../../dotnet/src/Pencil2.Application/Grades/StudentAverages.cs#L60-L79): propagate `Incomplete`/`Code` from `ComputeTermSubjectAverages` into `ComputeAnnualSubjectAverages`.
  - [SchoolCalendarService.cs](../../dotnet/src/Pencil2.Application/Calendar/SchoolCalendarService.cs#L48-L86): call `SchoolYearCalendar.ValidateSchoolYear`, use UTC `DateTimeOffset`, and throw explicit error instead of `!` if missing after write.
  - [StageThresholds.cs](../../dotnet/src/Pencil2.Domain/Grading/StageThresholds.cs#L49-L50): apply `DG-5` to `IsPassingAverage` and `ResolveMentionBand`.
  - [UserAdmin.cs](../../dotnet/src/Pencil2.Application/SettingsMin/UserAdmin.cs#L129): validate all cycle slugs in `RequireUsableCycle` (`L340-347`) via `CycleCodes.IsKnown`, wrap `SetCycleAccessAsync` (`L254-266`) in `RequireUserAsync` + `ExecuteAsync`, add `ArgumentNullException.ThrowIfNull(request)` on `CreateAsync`, and narrow `ResetPasswordAsync` catch (`L319-322`) while surfacing pending-promotion status.
  - [ClassCouncilService.cs](../../dotnet/src/Pencil2.Application/Councils/ClassCouncilService.cs#L125): filter enrollment history strictly `< schoolYear` instead of `!= schoolYear`, validate `SectionCode` and deduplicate `request.Students` on approval (`L364-558`), fail closed when `ClassCouncilSnapshotPayload.Deserialize` returns `null`, and project all snapshot fields in `ProjectFromApprovedSnapshot` (`L710-749`).

### WPF Threading, Lockups & UI Correctness (Uses `DG-2`, `DG-3`)

- [ ] **Eliminate infinite WebView2 release polling loop ([PdfViewerHost.cs](../../dotnet/src/Pencil2.App/Common/Documents/PdfViewerHost.cs#L221-L225), [PdfPreviewView.xaml.cs](../../dotnet/src/Pencil2.App/Common/Documents/PdfPreviewView.xaml.cs#L354-L362), [PdfPreviewView.xaml.cs](../../dotnet/src/Pencil2.App/Common/Documents/PdfPreviewView.xaml.cs#L513))**
  - Bound `WaitForViewerReleaseAsync` in `CloseCoreAsync` with a finite retry/timeout ceiling matching `DocumentOutputService.CloseAsync`; when `_environment is null` with no browser process recorded, release the lease and defer cleanup to `BrowserProfileLease.CleanupInactive()`.
- [ ] **Remove sync-over-async UI deadlocks ([TimetableTeacherEditViewModel.cs](../../dotnet/src/Pencil2.App/Timetable/TimetableTeacherEditViewModel.cs#L490), [DailyAbsencesViewModel.cs](../../dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs#L424-L452), [DailyAbsencesViewModel.cs](../../dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs#L585-L602))**
  - Convert `TimetableTeacherEditViewModel.Delete` to `DeleteAsync` via `GuardedCommand`; replace `.GetAwaiter().GetResult()` and `TaskScheduler.FromCurrentSynchronizationContext()` in `DailyAbsencesViewModel` property setters with async confirmation transitions.
- [ ] **Guard `async void` dialog handlers and unsubscribe Window/View events ([StudentProfileIssuanceHistoryDialog.xaml.cs](../../dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileIssuanceHistoryDialog.xaml.cs#L15-L29), [StudentCardDialog.xaml.cs](../../dotnet/src/Pencil2.App/Students/Views/StudentCardDialog.xaml.cs#L15-L31), [TimetableTeacherEditDialog.xaml.cs](../../dotnet/src/Pencil2.App/Timetable/Views/TimetableTeacherEditDialog.xaml.cs#L15-L28), [ClassCouncilView.xaml.cs](../../dotnet/src/Pencil2.App/Councils/Views/ClassCouncilView.xaml.cs#L14-L32))**
  - Invoke `LoadCommand.Execute(null)` (guarded) or wrap awaits with `ICommandErrorSink`, and unsubscribe VM handlers in `Closed`/`Unloaded`.
- [ ] **Fix `Debouncer` token disposal race ([Debouncer.cs](../../dotnet/src/Pencil2.App/Common/Mvvm/Debouncer.cs#L40-L62))**
  - Capture `CancellationToken token = cts.Token;` before `await Task.Delay` and filter `catch (OperationCanceledException) when (token.IsCancellationRequested)`.
- [ ] **Fix `LookupPicker` binding overwrite ([LookupPicker.cs](../../dotnet/src/Pencil2.UI/Controls/LookupPicker.cs#L516-L526), [Templates.Layout.xaml](../../dotnet/src/Pencil2.UI/Themes/Templates.Layout.xaml#L571-L585))**
  - Choose one synchronization path so `OnApplyTemplate` does not destroy `TwoWay` XAML `TemplatedParent` bindings.
- [ ] **Fix Dashboard demographic/age accuracy and fake `55%`/milestones (`DG-2`) ([DashboardViewModel.cs](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L596-L597), [DashboardViewModel.cs](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L730-L733), [DashboardViewModel.cs](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L932-L945), [StudentDashboardQuery.cs](../../dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs#L87-L88))**
  - Track `ActiveStudents` on `LevelBreakdown`; count females explicitly (`IsFemale`) instead of `total - males`; align `NormalAgeRangeText` and `DetermineLegalStatus` with `CycleCode` (`primary`, `secondary_collegial`, `secondary_qualifiant`); apply `DG-2` to `SeasonProgressPercent` and `BuildMilestones`.
- [ ] **Fix remaining UI/App correctness & lifecycle bugs**
  - [StudentsListConverters.cs](../../dotnet/src/Pencil2.App/Students/StudentsListConverters.cs#L79-L86): fix `Math.Abs(int.MinValue)` overflow in `AvatarBrushConverter` using `(int)((uint)hash % (uint)Palette.Length)`.
  - [PdfDocumentTheme.cs](../../dotnet/src/Pencil2.App/Common/Documents/PdfDocumentTheme.cs#L52): change `(metadata.ShowSeal || branding.ShowSeal)` to `metadata.ShowSeal && sealBytes is not null`.
  - [UnresolvedWorklistViewModel.cs](../../dotnet/src/Pencil2.App/UnresolvedWorklist/UnresolvedWorklistViewModel.cs#L150-L198): preserve Accept/Reject/ReResolve confirmation `StatusMessage` across `RefreshCoreAsync`.
  - [ExamsRoomsViewModel.cs](../../dotnet/src/Pencil2.App/Exams/ExamsRoomsViewModel.cs#L30-L40) & [ProctorsViewModel.cs](../../dotnet/src/Pencil2.App/Exams/ProctorsViewModel.cs#L18-L30): apply `DG-3`.
  - [ModuleAvailability.cs](../../dotnet/src/Pencil2.App/Services/ModuleAvailability.cs#L16-L21): track unavailable port `Type`s in a registered set instead of resolving from root `IServiceProvider` on every check.
  - [PagerControl.cs](../../dotnet/src/Pencil2.UI/Controls/PagerControl.cs#L34-L39), [DebouncedSearchBox.cs](../../dotnet/src/Pencil2.UI/Controls/DebouncedSearchBox.cs#L28-L39), [SearchBox.cs](../../dotnet/src/Pencil2.UI/Controls/SearchBox.cs#L106-L107), [Session.cs](../../dotnet/src/Pencil2.App/Services/Session.cs#L450-L454), [ThemeManager.cs](../../dotnet/src/Pencil2.UI/Theming/ThemeManager.cs#L21-L85): trigger `OnPagingChanged` on command changes; stop `_timer` on `Unloaded` and clear immediately on `SearchBox.OnClearClick`; unsubscribe `_session.Changed` in `AppSession.Dispose()`; remove mutable `ThemeManager.Shared` singleton and persist `ReducedMotion`.

**Verification (Batch 3):**
```powershell
dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj --verbosity minimal
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --verbosity minimal
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --verbosity minimal
```

## Batch 4 — Fail-Closed Guard Constructors, Interface Segregation & Query/Transaction Hardening

- [ ] **Require `IAcademicWriteGuard` (non-null) across all 18 permissive-default services**
  - Update [AbsenceService.cs](../../dotnet/src/Pencil2.Application/Absences/AbsenceService.cs#L71), [CorrespondenceService.cs](../../dotnet/src/Pencil2.Application/Absences/CorrespondenceService.cs#L38), [ClassCouncilService.cs](../../dotnet/src/Pencil2.Application/Councils/ClassCouncilService.cs#L37), [GradeStore.cs](../../dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L283), [ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs#L317), [GradeImportUndoService.cs](../../dotnet/src/Pencil2.Application/ImportCenter/GradeImportUndoService.cs#L64), [StudentCommands.cs](../../dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L58), [TeacherService.cs](../../dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L131), and the remaining 10 optional-guard services (`FetTeacherMappingService`, `FetSubjectMappingService`, `OrientationService`, `StageTransitionService`, `ProfileService`, `CompensationService`, `DailyReportService`, `StaffAttendanceService`, `TeacherProfileService`, `StudentProfileQuery`/`StudentCardQuery` callers where applicable) to require non-null `IAcademicWriteGuard`, deleting the 4 duplicate `file sealed class Permissive*CalendarSnapshot` definitions and keeping permissive snapshots strictly in test fixtures.
- [ ] **Split fat LSP/ISP-violating ports and remove `NotSupportedException` / lossy defaults**
  - [IAbsenceRepository.cs](../../dotnet/src/Pencil2.Application/Absences/IAbsenceRepository.cs#L65-L138): split into focused `IMonthlyAbsenceRepository`, `IDailyAbsenceRepository`, and `IClassSessionStatusRepository`; remove all `NotSupportedException` and `null`/`0`/`[]` defaults.
  - [OrientationService.cs](../../dotnet/src/Pencil2.Application/Profile/OrientationService.cs#L229-L260): split `IOrientationRepository` into sync legacy vs async workflow ports and remove the 5 `NotSupportedException` defaults.
  - [GradeStore.cs](../../dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L17-L81) & `#L126-L251`: split `IGradeStore` by client concern (query/write, import cells, teacher reassignment), remove 9 silent-fallback defaults, and replace mutable `GradeFilter : INotifyPropertyChanged` with an immutable record (no mutation during reads).
  - [ITimetableWorkspace.cs](../../dotnet/src/Pencil2.Application/Timetable/ITimetableWorkspace.cs#L33-L114): remove `NotSupportedException` default (`L65`) and segregate policy updates from workspace cell editing.
  - [StudentPorts.cs](../../dotnet/src/Pencil2.Application/Students/StudentPorts.cs#L33-L62) & [TeacherService.cs](../../dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L106): split `IStudentRepository` (27 methods) and require `expectedUpdatedAt` directly instead of parameter-dropping default overloads.
- [ ] **Fix N+1 queries, unchunked SQLite `IN` clauses, full-table scans, and missing transactions**
  - [ClosedYearBackstop.cs](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L142-L157), [RulePolicyWriteGuard.cs](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RulePolicyWriteGuard.cs#L27-L39), [ClassCouncilDecisionGuard.cs](../../dotnet/src/Pencil2.Infrastructure/Data/Councils/ClassCouncilDecisionGuard.cs#L34-L52): batch rule-row and original-value lookups instead of querying per loop iteration (and fix double `GetDatabaseValues()` on deleted council rows).
  - [EfClassCouncilRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfClassCouncilRepository.cs#L89-L193), [EfAssignmentReviewRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAssignmentReviewRepository.cs#L78-L92), [EfGradeStore.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs#L162), [EfCorrespondenceRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCorrespondenceRepository.cs#L154): batch lookups, detect intra-batch duplicates in `AddSuggestionsAsync`, push `SchoolYear` into `EfCorrespondenceRepository.LoadMapsAsync`, and chunk all `Contains(...)` filters at 500 items.
  - [EfAbsenceRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs#L52-L108): push student-code and section predicates into SQL instead of loading every student in the `data school year` and `education cycle`.
  - [StudentCommands.cs](../../dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L153-L260) & [DailyReportService.cs](../../dotnet/src/Pencil2.Application/Staff/DailyReportService.cs#L331): run multi-step reads/writes (`UpdateCoreAsync`, `UpdateStatusBulkAsync`, `UpsertFilesBulkAsync`) inside `IUnitOfWork` with batched queries and size caps; remove redundant duplicate `Compensation.QueryAsync` and N+1 teacher/status lookups in `DailyReportService`.
  - [TimetableWorkspaceSession.cs](../../dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs#L160-L163): replace fire-and-forget `_ = NotifyExternalModificationAsync(...)` with `await` and synchronization.
  - [StaffAttendanceService.cs](../../dotnet/src/Pencil2.Application/Staff/StaffAttendanceService.cs#L69), [JsonStaffTimetableReader.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs#L27-L33), [EfCalculationIssuanceStore.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCalculationIssuanceStore.cs#L31-L97), [Pencil2DbContextFactory.cs](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContextFactory.cs#L125-L140): remove silent `PassthroughUnitOfWork`; route `JsonStaffTimetableReader` through `AmbientDbScope`; combine TOCTOU double-lease in `AuthorizedMark*Async`; cache immutable `DbContextOptions` and `SqlitePragmaInterceptor`.

**Verification (Batch 4):**
```powershell
dotnet test dotnet/Pencil2.sln --verbosity minimal
```

## Batch 5 — Architectural DIP, OCP, DRY & God-Class Refactors (Behavior-Preserving)

> **Refactor discipline (`clean-code-guard` Rule 23):** Every change in Batch 5 must preserve observable behavior (same inputs, outputs, exceptions, side effects, and ordering). Land in separate commits from Batches 0–4; flag any newly discovered bugs separately rather than bundling fixes.

### DIP & ADR-0001 / ADR-0002 Boundaries

- [ ] **Invert Infrastructure-to-App ports into `Pencil2.Application` ([IBackupService.cs](../../dotnet/src/Pencil2.Infrastructure/Backup/IBackupService.cs#L11), [ReportCatalog.cs](../../dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs#L61), [AuditReader.cs](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditReader.cs#L27))**
  - Move `IBackupService`, `IReportRenderer`, read-only `IAuditReader` (splitting unguarded `RestoreAsync` onto a dedicated authorized service), `IUnresolvedWorklistService`, and `IDbFailureClassifier` into `Pencil2.Application`.
  - Extract EF migration/seeding/backfill orchestration from [StartupCoordinator.cs](../../dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs#L13-L19), `AmbientDbScope` usage from [StudentProfileViewModel.cs](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs#L24), and raw JSON/UoW/audit calls from [ImportCenterViewModel.cs](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L30) and [ImportCenterViewModel.Fet.cs](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs#L1269-L1358) into Application services returning typed previews/DTOs per [ADR-0001](../adr/0001-import-boundary-and-raw-row-provenance.md#L5).
  - Remove `using Pencil2.Infrastructure.*` from all non-composition `Pencil2.App` files.
- [ ] **Remove concrete `AppSession` downcasts ([ClassCouncilViewModel.cs](../../dotnet/src/Pencil2.App/Councils/ClassCouncilViewModel.cs#L172), [SessionContracts.cs](../../dotnet/src/Pencil2.App/Common/Session/SessionContracts.cs#L17))**
  - Expose `event Action? ContextChanged` on `ICycleProvider` (or a dedicated `ISessionContextEvents` interface) to eliminate `if (_cycles is AppSession appSession)` across `ClassCouncil`, `ExamPaperTracking`, `PeriodicGradeSheets`, and `Grades` ViewModels.
- [ ] **Clean Domain layer leaks ([StageRuleEntities.cs](../../dotnet/src/Pencil2.Domain/Grading/StageRuleEntities.cs#L134), [GradeValues.cs](../../dotnet/src/Pencil2.Domain/Grading/GradeValues.cs#L59-L67), [ProfileFieldOptions.cs](../../dotnet/src/Pencil2.Domain/Profile/ProfileFieldOptions.cs#L13-L198), [OrientationErrors.cs](../../dotnet/src/Pencil2.Domain/Profile/OrientationErrors.cs#L132-L136), [StudentOrientation.cs](../../dotnet/src/Pencil2.Domain/Profile/StudentOrientation.cs#L1))**
  - Move `[NotMapped]` / `HasCellValue` into an import DTO, UI hex colors/badge tones into `Pencil2.App`, SQL table lists into `Pencil2.Infrastructure`, and `ExtraChoicesJson` serialization into an EF converter/mapper.

### OCP Consolidation for Historical Corrections

- [ ] **Unify `confirmed correction` dispatch across Application & Infrastructure ([AcademicWriteGuard.cs](../../dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs#L50-L68), [ClosedYearBackstop.cs](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L159-L265), [RulePolicyWriteGuard.cs](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/RulePolicyWriteGuard.cs#L11-L61), [AuditSaveChangesInterceptor.cs](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L28))**
  - Replace the 13-branch `if` chains in `AcademicWriteGuard.EvaluateYear` (`L249-538`, including the 4 self-matching `correction.Matches(correction.Operation)` branches at `L321, 338, 353, 439`) and `ClosedYearBackstop.IsConfirmedEffect` (`L163-264`) with polymorphic `IHistoricalCorrectionPolicy` / `ICorrectionPlan` contracts, fixing `Evaluate` to return `Refused` instead of throwing and requiring explicit `Capability` on `EnsureWritableAsync`.
  - Fold `RuleCyclePolicy` into `ClosedYearBackstop.IsRuleRow` (eliminating `RulePolicyWriteGuard` duplication), extract common correction-plan boilerplate shared across the 7+ `*CorrectionPlan.cs` files, and key `AuditSaveChangesInterceptor.SavingWithAudit` per `DbContext`.

### Cross-Codebase DRY Extractions

- [ ] **Extract shared `HistoricalCorrectionWorkflow` across 10+ `*.Correction.cs` ViewModels** (`DailyAbsences`, `GradesSheets`, `ImportCenter.Fet`, `RulePackagePanel`, `StudentProfile`, `StudentEditor`, `StudentFiles`, `StudentMovements`, `TeacherEditor`, `TeacherDetail`, `Teachers`) to eliminate ~1,200 lines of drifted confirm/reason/drift/execute/error logic.
- [ ] **Extract `FlowDocumentReportComposer` & consolidate single-implementation `*PrintService` boilerplate** across the 11 `I*PrintService` / `FlowDocument*PrintService` pairs and unify [PrintPreviewService.cs](../../dotnet/src/Pencil2.App/Common/PrintPreviewService.cs#L87-L149).
- [ ] **Extract `TabularMassarRowMapper` across [CsvReader.cs](../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/CsvReader.cs#L206), [XlsxReader.cs](../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/XlsxReader.cs#L165), and [XlsReader.cs](../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/XlsReader.cs#L145)** (removing the 85-line copy-paste + dead `values["code"] = c` no-op, and check `XlsReader.cs:75` culture formatting separately if changing behavior).
- [ ] **Consolidate duplicated Domain & Application knowledge:**
  - Deduplicate `Grading` vs `Lookups` rule/profile entities ([StageRuleEntities.cs](../../dotnet/src/Pencil2.Domain/Grading/StageRuleEntities.cs#L10-L86), [LookupRules.cs](../../dotnet/src/Pencil2.Domain/Lookups/LookupRules.cs#L11-L87), [LookupProfiles.cs](../../dotnet/src/Pencil2.Domain/Lookups/LookupProfiles.cs#L12-L35)).
  - Reuse [SchoolYearCalendar.cs](../../dotnet/src/Pencil2.Domain/Calendar/SchoolYearCalendar.cs#L90) in [OrientationService.cs](../../dotnet/src/Pencil2.Application/Profile/OrientationService.cs#L996), [StudentValidation.cs](../../dotnet/src/Pencil2.Application/Students/StudentValidation.cs#L15), and `RulePackageReader`/`StaffAttendanceService` date bounds; reuse [SystemTagCatalog.cs](../../dotnet/src/Pencil2.Application/Staff/SystemTagCatalog.cs#L13) (`TagDetails.Parse`) inside `TeacherPerformanceService`.
  - Extract a shared `GradeSnapshotLoader` for `StudentProfileQuery` and `StudentCardQuery`; extract generic rule upsert/reset helpers in [EfReferenceDataService.cs](../../dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfReferenceDataService.cs#L843-L1360) and shared monthly upsert helpers in `EfAbsenceRepository`.
- [ ] **Unify App UI infrastructure & remove redundant ViewModel scaffolding:**
  - Extract `OneWayValueConverter` for the 17+ `ConvertBack` stubs; unify file pickers behind `IFileDialogService` and retire [IUserPrompts.cs](../../dotnet/src/Pencil2.App/Common/IUserPrompts.cs#L6) onto [Messaging.cs](../../dotnet/src/Pencil2.App/Services/Messaging.cs#L59) (`IMessageService`).
  - Route [PdfSaveWriter.cs](../../dotnet/src/Pencil2.App/Common/Documents/PdfSaveWriter.cs#L133-L158) and [PdfPreviewView.xaml.cs](../../dotnet/src/Pencil2.App/Common/Documents/PdfPreviewView.xaml.cs#L278-L292) through [ErrorClassifier.cs](../../dotnet/src/Pencil2.App/Common/Errors/ErrorClassifier.cs#L100-L131).
  - Link `PageToken` inside [PageViewModel.cs](../../dotnet/src/Pencil2.App/Common/Mvvm/PageViewModel.cs#L83-L105) (`GuardedCommand`) and remove redundant `BeginBusy()` / `try-catch` wrappers in [UsersAdminViewModel.cs](../../dotnet/src/Pencil2.App/Settings/UsersAdminViewModel.cs#L67-L187), `SetupViewModel`, `SchoolIdentityViewModel`, `UnresolvedWorklistViewModel`, and `Staff/*` ViewModels.
  - Move hardcoded attendance announcement templates out of [SlotRangeBehavior.cs](../../dotnet/src/Pencil2.UI/Behaviors/SlotRangeBehavior.cs#L403-L427) into attached properties/ViewModel callers, and pass `FindCandidates` results once per keypress in `RovingGridBehavior`/`SlotRangeBehavior`.

### God-Class & Parameter-Explosion Decomposition

- [ ] **Decompose mega-ViewModels & mega-services:**
  - Split [ImportCenterViewModel.cs](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs#L103-L131) (~5,365 lines across 4 partial files, 28 ctor params, 65 catches) into cohesive child ViewModels (`SingleImport`, `GradesBatch`, `AbsencesBatch`, `FetMapping`, `RecentImports`) and a thin coordinator.
  - Decompose [ClassCouncilService.cs](../../dotnet/src/Pencil2.Application/Councils/ClassCouncilService.cs#L41-L247), [ExamPaperTrackingService.cs](../../dotnet/src/Pencil2.Application/Grades/ExamPaperTrackingService.cs#L13-L464), [OrientationService.cs](../../dotnet/src/Pencil2.Application/Profile/OrientationService.cs#L1-L290), [DailyReportService.cs](../../dotnet/src/Pencil2.Application/Staff/DailyReportService.cs#L64-L127) (CQS read/seed split + 15 ctor params), [FetTeacherMappingService.cs](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTeacherMappingService.cs#L445-L647), [DatabaseKeyManager.cs](../../dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs#L1-L100), [EncryptedBackupService.cs](../../dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs#L600-L748), [SqliteImportTarget.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs#L1-L100), [LookupPicker.cs](../../dotnet/src/Pencil2.UI/Controls/LookupPicker.cs#L419-L446) (eliminate double reflection per match), [ShellViewModel.cs](../../dotnet/src/Pencil2.App/Shell/ShellViewModel.cs#L136-L152) (16 ctor params, replace `"DONE:"` toast prefix), and [GradesViewModels.cs](../../dotnet/src/Pencil2.App/Grades/GradesViewModels.cs#L1-L1204) (split 6 public classes).
  - Flatten the 7-level nesting in [TimetableGridModel.cs](../../dotnet/src/Pencil2.App/Timetable/TimetableGridModel.cs#L158-L350) with a shared `CreateGridCell` helper and replace repeated `"placeholder_"` string checks (`L100, 243, 304, 422`) with `TimetableActivity.IsPlaceholderTeacher`.
- [ ] **Replace parameter explosion with typed request/context records:**
  - Group wide parameter lists in [StudentMovementCorrection.cs](../../dotnet/src/Pencil2.Application/Students/StudentMovementCorrection.cs#L12-L43) (`26` params), [AcademicGradingSnapshot.cs](../../dotnet/src/Pencil2.Application/Issuance/AcademicGradingSnapshot.cs#L159-L264) (`ValidateHeaderConsistency`: `20` params -> `CalculationIssuanceRecord`), [GradeReassignmentReviewService.cs](../../dotnet/src/Pencil2.Application/Timetable/GradeReassignmentReviewService.cs#L72-L88) (`16` params), [OrientationPdfDocument.cs](../../dotnet/src/Pencil2.App/Orientation/Documents/OrientationPdfDocument.cs#L62-L74) (`12` params), and [DialogWindow.xaml.cs](../../dotnet/src/Pencil2.UI/Controls/DialogWindow.xaml.cs#L49-L58) (`9` params incl. 2 booleans).

**Verification (Batch 5):**
```powershell
dotnet test dotnet/Pencil2.sln --verbosity minimal
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~Architecture" --verbosity minimal
```

## Batch 6 — Dead Code Removal, YAGNI Cleanup & Polish (Nits)

- [ ] **Delete dead files, unused types, and speculative single-implementation wrappers**
  - Remove [AttadbirImportService.cs](../../dotnet/src/Pencil2.Infrastructure/AttadbirImport/AttadbirImportService.cs#L1-L87), [SchoolYearService.cs](../../dotnet/src/Pencil2.App/Dashboard/SchoolYearService.cs#L8-L64), `IShortcutService`/`ShortcutService` ([AppServices.cs](../../dotnet/src/Pencil2.App/Services/AppServices.cs#L58-L118)), [SharedBlocksComposition.cs](../../dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs#L12-L21), unused Domain types (`TeacherAbsence` in [StaffRecords.cs](../../dotnet/src/Pencil2.Domain/Teachers/StaffRecords.cs#L11), `SchoolEvent`/`Notification` in `SmallDomains.cs`, `Grading.CycleProfile*` in `StageRuleEntities.cs`), `ExamRoom` ([ExamModels.cs](../../dotnet/src/Pencil2.Application/Exams/ExamModels.cs#L23-L29)), and identical `ProctorAlgorithmVersion.V2` ([ProctorAssignmentService.cs](../../dotnet/src/Pencil2.Application/Exams/ProctorAssignmentService.cs#L54-L59)).
  - Move [PageAccess.cs](../../dotnet/src/Pencil2.Application/Auth/PageAccess.cs#L1-L132) out of production into test fixtures (if retained for parity tests) and delete dead `Roles.Admin` grants in `RoleCapabilities`.
  - Inline YAGNI single-implementation wrappers with no second implementation or test need (`IElectronDbImporter`, `ILookupResolveStage`, `IUnresolvedEntityWriter`, `ITimetableGradeSyncParticipantFactory`, `IClassResultsCalculationService`, `ISchoolYearActivationHooks`).
- [ ] **Strip leftover AI step-number, merge, and banner comments**
  - Remove step/merge/banner scaffolding in [StageRulesViewModel.cs](../../dotnet/src/Pencil2.App/StageRules/StageRulesViewModel.cs#L200-L1024), [LookupNormalizer.cs](../../dotnet/src/Pencil2.Domain/Lookups/LookupNormalizer.cs#L1) (plus 6 sibling `Lookups/*.cs` files), [LookupChildEntityConfigurations.cs](../../dotnet/src/Pencil2.Infrastructure/Data/LookupChildEntityConfigurations.cs#L1), [TimetableValidator.cs](../../dotnet/src/Pencil2.Application/Timetable/TimetableValidator.cs#L58-L68), [TimetableSaveService.cs](../../dotnet/src/Pencil2.Application/Timetable/TimetableSaveService.cs#L77-L132), [StudentProfilePrintCoordinator.cs](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintCoordinator.cs#L413-L641), [UnresolvedWorklistViewModel.cs](../../dotnet/src/Pencil2.App/UnresolvedWorklist/UnresolvedWorklistViewModel.cs#L1-L4), and [DatabaseKeyManager.cs](../../dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs#L734-L755).
- [ ] **Normalize naming, flags, `DbContextLease` awaits, line endings, and glossary drift**
  - Rename generic/cryptic identifiers (`DatabaseKeyManager`, `ThemeManager`, [FlowDocumentPrintHelper.cs](../../dotnet/src/Pencil2.App/Common/Documents/FlowDocumentPrintHelper.cs#L8), [TimetableExitDialogHelper.cs](../../dotnet/src/Pencil2.App/Timetable/TimetableExitDialogHelper.cs#L12), `RiskLayer2.A..F` / `RiskConfig.WeightA..F`), add `_` prefix to private fields in `StageRulesViewModel`, `RulePackagePanelViewModel`, `GradesViewModels`, and `RetainedPdf`, and fix camelCase `portTypes` in [PageRegistrations.cs](../../dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs#L25).
  - Split boolean flag arguments (`StageThresholds.ResolveBands`, `LookupPicker.Close`, `NavigationService.NavigateCoreAsync`, `ShutdownCoordinator.RequestCloseAsync`, `CompensationViewModel.RefreshCoreAsync`) and replace `ref`/`out` output args (`OrientationPrintService.BuildDataTable`, `WpfSchoolIdentityImageService.PickImageBytes`) with return records.
  - Remove unused fields, parameters, and `using` directives (`ProfileService._unitOfWork`, `SchoolIdentityViewModel._schoolYears`, `TimetableValidator` `_ = diagnostics`, `UnresolvedWorklistService.RequireScope` discarded params, `ElectronDbImporter` `importTime`, `PageRegistrations` unused imports).
  - Upgrade the 39 synchronous `using DbContextLease` blocks inside `async` Infrastructure methods to `await using DbContextLease`.
  - Fix `\r\r\n` double-CR line endings in [AuditReader.cs](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditReader.cs#L1) and [PprXmlReader.cs](../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/PprXmlReader.cs#L1).
  - Align [GLOSSARY.md](../../GLOSSARY.md) naming drift (`ClassRank`/`ClassCohortSize` vs `Section` in [ClassCouncilDecision.cs](../../dotnet/src/Pencil2.Domain/Councils/ClassCouncilDecision.cs#L57-L59); `ImportBatch` vs `Import attempt` in [ImportBatch.cs](../../dotnet/src/Pencil2.Domain/Importing/ImportBatch.cs#L16)).

**Verification (Batch 6):**
```powershell
dotnet test dotnet/Pencil2.sln --verbosity minimal
git diff --check
```

## Batch Summary & Tracking Matrix

| Batch | Focus | Type | Decision Gates | Primary Projects | Status | Verification Command |
| --- | --- | --- | --- | --- | --- | --- |
| **0** | Uncommitted working-tree regressions (`Teachers`, `Dashboard`, `Timetable`, `Pencil2.UI`) | Behavior fix | None | `Application`, `UI`, `App` | Not started | `dotnet test` (`Teachers`, `Dashboard`, `Timetable`, `Theming`) |
| **1** | Security, cycle isolation, write guards, audit markers, secret hygiene, Excel sanitization | Behavior fix | `DG-1` | `Domain`, `Application`, `Infrastructure`, `App` | Not started | `dotnet test` (Security/Auth/Repo/Exporter filters) |
| **2** | Async lease lifetimes, raw ADO transactions, rollback completeness, eliminate broad error swallowing | Behavior fix | None | `Application`, `Infrastructure`, `UI`, `App` | Not started | `dotnet test` (`Infrastructure` + targeted `Application`/`App`) |
| **3** | Domain timezone/digit/bounds bugs, calculation/matching fixes, WPF threading/lockup/lifecycle bugs | Behavior fix | `DG-2`, `DG-3`, `DG-4`, `DG-5`, `DG-6` | `Domain`, `Application`, `Infrastructure`, `UI`, `App` | Not started | `dotnet test` (`Domain`, `Application`, `App`) |
| **4** | Required guard constructors, split fat LSP/ISP interfaces, N+1/chunking/transaction hardening | Behavior fix | None | `Application`, `Infrastructure`, `App` | Not started | `dotnet test dotnet/Pencil2.sln` |
| **5** | DIP/ADR boundary alignment, OCP correction unification, DRY extractions, god-class splits | Refactor | None | All 5 `dotnet/src` projects | Not started | `dotnet test dotnet/Pencil2.sln` + `Architecture` tests |
| **6** | Dead code removal, YAGNI cleanup, comment/style/line-ending/glossary polish | Cleanup | None | All 5 `dotnet/src` projects | Not started | `dotnet test dotnet/Pencil2.sln` + `git diff --check` |
