# 06 Guidance analysis port

Status: resolved
Blocked by: 03, 04
Spec: ../spec.md §2, §4 (D-SP7)

## What

Add `Pencil2.Application/Profile/GuidanceAnalysis.cs`, a pure port of:

- `buildGuidanceSubjectAverages`, `pickSubjectAverage` and
  `_guideNormalizeName` (lines 2155–2220), which map the student's subject
  averages to the 8 guidance subjects (ar, fr, en, philo, hg, math, pc, svt).
- `mapBranchToGuideStream` (line 2221), which suggests the stream from the
  class.
- `updateGuidanceAnalysis` (lines 2386–2600): literary and science averages,
  the alignment score 0–100, the tone (good / ok / warn / danger / neutral),
  and the title and body text.
- `isQualifiantStage` / `applyGuidanceStreamStageGate` (lines 127–200): when the
  cycle selected in the shell header (D-SP8) is not qualifiant, return the notice "التوجيه حسب الشعب خاص بالسلك
  التأهيلي" and no score.

`GuidanceTabViewModel` auto-fills empty fields from grades on load
(`linked_from_grades`, `source_subjects`). "تحديث من النتائج" refills them.
Manual edits are kept until the user refreshes.

`GuidanceAnalysis` returns a result that ticket 05 feeds into risk axis F:
`Applicable`, `AlignmentScore` (0–100), `Stream`, and the tone. It uses the
current year's annual subject averages (both semesters).

## Acceptance

- Table-driven tests copied from the JS behavior: each stream with
  strong-literary, strong-science and balanced profiles; missing averages;
  the collegial-cycle notice.
- Saved guidance JSON includes `lit_avg`, `sci_avg`, `alignment_score`,
  `analysis_title` and `analysis_body`, as legacy did.

## Comments


## Answer

- Added `Pencil2.Application/Profile/GuidanceAnalysis.cs`; updated `Pencil2.App/StudentProfile/Tabs/GuidanceTabViewModel.cs` and `StudentProfileViewModel.cs` to link current-year subject averages, preserve manual edits, refresh from results, and save the analysis fields.
- Added `GuidanceAnalysisTests.cs` for the stream families, missing values, cycle gate and subject matching; extended `ProfileTabViewModelTests.cs` and `StudentProfileViewModelTests.cs` for grade linking, manual edits, refresh and saved analysis.
- Release build passed. Full Release suite passed: 53 domain, 1396 application, 604 infrastructure and 729 app tests.
- Visual guidance gauge and refresh-button checks remain for ticket 07.
