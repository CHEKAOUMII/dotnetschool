# Sol validation of the FET post-validation repair

Date: 2026-11-05. Parent read the entire terminal Crouton delivery and cancelled the finished handle before reviewing the released files. Implementation remains on the explicitly authorized free-model set; Sol owns review and execution.

## Source review

Compared FET-owned files with `checkpoints/sol-preview-fet-review-20261105/manifest.json`: only `FetMappingCorrectionPlan.cs` and `FetMappingCorrectionIntegrationTests.cs` changed. The returned code leaves shared guards, DbContext, publisher, repositories, grade/absence/package/profile/issuance code untouched.

`BuildExpectedAliases` and `BuildExpectedMappings` derive business values from frozen plan entries and independently captured before-state. Existing rows match the frozen ID; new rows must match the frozen source key and obtain distinct fresh IDs. They validate all mapped scalar business values, deletion state and preserved creation timestamp. `BuildExpectedTimetable` validates the frozen ID/destination/revision/generation/policy/content. `BuildExpectedAudit` validates the exact frozen actor/destination/action/reason/before/after payload. The independently queried persisted verification at completion/final commit retains these frozen expected states, instead of learning mutable business values after SaveChanges.

Generated identities and provider timestamps are still learned under the checked conventions described in 18-crouton-postvalidation-repair.md. A different valid UTC-millisecond stamp before completion is not covered by a strict wall-clock equality guarantee; stamps are frozen at completion and later changes are refused. The review does not claim every individual scalar tamper was separately executed.

## First executed class and test-fixture correction

Normal Release solution build initially stopped at four active package compile errors, then a retained package white-box call missing the newly added actor ID. Parent made only mechanical await/string-index/namespace/call-argument repairs, steering the active owner. The next normal solution build passed, 0 warnings/errors. No file was excluded or substituted to validate FET.

Normal-built `FetMappingCorrectionIntegrationTests` first run: **30 passed, 2 failed, 0 skipped**, 32 cases, 2.53 minutes. The original red synchronized-timetable regression and the new alias/audit attacks passed. Both failures were the new section attacks writing SectionCode `TAMPERED` without any matching canonical section. SQLite's foreign key stopped the attack before the plan could be tested.

Parent added a valid unreviewed `TAMPERED` section only to those two isolated test fixtures. Expected exceptions/messages and rollback assertions stay unchanged; production code and foreign-key enforcement stay unchanged. The malicious write now targets a real but unconfirmed class, exercising the intended exact-plan check.

## Final commands/results

```powershell
dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~FetMappingCorrectionIntegrationTests' --logger 'console;verbosity=normal' -v:q
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~Fet' -v:q
```

Normal solution build passed, **0 warnings/errors**. Final full Infrastructure rerun after the two fixture repairs: **32 passed, 0 failed, 0 skipped**, 2.60 minutes. Application FET: **126 passed, 0 failed, 0 skipped**, 371 milliseconds test duration. The formerly red synchronized-timetable case and all five new synchronized alias/mapping/audit attacks execute successfully.

```powershell
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~ImportCenterFetMappingTests' -v:q
```

App mapper regression rerun passed **11**, failed **0**, skipped **0**, 2 seconds. The scoped post-validation finding is repaired and independently verified. Whole02/05/06 acceptance is still separate from these focused checks.

No live database, skip, assertion weakening, dependency/schema change, compile substitution, commit, push or PR was used. Whole-feature acceptance also requires active22/23, remaining maintenance24 and final solution suites.
