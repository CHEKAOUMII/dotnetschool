# Copilot monthly quota interruption

All three active Copilot GPT-6.1 Terra High continuations ended with the provider's monthly-quota error before a verified delivery report:13 calculation runtime,14 package UI and15 historical mapping correction. Their thread status says completed, but that is not evidence of completed implementation. No replacement provider/model was selected automatically. The parent requested the owner's choice between direct implementation in the current session, waiting for Copilot quota renewal, or naming another provider/model; the answer is pending.

Resolution: the owner subsequently chose **AGY-CHEKAOUMI-PRO Gemini High**. Capability discovery confirmed Gemini3.8 Flash with `thinking_level: high` on that provider. The preserved13/14/15 source is the continuation point; their old tasks were cancelled before replacement. The pending-choice statements above describe the interruption checkpoint, not the current assignment.

## Work retained

- Ticket13 left CalculationPolicy and persisted-policy validation, a separate calculation read in EfStageRuleSetStore, result/profile integration and new tests. No final lane report or completed verification was supplied.
- Ticket14 left the package panel/file boundary, actual StageRules tab/composition, a read-only revision-list service API and service-backed UI tests. No final lane report or completed verification was supplied.
- Ticket15 failed during its initial exploration. No delivered historical mapping adapter or test evidence was found; ordinary historical mapping writes are not considered enabled.
- Existing accepted bounded evidence for backend12 and current-year matching02 remains in their reports and validation/progress.md. New partial source must be reviewed in addition to that earlier evidence.

## Parent bounded repairs and validation

The initial normal Release solution build failed with eight syntax diagnostics caused by object initializers applied to factory-method calls in two new GradesResultsViewModelTests. The parent replaced those initializers with equivalent property assignments, preserving all inputs/assertions. The next build found xUnit2031 in the new package UI tests; the parent used Assert.Single's predicate overload without weakening the assertion.

After these repairs, normal `dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q` passed with zero warnings/errors. Focused test results are recorded in the follow-up below; build success alone does not accept13/14/15 or the whole feature.

The following parent selections used the normally built Release assemblies, `dotnet test <project> -c Release --no-build --no-restore -m:1 --filter '<selection>' -v:q`, with no skips/source substitutions/analyzer suppression:

| Project under dotnet/tests | Selection | Actual result |
| --- | --- | --- |
| Pencil2.Application.Tests | CalculationPolicyTests / StudentProfileQueryTests / StageRules.Packages |139 passed,0failed/skipped,225ms |
| Pencil2.App.Tests | RulePackageUiTests / GradesResultsViewModelTests |17 passed,0failed/skipped,27s |
| Pencil2.Infrastructure.Tests | RulePackagePublicationTests |30 passed,0failed/skipped,40s |

Selection entries are joined with `FullyQualifiedName~...` and `|` in the actual filter. These bounded checks exercise the retained source; they are not full-project verification or acceptance of the unresolved historical reference-date behavior.

## Known integration risk requiring continuation

The interrupted runtime currently obtains a calculation reference date only for the date-derived current year. Historical result/profile callers have no reachable reference-date selection and therefore do not load historical calculation rules. This must be resolved while preserving the user's historical browsing/printing requirement; a test that merely expects official export to be blocked does not prove historical read/preview remains useful. Do not present13 as complete from its new helper tests.

Historical package correction, historical teacher/section mapping correction15, canonical timetable consumer/grade-sync16, other historical module adapters05, durable issuance03 and final integrated suites remain required. No live database, commit/push, dependency addition or automatic provider substitution was performed.
