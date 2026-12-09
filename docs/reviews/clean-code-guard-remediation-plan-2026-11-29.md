# Clean-Code-Guard Remediation Plan

- **Report date**: 2026-11-29 (Rev. 2)
- **Baseline**: Working-tree changes across ~36 modified and ~22 new production C# files plus XAML views in `dotnet/src/`
- **Scope**: `dotnet/src` across all five projects (`Pencil2.Domain`, `Pencil2.Application`, `Pencil2.Infrastructure`, `Pencil2.UI`, `Pencil2.App`)
- **Audit basis**: `clean-code-guard` correctness and clean-code audit (Sections A–E: Naming & Functions, Comments & Formatting, SOLID, DRY/KISS/YAGNI, and 14 AI Failure Modes)
- **Domain vocabulary & ADRs**: Canonical terms follow [GLOSSARY.md](../../GLOSSARY.md) and [domain guidance](../agents/domain.md); import boundaries follow [ADR-0001](../adr/0001-import-boundary-and-raw-row-provenance.md) and [ADR-0002](../adr/0002-import-attempt-lifecycle-and-raw-retention.md).

## Execution Principles

1. **Strict separation of behavior changes and refactors (`clean-code-guard` Rule 23).**
   - **Batches 1–3** fix observable correctness, concurrency, data-loss, memory-leak, and mock-fixture defects. Each batch lands with targeted regression tests proving the defect and verifying the fix.
   - **Batches 4–6** are strictly behavior-preserving structural refactors (SOLID/DIP/OCP/SRP, DRY extraction, KISS decomposition, dead-code removal, and naming/comment cleanup) verified against the full test suite.
2. **Zero-warning builds.** Every batch must build cleanly under `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` (using an alternate `--artifacts-path` if a running `Pencil2` instance locks the default output directory).

## Decision Gates (Defaults Adopted for Execution)

| ID | Area | Decision |
| --- | --- | --- |
| **DG-1** | **Dashboard mock data & static milestones** | **Option A:** Remove the unbacked composite-risk card from [DashboardView.xaml](../../dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml#L740-L799) and delete dead `LastUpdatedText`; compute `SeasonProgressPercent`/`SeasonProgressText` and `BuildMilestones` statuses dynamically from `TimeProvider` against the Aug 1–Jul 31 `session school year` bounds. |
| **DG-2** | **Duplicate WorkCertificate re-issue** | **Option A:** Reject any duplicate `(SchoolYear, Number, Language)` in [EfWorkCertificateRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfWorkCertificateRepository.cs#L40-L57) with a clear `BusinessRuleException` directing the user to preview the existing certificate or issue under a **new number**. |
| **DG-3** | **PPR uniqueness & casing policy** | **Option A:** Introduce shared `PprNormalizer` (trim + `ImportNormalizer.ToLatinDigits` + `.ToUpperInvariant()`, ASCII/alphanumeric policy) across `TeacherService`, `PprTeachersValidator`, and `PprTeachersCommitter`, plus an EF data migration normalizing existing mixed-case `teachers.ppr` rows safely. |
| **DG-4** | **Repo copy & stray artifacts** | **Option A:** Save repo copy at `docs/reviews/clean-code-guard-remediation-plan-2026-11-29.md`; leave `.scratch/` and `output/pdf/` untouched. |

## Batch 1 — Behavior Fixes: Teachers & Historical Corrections

- **Slice 1.1 (`AuditSaveChangesInterceptor` + `TeacherCorrectionEffects`)**: Bind single authoritative pass-1 `StampedAtUtc` from `AuditSaveChangesInterceptor.Capture` onto `AsyncLocal<PassOneAuditScope?>`; allow `Teacher.UpdatedAt` in `TeacherCorrectionEffects.AllowsProperty` only when `IsOwnedPassOneTimestamp(context, property.CurrentValue)` is true. Add stepping-clock within-save regression test + outer-save `UpdatedAt` tampering test.
- **Slice 1.2 (`TeacherService`)**: Validate `fields`/`request.Fields` and `Reason` before trimming/normalizing in `CaptureCorrectionAsync` and `CorrectHistoricalTeacherAsync`; align default `IAcademicWriteGuard` to fail-closed (`() => null`).
- **Slice 1.3 (`PprNormalizer` + importer + migration)**: Align PPR normalization across `TeacherService`, `PprTeachersValidator`, and `PprTeachersCommitter`; add collision-guarded EF migration normalizing existing `teachers.ppr` rows.
- **Slice 1.4 (`TeacherEditorViewModel` + `TeacherService`)**: Return saved `TeacherId`, `UpdatedAt`, and normalized fields from `AddWithResultAsync`/`UpdateWithResultAsync`; update `_editingId`/`_loadedUpdatedAt` on save; subscribe `TeacherEditorViewModel` to `ICorrectionSessionEvents.ContextChanged`.
- **Slice 1.5 (`TeachersViewModel` + `EfTeacherRepository`)**: Add monotonic `_refreshGeneration` + `ct`/current-year publication guard in `RefreshAsync`; observe `ct.ThrowIfCancellationRequested()` in `EfTeacherRepository`; cancel `_editor` on year mismatch in `OpenEditorAsync`.
- **Slice 1.6 (`TeacherWorkspaceViewModel` + `TeacherEditorModal`)**: Normalize Arabic-Indic digits via `ImportNormalizer.ToLatinDigits` in `TryParseDouble`/`TryParseInt`; implement `IDirtyAware.IsDirty` via `HasPendingChanges`; guard `e.Handled` on `Escape` and decouple `_pendingOpener` from `FallbackFocus` in `TeacherEditorModal`.

## Batch 2 — Behavior Fixes: Staff Documents, Minutes & Work Certificates

- **Distinct minutes layout keys with legacy fallback** ([StaffDocumentsService.cs](../../dotnet/src/Pencil2.Application/Staff/StaffDocumentsService.cs)): Save each `StaffMinutesKind` to its own key and fall back to legacy `staffMinutes.entryLayout`/`exitLayout` when missing; validate & authorize before opening `unit.ExecuteAsync`; trim normalized strings.
- **WorkCertificate repository (`EfWorkCertificateRepository.cs`)**: Keep existing `EfUnitOfWork` immediate transaction (no nested `BEGIN IMMEDIATE`), translate `DbUpdateException` (`DbFailure.Duplicate`) into `BusinessRuleException`, reject duplicate `(SchoolYear, Number, Language)` with new-number guidance, guard empty `ids` and `NextNumberAsync` ceiling, and add two-connection SQLite concurrency test.
- **Office export (`StaffOfficeExport.cs`)**: Exhaustive `format` switch, `Path.GetFullPath`, safe staging cleanup preserving original exceptions, `@` text format on identifier columns, merged signature rows before `AdjustToContents`, Word `RightToLeftText` + XML control-char stripping, and automated verification of verbatim identifiers and zero formula cells.
- **Document & ViewModel fixes**: Fix inverted `StaffEmployeeOption.Group` priority (`SpecialtySubject` over `Subject`), unify PDF/Print/Word/Excel certificate & minutes content, fix French/Arabic `Unknown` gender phrasing and BiDi letter heuristic, sort admin staff with `ArabicOrder`, fix `StaffMinutesViewModel` & `WorkCertificatesViewModel` lifecycle/refresh/cancellation bugs.

## Batch 3 — Behavior Fixes: Timetable, Dashboard, Branding, Settings & UI Controls

- **`TimetableRedistributionViewModel`**: Cache `ValidationErrors` once, return `false` from `SaveChangesAsync` when `!CanWrite || Workspace is null`, call `InvalidateGradeReview()` in `CancelChanges()`, wrap `ExportAsync` in `BeginBusy()`, and override `virtual PageViewModel.IsDirty`.
- **Dashboard (`DashboardView.xaml`, `DashboardViewModel.cs`, `StudentDashboardQuery.cs`)**: Remove hardcoded composite-risk card and dead `LastUpdatedText`; compute `SeasonProgressPercent` and `BuildMilestones` statuses dynamically from `TimeProvider`; reuse `StudentGender.IsMale`/`IsFemale`; normalize level keys case-insensitively and resolve `canonical` across group rows; use `OrdinalIgnoreCase` for section counts; expose `NotEnrolled` explicitly on `JourneySummary`; fix cancelled first-load `IsLoaded`.
- **Branding & Settings (`PdfDocumentTheme.cs`, `FlowDocumentBrandingBuilder.cs`, `SchoolIdentityViewModel.cs`)**: Fix `ShowSeal` precedence, trim `docYear`, enforce `DefaultSignatureMaxHeightPx`, guard `FitImage` zero dimensions, make `SchoolIdentityViewModel.SchoolYear` read-only and raise scale `PropertyChanged` on save, exclude `OperationCanceledException` from catches.
- **UI Controls (`PagerControl.cs`, `PageScaffold.cs`, `DetailDrawer.cs`, `ThemeManager.cs`)**: Add `OnPagingChanged` to `PrevCommandProperty`/`NextCommandProperty` and check `Total <= 0`; move `PageScaffold.IsCompact` to `OnRenderSizeChanged`; clear `DetailDrawer._opener` on `Unloaded` and keep logical tree symmetric; persist `ThemeManager.ReducedMotion`, guard bare filenames, validate JSON `ValueKind`, narrow catches, and remove `Shared = this;` mutation.

## Batches 4–6 — Behavior-Preserving Structural Refactors

- **Batch 4 (Staff)**: Move Office export to `Pencil2.Infrastructure.Reporting` behind `IStaffOfficeExporter`, inject save-dialog port into `StaffDocumentOutput`, replace `StaffDocumentContent` nullables with polymorphic `IStaffDocument`, extract `StaffFlowDocumentHelper`, split `StaffDocumentsService` into `WorkCertificateService` and `StaffMinutesService`, move `LanguageLabel` out of Domain, extract `StaffMinutesLayoutEditorViewModel`, and split boolean-flag helpers.
- **Batch 5 (Teachers)**: Split `TeacherService.cs` into focused files, remove silent `ITeacherRepository` defaults, return `Task` from `CorrectHistorical*Async`, centralize `CorrectionEligibility` & EF error translation, remove direct `ITeacherRepository` from `TeacherEditorViewModel`, delete unused commands/dead code, and decompose high-complexity methods.
- **Batch 6 (Timetable, Dashboard, Branding, Settings)**: Split `RunValidationPreview` (CQS), inject `TimeProvider` into `TimetableRedistributionViewModel`, introduce request/options records (and `required init` on `SchoolIdentitySaveCommand`), pre-index timetable data once in `StudentDashboardQuery`, extract `IdentityImageSlotViewModel` and `DocumentBrandingFormatter`, freeze brushes, and clean up naming/comments.
