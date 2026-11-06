# Parent delivery — exact historical grade correction

Date: 2026-11-05. Implementer/reviewer: parent. Scope: tickets21/25; the wider academic-policy feature remains incomplete. Canonical issue Status stays `ready-for-agent`.

Three delegated grade attempts ended at investigation. Parent compared the22 grade files against `checkpoints/alternate-resume-20261105-144455` before implementing this slice directly. Those returns are not implementation evidence.

## Delivered behavior

The real historical grade grid stays read-only for ordinary saves. Selecting an existing row exposes a separate correction editor only for an actual prior data school year and an actor with GradesWrite and YearReopen in that session year/cycle. The editor loads an authoritative persisted snapshot rather than reconstructing GradeRecord from the grid projection. It shows student, subject, Arabic assessment label, semester, year, old value, and a finite0..20 mark or justified absence.

The proposed immutable request and pending correction are prepared before the Arabic reason dialog. Its warning explains later calculation impact and preservation of existing issuance evidence. Cancel, blank reason, changed proposal/selection/filter/year/cycle, logout/relogin, changed roles, reload or disposal invalidate execution. A successful correction reloads the grid. The actual WPF toolbar/selection binding and PageViewModelFactory dependency resolution are covered, not merely an unattached editor.

`GradeCorrection.Fingerprint` covers all22 mapped GradeRecord fields, including source/import/teacher ownership, timestamps and soft deletion. `EfGradeCorrectionStore` re-reads database values inside the production unit of work and compares the fingerprint, identity, old cell and timestamp. Only Grade, Absence and the system UpdatedAt may change. No insert/delete/reassignment is enabled.

`GradeCorrectionPlan` binds the exact context, row, independently loaded database values, immutable request and ambient confirmed instance. It compares every old/current mapped property, rejects forged OriginalValues and unrelated/same-type effects, and requires the exact compact audit. Persisted grade and audit are checked again before completion. The generic interceptor skips only the duplicate automatic audit for this confirmed grade operation. Audit failure or missing persisted audit rolls back the grade. Existing RuleRevisionPublisher savepoint/tracker/confirmed-write restoration is reused for a nested caller that catches a failure; EfUnitOfWork retains final session validation.

## Changed production seams

- `Application/Grades/GradeCorrection.cs`: required full-state hash, operation digest, numeric/absence validation.
- `Infrastructure/Repositories/EfGradeCorrectionStore.cs`: injected actual IUnitOfWork, persisted-state check, atomic exact audit, nested savepoint.
- `Infrastructure/Data/GradeCorrectionPlan.cs`: trusted exact effect and persisted completion checks.
- `Infrastructure/Audit/AuditSaveChangesInterceptor.cs`: narrow duplicate-audit exclusion.
- `App/Grades/GradesViewModels.cs`, new `GradesSheetsViewModel.Correction.cs`, and `Views/GradesSheetsView.xaml`: reachable editor and context lifetime. GradesResults policy/reference-date behavior is preserved.

Retained earlier grade service/guard/composition hooks are exercised by the real path. No schema/migration or live database changes were made. Old fixed2025 Application grade/committer fixtures were given explicit matching test clocks; their assertions and real default guards remain.

## Parent verification on final source

Normal commands from the repository root; no source substitution, skipped tests or analyzer suppression:

```powershell
dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q
# Passed, 0 warnings/errors.

dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --no-restore -m:1 --filter 'FullyQualifiedName~GradeCorrectionIntegrationTests|FullyQualifiedName~FetMappingCorrectionIntegrationTests|FullyQualifiedName~CalculationIssuanceMigrationAndStorageTests' -v:q
# 27 passed, 0 failed/skipped, 58s: grade10, FET10, issuance7.

dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~StudentProfile|FullyQualifiedName~ProfilePreviewSessionTests|FullyQualifiedName~GradeCorrectionUi|FullyQualifiedName~GradesSheets' -v:q
# 99 passed, 0 failed/skipped, 3s: includes21 new grade UI cases plus17 existing GradesSheets cases.

dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --no-restore -m:1 --filter 'FullyQualifiedName~StageRules|FullyQualifiedName~GradesResultsViewModelTests|FullyQualifiedName~ImportCenterFetMappingTests' -v:q
# 68 passed, 0 failed/skipped, 24s.

dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-build --no-restore -m:1 --filter 'FullyQualifiedName~Grades|FullyQualifiedName~Fet|FullyQualifiedName~ImportPipeline' -v:q
# 229 passed, 0 failed/skipped.
```

The10 grade integration cases use migrated temporary encrypted SQLite, the real snapshot accessor/clock/backstop/unit of work/audit path. They cover open/closed historical mark/justified correction, exact preservation/audit, audit abort or deletion rollback, forged originals, extra audit, final-commit session drift, provenance staleness without UpdatedAt change, replay/no-plan refusal, and caught nested failure followed by an unrelated outer commit. Test-only fault triggers/ExecuteUpdate are not production bypasses.

An earlier separate artifacts-path attempt aborted in testhost with Windows parent-process access denied; it is not counted. Initial shared-output lock failures were superseded by the successful normal commands above. Broader storage testing exposed issuance fixture/precision bugs; see the separate20 parent checkpoint. No entire solution test-suite or whole01/03/04/05/06 acceptance is claimed by these focused runs.

## Remaining work outside this slice

Independent FET effect review, completion of issuance boundary20, daily absence22, historical package23 and the explicit remaining maintenance24 still require delivery/review. Existing unavailable stage-transition repository remains an inherited limitation; no rollover engine is invented.
