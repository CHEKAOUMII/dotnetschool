# 26/29 — guarded storage validation after reviewed integration

2026-11-06. Normal Release Infrastructure run with fresh compilation and warnings as errors:

`dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~StudentMovementCorrectionIntegrationTests.CorrectUpdatesLatestMovementAndStudentWithSingleCompactAudit|FullyQualifiedName~ProfileCorrectionIntegrationTests|FullyQualifiedName~StudentFileCorrectionIntegrationTests' --logger 'trx;LogFileName=26-29-31-infrastructure-reviewed.trx' --results-directory .scratch/academic-policy/validation/test-results -v:q`

Evidence: `test-results/26-29-31-infrastructure-reviewed.trx`.

- ProfileCorrectionIntegrationTests: **25 passed, 0 failed, 0 skipped**.
- StudentFileCorrectionIntegrationTests: **21 passed, 0 failed, 0 skipped**.
- The separate movement positive failed only at its post-save audit-count assertion: expected2, actual3 (automatic creation audit + explicitly seeded prior audit + correction). The correction itself persisted successfully. Parent now captures prior audit IDs, requires exactly one fresh correction, preserves the earlier IDs, and verifies paired before/after evidence against the reviewed old state and actual persisted new rows. A fresh full movement run is underway; it is not counted as a pass here.

The combined command therefore had **46 passed, 1 failed, 0 skipped**; do not describe the combined run as green or sum these overlapping gates with earlier positives.

The passing profile class includes ordinary historical refusal, genuine past-year boundaries, precise new/existing tab effects and truthful advancing-clock hashes, protected live/deleted tab/risk sets, audit replacement/backdating/scope attacks, and real savepoint retry with confirmation alive through commit. The passing student-file class covers exact automatic diff/time behavior with ticking and identical fixed clocks, compact scoped target authorization, SQL+Reload attacks, exact audit identity/scope, rollback and preserved old/deleted cells.

This accepts the scoped storage gates only.26/29 App UI/production composition and full solution gates remain pending the separately owned UI compile repair. No whole01/05/24 acceptance or status completion is claimed.
