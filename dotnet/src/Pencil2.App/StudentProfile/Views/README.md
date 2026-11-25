# StudentProfile.Views

## Overview

Provides WPF user control views, dialog windows, and value converters for rendering student profiles, risk score badges, guidance arcs, issuance history, and profile correction editors (`Pencil2.App.StudentProfile.Views`).

## Interface

- `[ProfileConverters.cs:GuidanceArcConverter]` — `public sealed class GuidanceArcConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileRiskChipStyleConverter]` — `public sealed class ProfileRiskChipStyleConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileRiskBrushConverter]` — `public sealed class ProfileRiskBrushConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileStatusChipStyleConverter]` — `public sealed class ProfileStatusChipStyleConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfilePassingChipStyleConverter]` — `public sealed class ProfilePassingChipStyleConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileAbsenceSeverityConverter]` — `public sealed class ProfileAbsenceSeverityConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileRiskLevelConverter]` — `public sealed class ProfileRiskLevelConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileStatusLabelConverter]` — `public sealed class ProfileStatusLabelConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileRegistrationLabelConverter]` — `public sealed class ProfileRegistrationLabelConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileCommandAvailableConverter]` — `public sealed class ProfileCommandAvailableConverter : IValueConverter`.
- `[ProfileTabCorrectionEditorView.xaml.cs:ProfileTabCorrectionEditorView]` — `public partial class ProfileTabCorrectionEditorView : UserControl` parameterless constructor; `[ProfileTabCorrectionEditorView.xaml:UserControl.Resources]` maps implicit `DataTemplate`s for `EconomicTabViewModel`, `SocialTabViewModel`, `HealthTabViewModel`, `FollowupTabViewModel`, and `GuidanceTabViewModel`.
- `[StudentProfileIssuanceHistoryDialog.xaml.cs:StudentProfileIssuanceHistoryDialog]` — `public partial class StudentProfileIssuanceHistoryDialog : Window` parameterless constructor.
- `[StudentProfileView.xaml.cs:StudentProfileView]` — `public partial class StudentProfileView : UserControl` parameterless constructor; `[StudentProfileView.xaml:ProfileLayout]`, `[StudentProfileView.xaml:AcademicAverages]`, `[StudentProfileView.xaml:GuidanceArcPath]`, `[StudentProfileView.xaml:CorrectionEditorControl]`.
- `[HealthProfileSectionView.xaml.cs:HealthProfileSectionView]` — `public partial class HealthProfileSectionView : UserControl` parameterless constructor; health and psychological sections inherit the page view-model; summaries remain accessible when editing is disabled.

## Invariants

- `[ProfileConverters.cs:GuidanceArcConverter.Convert]` — Returns `Geometry.Empty` for non-finite or `<= 0` scores, clamps positive scores to `[0, 100]` (`StreamGeometry` arc); `[ProfileConverters.cs:ProfileAbsenceSeverityConverter.Convert]` returns `StatSeverity.Warning` only when `double hours > 10`; `[ProfileConverters.cs:ProfileRiskChipStyleConverter.Convert]` maps `RiskLevel` (`Critical` -> `Ui.Chip.Danger`, `Risk` -> `Ui.Chip.Warning`, other `RiskLevel` -> `Ui.Chip.Success`, fallback -> `Ui.Chip.Neutral`); all `ProfileConverters` implementations throw `NotSupportedException` from `ConvertBack`.
- `[ProfileTabCorrectionEditorView.xaml:ProfileTabCorrectionEditorView]` — Root layout enforces `FlowDirection="RightToLeft"` and isolates radio groups via `ItemsControl.Tag` (`Correction_*`).
- `[StudentProfileIssuanceHistoryDialog.xaml:StudentProfileIssuanceHistoryDialog]` — Root window enforces `FlowDirection="RightToLeft"` and `WindowStartupLocation="CenterOwner"`; `[StudentProfileIssuanceHistoryDialog.xaml:VerifiedEvidencePanel]` stays collapsed until `IsSnapshotVerified` is `true` via `Ui.BoolToVisibility`.
- `[StudentProfileView.xaml:StudentProfileView]` — Root layout enforces `FlowDirection="RightToLeft"` with `LeftToRight` overrides on numeric/code elements; identity precedes correction controls; the save action stays outside the content scroll area; guidance/economic/social/followup inputs gate `IsEnabled` on `CanWriteProfile` (plus `IsQualifiant` for `CurrentStream`), and `TwoWay` text inputs set `ValidatesOnExceptions=True` and `NotifyOnValidationError=True`.
- `[StudentProfileView.xaml.cs:ProfileLayout_SizeChanged]` — Narrow layouts (`< 1100`) put `MainContent` at Row=0 before `SideContent` at Row=1 (`>= 1100` uses 300px `SideColumn` + `1*` `MainColumn`); `[StudentProfileView.xaml.cs:MainContent_SizeChanged]` clamps `AcademicAverages.Columns` to `[1, 3]`; `[StudentProfileView.xaml.cs:OnValidationError]` synchronizes `HasValidationErrors` from `_validationErrors.Count > 0`.
- `[HealthProfileSectionView.xaml:HealthProfileSectionView]` — Both sections initially show summaries (`HealthSection`, `PsychSection` `Expanders` remain interactive while editing inputs bind `IsEnabled="{Binding CanWriteProfile}"`). Opening them reveals grouped fields; `[HealthProfileSectionView.xaml.cs:ReflowBreakpoint]` switches two-column grids at width `< 640`, `[HealthProfileSectionView.xaml.cs:ScaleReflowBreakpoint]` switches `ScalesGrid` at width `< 800`; clearing a scale uses `[HealthProfileSectionView.xaml.cs:ClearScale_Click]` or `Delete`/`Back` in `[HealthProfileSectionView.xaml.cs:OnScaleListBoxKeyDown]` (gated on `CanWriteProfile`) and preserves its binding.

## Side Effects

- `[ProfileTabCorrectionEditorView.xaml.cs:ProfileTabCorrectionEditorView]` — Invokes `InitializeComponent()` and binds `ProposedTab` inputs and `ConfirmCommand`/`CancelCommand`.
- `[StudentProfileIssuanceHistoryDialog.xaml.cs:StudentProfileIssuanceHistoryDialog]` — Invokes `InitializeComponent()`; `[StudentProfileIssuanceHistoryDialog.xaml.cs:OnDataContextChanged]` subscribes `CloseRequested`, runs `_viewModel.LoadCommand.ExecuteAsync(null)`, and `[StudentProfileIssuanceHistoryDialog.xaml.cs:OnCloseRequested]` calls `Window.Close()`.
- `[StudentProfileView.xaml.cs:StudentProfileView]` — Invokes `InitializeComponent()`; `[StudentProfileView.xaml.cs:OnValidationError]` mutates `_validationErrors` and `viewModel.HasValidationErrors`; resize handlers mutate `ProfileLayout` placement and `AcademicAverages.Columns`.
- `[HealthProfileSectionView.xaml.cs:HealthProfileSectionView]` — Invokes `InitializeComponent()`; `[HealthProfileSectionView.xaml.cs:HealthFormContainer_SizeChanged]` reflows grid column/row placement; `[HealthProfileSectionView.xaml.cs:ClearScale_Click]` and `[HealthProfileSectionView.xaml.cs:OnScaleListBoxKeyDown]` reset `Selector.SelectedValueProperty` to `null`.
- `[ProfileConverters.cs:ProfileRiskChipStyleConverter.Convert]` — Queries `Application.Current?.TryFindResource(key)`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
