# Test evidence

## Current solution run

Command, run from D:/Projects/dotnetschool:

```powershell
dotnet test dotnet/Pencil2.sln --no-restore --nologo --verbosity minimal -m:1 --logger trx --results-directory D:/Projects/dotnetschool/.scratch/egm-codebase-review-2026-11-08/test-results
```

Output was captured with Tee-Object in [solution-tests.log](solution-tests.log). The command finished with exit code 1. Counters below were independently read from the four completed TRX files; they are not inferred from reviewer statements or previous run logs.

| Project | Total | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: | ---: |
| Domain | 239 | 239 | 0 | 0 |
| Application | 2,050 | 2,049 | 1 | 0 |
| Infrastructure | 1,133 | 1,133 | 0 | 0 |
| App | 1,213 | 1,212 | 1 | 0 |
| Total | 4,635 | 4,633 | 2 | 0 |

Machine-readable results and error messages: [completed-test-results.json](completed-test-results.json). The original .trx files are in test-results/. All four projects compiled and ran in this Debug test command. No separate Release build, installed-package test, or GUI session is claimed.

## TG01 — Golden fixture byte hash fails on this CRLF checkout

Test: Pencil2.Application.Tests.Golden.GoldenManifestTests.ManifestPinsEveryFixtureBySha256.

The failing fixture is dotnet/fixtures/golden/student-averages.json. A direct byte check found:

- Working-tree SHA-256: 0eeee3be48d59304f5a2322d34f883dfc12679987d310e64a5b00dbcf80c6245.
- Manifest and HEAD SHA-256: d5b9c037f358905b7bdb8e18cd44a08dbf1636b622b6cb73af13621ea915a4fe.
- Replacing CRLF with LF in memory yields exactly the expected HEAD hash.
- git ls-files --eol reports index LF and working-tree CRLF; text/eol attributes are unspecified and no root .gitattributes exists.

This is a checkout/reproducibility failure, not evidence of changed grade calculation outputs. Stabilize line endings for byte-pinned fixtures rather than regenerating expected values merely to silence the check. No fixture, manifest, attribute, or test was changed.

## TG02 — App XAML violates the existing design-rule check

Test: Pencil2.App.Tests.Architecture.XamlDesignRulesTests.AppXamlStaysWithinTheDesignRuleAllowlist.

Reported violations:

- src/Pencil2.App/Staff/Views/DailyReportView.xaml: 19 unapproved Margin/Padding values outside the spacing scales.
- src/Pencil2.App/Timetable/Views/TimetableView.xaml: 4 unapproved Margin/Padding values.
- src/Pencil2.App/Timetable/Views/TimetableView.xaml: 1 unapproved keyed style inside a view.

Use the established spacing tokens/styles and the intended shared style location, or document a legitimate exception under the repository's process. Do not weaken or disable the test to obtain a pass. The failed assertion is at XamlDesignRulesTests.cs:87. No source correction was requested or applied.

## Focused runtime checks

See [runtime-probes.json](runtime-probes.json):

1. A two-slot Monday H2–H3 lesson moved toward H1–H2 is allowed by the workspace but rejected by the teacher-tab preview, with the draft unchanged. This reproduces C04.
2. An explicit WPF ContentPresenter DataTemplate renders its TextBlock for both null and non-null content. This refutes the framework premise of R6-F3; it does not substitute for rendering the full app.

These checks used local assemblies and offscreen objects, without opening a user-facing window. No additional test source was introduced. No rerun or broadened test matrix was performed after the single solution run, because this task did not change implementation code.

