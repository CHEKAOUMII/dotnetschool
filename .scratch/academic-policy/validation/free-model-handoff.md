# Free-model implementation handoff; Sol review

Date: 2026-11-05. Latest owner instruction supersedes Luna: use only the explicitly named OpenCode free models for implementation, retaining Sol for review/verification. Authorized set: `opencode/crouton-alpha-free`, `opencode/deepseek-v4.1-flash-free`, `opencode/pulse-alpha-free`. Capability discovery confirms all three and their variant options. No other provider/model substitution is authorized by this change.

Parent cancelled all three active Luna tasks and read their interrupted activity after confirming activeRunId=null. Partial source is retained. No final18/20/22 report or acceptance exists. Unlike the preceding planning-only OpenCode returns, Luna made substantive partial edits; do not discard or blindly reimplement them. Compare against `checkpoints/luna-handoff-20261105-160339` for the earlier148-file baseline.

## Retained partial work

-18: extended mapping request/plan state, large exact plan rewrite with actual persisted effect checks, async completion and savepoint support, updated mapping services/audit support and partial integration test edits. Last activity was adding hostile-state/nested rollback tests and correcting entity list types. APIs in IFetMappingCorrectionPlanScope now include asynchronous completion/transaction wrapping; verify every fake and production caller matches. Existing grade/absence/issuance code is outside this lane.
-20: additional production preview/session/output handling, authenticated issuance attribution and cycle checks, expanded frozen-field/forged-original/concurrent-transition storage tests and profile tests. Test launches did not execute tests because Application compilation failed in another lane. Complete actual production-boundary coverage and report; do not treat test code as a pass.
-22: AbsenceCorrection contract, EfAbsenceCorrectionStore, AbsenceCorrectionPlan, actual partial DailyAbsences editor/view, operation-specific main guard/backstop/interceptor/registration hooks, partial migrated integration and UI tests. Latest work was tightening independently loaded/tracked state and compact audit; still incomplete and unverified.

## Current verified build failure

Parent independently ran:

```powershell
dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q
```

Result: failed with one CA1716 at `Application/Absences/AbsenceCorrection.cs:44`: interface `ReadSnapshotAsync` parameter `date` must use a nonreserved name such as `absenceDate`.22 owns the repair and corresponding callers. No analyzer suppression. More compile/runtime findings may emerge once this blocker clears. The pre-Luna229 Application/167 App/27 Infrastructure passes are the last successful baseline, not validation of these new edits.

## Next ownership

Implementation18: DeepSeek V4.1 Flash Free. Implementation20: Pulse Alpha Free. Implementation22: Crouton Alpha Free. Existing authorized max variants are used. Parent Sol reviews changed production/tests/docs and runs integration checks; parent does not launch a new paid implementation lane. If one named free model cannot run, only another member of the authorized three-model set may replace it.

20 owns shared-output dotnet launches this wave;18/22 finish source and meaningful tests for subsequent Sol validation. Do not mistake this coordination for permission to return only planning. Main guard/backstop edits remain22's surgical absence hooks;18 owns only FET plan/scope/service/repository/audit effects,20 issuance only. Preserve grade21/25 and all earlier parent repairs. No commits/push/PR, destructive git, live DBs, new dependencies or gratuitous migrations. Status stays canonical; Delivery and validation record actual outcomes.23/24/final whole-feature work remains required.
