# Ticket 14: Rule-Package UI and Settings Integration

## Delivery Summary

Integrated the registered `IRulePackageService` into the real StageRules settings workflow in WPF (`Pencil2.App`):
- **Bounded Local JSON Read**: Integrated `IRulePackageFiles` with `RulePackageFiles` enforcing `RulePackageFormat.MaxInputChars` (1,000,000 chars) via chunked streaming and UTF-8 validation; raises `RulePackageFileTooLargeException` caught by UI with localized Arabic error message.
- **Deterministic Old/New Diff & Diagnostics**: Shows section-by-section changes (`Changes` collection) with Arabic section labels (فترة التطبيق، المصدر، التقييم، التقديرات، الملاحظات، المعاملات، عدد الفروض، النسب، خطر الغياب) and key descriptions. Diagnostics are mapped to clean Arabic explanations without exposing raw technical error codes (`PACKAGE_`).
- **Explicit Whole-Cycle Replacement & Empty Row Warnings**: Review summary explicitly warns when coefficient, exam-count, or weight lists are empty (`تنبيه: الفئات التالية فارغة وستُحذف جميع قواعدها في هذا السلك...`). Confirmation dialog detail explicitly warns that publishing replaces the entire cycle rules atomically and empty arrays wipe that rule category.
- **Mandatory Reason & Confirmation**: Requires non-empty reason in confirmation dialog before calling `PublishAsync`.
- **Token / Session Lifecycle Safety**: Cancels process-local preview token on user cancel (`CancelCommand`), revision selection change, session context change (`AppSession.ContextChanged`), parent page disposal (`StageRulesViewModel.Dispose()`), or destination mismatch. Changes during file open, preview generation, export save, or confirmation dialog immediately invalidate the pending request and prevent stale publications.
- **Role & Historical Year Scoping**: Viewers and users in non-current years can browse revision history and export existing packages, but staging, restoring, and publishing commands are disabled (`CanStage = false`) with clear localized limitation notices. Historical package writes remain denied without a dedicated exceptional package correction adapter.
- **Restore via Fresh Successor**: Restoring an earlier exported package operates through the identical review/reason/confirmation workflow, publishing a fresh successor revision without mutating historical revisions.
- **Legacy Policy Handling**: Honest refusal when exporting or restoring legacy revisions lacking policy rows (`LegacyPolicyUnavailable = true`), without fabricating synthetic metadata or historical auto-seeding.
- **Unsupported Absence Risk**: Rejects packages with `absenceRisk` parameters with localized diagnostic explaining analytics runtime is not yet applied.

## Production Wiring and DI

- `Pencil2.App/Services/ReferenceDataComposition.cs`:
  - Registers `IRulePackageService` backed by `EfRulePackageService` with `IDbContextFactory<Pencil2DbContext>`, `ICorrectionSession`, `IAcademicWriteGuard`, and `TimeProvider`.
  - Registers `IRulePackageFiles` backed by `RulePackageFiles`.
  - Registers transient `RulePackagePanelViewModel`.
- `Pencil2.App/StageRules/StageRulesViewModel.cs`:
  - Injects `RulePackagePanelViewModel` and wires `AfterPublicationAsync = RefreshAsync` to refresh rule tabs and change log upon publication.
  - Passes active `SchoolYear` and `CycleCode` on `LoadAsync` to `PackagePanel.SetContextAsync`.
  - Disposes `PackagePanel` on `StageRulesViewModel.Dispose()`.
- `Pencil2.App/StageRules/Views/StageRulesView.xaml`:
  - Added "حزم القواعد" tab with accessible controls (`AutomationProperties.Name`), RTL flow direction, styled DataGrid, localized status text, revision ComboBox, and action buttons.

## Touched Files

- `dotnet/src/Pencil2.Application/StageRules/Packages/IRulePackageService.cs`
- `dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfRulePackageService.cs`
- `dotnet/src/Pencil2.Infrastructure/Data/StageRules/EfRulePackageService.Storage.cs`
- `dotnet/src/Pencil2.App/StageRules/RulePackageFiles.cs`
- `dotnet/src/Pencil2.App/StageRules/RulePackagePanelViewModel.cs`
- `dotnet/src/Pencil2.App/StageRules/StageRulesViewModel.cs`
- `dotnet/src/Pencil2.App/StageRules/Views/StageRulesView.xaml`
- `dotnet/src/Pencil2.App/Services/ReferenceDataComposition.cs`
- `dotnet/tests/Pencil2.App.Tests/StageRules/RulePackageUiTests.cs`
- `.scratch/academic-policy/issues/14-rule-package-ui.md`
- `.scratch/academic-policy/validation/14-agy-package-ui.md`

## Validation Results

Normal Release test runs without test skips, source substitutions, or analyzer suppressions:

1. **Pencil2.App.Tests (RulePackageUiTests)**:
   ```text
   dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --no-restore -m:1 --filter 'FullyQualifiedName~RulePackageUiTests' -v:q
   15 passed, 0 failed, 0 skipped
   ```
   Covers:
   - Full publication and restore workflow creating fresh successor revision while preserving historical revisions and audit log.
   - Confirmation failures and context loss scenarios (user cancel, blank reason, destination year switch during dialog, sign-out during dialog, page disposal during dialog).
   - Invalid and cancelled files (null file, malformed JSON, invalid cycle, absenceRisk rejection without technical codes).
   - Read-only viewer permissions (can export historical/current revisions, cannot stage or restore).
   - Legacy revision export unavailability without invented policy.
   - User explicit cancel command clearing view state and discarding service token.
   - Selecting a different revision cancelling staged review.
   - File size exceeding bound setting clear localized error message.
   - Explicit warnings for empty row categories in summary and confirmation dialog.
   - Historical year disabling staging while retaining export.

2. **Pencil2.App.Tests (All StageRules Tests)**:
   ```text
   dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --no-restore -m:1 --filter 'FullyQualifiedName~StageRules' -v:q
   44 passed, 0 failed, 0 skipped
   ```
   Verifies zero regressions in existing stage-rules UI tests (`HistoricalRuleCorrectionUiTests`, `StageRulesViewModelTests`, `RuleYearActivationTests`).

3. **Pencil2.Application.Tests (Packages)**:
   ```text
   dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~Packages' -v:q
   127 passed, 0 failed, 0 skipped
   ```

4. **Pencil2.Infrastructure.Tests (RulePackagePublicationTests)**:
   ```text
   dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~RulePackagePublicationTests' -v:q
   30 passed, 0 failed, 0 skipped
   ```

## Remaining Gaps and Scope Boundaries

- **Historical Package Correction Adapter**: As specified in the ticket and spec, historical package modifications remain denied without a dedicated exceptional package correction adapter (individual historical rule edits remain supported via `HistoricalRuleEditor` and `RuleCorrectionPlan`).
- **Absence Risk Runtime**: `absenceRisk` parameters are rejected by validation and UI as the analytics runtime consumer is not yet implemented.
- **Durable Document Issuance (Ticket 03)**: Durable official-result calculation records remain tracked separately under Ticket 03; this ticket completes only the UI and package workflow for StageRules.
- Entire Ticket 04 is not claimed as complete until calculation policy runtime (Lane 13) and historical package adapters are finished.

### Parent review follow-up

Parent read the completed14 thread/report and inspected panel lifecycle, actual navigation disposal, service revision listing/preview, XAML/composition, local file boundary and service-backed tests. Two findings were repaired directly: IRulePackageService's successful review now exposes its captured canonical JSON so the UI source summary exactly matches normalized published data; export links its save token to page disposal/session changes and the native save boundary checks cancellation after closing the dialog before writing. New real-service UI regressions verify normalized official-source summary and session/page invalidation during Save. Existing assertions were preserved.

Parent attempted the normal Release App StageRules test rebuild twice; both were blocked by concurrent15 source compilation (first missing TeacherNameKey/nullability in FetMappingCorrectionPlan, then missing CorrectTeacherMappingsWithinUnitOfWorkAsync while its service was being edited). Parent did not modify15's owned files or substitute source. The new review repairs and final14 acceptance need a normal rerun once shared compilation settles. The worker's15/44/127/30 completed-run evidence above is retained as worker evidence, not claimed as parent validation of these subsequent repairs.
