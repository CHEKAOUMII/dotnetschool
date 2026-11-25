# StudentProfile

## Overview

Comprehensive 360-degree student profile module integrating academic history, dropout risk evaluation, health/social/economic/followup/guidance tabs, historical tab corrections, certificate issuance tracking/freezing, and profile document printing (`Pencil2.App.StudentProfile`).

## Interface

- `[StudentProfileViewModel.cs:StudentProfileRequest]` — `public sealed record StudentProfileRequest(string StudentCode)`.
- `[StudentProfileViewModel.cs:ProfileScaleOption]` — `public sealed record ProfileScaleOption(int Value, string Label)`.
- `[StudentProfileViewModel.cs:StudentProfileViewModel]` — `public sealed partial class StudentProfileViewModel : PageViewModel, IDirtyAware, IPageActivation, INavigationTarget` managing student picker (`ChangeStudentCommand`, `CanChangeStudent`), active tabs (`Economic`, `Social`, `Health`, `Followup`, `Guidance`, `RiskTab`), per-tab and aggregate dirty state (`IsGuidanceDirty`, `IsSocioEconomicDirty`, `IsHealthDirty`, `IsFollowupDirty`), risk/BM recomputation, issuance history, and printing.
- `[StudentProfileViewModel.Correction.cs:StudentProfileViewModel]` — Partial class extension exposing `CorrectionTabOption`, `AvailableCorrectionTabs`, `SelectedCorrectionTabKey`, `CorrectionEditor`, `HasCorrectionEditor`, `BeginHistoricalCorrectionCommand`, and `CanCorrectHistoricalTab`.
- `[StudentProfileIssuanceHistoryViewModel.cs:StudentProfileIssuanceHistoryViewModel]` — `public sealed partial class StudentProfileIssuanceHistoryViewModel : PageViewModel` displaying historical issuance log entries (`Records`), `SelectedRecord`, SHA-256 verified `SelectedSnapshot`, `IsSnapshotVerified`, `StoredSubjectAverages`, and `FormatStatusLabel`.
- `[ProfileTabCorrectionEditorViewModel.cs:ProfileTabCorrectionEditorViewModel]` — `public sealed class ProfileTabCorrectionEditorViewModel : PageViewModel` editing historical profile tabs (`ProposedTab`, `DescribeChanges()`, `ConfirmCommand`, `CancelCommand`) under active correction sessions.
- `[IProfilePrinterAdapter.cs:PrintDialogResult]` — `public sealed record PrintDialogResult(...)`.
- `[IProfilePrinterAdapter.cs:IProfilePrinterAdapter]` — `public interface IProfilePrinterAdapter` exposing `ShowPrintDialog()` and `PrintDocument(...)`; implemented by `WpfProfilePrinterAdapter`.
- `[IssuanceFreeze.cs:FrozenPrintContent]` / `FrozenRisk` — Immutable frozen snapshot records for print preview and issuance verification.
- `[IssuanceFreeze.cs:IssuanceFreeze]` — `public static class IssuanceFreeze` exposing `Capture(StudentProfilePrintRequest)` and `CaptureFrame(...)`.
- `[ProfilePrintPreview.cs:ProfilePrintPreviewViewer]` / `ProfilePrintPreviewController` — Internal WPF preview viewer/controller intercepting `OnPrintCommand` and coordinating print submission/seal toggling/history inspection.
- `[StudentProfilePrintCoordinator.cs:ProfilePrintContext]` / `ProfilePrintPreviewFrame` / `ProfilePrintSubmissionResult` — Context/frame/result records for print submission validation.
- `[StudentProfilePrintCoordinator.cs:IStudentProfilePrintCoordinator]` / `StudentProfilePrintCoordinator` — Coordinates authorized `Prepared` -> `Submitted`/`Cancelled`/`Failed` issuance lifecycle around `IProfilePrinterAdapter`.
- `[StudentProfilePrintService.cs:StudentProfilePrintRequest]` / `IStudentProfilePrintService` / `StudentProfilePrintService` — Prepares A4 RTL `FlowDocument` dossiers from `FrozenPrintContent`, displays `ProfilePrintPreviewController`, and exposes `ApplyIssuanceKeyToDocument`.
- Tabs: [Tabs](./Tabs/README.md) — Domain-specific tab view-models for economic, followup, guidance, health, risk, and social factors.
- Views: [Views](./Views/README.md) — WPF user controls, value converters, and issuance history dialogs.

## Invariants

- `[StudentProfileViewModel.cs:StudentProfileViewModel.SaveTabAsync]` — Blocks saving when `_invalidTabs.Count > 0`, `!CanWriteProfile`, or `tabKey` is blank; passes `ExpectedUpdatedAt` for optimistic concurrency; `[StudentProfileViewModel.cs:StudentProfileViewModel.SaveAllTabsAsync]` also blocks on `HasValidationErrors` or context drift and clears `HasUnsavedChanges` only when all tabs persist without context/JSON drift.
- `[StudentProfileViewModel.cs:StudentProfileViewModel.LoadAsync]` — Reads the profile and tab data on a worker thread. The production database scope shares one open connection for those sequential reads. The view model applies the loaded state only if the student, school year, cycle, and reference date still match, and isolates invalid tab JSON into `_invalidTabs`.
- `[StudentProfileViewModel.Correction.cs:StudentProfileViewModel.CanCorrectHistoricalTab]` — Checks `CorrectionEligibility.CanCorrectHistoricalYear`, actor cycle, and `_correctionSession.CorrectionStamp.SelectedYear`; `[StudentProfileViewModel.Correction.cs:StudentProfileViewModel.IsCorrectionCurrent]` verifies generation, student/year/cycle/actor/stamp consistency across confirmation.
- `[StudentProfileIssuanceHistoryViewModel.cs:OnSelectedRecordChanged]` — Verifies non-blank `GradingSnapshotJson` against `GradingSnapshotHash` via SHA-256 and header consistency before setting `IsSnapshotVerified`.
- `[ProfileTabCorrectionEditorViewModel.cs:CreateTabViewModel]` — Restricts `TabKey` to `"economic"`, `"social"`, `"health"`, `"followup"`, or `"guidance"`.
- `[IssuanceFreeze.cs:IssuanceFreeze.Capture]` — Deep-copies subject averages, absence months, risk, tabs, and hidden tabs before any `await`.
- `[ProfilePrintPreview.cs:ProfilePrintPreviewViewer.OnPrintCommand]` — Never calls `base.OnPrintCommand()`, routing all print commands through `PrintRequested`; `[ProfilePrintPreview.cs:ProfilePrintPreviewController]` allows at most one successful print submission per preview via `ProfilePreviewSubmissionGate` and `_submitted`.
- `[StudentProfilePrintCoordinator.cs:ExecutePrintSubmissionAsync]` — Validates `ProfilePrintPreviewFrame` (`ValidateAcademicContent`, `MatchesCurrent`, `ReferenceEquals(document.Tag, frame.Frozen)`), persists `Prepared` issuance before `ShowPrintDialog()`, revalidates before applying `IssuanceKey`, and marks `Submitted` only after `PrintDocument` succeeds.
- `[StudentProfilePrintService.cs:StudentProfilePrintService.BuildDocumentFromFrozen]` — Renders A4 RTL `FlowDocument` (`793.7 x 1122.5`), binds `document.Tag = frozen`, and excludes tabs in `frozen.HiddenTabs`.

## Side Effects

- `[StudentProfileViewModel.cs:StudentProfileViewModel]` — Runs a 150ms `DispatcherTimer` for risk recomputation, loads/saves tab JSON and risk snapshots via `ProfileTabService`, opens modal `StudentProfileIssuanceHistoryDialog`, and calls `IStudentProfilePrintService.PreviewAsync`; `[StudentProfileViewModel.Correction.cs:ConfirmHistoricalTabCorrectionAsync]` prepares/executes `CorrectionExecution` and calls `_tabs.CorrectHistoricalTabAsync`.
- `[StudentProfileIssuanceHistoryViewModel.cs:LoadAsync]` — Queries `ICalculationIssuanceStore.AuthorizedListByStudentAsync` and raises `CloseRequested` on `CloseCommand`.
- `[StudentProfilePrintCoordinator.cs:ExecutePrintSubmissionAsync]` — Mutates issuance rows in `ICalculationIssuanceStore`, updates `document` via `ApplyIssuanceKeyToDocument`, opens OS `PrintDialog`, and spools `FlowDocument` to Windows printer.
- `[StudentProfilePrintService.cs:StudentProfilePrintService]` — Reads `ISchoolIdentityStore` branding, opens modal `ProfilePrintPreviewController` window, and updates approval footers in place.
- `[IProfilePrinterAdapter.cs:WpfProfilePrinterAdapter.PrintDocument]` — Retains the accepted native dialog so submission uses the selected printer queue and ticket. Temporarily changes `FlowDocument` `PageWidth`/`PageHeight` (restored in `finally`) and calls `PrintDialog.PrintDocument` on that same dialog.
- `[StudentProfilePrintCoordinator.cs:ExecutePrintSubmissionAsync]` — Honors preview cancellation before the spooler handoff. After successful handoff, status recording uses `CancellationToken.None`; a genuine database failure still returns `PostSubmitDbFailure`. Submitted records describe spooler acceptance, not confirmed physical printing.

## Subdirectories & Boundaries

- Tabs: [Tabs](./Tabs/README.md) — Domain-specific tab view-models for economic, followup, guidance, health, risk, and social factors.
- Views: [Views](./Views/README.md) — WPF user controls, value converters, and issuance history dialogs.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
