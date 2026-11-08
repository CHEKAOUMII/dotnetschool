# Codebase Review — Pencil2 (dotnetschool)

**Date:** 2026-11-07
**Scope:** `dotnet/Pencil2.sln` — Pencil2.App (WPF shell), Pencil2.Application, Pencil2.Domain, Pencil2.Infrastructure, Pencil2.UI + 4 test projects
**Method:** 3 parallel static-review passes (Code Quality & Health / Simplicity & Architecture / Performance & Optimization). Read-only; no build or test run. All findings cite file:line evidence from the working tree as of this date (Timetable area includes uncommitted changes).

---

## Overall Verdict

**Disciplined, above-average codebase.** Layering matches its documented target and is mechanically enforced by architecture tests (`ModuleAvailabilityDriftTests`, `BulkWriteAllowlistTests`, `MvvmArchitectureTests`); **zero empty catch blocks across 470 catch sites**; NRT consistently used; tests ban literal `Task.Delay` via an arch test; test:source ratios are 0.77–0.97 in three of five projects.

The problems are **concentration and duplication, not rot**:

- A few god classes (`ImportCenterViewModel` 4,766 lines / 27 ctor params).
- A heavily copy-pasted "correction" pattern (9 Infrastructure classes + 8 VM partials + a predicate pasted in 16 files).
- One quadratic hot path in the most interactive screen (timetable validation, ~50–200 ms freeze per edit).

---

## 1. Code Quality & Health

### Assessment

Strong fundamentals — CommunityToolkit MVVM with a shared `PageViewModel` base that routes every command exception to an error sink, generation-token cancellation in hot view models, and consistent nullability. Weaknesses concentrate in ImportCenter and the Timetable feature: a 4,766-line god VM, ~150 hardcoded Arabic strings bypassing the localization pipeline, and Domain tests an order of magnitude thinner than the rest of the solution.

### Findings

#### [P1] ImportCenterViewModel is a god class: 4,766 lines, 27 constructor parameters
- **Where:** `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs:103-131` (plus `.Fet.cs` 1,598, `.Batch.cs` 940, `.AbsencesBatch.cs` 479)
- **Evidence:** `ImportCenterViewModel(ImportPipeline pipeline, ..., FetSubjectMappingService? fetSubjectMappingService = null, IUnitOfWork? unitOfWork = null, AbsenceService? absenceService = null, DatabaseLifecycle? databaseLifecycle = null, IMessageService? messages = null, TimeProvider? clock = null, CorrectionExecution? corrections = null)`
- **Why it matters:** One class coordinates 7 import kinds (Massar students, PPR teachers, FET timetable, grades, absences, student status), destination switching, audit, undo, and DB lifecycle; 15 optional nullable dependencies mean any of them can be null at runtime and every caller must remember the right combination. Highest-churn file in the app and the natural place for regressions.
- **Fix:** Split the partials into one view model per import kind sharing a small common core; require the dependencies each handler actually needs (constructor injection per card handler instead of one 27-arg constructor).

#### [P1] Timetable feature bypasses the localization pipeline with hardcoded Arabic strings
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:357,371,380,883,962`; `TimetableTeacherTabViewModel.cs:35,102,242`; `TimetableGridModel.cs:553-564,583-584`; `TimetableGridCellViewModel.cs:162,175,196`; `Views/WeeklyTimetableGrid.xaml:67,75`
- **Evidence:** `StatusMessage = "تم حفظ جدول الحصص بنجاح.";` (`TimetableViewModel.cs:371`), `TeacherSubjectOptions.Add("جميع المواد");` (:962), `TargetNullValue='تعارض'` (`WeeklyTimetableGrid.xaml:67`)
- **Why it matters:** The app is EN/AR/FR with a working `ResxLocalizer` (458 keys in `Strings.resx`/`Strings.fr.resx`); every other feature (ImportCenter, StaffAttendance) routes strings through `ILocalizer`. Only 1 of ~10 Timetable files uses `GetString`. French users get Arabic status messages, tooltips, and accessibility names — and the uncommitted work adds more (`AccessibleName` strings in `TimetableGridCellViewModel.cs:187-208`). Tests are already coupled to these literals (`TimetableParentReviewTests.cs:88` asserts on `"يمكن نقل الحصة"`).
- **Fix:** Before committing the working-tree Timetable changes, route the ~150 literals through `ILocalizer`/resx keys like the rest of the app; start with the user-visible `StatusMessage`/banner strings and `AccessibleName`.

#### [P1] Domain test coverage is an order of magnitude thinner than the rest of the solution
- **Where:** `dotnet/tests/Pencil2.Domain.Tests/` (8 files, 521 lines, 34 tests) vs `dotnet/src/Pencil2.Domain/` (54 files, 3,692 lines)
- **Evidence:** Test folders are only `Calendar/`, `Common/`, `Grading/`, `Staff/`, `Students/` — no tests for `Absences/` (10 files), `Lookups/` (10), `Teachers/` (6), `Importing/`, `Identity/`, `Profile/`, `Issuance/`
- **Why it matters:** Test:source ratios elsewhere are 0.77–0.97; Domain sits at 0.14. The untested domain code includes absence analytics, lookup normalization, and teacher records — pure logic that is cheap to test and sits under every write path.
- **Fix:** Add table-driven tests for `Absences/AbsenceAnalytics`, `Lookups/LookupNormalizer`, and `Teachers/*` records first (highest usage, lowest effort).

#### [P2] Two import validators are monolithic 300-400 line methods
- **Where:** `dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesValidator.cs:40-436` (397 lines); `dotnet/src/Pencil2.Application/ImportCenter/GradesValidator.cs:42-355` (314 lines)
- **Evidence:** `public async Task<ImportReviewReport> ValidateAsync(...)` — builds 5 dictionaries (students, code cycles, stored absences, day totals) then one 200+-line `foreach (ImportRow row in rows)` loop handling guards, dedup, diffs, and clears
- **Why it matters:** Each stage is individually simple but the method mixes loading, keying, row classification, and summary counting; a change to any stage risks the others and the method cannot be unit-tested in isolation.
- **Fix:** Extract per-stage helpers (`BuildStoredState`, `EvaluateRow`, `Summarize`) inside the same class — no interface change needed.

#### [P2] Duplicated teacher/catalog filtering between TimetableViewModel and TimetableTeacherTabViewModel
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:948-1096` vs `dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs:232-307`
- **Evidence:** Both build distinct teacher dictionaries from `DraftDocument`, both filter by subject with the same `"جميع المواد"` sentinel string, both re-select the previous teacher falling back to `AvailableTeachers[0]`
- **Why it matters:** Two teacher lists can drift out of sync — the outer grid (`TeacherGridModel`) and the inner tab grid resolve the same teacher differently (outer uses `TeacherMetaByKey` + activities; inner uses activities then falls back to `TeacherMetaByKey` only when empty).
- **Fix:** Extract one shared catalog builder (e.g. `TimetableCatalogs.FromDocument`) used by both.

#### [P2] Stringly-typed slot-key and badge protocols across the grid
- **Where:** `dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml.cs:423-425,574-576,142-156,14-32`; `dotnet/src/Pencil2.App/Timetable/TimetableGridCellViewModel.cs:74-81`
- **Evidence:** `clickedSlot = $"H{startIdx + slotOffset}";` with `int.TryParse(cell.StartSlot.AsSpan(1), ...)`; converter: `if (value is string s && ... && s != "1 س" && s != "1h")`
- **Why it matters:** `"H1".."H4"` encoding is re-parsed by string surgery in 3 places plus a `"day|period|slot"` tag format; `DurationVisibilityConverter` hides a badge by comparing rendered display text — and `"1h"` is produced by nothing (dead check), so renaming the Arabic duration text silently breaks badge visibility.
- **Fix:** Put slot parse/format in one static (`TimetableSlots` already exists) and make `DurationBadgeText` null-when-1 the only visibility signal (it already is null at `TimetableGridModel.cs:124` — delete the string comparison).

#### [P2] Pixel geometry and grid math hard-coded inside TimetableGridModel
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableGridModel.cs:63,97,104-105` (repeated at 184,206,207,236)
- **Evidence:** `double? cellHeight = trackCount > 1 ? 58 : null; Thickness cellMargin = trackCount > 1 ? new Thickness(1, t * 80 + 1, 1, 1) : ...` and `for (int dayIndex = 0; dayIndex < 6; ...)` and `Math.Min(act.Span.Duration, 4 - ...)`
- **Why it matters:** Overlapping-card offsets (58px, 80px) must stay in sync with XAML row heights in `WeeklyTimetableGrid.xaml`; the model re-hardcodes 6 days/4 slots while `WeeklyTimetableGrid` uses `TimetableDays.StandardDays.Count` and a `SlotsPerPeriod` const — a week-length change updates one and silently misplaces cards in the other.
- **Fix:** Move track-offset computation to the control (or a shared layout constant), and derive day/slot counts from `TimetableDays.StandardDays.Count`/shared consts.

#### [P2] Room-capacity magic number 48 duplicated in four places
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:104,1236,1248`; `dotnet/src/Pencil2.App/Timetable/TimetableGridModel.cs:492`
- **Evidence:** `RoomUtilizationText = $"{util.UniqueOccupiedPeriods} / 48 ({util.UtilizationPercentage:F1}%)"` and `double percentage = Math.Min(100.0, (uniqueOccupied / 48.0) * 100.0);`
- **Why it matters:** 48 = `StandardDays(6) × periods(2) × SlotsPerPeriod(4)`; if the slot grid ever changes, utilization percentages silently become wrong while the label still says "/ 48".
- **Fix:** Have `CalculateRoomUtilization` take/derive the capacity and return both `TotalSlots` and the percentage so the VM renders `util.TotalSlots`, not a literal.

#### [P2] Dead legacy surface in TimetableViewModel (1,296 lines, dual constructor)
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:62-66,146-166,504-553`
- **Evidence:** `// Backwards-compatible fields for legacy ITimetableQuery` … `StatusKey = Blocks.Count == 0 ? "Timetable_EmptyState" : "Timetable_Loaded";` — the legacy ctor `TimetableViewModel(ITimetableQuery, ICommandErrorSink)` has zero callers in src or tests; `Timetable_EmptyState`/`Timetable_Loaded` keys are not in resx and `StatusKey`/`Blocks` are bound nowhere in `TimetableView.xaml`
- **Why it matters:** ~90 lines of dead members plus 11 command stubs hardwired to `() => false` keep the class at 1,296 lines and mislead readers into thinking two modes are live.
- **Fix:** Delete the legacy constructor and members (grep confirms no usages), or move them to a test fixture if kept for tests.

#### [P2] Magic-string status codes and duplicated hardcoded year-missing message
- **Where:** `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:743,910-917`; also `AbsencesViewModel.cs:57`, `CorrespondenceViewModel.cs:55`
- **Evidence:** `if (string.Equals(status, "not_held", StringComparison.OrdinalIgnoreCase))` and `StatusMessage = "السنة الدراسية غير محددة";` — the same sentence is hardcoded 7 times across 4+ view models
- **Why it matters:** Session-status strings are a wire protocol between DB and UI spelled inline; the duplicated year message drifts (some variants have/omit trailing punctuation) and is unlocalizable.
- **Fix:** Introduce `ClassSessionStatus` constants (Domain already has a `ClassSessionStatus` type) and one shared resx key for the year-missing message.

#### [P3] 24 `= null!` command/dependency initializers hide an initialization window
- **Where:** `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs:21-25`, `.Fet.cs:24-32`; `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.Correction.cs:167-169`; `StudentFilesViewModel.cs:102`; `TeachersViewModel.Correction.cs:37` etc.
- **Evidence:** `private IAsyncRelayCommand _loadFilesCommand = null!;` … assigned later at `ImportCenterViewModel.Batch.cs:274` inside a partial `Initialize` flow
- **Why it matters:** The suppression silences the compiler on members that genuinely are null until a constructor/initializer runs; today assignment happens in the ctor path, but partial-class ordering makes an NRE-on-first-binding possible after refactors.
- **Fix:** Assign in the constructor directly or declare nullable and guard in `CanXxx` predicates.

#### [P3] ViewModel instantiates a WPF Window as its dialog fallback
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs:782-796`
- **Evidence:** `var dialog = new TimetableTeacherEditDialog { DataContext = vm, Owner = System.Windows.Application.Current?.MainWindow }; return dialog.ShowDialog() == true;`
- **Why it matters:** A `Views`-namespace window is constructed inside the VM (the `DialogOpener` seam exists but is optional), coupling the VM to WPF and making headless tests depend on `Application.Current`.
- **Fix:** Make `DialogOpener` a required constructor dependency supplied by the shell/composition root.

#### [P3] Grades compute path loads the entire grade table with PageSize = int.MaxValue
- **Where:** `dotnet/src/Pencil2.App/Grades/GradesViewModels.cs:648`
- **Evidence:** `PageSize = int.MaxValue,` inside `ComputeAsync`'s `GradeFilter`
- **Why it matters:** Calculation issuance runs over a whole year/cycle in one query on the UI thread's `await` path; on a school-wide dataset this is the app's largest unbounded read.
- **Fix:** Stream or page by class, or move aggregation into a store-level query.

#### [P3] "Phase A" and task-number comments act as in-code TODOs
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:88` (`// Issues & Validation presentation projection (Phase A)`), `285`; `App.xaml.cs:126` (`// Task 21 / D-RF9:`); `EfReferenceDataService.cs:1` (`// Task 6:`)
- **Evidence:** Comments reference tracker phases rather than behavior
- **Why it matters:** Process artifacts age badly and confuse newcomers; the repo has a real issue tracker under `docs/agents/issue-tracker.md`.
- **Fix:** Replace with issue references or delete.

### Metrics (Quality)

**Largest classes (source lines, non-generated)**

| Class | Lines |
|---|---|
| ImportCenterViewModel (4 partials) | 4,766 (1,749 + 1,598 + 940 + 479) |
| FetTeacherMappingService | 1,693 |
| EfReferenceDataService | 1,634 |
| TimetableViewModel | 1,296 |
| ImportPipeline | 1,293 |
| SqliteImportTarget | 1,239 |
| DailyAbsencesViewModel | 1,213 |
| StaffAttendanceViewModel | 1,200 |
| StageRulesViewModel | 1,186 |
| DatabaseKeyManager | 1,182 |

**Longest methods** (brace-matched scan): `AbsencesValidator.ValidateAsync` 397 (`AbsencesValidator.cs:40`), `GradesValidator.ValidateAsync` 314 (`GradesValidator.cs:42`), `AcademicWriteGuard.EvaluateYear` 278 (`AcademicWriteGuard.cs:243`), `TimetableSaveService.SaveAsync` 276 (`TimetableSaveService.cs:51`), `ImportPreflight.EvaluateNotesCc` 260 (`ImportPreflight.cs:316`), `StudentProfilePrintCoordinator.ExecutePrintSubmissionAsync` 257 (`:403`), `ImportPipeline.PreviewWithRowsAsync` 243 (`:369`), `EfAffiliationCorrectionStore.ApplyAsync` 239 (`EfAffiliationCorrectionStore.cs:103`).

**Exception handling:** 470 catch blocks in src; **0 empty catches** (all filtered, `ReportError`-routed, or documented best-effort in `EncryptedBackupService`). 222 `catch (Exception` sites, nearly all feeding the error sink. 2 `async void` (both WPF overrides); 0 blocking `.Result`/`.Wait()`.

**Nullability:** 24 `null!` sites (all command/dependency initializers); NRT otherwise consistent (`is { }` patterns everywhere).

**Test-to-source ratios (lines, tests:src)**

| Project | Src | Tests | Ratio | Test cases |
|---|---|---|---|---|
| Pencil2.App | 44,197 | 34,066 (122 files) | 0.77 | 842 |
| Pencil2.Application | 43,393 | 35,148 (145 files) | 0.81 | 1,129 |
| Pencil2.Infrastructure | 45,819 | 44,676 (129 files) | 0.97 | 913 |
| Pencil2.Domain | 3,692 | **521** (8 files) | **0.14** | **34** |
| Pencil2.UI | 2,991 | 0 | 0 | 0 |

Test quality is high where present (WPF HwndSource drag regression tests, exhaustive 48-cell `PreviewMove`-vs-full-validation fingerprint cross-check in `TimetableWorkspaceTests.cs`, boundary theories in `GradeBandsTests`); no `Thread.Sleep`, and literal `Task.Delay` is banned by an architecture test (`TaskDelayAllowlistTests.cs`). The 65 `DateTime.Now/UtcNow` in tests are timestamp-filling, not timing-sensitive.

---

## 2. Simplicity & Architecture

### Assessment

Disciplined layering that matches its own documented target: Application and Domain hold no WPF and no EF Core types, Infrastructure implements Application-declared ports (the `Infrastructure → Application` reference is intentional, per `dotnet-desktop-architecture-revised.md` §1.1), the composition root is confined to `Pencil2.App`, and architecture/drift tests enforce the rules mechanically. The drift is not in the layer diagram — it is in **mechanical duplication**: the "confirmed correction" pattern exists as nine hand-copied ~700-line classes in Infrastructure plus eight re-implementations of the same correction workflow in App ViewModels; a closed-year eligibility predicate is pasted in 16 files; five byte-identical `RequireSchoolYearAsync` helpers; seven near-identical FlowDocument print services. There is also a thin layer of genuine dead code (a superseded service file still kept alive by its own tests, an orphan FET parser, an interface with no implementation, and a registered-but-never-consumed services file). DI is well organized but over-fragmented in one spot (seven one-line composition classes), and VM constructors lean heavily on optional `= null` parameters that quietly defeat the documented `ValidateOnBuild` guarantee.

### Findings

#### [P1] Correction-plan pattern copy-pasted across 9 Infrastructure classes (~6.8k lines), entangled into the DbContext
- **Where:** `dotnet/src/Pencil2.Infrastructure/Data/` — `GradeCorrectionPlan.cs` (165), `AbsenceCorrectionPlan.cs` (410), `AffiliationCorrectionPlan.cs` (904), `AssignmentCorrectionPlan.cs` (853), `FetMappingCorrectionPlan.cs` (901), `GradeTeacherCorrectionPlan.cs` (753), `StudentFileCorrectionPlan.cs` (833), `StudentMovementCorrectionPlan.cs` (923), `ProfileCorrectionPlan.cs` (1025) = 6,879 lines; hook list in `Pencil2DbContext.cs:25-33`
- **Evidence:** every file independently declares `private static readonly AsyncLocal<XCorrectionPlan?> Ambient = new();`, a `Dispose`/`Enter`/`IsConfirmed(DbContext, EntityEntry, ConfirmedCorrection)` trio, the flags `rowValidated/auditValidated/auditRegistered/completed`, its own nested `SavedAuditState` record (8 private copies), and a near-identical `AuditLogEntry` builder. `Pencil2DbContext.cs:25-33` carries a typed `internal List<...Plan>` for each one.
- **Why it matters:** the ambient-tx guard (the actually subtle part — optimistic-concurrency confirmation against a snapshot) exists 9 times; a fix to the pattern (e.g. the `ReferenceEquals(db, plan.context)` check in `GradeCorrectionPlan.cs:70-79`) must be replicated 9×, and a 10th entity type means another ~800-line copy.
- **Fix:** extract one generic `CorrectionPlanBase<TEntity>` holding the `AsyncLocal`, `Enter`/`IsConfirmed`, validation flags, audit-row builder and `SavedAuditState`; subclasses keep only entity-specific field expectations. The DbContext keeps a single `List<CorrectionPlanBase>`.

#### [P1] Historical-correction workflow re-implemented per ViewModel (~3.3k lines) with the closed-year eligibility predicate pasted in 16 files
- **Where:** `Pencil2.App/Teachers/TeacherDetailViewModel.Correction.cs` (597), `Students/StudentMovementsViewModel.Correction.cs` (371), `Teachers/TeachersViewModel.Correction.cs` (389), `Students/StudentMovementCorrectionEditorViewModel.cs` (415), `Absences/DailyAbsencesViewModel.Correction.cs` (352), `StudentProfile/StudentProfileViewModel.Correction.cs` (332), `Grades/GradesSheetsViewModel.Correction.cs` (215), `Grades/GradesSheetsViewModel.TeacherCorrection.cs` (274), plus editor VMs — 4,013 lines total under `*Correction*.cs`
- **Evidence:** same member set in each: `InitializeCorrection`, `RaiseCorrectionState`, `OnCorrectionContextChanged`, `IsCorrectionCurrent`, a `CorrectionContext` record, `BeginHistoricalCorrectionCommand`, `CorrectionEditor` property, CTS+generation disposal. The guard predicate `string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(clock)) < 0 && ... AccessPolicy.IsAllowed(actor, Capability.YearReopen) && AccessPolicy.IsAllowed(actor, Capability.<X>Write)` appears in 16 files (e.g. `DailyAbsencesViewModel.Correction.cs:186-190`, `GradesSheetsViewModel.Correction.cs:56-60`, `StudentEditorViewModel.cs:105-108`, `HistoricalRuleEditor.cs:16`, `StudentMovementsViewModel.cs:79`, `Application/Auth/CorrectionExecution.cs:38`).
- **Why it matters:** "may this user correct row X in closed year Y" is a policy, not a view concern; today a change to the reopen window or capability rules touches a dozen VMs, and the copies already drift slightly (some capture `_cycleCode`, some don't).
- **Fix:** one shared `CorrectionWorkflow` helper/base (owns session capture, stamp, generation, CTS, editor property) plus a single `CorrectionEligibility.CanReopen(actor, year, capability, clock)` in Application consumed by all VMs.

#### [P1] Dead code kept alive, including tests that test dead services
- **Where:** `dotnet/src/Pencil2.Application/Teachers/StaffService.cs:1-143`; `dotnet/src/Pencil2.Infrastructure/FetParser/FetXmlParser.cs:1-111`; `dotnet/src/Pencil2.Infrastructure/AttadbirImport/AttadbirImportService.cs:78-87`; `dotnet/src/Pencil2.App/Services/AppServices.cs:59-266`
- **Evidence:** `StaffService.cs:7-9` says the ports "replace them", yet `StaffRecordsService`/`SmallDomainService` and `IStaffRecordsRepository`/`ISmallDomainRepository` have zero production references and zero implementations (grep across src/tests/XAML; only their own tests use them: `tests/Pencil2.Application.Tests/Authorization/WriteServiceAuthorizationTests.cs:188,227`, `StaffRecordsServiceClosedYearTests.cs`). `FetXmlParser` is referenced nowhere (the live parser is `ImportCenter/Readers/Fet/FetDocumentParser.cs`, 957 lines). `IAttadbirImportService` has no implementation and no registration. `IPrintService`/`NotConfiguredPrintService` (AppServices.cs:59-90), `IShortcutService`/`ShortcutService` (93-153) and `IFilterManager`/`FilterManager`/`IFilterDataSource` (162-266) are registered (`AppHostFactory.cs:110-112`) but consumed by nothing in src, tests, or XAML.
- **Why it matters:** ~500 lines of src plus two test files assert behavior of code no user path can reach; `ShortcutService` even hard-registers 8 gestures (AppServices.cs:117-124) that never fire, suggesting a parallel mechanism to the per-view `KeyBinding`s actually in use.
- **Fix:** delete `StaffService.cs` and its two test files, `FetXmlParser.cs`, `AttadbirImportService.cs`; strip the four dead services (keep `ResxLocalizer`); for `IPrintService`, follow the plan's own note (decision 6.1.5) and remove `NotConfiguredPrintService` until the QuestPDF renderer lands.

#### [P2] Optional-parameter injection silently defeats the documented ValidateOnBuild guarantee
- **Where:** `dotnet/src/Pencil2.App/Services/AppHostFactory.cs:65-67,90-96`; 62 files in `Pencil2.App` use `= null)` constructor parameters (e.g. `ImportCenter/ImportCenterViewModel.cs:110-135`, `Absences/DailyAbsencesViewModel.cs`, `Timetable/TimetableViewModel.cs`)
- **Evidence:** `// N16: fail at startup, in every environment, when the graph is incomplete` + `options.ValidateOnBuild = true` (AppHostFactory.cs:65-67, 94-95) — but `DailyAbsencesViewModel(IStudentRepository? students = null, ..., IMessageService? messages = null, ...)` means a missing registration resolves `null` at runtime and every consumer must null-guard (`ImportCenterViewModel.cs` holds 17 nullable service fields).
- **Why it matters:** the "broken graph fails fast" invariant the docs and `CompositionTests` advertise only covers required parameters; the most error-prone dependencies (optional feature services) fail lazily and silently instead.
- **Fix:** keep optionals only where absence is a real feature state (fail-closed `UnavailablePort` already covers the module case); make everything else required so `ValidateOnBuild` actually validates the graph.

#### [P2] ImportCenterViewModel is a god-VM: 27 constructor parameters across 4 partials (~4.8k lines)
- **Where:** `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs` (1749), `.Fet.cs` (1598), `.Batch.cs` (940), `.AbsencesBatch.cs` (479)
- **Evidence:** constructor spans `ImportCenterViewModel.cs:99-135` — 10 required + 17 optional parameters including `GradeService?`, `ITeacherImportStore?`, `FetTeacherMappingService?`, `AbsenceService?`, `DatabaseLifecycle?`, `TimeProvider?`, `CorrectionExecution?`.
- **Why it matters:** one class orchestrates every import kind (students, notes, PPR, FET, absences), destination switching, undo, recents and reporting; the partial split is organizational only — every partial shares the same mutable state, so the blast radius of any change is the whole import center.
- **Fix:** split per import-kind (already hinted by the card model): a shell VM + `StudentsImportViewModel`, `FetImportViewModel`, `AbsencesBatchViewModel` sharing the pipeline/stage services; this also removes most optional parameters.

#### [P2] `RequireSchoolYearAsync` duplicated 5× byte-identical (+4 variants)
- **Where:** `dotnet/src/Pencil2.Application/Staff/CompensationService.cs:254-263`, `StaffAttendanceService.cs:407-416`, `DailyReportService.cs:330-339`, `TagNoteService.cs:189-198`, `Teachers/AssignmentReview.cs:296-305`; variant `InspectorService.cs:237-241`; inline repeats in `ImportCenter/Fet/FetSubjectMappingService.cs:170-186`, `FetTeacherMappingService.cs:360-380`, `FetSectionMappingService.cs:295-310`; near-copies `Absences/CorrespondenceService.cs:147-153`, `AbsenceService.cs`
- **Evidence:** all five identical bodies: `var year = await _schoolYears.GetActiveAsync(ct)...; if (string.IsNullOrWhiteSpace(year)) throw new BusinessRuleException("الموسم الدراسي مطلوب"); return year.Trim();`
- **Why it matters:** the Arabic error message and trim semantics live in 9 places; glossary terms (session school year) must be checked 9× when they evolve.
- **Fix:** one static `SchoolYearRequirement.RequireAsync(ISchoolYearProvider, ct)` (or extension) in `Application.Staff`/`Application.Calendar`; ~80 lines saved and one message to localize.

#### [P2] Seven near-identical FlowDocument print services (~1.26k lines)
- **Where:** `dotnet/src/Pencil2.App/Staff/CompensationPrintService.cs` (166), `Staff/DailyReportPrintService.cs` (295), `Staff/PerformancePrintService.cs` (262), `Students/StudentListPrintService.cs` (167), `Teachers/TeacherListPrintService.cs` (183), `StudentProfile/StudentProfilePrintService.cs`, `Timetable/Output/TimetablePrintDocumentBuilder.cs`
- **Evidence:** identical `PrintDialog` block at `CompensationPrintService.cs:41-48` = `TeacherListPrintService.cs:41-48` = `StudentListPrintService.cs:35-42` = `DailyReportPrintService.cs:34-41` = `PerformancePrintService.cs:33-40`; the same 7-line font/document header (`CultureInfo.GetCultureInfo("ar-MA")` + `TryFindResource("Pencil.FontMain")` fallback + RTL `FlowDocument` setup) in all 7 files.
- **Why it matters:** ~400 lines of copy-paste; any change to letterhead, margins or print-thread behavior must be made 7 times (and these run `PrintDialog` on the UI thread, a documented concern in architecture doc §6.2 "Data volume" row).
- **Fix:** one `FlowDocumentListPrinter` (PrintDialog dance + document header + title/date paragraph) with per-report column builders passed in.

#### [P2] Composition over-fragmented: seven 14-line "CorrectionComposition" files for seven one-line registrations
- **Where:** `dotnet/src/Pencil2.App/Services/CorrectionComposition.cs` (14), `GradeCorrectionComposition.cs` (14), `GradeTeacherCorrectionComposition.cs` (14), `ProfileCorrectionComposition.cs` (14), `StudentFileCorrectionComposition.cs` (14), `StudentMovementCorrectionComposition.cs` (17), `TeacherCorrectionComposition.cs` (14), `TeacherRelationshipCorrectionComposition.cs` (14) — called from `AppHostFactory.cs:165-171`
- **Evidence:** each file is `public static IServiceCollection AddXCorrections(this IServiceCollection services) { services.AddTransient<IXStore, EfXStore>(); return services; }` — e.g. `GradeCorrectionComposition.cs` registers exactly `IGradeCorrectionStore, EfGradeCorrectionStore`.
- **Why it matters:** 115 lines and 7 files to express 7 registrations; the split buys nothing (no optional/conditional wiring) and forces readers to chase 7 hops to see the store bindings.
- **Fix:** fold into a single `CorrectionStores.AddCorrectionStores(services)` (one file, 7 lines) or inline into `AddPencil2Application`.

#### [P3] Duplicate `ISchoolYearProvider` (App + Application) bridged by a pass-through adapter
- **Where:** `dotnet/src/Pencil2.App/Common/Session/SessionContracts.cs:25-31` vs `dotnet/src/Pencil2.Application/Staff/StaffPorts.cs:223-227`; adapter `Pencil2.App/Services/AppComposition.cs:266-269` (`file sealed class StaffSchoolYearAdapter(ISchoolYearProvider inner) ... => inner.GetActiveAsync(ct);`), wired at AppComposition.cs:75-76
- **Evidence:** both interfaces declare `Task<string?> GetActiveAsync(CancellationToken ct = default);`; the Application one is a strict subset of the App one.
- **Why it matters:** two names for one concept (the glossary mandates "session school year") plus a wrapper class that exists only to convert them; every new Staff service consumes the subset interface while the rest of the app uses the superset.
- **Fix:** delete `Application.Staff.ISchoolYearProvider` and have Staff services depend on a minimal `IActiveSchoolYearSource` defined in Application (implemented directly by `AppSession`), removing the adapter.

#### [P3] `AppSession` dead constructor parameter and 6-interface facade
- **Where:** `dotnet/src/Pencil2.App/Services/Session.cs:51-66` (constructor), `:62` (`_ = identityStoreFactory;`); registration `AppComposition.cs:52-70`; `Session.cs:23` (`AppSession : IActorProvider, ICycleProvider, ISchoolYearProvider, ISchoolYearActivationHooks, ICorrectionSession, ICorrectionSessionEvents`)
- **Evidence:** `Func<ISchoolIdentityStore>? identityStoreFactory = null` is accepted and explicitly discarded (`_ = identityStoreFactory;`), yet `AppComposition.cs:63` still passes `() => sp.GetRequiredService<ISchoolIdentityStore>()`.
- **Why it matters:** the parameter suggests identity-store coupling that doesn't exist; the 6-interface facade is workable but every new session facet gets bolted onto one class.
- **Fix:** drop the parameter from ctor and registration; split `ICorrectionSessionEvents` wiring into the correction workflow helper.

#### [P3] One-time Electron importer pipeline (~6.2k lines) reachable only from tests
- **Where:** `dotnet/src/Pencil2.Infrastructure/Importer/` — `ElectronDbImporter.cs` (532), `SqliteImportTarget.cs` (1239), `LookupResolve/*` (~3.5k); production references: only `AppComposition.cs:122` (UnresolvedWorklistService) and `UnresolvedWorklistViewModel.cs`
- **Evidence:** `new ElectronDbImporter(...)` appears only in `tests/Pencil2.Infrastructure.Tests/Importer/*` (ElectronImportEndToEndTests.cs:64, LegacyEdgeCaseImportTests.cs:66, ResolveStageTests.cs:131…) and `AbsenceDaysMigrationTests.cs:186`; no App/Application code calls it.
- **Why it matters:** a one-shot migration tool the size of the whole UI project sits in the shipping assembly; only the unresolved-reference worklist portion is actually productized.
- **Fix:** keep `LookupResolve/UnresolvedWorklist*`; move `ElectronDbImporter` + `SqliteImportTarget` + their tests into `dotnet/tools/` (the repo already has a tools project pattern, cf. `tools/ImportBatchCrashProbe`).

#### [P3] Startup data logic (migrate, backfill, seed) embedded in the WPF shell project
- **Where:** `dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs:1-487` — `MigrateAsync` (132-165) calls `db.Database.MigrateAsync`, `BackfillGradeAssessmentsAsync` (222-246) and `BackfillAbsenceDaysAsync` (247-266) call Infrastructure statics `GradeAssessmentBackfill.RunAsync` / `AbsenceDayBackfill.RunAsync`; EF usings at `StartupCoordinator.cs:4`, `AppComposition.cs:5`, `ReferenceDataComposition.cs:3`
- **Evidence:** the App project imports `Microsoft.EntityFrameworkCore` and consumes `Pencil2DbContext`/`IDbContextFactory` directly (StartupCoordinator.cs:38,137,150).
- **Why it matters:** the only EF-in-App code lives here; the shell now knows about migration catalogs, backfills and lookup seeding — a second place (besides Infrastructure) that must understand schema evolution.
- **Fix:** move the sequence into one `IStartupDataInitializer` in Infrastructure (it already owns `MigrationCatalog`, backfills, `RuleProvisioner`); `StartupCoordinator` keeps only gate/backup orchestration.

#### [P3] `PagerMath` in UI mirrors `Pagination` in Application (~100 lines)
- **Where:** `dotnet/src/Pencil2.UI/Controls/PagerMath.cs:4-93` vs `dotnet/src/Pencil2.Application/Staff/Pagination.cs`
- **Evidence:** `PagerMath.cs:4` — "Mirrors Pencil2.Application.Staff.Pagination ... so Pencil2.UI stays free of domain references"; both implement `TotalPages`, `ClampPage`, `ItemRange`, 5-page window with ellipsis.
- **Why it matters:** an acknowledged manual mirror that can drift (e.g. if Application gains "empty set reports page 1" changes, UI won't).
- **Fix:** acceptable as-is; if it grows, move the math into a tiny shared file both reference, or accept drift risk explicitly in the comment with a cross-test asserting equality.

#### [P3] XAML toolbar icon-button block repeated ~96 times
- **Where:** `dotnet/src/Pencil2.App/**/Views/*.xaml` — e.g. `Students/Views/StudentsListView.xaml:21-44`
- **Evidence:** 96 `Ui.Button.Toolbar` usages and 140 `StackPanel Orientation="Horizontal"`; the icon+label button content block (`StackPanel` + `{x:Static ui:Icons.X}` + `TextBlock`) is re-typed for every toolbar button; 34 views already reuse `ui:PageScaffold`.
- **Why it matters:** ~250-300 lines of repeated XAML that a templated control would collapse; inconsistent margins across pages are already visible.
- **Fix:** add an `IconButton` (or implicit `Ui.Button.Toolbar` template with `Icon`/`Text` attached properties) in `Pencil2.UI/Themes/Controls.Buttons.xaml`.

#### [P3] Grab-bag files: `AppServices.cs`, `Domain/Teachers/SmallDomains.cs`, naming debt
- **Where:** `dotnet/src/Pencil2.App/Services/AppServices.cs:1-266` (266 lines, 4 unrelated concepts, half dead); `dotnet/src/Pencil2.Domain/Teachers/SmallDomains.cs:1-116` (Inspector, SchoolEvent, SystemTag, Notification — none are teachers); `Pencil2.Application/SettingsMin` ("M0 minimum settings" now holds user admin + key slots)
- **Evidence:** file headers themselves admit the accretion (`AppServices.cs:1-3`, `SmallDomains.cs:1-6`, `StaffService.cs:1-9`).
- **Why it matters:** after removing the dead half of `AppServices.cs` the file is just the localizer — rename/move it; `SmallDomains.cs` puts `Notification` in `Pencil2.Domain.Teachers`, misleading imports for future work.
- **Fix:** `ILocalizer` → `Pencil2.App/Common/Localization`; move `SmallDomains.cs` content to `Domain/Staff/` and `Domain/Notifications/` (or a `Domain/Common/` misc with a real name); rename `SettingsMin` once the "minimum" era ends.

### Actual Dependency Graph

```
                     ┌────────────────────────────┐
                     │  tests (4 projects)        │
                     │  App.Tests ──────────────► App + UI
                     │  Application.Tests ──────► Application
                     │  Domain.Tests ───────────► Domain
                     │  Infra.Tests ────────────► Infrastructure (+ tools probe)
                     └────────────────────────────┘

  ┌─────────────────────────────────────────────────────────────────┐
  │ Pencil2.App (net10.0-windows, WPF, WinExe)  = Presentation +    │
  │                                                Composition root │
  │  packages: CommunityToolkit.Mvvm, Hosting, Serilog.*            │
  └───────┬───────────────┬────────────────┬───────────────┬────────┘
          │               │                │               │
          ▼               ▼                ▼               ▼
  ┌──────────────┐ ┌───────────────┐ ┌────────────────┐ ┌────────────┐
  │ Pencil2.UI   │ │Pencil2.Domain │ │Pencil2.Applica-│ │Pencil2.Infr│
  │ (WPF lib)    │ │ (net10.0)     │ │ tion (net10.0) │ │ astructure │
  │ 0 references │ │ 0 references  │ │ 1 ref: Domain  │ │ (net10.0-  │
  └──────────────┘ └───────────────┘ └────────────────┘ │ windows)   │
                     ▲                ▲                  │ 2 refs:    │
                     │                │                  │ Domain,    │
                     └────────────────┼──────────────────┤ Application│
                                      │                  └────────────┘
                                      │  packages: EFCore.Sqlite+Design,
                                      │  SQLCipher bundle, ProtectedData,
                                      │  ClosedXML, ExcelDataReader
                                      │
          (no EF/WPF types outside Infrastructure + App composition:
           EF usings only in AppComposition/StartupCoordinator/ReferenceDataComposition;
           `using System.Windows` only in App and UI; CommunityToolkit.Mvvm only in App)
```

### Metrics (Architecture)

- **Size:** App 56,074 LOC · Infrastructure 49,532 · Application 43,393 · UI 6,522 · Domain 3,692 (~159k total, 764 files; 378 test files). Domain at 2% of the codebase — thin domain, behavior concentrated in Application services.
- **Duplication estimates (verified copies):**
  - CorrectionPlan pattern: 9 classes / 6,879 lines, ~2.5–3k lines of shared skeleton (AsyncLocal, flags, audit builder, `SavedAuditState` ×8).
  - VM correction workflow: 8+ partials / ~3,300 lines, ~800–1,000 extractable; closed-year eligibility predicate in **16 files**; `RequireSchoolYearAsync` **5 identical + 4 variants** (~90 lines).
  - FlowDocument print services: 7 services / 1,262 lines, ~400 extractable (identical PrintDialog block ×5, font header ×7).
  - Composition fragmentation: 7 files / 115 lines for 7 registrations. PagerMath↔Pagination mirror ~100 lines. Toolbar XAML block ×96 (~280 lines).
- **Interfaces:** 92 public in Application + ~38 in App/UI; 320 hand-rolled fakes in tests (no mocking library — the interface density is test-justified). Interfaces with **zero implementations**: `IAttadbirImportService`, `ISmallDomainRepository`, `IStaffRecordsRepository`, `IFilterDataSource` (all dead); `IExamScheduleService`, `IOrientationRepository`, `IStageTransitionRepository`, `IReportRenderer`, `IStudentStatusExcelExporter` (documented fail-closed `UnavailablePort` stubs).
- **Largest grab-bags:** `ImportCenterViewModel` 4 partials ≈ 4,786 lines (27 ctor params) · `FetTeacherMappingService` 1,693 · `EfReferenceDataService` 1,634 · `TimetableViewModel` 1,296 · `ImportPipeline` 1,293 · `AppSession` 6 interfaces · `AppServices.cs` 4 concepts/1 file.
- **Dead code:** ~500 lines src (StaffService.cs 143, FetXmlParser.cs 111, AttadbirImportService.cs 87, AppServices.cs ~150) + 2 test files; ElectronDbImporter pipeline ~6.2k lines test-only. No commented-out code found anywhere (analyzers + `TreatWarningsAsErrors` visibly enforced).

---

## 3. Performance & Optimization

### Assessment

The data layer is in good shape for the app's scale: SQLite imports use prepared commands inside a single transaction, absence/grade repositories consistently use `AsNoTracking` and batched upserts, and indexes align with the `SchoolYear`/`CycleCode` predicates used everywhere. The clear weak spot is the **timetable editor**, which is the most interactive screen and also the one carrying quadratic validation: every confirmed lesson move re-validates the whole cycle document **twice** (candidate + baseline) with O(N²) pairwise conflict detection plus an O(N·M) linear cross-cycle scan, all on the UI thread, then rebuilds every grid card and re-fills all filter collections. The redistribution screen compounds this by re-running the same full validation on **every dropdown selection change**. Secondary hot spots are repeated full-table loads (`ListByYearAsync`) in the staff-performance page, the absences list, and the weekly absence sheet. Expected user-visible symptoms: 50–300 ms UI hitches on every timetable move/undo and on every teacher-reassignment dropdown change, and sluggish cascade dropdowns on the performance page.

### Findings

#### [P0] Timetable validation is O(N²) pairwise × 2 documents on every edit, on the UI thread
- **Where:** `dotnet/src/Pencil2.Application/Timetable/TimetableValidator.cs:260-365` (pairwise), `:402-483` (cross-cycle), `:31-53` (baseline re-validated); `dotnet/src/Pencil2.Application/Timetable/TimetableWorkspace.cs:829-830` (full `BaselineDocument` passed as baseline)
- **Evidence:**
  ```csharp
  for (int i = 0; i < activities.Count; i++) { ... for (int j = i + 1; j < activities.Count; j++) { if (!a1.Span.Overlaps(a2.Span)) continue; ...
  // Validate(): ExecuteValidationRules(candidate) then ExecuteValidationRules(baseline, ...) — baseline is the FULL document
  ```
  plus `OtherCycleOccupancy.FindTeacherOccupancy` (`OtherCycleOccupancy.cs:124-150`) is a linear scan of all other-cycle slots per activity per slot.
- **Why it matters:** One cycle document holds ~30 classes × ~32 lesson-slots ≈ 1,000–1,500 activities; other-cycle occupancy M is the same order. Per `ApplyChangeSet` (every confirmed move/add/edit/delete, every undo/redo, every policy change): Clone + projection + `ExecuteValidationRules` on candidate **and** baseline → 2 × (N²/2 pair checks + N × 4 slots × M occupancy scan) ≈ **10–20M operations + allocations, ~50–200 ms UI freeze per action**. During drag-move sessions users confirm repeatedly, so this compounds.
- **Fix:** Cache baseline violations keyed by `CurrentRevision`/document identity so `Validate` reuses them instead of re-running rules on the baseline; replace the cross-cycle linear scan with a `Dictionary<(day, period, slotKey), List<slot>>` lookup; optionally restrict pairwise checks to per-(day, period) buckets instead of the full N². Move-validation already scopes correctly (`MoveValidationScope`) — apply the same idea to document validation.

#### [P1] Redistribution screen re-validates the entire timetable on every row dropdown change
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs:574-586` (`OnRowSelectionChanged` → `RunValidationPreview`), `:592-610`; `dotnet/src/Pencil2.Application/Timetable/TimetableRedistributionBatchBuilder.cs:105, 151, 175`
- **Evidence:**
  ```csharp
  var initialValidation = validator.Validate(draftDocument, baselineDocument, otherCycles, policy);   // :105
  var candidate = draftDocument.Clone();  ... var validation = validator.Validate(candidate, baselineDocument ?? draftDocument, otherCycles, policy);  // :158,175
  ```
- **Why it matters:** Each `Validate` = 2 × O(N²) runs (finding 1). With ≥1 pending reassignment it also does a full `Clone()` + `BuildTimetablesProjection` per selection change. A bulk reassignment session (dozens of dropdown changes) pays ~2–4 full school-wide validations **per click** — a perceptible freeze each time on a page whose whole purpose is many rapid selections.
- **Fix:** Debounce `RunValidationPreview` (it is a preview, not a commit); validate only the union of resources touched by pending reassignments (like `MoveValidationScope`) for the preview, and run the full validation once on `ApplyBatchAsync`.

#### [P1] Every DraftChanged rebuilds all filter catalogs and the whole lesson-card visual tree
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:906-929` (`RefreshWorkspaceState`), `:948-1019` (`PopulateAllCatalogs` — `TeacherSubjectOptions.Clear()`, `TeacherOptions.Clear()`, `StudentLevelOptions.Clear()`, `ClassOptions.Clear()`, `RoomOptions.Clear()` + re-Add); `dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml.cs:195-209` (`RebuildLessonCards` removes/re-adds every `ContentPresenter`)
- **Evidence:**
  ```csharp
  TeacherSubjectOptions.Clear(); ... foreach (string sub in doc.Subjects.Order(...)) TeacherSubjectOptions.Add(sub);
  foreach (ContentPresenter card in MasterGrid.Children.OfType<ContentPresenter>().ToArray()) MasterGrid.Children.Remove(card); ... MasterGrid.Children.Add(CreateLessonCard(cell));
  ```
- **Why it matters:** `DraftChanged` fires after every move/edit/undo/save. Each firing: ~5 ObservableCollections Clear+re-Add (~90 items for 50 teachers + 30 classes + rooms → ComboBox item-container regeneration and re-selection), a fresh `TimetableGridModel` (~40 cells × strings/tooltips), and destruction/re-creation of ~40 lesson cards × ~20 visuals ≈ **800 visual-tree nodes rebuilt per single lesson move**.
- **Fix:** Only repopulate catalogs when the catalog key set actually changes (compare a cheap fingerprint: teacher/class/subject counts + revision); make `RebuildLessonCards` diff by `ActivityId` (reuse/reposition existing presenters instead of removing all).

#### [P1] TeacherPerformanceService reloads the entire grades table for every dropdown interaction
- **Where:** `dotnet/src/Pencil2.Application/Staff/TeacherPerformanceService.cs:77-83, 90-95, 111-117, 136-142`
- **Evidence:** every method starts with `IReadOnlyList<GradeRecord> rows = await _grades.ListByYearAsync(year, cycle, ct)` then `ToContexts(rows)` re-maps all rows.
- **Why it matters:** One year/cycle ≈ 800 students × 8 subjects × 2 semesters ≈ **12,000 grade rows** fetched and re-materialized into `GradeContext` lists on *each* cascade step (`PerformanceViewModel.cs:397, 406, 416, 365` — subject → semester → teacher → analyze all reload). Nothing changes between the calls, so 3–4 redundant full-table round trips + mapping per user selection.
- **Fix:** Cache `ListByYearAsync` + `ToContexts` per (year, cycle) inside the service; invalidate on grade writes (a simple revision/rowcount token or short-lived memo is enough).

#### [P2] Absences list loads the whole year and refetches everything after every single-row save/delete
- **Where:** `dotnet/src/Pencil2.App/Absences/AbsencesViewModel.cs:91-94` (`Rows = await _service.ListByYearAsync(...)`), called again at `:99` and `:107` after each save/delete; `dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs:31-38`
- **Evidence:** `List<Absence> rows = await Base(context, schoolYear, cycleCode).ToListAsync(ct)` (unbounded, `AsNoTracking`) + `WithStudentsAsync` loads **all** students of the cycle to enrich each DTO.
- **Why it matters:** Up to 5,000 rows/year (`AbsenceService.MaxBatchSize`) + 800+ students materialized per refresh; bound straight to a `DataGrid`. Every delete of one row re-downloads and re-materializes everything — ~100–300 ms of avoidable DB + GC work per action.
- **Fix:** For single-row mutations, update `Rows` in place; optionally page or filter server-side (index `SchoolYear, CycleCode` exists, `StudentCode, Month, SchoolYear, AbsenceType` index at snapshot line 86 supports per-student paging).

#### [P2] Weekly absence sheet fetches all students and a full year of absence days without a date predicate
- **Where:** `dotnet/src/Pencil2.App/Absences/AbsenceWeeklyViewModel.cs:147-172`
- **Evidence:**
  ```csharp
  await _students!.ListByYearAsync(year, _cycleCode, ct);                    // all students
  dayRows = await _absenceRepo.ListDaysAsync(year, _cycleCode, section, null, ct);  // targetDate: null → whole year
  ```
  then filters to `WeekStart..weekEnd` in memory at `:180`.
- **Why it matters:** Rendering one class × one week (40 × 6 marks) costs a full year of `absence_days` rows (a school with ~20 absences/day ≈ 3,600+ rows) plus the whole student table — on every week/class change. The index `(SchoolYear, CycleCode, AbsenceDate)` (snapshot line 160) would serve a range predicate directly.
- **Fix:** Pass `weekStart`/`weekEnd` down to `ListDaysAsync` (add a range overload) and load students for the selected section/level only.

#### [P2] Drag-move preview copies the full activity list per empty slot
- **Where:** `dotnet/src/Pencil2.Application/Timetable/TimetableWorkspace.cs:478-508` (`PreviewMove`: `DraftDocument.Activities.ToList()` per call); `dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs:586-601` (`RefreshMoveTargets` calls `PreviewMove` for every non-occupied cell) and `:603-619` (`GridCells.Any(...)` inside `PreviewEmptyTarget` → O(48²))
- **Evidence:**
  ```csharp
  var activities = DraftDocument.Activities.ToList();  // per previewed slot
  ```
- **Why it matters:** Starting a move (and every draft change while moving) evaluates ~30 empty slots × (N=1,500-element list copy + O(N) `SharesResources` scan + scoped validation) ≈ 45K+ element copies and ~30 validations per drag start. Millisecond-scale individually, but it runs during interactive drag UX and allocates tens of MB/min under heavy use.
- **Fix:** `MoveValidationScope` already needs only a filtered subset — filter first (`Where(SharesResources)`) and skip the full `ToList()` of all activities; precompute the occupied-cell map once per `RefreshMoveTargets` instead of `GridCells.Any` per cell.

#### [P2] Validator secondary rules re-scan activity lists per day/track/teacher with allocations
- **Where:** `dotnet/src/Pencil2.Application/Timetable/TimetableValidator.cs:485-532` (`ValidateDailyWorkload`), `:534-622` (`ValidateInternalGaps`), `:624-679` (`ValidateDuplicateSubjects`)
- **Evidence:**
  ```csharp
  foreach (StudentGroupReference track in studentTracks) { ... foreach (TimetableActivity act in dayActivities) { if (act.StudentGroups.Any(g => g.Overlaps(track))) ...
  ```
- **Why it matters:** Each rule re-groups activities per day (`.Where(day).ToList()` per day per rule), then per track/teacher re-scans the day's activities: O(D × tracks × A_day) ≈ 6 days × ~60 tracks × ~250 = ~90K overlaps + list allocations, **×2 documents × every validation**. Adds measurably to finding 1's cost and GC pressure.
- **Fix:** Group activities once by `(day, period)` and index activities by track/teacher into dictionaries at the start of `ExecuteValidationRules`; reuse the grouping across rules 4–6.

#### [P2] Empty-slot refresh pass runs O(48×48) lookups and rewrites AutomationProperties names on every UI event
- **Where:** `dotnet/src/Pencil2.App/Timetable/Views/WeeklyTimetableGrid.xaml.cs:289-314` (`RefreshEmptySlotStates`), `:316-320` (`ResolveEmptySlot` → `GetCell`), `dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs:223-230` (`GetCell` = `GridCells.FirstOrDefault` linear scan); refresh is wired at `:107-108, 256-271, 344`
- **Evidence:**
  ```csharp
  foreach (var slot in MasterGrid.Children.OfType<Border>().Where(border => border.Tag is string)) { var cell = ResolveEmptySlot(slot); ... AutomationProperties.SetName(slot, cell?.AccessibleName ?? ...); ... slot.SetResourceReference(BackgroundProperty, background); ...
  ```
- **Why it matters:** 48 slots × linear `GetCell` (48 cells) = ~2,300 comparisons plus 48 `SetName` + resource-reference updates **per call**, and the call fires on every keyboard-focus change, every non-skipped `TeacherTab` PropertyChanged, and during drags. With a screen reader or UIA client attached, 48 name-changed events per slot crossing add real latency.
- **Fix:** Keep a `Dictionary<(day, period, slotKey), (Border slot, TimetableGridCellViewModel cell)>` built once; skip `SetName` when the computed string is unchanged; suppress refreshes while properties in the skip list change (already partially done).

#### [P2] Teacher tab grid recomputes clash/notice lists per occupied cell from the full violation list
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs:324-357` (`RefreshGrid`)
- **Evidence:**
  ```csharp
  TimetableActivity[] lessons = teacherLessons.Where(a => string.Equals(a.Span.Day, cell.Day, ...) && a.Span.ContainsSlot(cell.Period, cell.SlotKey)).ToArray();
  var clashes = _workspace.ValidationResult.Violations.Where(v => (v.Kind == ...TeacherOverlap || ...) && lessons.Any(a => a.Id == v.ActivityId || ...)).Select(v => v.Message).ToList();
  ```
- **Why it matters:** For each of 48 cells: scan all teacher lessons, then (for occupied cells) scan the **entire** violation list twice with `lessons.Any` inside → O(48 × V × lessons). With ~1,500 unresolved-identity violations (imported FET with unmatched teachers, V is realistically 100–1,500), that's ~150K–2M comparisons per refresh — which runs on every draft change and selection change.
- **Fix:** Pre-bucket violations by `ActivityId` (HashSet of violations per activity) once per `ValidationResult`; look up the 1–2 lessons' buckets instead of scanning V per cell.

#### [P3] Totals properties each perform a full O(N) scan per binding read
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs:173-174`
- **Evidence:** `public int TotalLessonsCount => _selectedTeacher is null ? 0 : _workspace.GetTeacherLessons(SelectedTeacherKey).Count;` and `TotalHoursCount => ...GetTeacherLessons(...).Sum(...)` — two separate scans + list allocations, re-evaluated on every `OnPropertyChanged` from `RefreshGrid`.
- **Why it matters:** `GetTeacherLessons` filters all ~1,500 activities with 4 string comparisons each; bindings read both properties on every refresh → ~12K string comparisons of avoidable work per refresh. Minor but free to fix.
- **Fix:** Compute both in `RefreshGrid` into fields and raise change notifications for stored values.

#### [P3] Issue-report relevance check does linear activity lookups per issue
- **Where:** `dotnet/src/Pencil2.App/Timetable/TimetableIssuePresentation.cs:360, 395, 427` (`doc.Activities.FirstOrDefault(a => a.Id == item.ActivityId)`), called from `Build` (`:114`) on every `RefreshIssues`
- **Evidence:** `var act = doc.Activities.FirstOrDefault(a => a.Id == item.ActivityId);` ×2 per issue item × 3 tab branches.
- **Why it matters:** O(issues × N) ≈ 200 × 1,500 = 300K comparisons per draft change; sub-millisecond alone but it sits in the same refresh cascade as findings 1–3.
- **Fix:** Build `Dictionary<string, TimetableActivity> byId` once per `Build` call.

#### [P3] Full student-table loads (tracked entities) for single-section views and dashboard aggregates
- **Where:** `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentRepository.cs:49-58` (`ListByYearAsync` — no `AsNoTracking`, only 1 `AsNoTracking` in the whole 45 KB repository); callers: `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:24`, `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:758`, `dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs:290`
- **Evidence:** `return await context.Students.Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode).OrderBy(...).ToListAsync(ct)` — entities tracked by the lease context.
- **Why it matters:** 800–2,000 students materialized **with change tracking** to compute a handful of aggregates or filter one section. Tens of ms plus GC churn per navigation; scales linearly as the school grows. (The students *list* page is fine: paged to 25 rows and loaded via `Task.Run`.)
- **Fix:** Add `.AsNoTracking()` to read-only paths; project to aggregates in SQL for the dashboard (COUNT/GROUP BY over the existing `SchoolYear, CycleCode` index, snapshot line 82).

### Metrics (Performance)

- **Sync-over-async (`.Result` / `.Wait()` / `GetAwaiter().GetResult()`):** Pencil2.App 7 (4 in `DailyAbsencesViewModel.cs:427/482/539` — guarded by `confirmTask.IsCompleted`, so no deadlock; 3 in `App.xaml.cs:303/315/350` — shutdown path only); Pencil2.Infrastructure 4 (correction-plan verify wrappers `GradeTeacherCorrectionPlan.cs:606-607`, `StudentMovementCorrectionPlan.cs:865`, `StudentFileCorrectionPlan.cs:818` — DB-touching, run inside correction commits); Pencil2.Application / Domain / UI: 0.
- **AsNoTracking:** 301 occurrences across Infrastructure vs 431 async query terminals (`ToListAsync`/`FirstOrDefaultAsync`/`CountAsync`/…) — strong read-path coverage; the notable gap is `EfStudentRepository` (1 usage in ~900 lines).
- **Virtualization:** default `DataGrid` style sets `ScrollViewer.CanContentScroll="True"` (`Pencil2.UI/Themes/Controls.Data.xaml:369`) — all DataGrids virtualize; students grid is additionally paged (25/page). Explicitly disabled: 4 spots in `ImportCenterView.xaml:740, 793, 903, 994` (ComboBoxes/section-mapping ItemsControl with bounded option lists). The weekly timetable grid is a fixed 6×10 `Grid` (48 slot `Border`s + ~40 lesson cards) — virtualization is not applicable by design.
- **ObservableCollection churn:** 7 Clear+re-Add collection rebuilds (`TeacherSubjectOptions`, `TeacherOptions` ×2 paths, `StudentLevelOptions`, `ClassOptions`, `RoomOptions`, plus `AvailableTeachers`/`AvailableSubjectsFilter` in the teacher tab) execute on **every** DraftChanged via `PopulateAllCatalogs`.
- **Worst complexity found:** `TimetableValidator.ExecuteValidationRules` — O(N²) pairwise + O(N×4×M) cross-cycle scans, executed on 2 documents per `Validate` call; worst caller: `TimetableRedistributionBatchBuilder.BuildBatch` (up to 2 `Validate` calls per dropdown selection change, `TimetableRedistributionViewModel.OnRowSelectionChanged`).

---

## Priority Roadmap

If you fix only five things:

1. **Timetable validation incrementalization** (`TimetableValidator` + `TimetableWorkspace`) — cache baseline violations per revision, bucket activities per (day, period), key the other-cycle occupancy by slot. Removes the 50–200 ms freeze from every move/undo/redo and the per-click jank in the redistribution screen (P0 + two P1s share this root cause).
2. **Localize the Timetable feature before committing the working tree** — route the ~150 hardcoded Arabic strings (status messages, banner text, `AccessibleName`, badges, tooltips) through `ILocalizer`/resx as every other feature does; tests already assert on the literals, so do it while the surface is fresh.
3. **Extract the correction machinery** — one generic `CorrectionPlanBase<TEntity>` in Infrastructure plus a shared `CorrectionWorkflow`/`CorrectionEligibility` for the VMs deletes roughly 3,000–4,000 duplicated lines, shrinks `Pencil2DbContext`'s 8 plan collections to 1, and turns the 16 scattered closed-year predicates into one tested policy.
4. **Split `ImportCenterViewModel`** per import kind and make its dependencies required — also fixes the `ValidateOnBuild` hole (optional `= null` params resolving to runtime nulls).
5. **Purge the dead cluster** — delete `StaffService.cs` (+ its 2 test files), `FetXmlParser.cs`, `AttadbirImportService.cs`, and the unconsumed `IPrintService`/`IShortcutService`/`IFilterManager` half of `AppServices.cs`; move the 6.2k-line test-only `ElectronDbImporter`/`SqliteImportTarget` into `dotnet/tools/`. Net effect: ~7k fewer lines compiled into the shipping app, and the test suite stops certifying unreachable behavior.

**Secondary:** close the Domain test gap (start with `Absences`, `Lookups`, `Teachers`); cache the grades table in `TeacherPerformanceService`; in-place row updates for `AbsencesViewModel`; push date predicates into the weekly absence query; split the 397/314-line import validators into stage helpers; consolidate the 7 FlowDocument print services behind one `FlowDocumentListPrinter`.
