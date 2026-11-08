# 04 — Timetable self-overlap, RTL confirmation and XAML rules

Status: ready-for-agent
Execution: completed and parent-reviewed
Type: task
Worker: W4
Provider: chakaoumi
Findings: C04, C07, TG02
Blocked by: none

## Owned files

- dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs
- dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml
- dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml.cs
- dotnet/src/Pencil2.App/Staff/Views/DailyReportView.xaml
- dotnet/src/Pencil2.UI/Themes/Components.xaml (a shared roster style if needed)
- dotnet/src/Pencil2.UI/Themes/Controls.Data.xaml (alternative existing shared style location, choose one)
- dotnet/tests/Pencil2.App.Tests/Timetable/TimetableTeacherInteractionTests.cs
- dotnet/tests/Pencil2.App.Tests/Timetable/TimetableParentReviewTests.cs (only meaningful behavior if needed)

## Work

Fix PreviewEmptyTarget occupancy so the moving activity's own cells do not block its candidate span. A different activity in the target must still block, including a cell with mixed occupancy. Do not disable workspace validation or permit arbitrary occupied starts. Existing runtime reproduction: Monday H2-H3 to H1-H2, workspace allows but UI rejects.

C07: ensure clear confirmation reads/alines RTL. Reuse the existing shared dialog route if available without expanding the dependency graph; otherwise use explicit MessageBox RTL/right-alignment options and an appropriate owner. Preserve confirmation/cancel behavior; avoid tests that merely re-test WPF flags.

TG02: correct the 19 DailyReportView off-scale spacings, 4 TimetableView off-scale spacings, and the single view-local keyed style. Read XamlDesignRulesTests (scale 0,4,8,12,16,24,32) and existing UI styles/tokens; reuse them. Move the roster style to the appropriate existing shared dictionary with a scoped name if needed; preserve dynamic resource theming, table layout and RTL. Do not edit XamlDesignRulesTests or its allowlist, alter header ContentTemplates based on the rejected R6-F3, or perform a broad UI redesign.

## Acceptance and verification to prepare

One behavior regression must prove self-overlapping two-slot movement succeeds and is undoable as one edit; a distinct scenario must still reject another activity's target occupancy. Reuse existing setup, no redundant framework tests.

The parent runs timetable interaction/print/parent suites plus XamlDesignRulesTests and relevant theme/resource tests. Keep the XAML changes limited enough for source/layout review.

## Comments

### Completion — 2026-11-08

Implemented C04, C07 and TG02. Parent simplified occupancy checking and reviewed self-overlap, other/mixed occupancy rejection and single Undo. XAML rules pass without increased exceptions. RTL dialog options were source-reviewed; no manual GUI sign-off.

Final full-solution validation: 4,652 passed, zero failed, zero skipped. See [implementation report](../implementation-report.md), [parent review](../parent-review.md) and [test evidence](../validation/test-evidence.md). The Status field remains the repository's triage label; Execution records completion.
