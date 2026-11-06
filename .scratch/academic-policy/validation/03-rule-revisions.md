# Ticket 03 validation

## Status

**Partial; not ready to close.** Only the startup and year-activation path was
changed. Rule revision publication, the rule correction adapter, immutable-row
enforcement, and durable issuance remain unimplemented.

## Changes

- `dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs`: year activation and
  startup provisioning now return without opening a context unless the selected
  year equals the date-derived current school year. The current year still calls
  `RuleProvisioner.EnsureYearAsync`; its current in-place seed synchronization is
  unchanged and does not satisfy the revision requirement.
- `dotnet/tests/Pencil2.App.Tests/StageRules/RuleYearActivationTests.cs`: adds a
  fixed-clock production-container test using the temporary database. It checks
  current-year rule availability and that selecting missing historical and future
  years, including explicit startup provisioning, adds neither sets nor logs.
  The test has not run successfully yet.
- `.scratch/academic-policy/issues/03-rule-revisions.md` and this file: record
  the partial delivery and its limits.

## Existing paths and remaining integration

`StageRulesViewModel.SaveEditAsync` and `ResetEditAsync` still call
`IReferenceDataService` directly. `EfReferenceDataService` still updates or
soft-deletes rows in the selected active set. `RuleProvisioner` still modifies
official rows on seed updates. Its public `CreateOnly` mode can still create a
missing year if another caller uses it; startup no longer uses that mode.
Neither current-year published rows nor historical changes have the requested
publication protection. No rule-specific `CorrectionExecution` operation,
guard/backstop adapter, or publication API was added.

`GradesResultsViewModel.ComputeAsync` loads the active rule payload and computes
a preview with an export-availability flag. `GradesResultsView.xaml` has a
compute action but no official result export action. Separately,
`StudentProfilePrintService.PreviewAsync` prints a student profile that may
include computed averages; this is not connected to `ExportGates` and does not
record issuance. No existing official result issuance/export path was found in
the inspected .NET grades code, and no new one was invented. No calculation or
issuance evidence, algorithm identity, corrected issuance, or historical
reproduction API was implemented.

## Verification

Command attempted in the shared checkout, without source substitutions:

```powershell
dotnet test dotnet\tests\Pencil2.App.Tests\Pencil2.App.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~RuleYearActivationTests'
```

The build failed before tests ran: `FetSectionMappingService.cs` lines 50 and
61 report CS0246 for `ISchoolYearProvider`. This file belongs to the concurrent
FET lane and was not changed here. No test success or golden-grading validation
is claimed. The previously reported 56 Application tests are prior work, not
verification of this change. `git diff --check` on the owned startup file
reported no whitespace errors.

## Migration and snapshot

No migration or model change was created. `20261104140000_0022_ImmutableRuleRevisions`
had no collision when checked; the parent must recheck before use. The parent
must integrate any eventual rule revision and issuance entities, indexes,
relationships, and column mappings into the shared
`Pencil2DbContextModelSnapshot` alongside migration 0021, and ensure the 0022
designer target model matches that combined model. There is no 0022 target model
to merge from this partial work.

## Outstanding gates

Implement and verify atomic successor publication, legacy unknown provenance,
current seed successor with custom precedence, exact historical correction and
audit, durable issuance at a real official output boundary, and migrated SQLite
upgrade/history/rollback tests. Rerun the activation test and grading golden
tests on the normal combined tree after the FET build is fixed. Other module
correction integration is not complete.
