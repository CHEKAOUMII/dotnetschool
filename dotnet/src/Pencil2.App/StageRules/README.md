# StageRules

## Overview

Manages academic stage rules, subject coefficients, exam counts, evaluation weightings, label overrides, rule package exports/imports/diffs, missing rule resolution, and historical rule corrections (`Pencil2.App.StageRules`).

## Interface

- `[StageRulesViewModel.cs:StageRulesViewModel]` — `public sealed class StageRulesViewModel : PageViewModel, IDisposable, IPageActivation` managing stage rules display, filter options, coefficient/exam-count/weight/label edits, missing rule gap resolution, and `PackagePanel`.
- `[StageRulesRows.cs:RuleSourceText]` — `public static class RuleSourceText` with `Official`, `Custom`, and `Label(string?)`.
- `[StageRulesRows.cs:ReferenceDataTableText]` — `public static class ReferenceDataTableText` exposing `Label(string?)`.
- `[StageRulesRows.cs:WeightDisplay]` — `public static class WeightDisplay` exposing `Format`, `Percent`, `ToPercent`, and `ToBasisPoints`.
- `[StageRulesRows.cs:RuleRowViewModel]` — `public abstract class RuleRowViewModel` base class for stage rule rows (`CoefficientRowViewModel`, `ExamCountRowViewModel`, `WeightRowViewModel`, `LabelRowViewModel`), alongside `MissingRuleRowViewModel`, `ChangeLogRowViewModel`, `RuleEditKind`, and `RuleEditViewModel : INotifyPropertyChanged`.
- `[HistoricalRuleEditor.cs:HistoricalRuleEditor]` — `public sealed class HistoricalRuleEditor` exposing `IsHistorical(string schoolYear)` and `ApplyAsync(RuleCorrectionChange, CancellationToken)`.
- `[RulePackageFiles.cs:IRulePackageFiles]` — `public interface IRulePackageFiles` exposing `OpenAsync` and `SaveAsync` (`RulePackageFiles` implementation and `RulePackageFileTooLargeException : IOException`).
- `[RulePackagePanelViewModel.cs:PackageRevisionOption]` / `PackageDiffRow` — Public record projections for rule package revisions and diffs.
- `[RulePackagePanelViewModel.cs:RulePackagePanelViewModel]` — `public sealed class RulePackagePanelViewModel : PageViewModel` managing rule package revisions, imports/exports, side-by-side diffs, and publication.
- Views: [Views](./Views/README.md) — WPF user control view displaying stage rule criteria, subject weights, packages, changelog, and passing thresholds.

## Invariants

- `[StageRulesViewModel.cs:StageRulesViewModel]` — Requires `HasContext` (`SchoolYear` and `CycleCode` non-empty) before calling `IReferenceDataService`; `[StageRulesViewModel.cs:ActivateAsync]` loads only when `!IsInitialized && !IsBusy`; the first load reads catalogs and the coefficient section, and each other section loads when it is opened; `[StageRulesViewModel.cs:BeginEditLabel]` disallows label editing on historical years; `[StageRulesViewModel.cs:ExecuteWriteAsync]` validates `CanEdit`, non-whitespace `Reason`, `HasCompleteKey`, and `HasContext` before persisting; the change-log section caps history at 200 entries sorted descending and is not read until that section is opened.
- `[HistoricalRuleEditor.cs:HistoricalRuleEditor]` — Determines historical status via `CorrectionEligibility.IsHistoricalSchoolYear(schoolYear, clock)`; `[HistoricalRuleEditor.cs:ApplyAsync]` orders custom rows before official rows for `OriginalValue` and requires confirmed non-whitespace reason before executing `IRuleCorrectionService.CorrectAsync`.
- `[RulePackageFiles.cs:RulePackageFiles.OpenAsync]` — Uses strict UTF-8 decoding and enforces `RulePackageFormat.MaxInputChars`, throwing `RulePackageFileTooLargeException` if exceeded.
- `[RulePackagePanelViewModel.cs:RulePackagePanelViewModel]` — Computes `IsHistoricalYear` via ordinal comparison against `SchoolYearCalendar.FromTimeProvider(clock)` and gates `CanStage` on `authorizer.CanEditRules` (plus `HasYearReopen` for historical years); `[RulePackagePanelViewModel.cs:CancelReview]` increments a monotonic generation counter so stale async continuations abort; `[RulePackagePanelViewModel.cs:PublishAsync]` routes historical years through `CorrectionExecution`.
- `[StageRulesRows.cs:RuleEditViewModel]` — Rejects `isNew && kind == RuleEditKind.Label` with `ArgumentException` and validates `HasCompleteKey`; `[StageRulesRows.cs:WeightDisplay.ToBasisPoints]` rounds `percent * 100m` using `MidpointRounding.AwayFromZero`.

## Side Effects

- `[StageRulesViewModel.cs:StageRulesViewModel]` — Queries `IReferenceDataService`, populates rule/filter/changelog collections, persists edits/resets via `HistoricalRuleEditor.ApplyAsync` or `IReferenceDataService`, notifies `PackagePanel.SetContextAsync`, and subscribes/unsubscribes `ActiveEdit.PropertyChanged`.
- `[HistoricalRuleEditor.cs:HistoricalRuleEditor.ApplyAsync]` — Prepares/confirms `CorrectionExecution`, prompts via `IMessageService.ConfirmAsync`, and persists audited corrections via `IRuleCorrectionService.CorrectAsync`.
- `[RulePackageFiles.cs:RulePackageFiles]` — Opens `OpenFileDialog`/`SaveFileDialog` and reads/writes UTF-8 JSON rule package files on disk.
- `[RulePackagePanelViewModel.cs:RulePackagePanelViewModel]` — Subscribes to `AppSession.ContextChanged`, queries/previews/exports/publishes packages via `IRulePackageService`, prompts confirmations, and invokes `AfterPublicationAsync`.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view displaying stage rule criteria, subject weights, and passing thresholds.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
