# 05 Risk and axis wiring with snapshot policy

Status: resolved
Blocked by: 02, 03, 04, 06
Spec: ../spec.md §4 (D-SP3, D-SP4, D-SP5, D-SP7)

## What

1. Risk scope (D-SP5): the inputs come from the current school year only.
   `GeneralAverage` and `SubjectAverages` are the annual values over both
   semesters, from `StudentProfileDto`. Absence hours cover the whole year.
   When semester 2 has no grades yet, use semester 1 alone and set the
   preliminary flag.
2. New axis F "التوجيه" (D-SP7) in the domain and engine:
   - `Risk.cs`: add `RiskGuidanceInputs(bool Applicable, double? AlignmentScore,
     string? Stream)` to `RiskInputs`, `WeightF` to `RiskConfig`, and `F` to
     `RiskLayer2`.
   - `RiskConfig` defaults: A .25, B .25, C .15, D .15, E .10, F .10. These
     are proposed and pending owner confirmation, so keep them in one place.
   - `StudentRiskEngine`: the F score is `100 − AlignmentScore`, clamped to
     0–100, with the level from the composite cut-offs. When F is not
     applicable (the header-selected cycle is not qualifiant, no stream, or missing averages), its
     detail is "غير منطبق" and its weight is shared out over A–E in proportion
     to their weights, so the composite still runs on 0–100.
   - Update `RiskThresholdTests` and any test that builds `RiskLayer2`.
3. `Pencil2.Application/Profile/RiskInputsBuilder.cs`: port of
   `collectRiskInputs` (student-profile.js lines 1516–1559). It builds
   `RiskInputs` from `StudentProfileDto` and the economic, social, health and
   guidance tab VMs. `distance_km` comes from the economic tab. Axis F uses
   the live `GuidanceAnalysis` result from ticket 06 (current stream plus
   the current year's averages), not only the last saved `alignment_score`.
4. Derived flags: port of `bmAutoRiskFromTabs` (lines 1392–1419) as a pure
   function that returns the active flag set (`economic_fragile`,
   `family_issues`, `psych_symptoms`, `health_issues`, plus `excessive_absence`
   and `low_grades` from the layer-1 criteria). Add `guidance_mismatch` when
   axis F is at the خطر level or higher. The flags are read-only (D-SP4).
5. `RiskTabViewModel` holds the composite score, level, Arabic label, the six
   axis rows (score, weight, level, detail), the triggering axis (worst
   wins), the preliminary marker, the flags and the recommendation. Port the
   rendering logic of `renderStudentRiskTab` (lines 1561–1749). The
   recommendation mentions the stream mismatch when F triggers.
6. `StudentProfileViewModel` calls risk and BM recompute after load and on
   every tab `Changed` event (including stream or guidance average edits),
   with a short debounce on the UI thread.
7. Snapshot writes (D-SP3): write once after a "حفظ الكل" in which every tab
   saved. No write on edit or on load. Remove the separate
   SaveRiskSnapshotCommand from the UI. A failed write shows an `InfoBar` in
   the risk tab ("تعذر حفظ مؤشر الخطر") and does not block editing.

## Acceptance

- Tests: inputs built from fixed DTO + tab data equal a hand-checked
  `RiskInputs`; each derived flag rule; the snapshot is written after a fully
  successful save all, and not written on load, on edit, after a partial save
  failure, or in a closed year.
- Engine tests for axis F: a well-matched stream gives a low F score; a
  mismatched stream raises the composite; for a non-qualifiant student F is
  "غير منطبق" and the A–E weights still sum to 1.
- Year-scope tests: grades from an earlier year never change the score; only
  semester 1 graded gives a preliminary result; both semesters give an
  annual result.
- VM test: after `LoadAsync`, `Risk` and `BmScores` are set.

## Comments

- Review follow-up: saving one tab retains the dirty state of other edited
  tabs, and unreadable stored tabs block saves to protect the original data.
  Release build and full suite passed: 53 domain, 1405 application, 604
  infrastructure and 750 app tests.


## Answer

- Updated `Pencil2.Domain/Profile/Risk.cs` and `Pencil2.Application/Profile/StudentRiskEngine.cs`; added `RiskInputsBuilder.cs` and `StudentProfile/Tabs/RiskTabViewModel.cs`; updated the profile view model, tab base, and current risk area in `StudentProfileView.xaml` for live recomputation, derived flags, closed-year state and snapshot errors.
- Added `RiskGuidanceTests.cs` and `ProfileSnapshotPolicyTests.cs`, and updated the historical risk golden test and profile/query tests. Tests cover axis F, proportional weight redistribution, flag rules, year scoping, partial and closed-year saves, concurrent edits, and snapshot failures.
- Proposed defaults remain pending owner confirmation: A .25, B .25, C .15, D .15, E .10, F .10. Production defaults are defined only in `RiskConfig`.
- Release build passed; the full Release suite passed: 53 domain, 1405 application, 604 infrastructure and 736 app tests.
- The complete risk presentation and manual theme checks remain ticket 07.
