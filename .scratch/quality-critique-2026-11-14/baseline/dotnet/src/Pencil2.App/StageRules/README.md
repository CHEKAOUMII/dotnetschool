# StageRules

## Overview

Manages academic stage rules, subject coefficients, evaluation weightings, passing criteria, rule package exports/imports, and historical rule corrections (`Pencil2.App.StageRules`).

## Interface

- `[StageRulesViewModel.cs:StageRulesViewModel]` — `public sealed class StageRulesViewModel : PageViewModel, IDisposable, IPageActivation` managing stage rules display, coefficient/weight edits, and missing rule gap resolution.
- `[StageRulesRows.cs:RuleRowViewModel]` — `public abstract class RuleRowViewModel` base class for editable stage rule items.
- `[StageRulesRows.cs:CoefficientRowViewModel]` — `public sealed class CoefficientRowViewModel : RuleRowViewModel`.
- `[StageRulesRows.cs:ExamCountRowViewModel]` — `public sealed class ExamCountRowViewModel : RuleRowViewModel`.
- `[StageRulesRows.cs:WeightRowViewModel]` — `public sealed class WeightRowViewModel : RuleRowViewModel`.
- `[StageRulesRows.cs:LabelRowViewModel]` — `public sealed class LabelRowViewModel : RuleRowViewModel`.
- `[StageRulesRows.cs:MissingRuleRowViewModel]` — `public sealed class MissingRuleRowViewModel`.
- `[StageRulesRows.cs:ChangeLogRowViewModel]` — `public sealed class ChangeLogRowViewModel`.
- `[StageRulesRows.cs:RuleEditViewModel]` — `public sealed class RuleEditViewModel : INotifyPropertyChanged`.
- `[HistoricalRuleEditor.cs:HistoricalRuleEditor]` — `public sealed class HistoricalRuleEditor` managing audited corrections to historical school year stage rules.
- `[RulePackageFiles.cs:IRulePackageFiles]` — `public interface IRulePackageFiles` exposing `OpenAsync` and `SaveAsync`.
- `[RulePackageFiles.cs:RulePackageFiles]` — `public sealed class RulePackageFiles : IRulePackageFiles`.
- `[RulePackageFiles.cs:RulePackageFileTooLargeException]` — `public sealed class RulePackageFileTooLargeException : IOException`.
- `[RulePackagePanelViewModel.cs:RulePackagePanelViewModel]` — `public sealed class RulePackagePanelViewModel : PageViewModel` managing rule package revisions and side-by-side diffs.

## Invariants

- `[HistoricalRuleEditor.cs:HistoricalRuleEditor.IsHistorical]` — Determines historical status using `CorrectionEligibility.IsHistoricalSchoolYear(schoolYear, clock)`.
- `[RulePackageFiles.cs:RulePackageFiles.OpenAsync]` — Enforces 1,000,000 character file size limit, throwing `RulePackageFileTooLargeException` if exceeded.
- `[StageRulesViewModel.cs:StageRulesViewModel.LoadAsync]` — Populates subjects and weightings tailored to the selected cycle and school year.

## Side Effects

- `[HistoricalRuleEditor.cs:HistoricalRuleEditor.ApplyAsync]` — Persists audited rule corrections to the database via `IReferenceDataService`.
- `[RulePackageFiles.cs:RulePackageFiles.SaveAsync]` — Writes serialized rule package JSON files to the filesystem via file save dialog.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user control view displaying stage rule criteria, subject weights, and passing thresholds.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
