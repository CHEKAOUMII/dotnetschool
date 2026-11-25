# StudentProfile.Tabs

## Overview

Provides tab-specific view-models for the comprehensive student profile, covering economic status, followup actions, educational guidance, health indicators, social factors, and multidimensional dropout risk evaluation (`Pencil2.App.StudentProfile.Tabs`).

## Interface

- `[ProfileTabViewModel.cs:OptionToggle]` — `public sealed class OptionToggle(ProfileFieldOption option) : ObservableObject` exposing `Option` and `bool IsSelected`.
- `[ProfileTabViewModel.cs:ProfileTabViewModel]` — `public abstract partial class ProfileTabViewModel : ObservableObject` exposing `RadioGroups`, `RadioSelectionLabels`, `ClearRadioGroupCommand`, `Load(string json)`, `ToJson()`, `SelectedValues(string key)`, and `event EventHandler? Changed`.
- `[EconomicTabViewModel.cs:EconomicTabViewModel]` — `public sealed class EconomicTabViewModel : ProfileTabViewModel` with fields for economic status, income source, transport, family size, schooling children, distance in km, support programs, and unmet needs.
- `[FollowupTabViewModel.cs:FollowupTabViewModel]` — `public sealed class FollowupTabViewModel : ProfileTabViewModel` with fields for guardian contacts, interview notes, action plans, calls count, meetings count, contact dates, and actions taken.
- `[GuidanceTabViewModel.cs:GuidanceTabViewModel]` — `public sealed class GuidanceTabViewModel : ProfileTabViewModel` exposing grade/stream/analysis properties, `FillFromGrades(IReadOnlyDictionary<string, double>, string?, bool)`, and `UpdateAnalysis(string? cycle)`.
- `[HealthTabViewModel.cs:HealthTabViewModel]` — `public sealed class HealthTabViewModel : ProfileTabViewModel` with fields for physical health, chronic conditions, psychological support/referral, mood, motivation, confidence, learning disorders, substances, symptoms, `HealthSummary`, and `PsychSummary`.
- `[RiskTabViewModel.cs:RiskAxisRow]` — `public sealed record RiskAxisRow(string Key, string Label, double Score, double Weight, RiskLevel? Level, string Detail)`.
- `[RiskTabViewModel.cs:RiskFlag]` — `public sealed record RiskFlag(string Key, string Label)`.
- `[RiskTabViewModel.cs:RiskTabViewModel]` — `public sealed class RiskTabViewModel : ObservableObject` exposing `Score`, `Level`, `LevelLabel`, `Recommendation`, `TriggeringAxis`, `Preliminary`, `SnapshotError`, `Axes`, `Flags`, `HasFlags`, and `Update(RiskInputs, RiskAssessment, bool)`.
- `[SocialTabViewModel.cs:SocialTabViewModel]` — `public sealed class SocialTabViewModel : ProfileTabViewModel` with fields for family status, parents education, housing, study place, peer/teacher relationships, and social risks.

## Invariants

- `[ProfileTabViewModel.cs:ProfileTabViewModel.Load]` — Validates `json` via `ProfileTabSanitizer.Sanitize(_tab, json, out string sanitized)` (throwing `InvalidDataException` on failure) and synchronizes selection states of associated `OptionToggle` collections.
- `[ProfileTabViewModel.cs:ProfileTabViewModel]` — Radio groups exclude explicit multi-select keys and `"current_stream"` when filtering `ProfileTabs.Allowlist[tab]` against `ProfileFieldOptions.Groups`; `[ProfileTabViewModel.cs:SetValue]` is a no-op when the serialized `JsonElement` matches existing state.
- `[ProfileTabViewModel.cs:ClearRadioGroupCommand]` — Accepts a radio-group key, persists a null answer, clears its selections, and raises `Changed` once. Invalid keys and already-null answers are no-ops. Missing answers and unrecognized stored values have distinct display labels.
- `[ProfileTabViewModel.cs:SetDate]` — Non-empty date strings must match exact `"yyyy-MM-dd"` format (`CultureInfo.InvariantCulture`, `DateTimeStyles.None`), otherwise throwing `ArgumentException`.
- `[ProfileTabViewModel.cs:SetNumber]` — Non-null numeric properties (`FamilySize`, `SchoolingChildren`, `DistanceKm`, `CallsCount`, `MeetingsCount`) must satisfy `number >= 0 && double.IsFinite(number)`, otherwise throwing `ArgumentOutOfRangeException`.
- `[ProfileTabViewModel.cs:SetScale]` — Non-null scale properties (`Mood`, `Motivation`, `Confidence`) must be in range `1..5`, otherwise throwing `ArgumentOutOfRangeException`.
- `[HealthTabViewModel.cs:HealthSummary/PsychSummary]` — Summarizes recorded answers and missing fields. Empty multiselect lists do not imply a confirmed negative; notes are acknowledged without copying their contents into the summary; `[HealthTabViewModel.cs:OnPropertyChanged]` avoids re-raising summaries when only `RadioSelectionLabels` changed.
- `[GuidanceTabViewModel.cs:GuidanceTabViewModel.FillFromGrades]` — Resolves subject averages into literary and scientific tracks, preserving existing manual non-null grade overrides and non-whitespace `CurrentStream` unless `overwrite` is `true`; `[GuidanceTabViewModel.cs:GetGrade]` / `SetGrade` / `SourceId` throw `ArgumentOutOfRangeException` outside `GradeKeys`.
- `[RiskTabViewModel.cs:RiskTabViewModel.Update]` — Populates `Axes` with the 6 fixed axes (`A`..`F`) and `Flags` from `RiskAssessment`, selects `TriggeringAxis` by highest `Level` then highest `Score`, and appends stream-review guidance when `TriggeringAxis` is `"F"` at `RiskLevel.Risk` or higher.

## Side Effects

- `[ProfileTabViewModel.cs:ProfileTabViewModel]` — Subscribes `PropertyChanged` handlers (`SelectionChanged`, `RadioChanged`) to `OptionToggle` items; `[ProfileTabViewModel.cs:Load]`, `[ProfileTabViewModel.cs:SetValue]`, and `[ProfileTabViewModel.cs:ClearRadioGroup]` mutate `_values`, update `OptionToggle.IsSelected`, raise `PropertyChanged`/`Changed`, and refresh `ClearRadioGroupCommand`.
- `[GuidanceTabViewModel.cs:GuidanceTabViewModel]` — Subscribes `ClearEditedSource` to `PropertyChanged`; `[GuidanceTabViewModel.cs:FillFromGrades]` and `[GuidanceTabViewModel.cs:UpdateAnalysis]` mutate grade/average/alignment/analysis properties and emit `PropertyChanged`/`Changed`.
- `[HealthTabViewModel.cs:OnPropertyChanged]` — Re-emits `PropertyChanged` for `HealthSummary` and `PsychSummary` on field updates.
- `[RiskTabViewModel.cs:RiskTabViewModel.Update]` — Mutates score/level/recommendation properties and clears and repopulates `Axes` and `Flags` `ObservableCollection`s.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
