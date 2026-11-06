# Sol validation of academic-guard fixture repairs

Date: 2026-11-06. Parent read/cancelled the completed Gemini28 task and reviewed all six affected Application test diffs against checkpoints/gemini-high-resume-20261105. Child source/test return and three original production constructors were preserved in checkpoints/28-gemini-return-20261105 before parent repairs.

The canonical-year and controlled-clock fixture corrections preserve original authorization, date, ownership, monthly-import and undo assertions. CorrespondenceService has no clock constructor argument, so a real clock-bound AcademicWriteGuard in its fixtures is appropriate. No permissive replacement guard or assertion weakening was introduced.

## Proven constructor consistency fixes

StaffAttendanceService, CompensationService and GradeImportUndoService accepted/stored a clock but created their fallback AcademicWriteGuard without it. Parent merged the proposed three one-line fixes, forwarding the same _clock. Supplied production guards remain unchanged. Parent then removed the newly added explicit guards in these test factories so the default constructor path is exercised, rather than hiding the defect with test-only wiring.

The returned staff fixtures changed Today to2025 but left attendance dates in October2026, outside their2025/2026 data year and later than their clock. Parent moved the intended ordinary-write dates to the corresponding October2025 weekdays (Monday6, Tuesday7, Wednesday8, Thursday9, Sunday12); Today remains October14. Expectations still assert the same weekday/period behavior. Both staff clocks explicitly use UTC for stable Today semantics.

Parent merged the additive optional AcademicWriteIntent.ProfileTabKey field from the proposed26 patch to unblock normal Application compilation. This is target plumbing only: profile historical authorization/backstop/final-effect/DI hooks were not activated by that field. No source substitutions or stale artifacts were used.

## Actual normal Release gates

Both commands compiled normally with no restore, one MSBuild node and warnings as errors:

    dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~Absence' --logger 'trx;LogFileName=28-absence-reviewed.trx' --results-directory .scratch/academic-policy/validation/test-results -v:q

Result: **78 passed,0 failed,0 skipped**, replacing the recorded63pass/15fail baseline. Evidence: test-results/28-absence-reviewed.trx.

    dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~AbsenceValidationTests|FullyQualifiedName~AbsenceServiceAuthorizationTests|FullyQualifiedName~AbsencesCommitterTests|FullyQualifiedName~GradeImportUndoServiceTests|FullyQualifiedName~StaffAttendanceServiceTests|FullyQualifiedName~CompensationServiceTests' --logger 'trx;LogFileName=28-adjacent-reviewed.trx' --results-directory .scratch/academic-policy/validation/test-results -v:q

Result: **64 passed,0 failed,0 skipped**. Evidence: test-results/28-adjacent-reviewed.trx. The two filters overlap; their counts are not a unique-test total.

These bounded28 checks pass. They do not establish a clean whole-solution build or acceptance of pending23/26/27 historical adapters. Parent still owns shared-hook integration and package/UI/Infrastructure gates. No schema/dependencies/live DB/git publication changes were made.
