# StudentProfile

## Overview

Comprehensive 360-degree student profile module integrating academic history, dropout risk evaluation, health/social factors, certificate issuance tracking, and profile document printing (`Pencil2.App.StudentProfile`).

## Interface

- `[StudentProfileViewModel.cs:StudentProfileViewModel]` — `public sealed partial class StudentProfileViewModel : PageViewModel, IPageActivation, IDirtyAware` managing student selection, active tabs, dirty state, issuance history, and printing.
- `[StudentProfileViewModel.Correction.cs:StudentProfileViewModel]` — Partial class extension managing historical tab correction workflows and tab option selections.
- `[StudentProfileIssuanceHistoryViewModel.cs:StudentProfileIssuanceHistoryViewModel]` — `public sealed partial class StudentProfileIssuanceHistoryViewModel : PageViewModel` displaying historical issuance log entries and snapshots.
- `[ProfileTabCorrectionEditorViewModel.cs:ProfileTabCorrectionEditorViewModel]` — `public sealed class ProfileTabCorrectionEditorViewModel : PageViewModel` editing historical profile tabs under active correction sessions.
- `[ProfilePrintPreview.cs:ProfilePrintPreview]` — `public static class ProfilePrintPreview` constructing print document visual elements.
- `[StudentProfilePrintService.cs:StudentProfilePrintRequest]` — `public sealed record StudentProfilePrintRequest(...)`.
- `[StudentProfilePrintService.cs:IStudentProfilePrintService]` — `public interface IStudentProfilePrintService`.
- `[StudentProfilePrintService.cs:FlowDocumentStudentProfilePrintService]` — `public sealed class FlowDocumentStudentProfilePrintService : IStudentProfilePrintService`.

## Invariants

- `[StudentProfileViewModel.cs:StudentProfileViewModel.ActivateAsync]` — Loads active student demographics, calculates multidimensional risk score, and populates sub-tab data models.
- `[StudentProfileViewModel.cs:StudentProfileViewModel]` — Increments and logs issuance sequence numbers when formal profile documentation is printed.
- `[StudentProfileViewModel.Correction.cs:StudentProfileViewModel]` — Checks `ICorrectionSession.IsEligible` before displaying tab correction editors.

## Side Effects

- `[StudentProfileViewModel.cs:StudentProfileViewModel.SaveAllTabsAsync]` — Persists profile tab JSON through the application service. `DirtyTabSummary` lists pending tabs; partial failure identifies failed tabs and retains retryable edits.
- `[StudentProfilePrintService.cs:FlowDocumentStudentProfilePrintService.PrintAsync]` — Sends generated student dossier document to the Windows print spooler.

## Subdirectories & Boundaries

- Tabs: [Tabs](./Tabs/README.md) — Domain-specific tab view-models for economic, followup, guidance, health, risk, and social factors.
- Views: [Views](./Views/README.md) — WPF user controls, value converters, and issuance history dialogs.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
