# StudentProfile.Views

## Overview

Provides WPF user control views, dialog windows, and value converters for rendering student profiles, risk score badges, guidance arcs, issuance history, and profile correction editors (`Pencil2.App.StudentProfile.Views`).

## Interface

- `[ProfileConverters.cs:GuidanceArcConverter]` — `public sealed class GuidanceArcConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileRiskChipStyleConverter]` — `public sealed class ProfileRiskChipStyleConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileAbsenceSeverityConverter]` — `public sealed class ProfileAbsenceSeverityConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileRiskLevelConverter]` — `public sealed class ProfileRiskLevelConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileStatusLabelConverter]` — `public sealed class ProfileStatusLabelConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileRegistrationLabelConverter]` — `public sealed class ProfileRegistrationLabelConverter : IValueConverter`.
- `[ProfileConverters.cs:ProfileCommandAvailableConverter]` — `public sealed class ProfileCommandAvailableConverter : IValueConverter`.
- `[ProfileTabCorrectionEditorView.xaml.cs:ProfileTabCorrectionEditorView]` — `public partial class ProfileTabCorrectionEditorView : UserControl` parameterless constructor.
- `[StudentProfileIssuanceHistoryDialog.xaml.cs:StudentProfileIssuanceHistoryDialog]` — `public partial class StudentProfileIssuanceHistoryDialog : Window` parameterless constructor.
- `[StudentProfileView.xaml.cs:StudentProfileView]` — `public partial class StudentProfileView : UserControl` parameterless constructor.
- `[HealthProfileSectionView.xaml.cs:HealthProfileSectionView]` — Health and psychological sections inherit the page view-model; summaries remain accessible when editing is disabled.

## Invariants

- `[ProfileConverters.cs:GuidanceArcConverter]` — Requires numeric percentage input to produce geometric arc path data; `ConvertBack` throws `NotSupportedException`.
- `[ProfileTabCorrectionEditorView.xaml:ProfileTabCorrectionEditorView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[StudentProfileIssuanceHistoryDialog.xaml:StudentProfileIssuanceHistoryDialog]` — Root window enforces `FlowDirection="RightToLeft"`.
- `[StudentProfileView.xaml:StudentProfileView]` — Root layout enforces `FlowDirection="RightToLeft"`.
- `[StudentProfileView.xaml:StudentProfileView]` — Identity precedes correction controls. The save action stays outside the content scroll area; narrow layouts put the active tab before secondary details.
- `[HealthProfileSectionView.xaml:HealthProfileSectionView]` — Both sections initially show summaries. Opening them reveals grouped fields; clearing a scale uses an explicit action or Delete/Backspace and preserves its binding.

## Side Effects

- `[ProfileTabCorrectionEditorView.xaml.cs:ProfileTabCorrectionEditorView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentProfileIssuanceHistoryDialog.xaml.cs:StudentProfileIssuanceHistoryDialog]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.
- `[StudentProfileView.xaml.cs:StudentProfileView]` — Invokes `InitializeComponent()` to load and build the XAML visual tree.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
