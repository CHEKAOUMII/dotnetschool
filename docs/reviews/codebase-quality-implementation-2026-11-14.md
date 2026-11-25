# Codebase quality critique: verification and implementation

Date: 2026-11-14

Follow-up to [the original critique](codebase-quality-critique-2026-11-14.md). The original describes the starting working tree and retains its historical line references and test results. Implementation preserves the pre-existing, uncommitted Dashboard and document-output work.

## Claim review

All seven findings were supported by the starting source. The grading finding required a product decision; the owner selected **the mean of semester averages** for both card and profile.

| Finding | Verified evidence | Implementation |
| --- | --- | --- |
| 1. Missing timetable resources | Both reported keys were absent; canonical inverse-Boolean and secondary-button resources existed. | The [dialog](../../dotnet/src/Pencil2.App/Timetable/Views/TimetableTeacherEditDialog.xaml) uses `Ui.InverseBoolean` and `Ui.Button.Secondary`; source resource validation and dialog smoke coverage were added. |
| 2. Grading-policy disagreement | Card pooled grades across semesters; profile computed semester results first. The supplied example gives 13.6 versus 12.4. | Share [StudentAverages](../../dotnet/src/Pencil2.Application/Grades/StudentAverages.cs) methods `ComputeSemesterFirstAnnualAverage` and `ComputeAnnualSubjectAverages`; both queries now give 12.4. |
| 3. August absence grouping | Domain school year starts in August; profile used September for undated monthly rows. The repository actually persists these rows without `AbsenceDate`. | Use [SchoolYearCalendar.TryToYearMonth](../../dotnet/src/Pencil2.Domain/Calendar/SchoolYearCalendar.cs); August in data school year 2026/2027 groups under 2026-08. |
| 4. Dashboard command policy | Eight direct toolkit command constructions bypassed the guarded factories. | [DashboardViewModel](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs) uses existing `GuardedSyncCommand` overloads, preserving null-parameter behavior. |
| 5. Holiday lookup failure | Both provider methods converted SQLite error 1 into valid-looking business answers. Daily absence validation runs before the write transaction. | [DatabaseHolidayProvider](../../dotnet/src/Pencil2.Infrastructure/Data/DatabaseHolidayProvider.cs) propagates failures; real SQLite tests cover missing/malformed schema and absence-write prevention. |
| 6. Document preparation | Student and teacher print/PDF paths independently selected rows and assembled document metadata; both print services repeated dialog mechanics. | Capture immutable [student](../../dotnet/src/Pencil2.App/Students/StudentListDocumentSnapshot.cs) and [teacher](../../dotnet/src/Pencil2.App/Teachers/TeacherListDocumentSnapshot.cs) snapshots before branding I/O, feed separate renderers, and share printer mechanics. |
| 7. Inline validation contract | Input styles suppressed the default adorner; FormField only considered its explicit Error property. | [FormField](../../dotnet/src/Pencil2.UI/Controls/FormField.cs) bridges child validation into `DisplayError` while preserving explicit `Error` bindings. |

## Additional observations

- The baseline architecture command reproduced **29 tests: 27 passed, 2 failed**, with exactly the reported Dashboard command and style violations. The fixes retain the existing ratchets and allowances.
- The six student sort headers repeated their key in command and glyph bindings. `StudentSortHeader` now uses one `SortKey` for both, while labels, sizing, and accessibility names stay in the student feature.
- The Dashboard font-size literal and seven off-scale spacing values were confirmed. The implementation uses the existing design-system tokens and spacing scale.
- The original adoption counts were independently reproduced: 44 feature-view XAML files, with PageScaffold in 33, StateView in 31, and FormField in 36.
- The original count of 22 production C#/XAML files over 1,000 lines, excluding migrations, was reproduced. File length alone does not justify splitting classes. This work extracts document preparation and repeated header behavior where responsibilities are clear.

## Behavior decisions

Semester results are calculated independently, then their rounded mean is used when both are available. A single available semester supplies the annual result; neither yields null. This applies to annual subject averages as well as the general average. Missing coefficients or subject weights continue to mark the calculation incomplete and block official export. A numeric result from a remaining calculable semester can coexist with incomplete metadata, as in the existing profile policy.

Explicitly dated and year-qualified absence months keep their calendar year. Only undated months derive a year from the data school year. A healthy empty holiday table still means no configured holidays; an unavailable query now aborts validation.

The daily-absence page catches unavailable validation at the UI boundary, records the error through the shared error sink, and sets an inline error that disables saving. This also protects page construction when a query fails. Revalidation clears the state after recovery; the underlying absence service continues to propagate the failure before writing.

FlowDocument and QuestPDF remain separate renderers. Selection, document school year, filter context, timestamp, seal choice, and branding are captured consistently for their feature.

## Validation

Executed from the repository root:

| Check | Result |
| --- | --- |
| Full Domain suite | 254 passed, 0 failed, 0 skipped |
| Full Application suite | 2,071 passed, 0 failed, 0 skipped |
| Full App suite | 1,312 passed, 0 failed, 0 skipped |
| Full Infrastructure suite, first run | 1,145 passed, 1 failed, 0 skipped; the new healthy-save test used separate ambient scopes and locked its own database |
| Infrastructure holiday regressions after fixing the fixture | All 6 passed, including the corrected healthy-save test and missing/malformed schema tests |
| Focused App regressions after review fixes | All 46 passed, including all 31 architecture tests |
| App test-project build, including all production projects | Succeeded with 0 warnings and 0 errors |
| `git diff --check` | Passed |

Full Infrastructure was not repeated after the fixture correction; its affected holiday test class was rerun successfully. The full App run also exposed a pre-existing theme test that hardcoded an obsolete light-surface color. Its assertion now reads the canonical theme dictionaries and still verifies theme switching and dictionary position; no palette was changed.

The running Pencil2 process locked the normal App build output. Verification used a separate artifacts directory without closing that process:

```powershell
dotnet build dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --no-restore --artifacts-path .scratch/quality-critique-2026-11-14/artifacts --verbosity minimal
Copy-Item -Path '.scratch/quality-critique-2026-11-14/artifacts/bin/Pencil2.App.Tests/debug/*' -Destination 'dotnet/tests/Pencil2.App.Tests/bin/Debug/net10.0-windows' -Recurse -Force
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --no-build --no-restore --verbosity minimal
dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj --no-restore --verbosity minimal
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --no-restore --verbosity minimal
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --no-restore --filter FullyQualifiedName~SchoolHolidayValidationTests --verbosity minimal
```

The copy step is needed in this environment because VSTest's host process failed to monitor its parent when launched directly from the scratch artifacts directory. The compiled test output ran successfully from the usual test directory. TRX results are saved under `.scratch/quality-critique-2026-11-14/test-results/`.

WPF tests exercise control binding, inline validation, resource lookup, and dialog loading. No manual interface walkthrough or physical-printer interaction was performed. This is a targeted implementation and verification of the critique, not an exhaustive correctness or security review.
