# Parent mechanical build-review repairs

Date: 2026-11-05. Sol review/integration corrections, not a new feature implementation.18's finished task was read/cancelled before changes to its released files.22 was notified before tiny import-only integration edits in its owned files; its substantial repair remains free-agent-owned.

## Exact small corrections

Latest package compilation repairs during returned18 review (active23 owner notified): `VerifyAssignmentsAsync` awaits its query and returns the optional shared stamp instead of applying Select to a Task; `FromPropertyValues` uses the actual string-key EF indexer; EfRulePackageService aliases the intended Lookups.CycleProfileAssignment; the retained white-box CreateAsync call passes the authenticated fixture actor ID. All substantive package acceptance and shared-hook activation remain pending23 delivery/review. Normal solution build then passed0warnings/errors.

- EfFetMappingCorrectionPlanScope: align expected-alias/mapping collection and expected timetable timestamp argument order with the actual Enter signatures.
- FetMappingCorrectionPlan.Register: concrete private return type resolves CA1859 without changing its public scope API.
- FetMappingCorrectionPlan: add39 required control-statement brace blocks. Roslyn parsed the original and edited source with zero syntax errors; comparison of all non-brace token texts was identical. The scoped dotnet-format attempts made no changes, so these were corrected through syntax-node spans without changing conditions/statements.
- EfAbsenceCorrectionStore: add missing ChangeTracking and Audit namespace imports only.
- FET integration test: rename the shadowed inner alias local to originalAlias in one test, and keep two test-method await continuations on the xUnit context. No assertions changed.
- Issuance storage tests: Assert.Single predicate overload instead of filtering first; six required if brace blocks, syntax/non-brace-token verified.
- Absence integration test: missing Audit namespace import and one required cleanup brace block only.22 owns all scenario/fixture and transaction changes.

## Commands and actual results

Latest follow-up: added the missing Domain.Common import to the active absence plan (owner notified), converted the package test's illegal nested extension helper into an ordinary static call, added missing package-test Lookups/Encryption imports, and forwarded actual cancellation tokens at test SQL/query boundaries. Three newly added absence fixture helpers referenced their lambda token outside its scope; outer ExecuteAsync now explicitly receives CancellationToken.None while inner operations retain the actual supplied token. Owners were steered before these small fixes. No assertion/analyzer was suppressed. The normal Release solution build then passed0warnings/errors. Latest95 App/7 issuance/11 App FET results and the proven new FET red case are documented in20-sol-validation.md and18-sol-postvalidation-review.md, not hidden by earlier compile failures.

1. Normal Release solution build before repairs:0 warnings/47 errors in18/22 Infrastructure. No App/tests reached.
2. Normal Release solution build after production fixes: Infrastructure compiled; build failed17 errors in App/tests, including22 editor braces and fixture imports,20 gate CA1001 and storage-test style, FET test shadowing and xUnit await warnings. No test pass was claimed.
3. After the small test corrections, ran:

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~FetMappingCorrectionIntegrationTests|FullyQualifiedName~CalculationIssuanceMigrationAndStorageTests' -v:q
```

Result: compile stopped with4 CS7036 errors in the actively edited22 store as its month-daily snapshot/plan API changed. **No tests executed.** This is an in-progress integration blocker for22, not evidence that the unexecuted FET/issuance tests passed or failed. Do not rerun until matching22 API updates land. Parent owns shared output checks; free implementation agents do not launch concurrent dotnet commands.

The new20 preview continuation also owns its ProfilePreviewSubmissionGate CA1001 lifetime repair as part of the reviewed actual-window lifetime work. No analyzer is disabled or test weakened. Final normal build/test acceptance remains outstanding.
