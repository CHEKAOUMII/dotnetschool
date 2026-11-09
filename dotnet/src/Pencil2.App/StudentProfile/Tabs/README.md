# StudentProfile.Tabs

## Overview

Provides tab-specific view-models for the comprehensive student profile, covering economic status, followup actions, educational guidance, health indicators, social factors, and multidimensional dropout risk evaluation (`Pencil2.App.StudentProfile.Tabs`).

## Interface

- `[ProfileTabViewModel.cs:OptionToggle]` — `public sealed class OptionToggle(ProfileFieldOption option) : ObservableObject` exposing `Option` and `bool IsSelected`.
- `[ProfileTabViewModel.cs:ProfileTabViewModel]` — `public abstract partial class ProfileTabViewModel : ObservableObject` exposing `RadioGroups`, `RadioSelectionLabels`, `ClearRadioGroupCommand`, `Load(string json)`, `ToJson()`, `SelectedValues(string key)`, and `event EventHandler? Changed`.
- `[EconomicTabViewModel.cs:EconomicTabViewModel]` — `public sealed class EconomicTabViewModel : ProfileTabViewModel` with fields for economic status, income source, transport, family size, schooling children, distance in km, support programs, and unmet needs.
- `[FollowupTabViewModel.cs:FollowupTabViewModel]` — `public sealed class FollowupTabViewModel : ProfileTabViewModel` with fields for guardian contacts, interview notes, action plans, calls count, meetings count, contact dates, and actions taken.
- `[GuidanceTabViewModel.cs:GuidanceTabViewModel]` — `public sealed class GuidanceTabViewModel : ProfileTabViewModel` exposing `FillFromGrades(IReadOnlyDictionary<string, double>, string?, bool)` and `UpdateAnalysis(string? cycle)`.
- `[HealthTabViewModel.cs:HealthTabViewModel]` — `public sealed class HealthTabViewModel : ProfileTabViewModel` with fields for physical health, chronic conditions, psychological support/referral, mood, motivation, learning disorders, and substances.
- `[RiskTabViewModel.cs:RiskAxisRow]` — `public sealed record RiskAxisRow(string Key, string Label, double Score, double Weight, RiskLevel? Level, string Detail)`.
- `[RiskTabViewModel.cs:RiskFlag]` — `public sealed record RiskFlag(string Key, string Label)`.
- `[RiskTabViewModel.cs:RiskTabViewModel]` — `public sealed class RiskTabViewModel : ObservableObject` exposing `Score`, `Level`, `LevelLabel`, `Recommendation`, `TriggeringAxis`, `Preliminary`, `Axes`, `Flags`, and `Update(RiskInputs, RiskAssessment, bool)`.
- `[SocialTabViewModel.cs:SocialTabViewModel]` — `public sealed class SocialTabViewModel : ProfileTabViewModel` with fields for family status, parents education, housing, study place, peer/teacher relationships, and social risks.

## Invariants

- `[ProfileTabViewModel.cs:ProfileTabViewModel.Load]` — Deserializes JSON payload into field values and synchronizes selection states of associated `OptionToggle` collections.
- `[ProfileTabViewModel.cs:ClearRadioGroupCommand]` — Accepts a radio-group key, persists a null answer, clears its selections, and raises `Changed` once. Invalid keys and already-null answers are no-ops. Missing answers and unrecognized stored values have distinct display labels.
- `[HealthTabViewModel.cs:HealthSummary/PsychSummary]` — Summarizes recorded answers and missing fields. Empty multiselect lists do not imply a confirmed negative; notes are acknowledged without copying their contents into the summary.
- `[GuidanceTabViewModel.cs:GuidanceTabViewModel.FillFromGrades]` — Resolves subject averages into literary and scientific tracks, preserving existing manual overrides unless `overwrite` is true.
- `[RiskTabViewModel.cs:RiskTabViewModel.Update]` — Populates `Axes` and `Flags` collections from `RiskAssessment`, updating composite risk score and category labels.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
