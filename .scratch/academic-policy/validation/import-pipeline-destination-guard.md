# Parent review: structured refusal at the import destination boundary

2026-11-05. Confirmed inventory19's finding in ImportPipeline: destination preview and staged commit checked only YEAR_CLOSED, allowing NON_CURRENT_SCHOOL_YEAR refusals to reach committers/backstops. Both destination checks now return the actual refusal code/reason; commit also finalizes the metadata-only batch as Rejected with that code and zero writes. The default guard now receives the same injected clock used by the pipeline.

The source-file metadata year check is intentionally different: a non-current source file with a current destination must retain the existing YEAR_MISMATCH preflight and switch suggestion. Its existing closed-source prohibition remains. No generic exception catch, historical write bypass or lifecycle ownership change was added.

Added two fixed-clock preview cases (open past year and future year; reader not called) and two direct staged-commit cases (committer/audit not called; actual batch rejection code). Existing fixed2025 import fixtures now inject a fixed2025 clock rather than bypassing the real guard. Existing closed-year fixtures inject a fixed2026 clock.

Attempted normal command:

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~ImportPipeline' -v:q
```

Compilation failed in active18's concurrently edited FetTeacherMappingService (includeResolved, BuildUnresolvedTeachers/BuildPendingMappings signatures and JsonNode/JsonObject). No test result is claimed. Parent notified18 for build coordination and will rerun the normal tests when those edits compile. No isolated source override or no-build run was used to claim this fix validated.

Follow-up after the AGY quota interruption: normal Release solution rebuild passed0warnings/errors after parent compile repairs. The normal-built combined ImportPipeline/Fet/GradeCorrection Application selection passed194,0failed/skipped, including all four new past/future destination regressions and existing mismatch/lifecycle tests. See agy-cheka-quota-interruption.md for exact commands and the retained lane limitations. This closes the focused ImportPipeline test blocker; the broader feature remains incomplete.
