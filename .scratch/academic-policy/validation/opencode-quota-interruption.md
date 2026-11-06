# OpenCode quota interruption and parent verification

Both approved OpenCode `opencode/pulse-alpha-free` / `variant:max` lanes failed with the free usage limit before returning a final report: ticket02 matching and ticket10 package codec. No replacement provider/model has been chosen automatically. The parent asked the owner whether to transfer remaining work to the already approved Copilot lane or retain OpenCode until quota renewal; that selection is pending. Copilot's historical-rule backend lane continues independently.

## Work found in the shared tree

- Matching now has actual section stores registered in the EF model, an annual canonical-section FK, complete0021 migration target model/snapshot, tracked writes instead of the broken raw upsert, and App import-center mapping UI/registration. This is a source inventory, not full acceptance of migration, concurrency, matching UI or historical mapping behavior.
- Packages now have schema/model, strict reader/validator, canonical writer/hash, defaults and preview/diff files under Application/StageRules/Packages, plus three test classes. There is no package persistence/publication UI integration yet; ticket04 remains incomplete.

## Small review repairs by parent

These repairs remove concrete review/test defects; they do not substitute a new model for unfinished implementation.

- Renamed25 new package test methods to comply with the repository's CA1707 analyzer; assertions were unchanged.
- Allowed existing camel-case band identifiers (`veryGood`, `belowAverage`) in the package key validator instead of rejecting the application's own defaults.
- Corrected invalid test fixtures: the supposed invalid weight pair9000+1000 actually summed10000; the replacement9000+500 exercises the same rejection assertion. A different-year preview fixture now has dates in that year. The alias-only scenario now uses a source name that is not also an exact normalized canonical name.
- Corrected round-trip comparisons to assert all package values/row/band sequences, since record equality on IReadOnlyList fields compares collection references. Preserved expected source-note content rather than falsely asserting its absence. Corrected the expected ordinal row order.
- Aligned the timetable-store fake with the real concurrency overload including `newGenerationId`, retaining the expected-revision assertion.
- Fixed the actual FET statistics bug: writing a tuple's incremented lesson count back into its dictionary.
- Compared timetable span values/occupied slots across codec reconstruction rather than record equality of list references; occupancy and subgroup assertions remain.

## Actual validation

Normal shared-tree command, with no source substitution or analyzer suppression:

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~StageRules.Packages|FullyQualifiedName~FetSection' -v:q
```

Final result: **138 passed, 0 failed, 0 skipped**, duration172ms. Before the bounded repairs the same selection had31 failures; failures were inspected with focused normal-console reruns, not hidden by weakened/removed assertions.

## Remaining review/integration

- Ticket02 still needs real migrated persistence/upgrade/schema verification and App mapping confirmation/stale-context tests, plus final review of subgroup/output/grade-sync consumers. New Application fakes do not prove the database or UI boundaries.
- Ticket10's validated package layer must still be reviewed in full and integrated into actual offline publication/export/restore UI and calculation-policy consumption under04. A public IReadOnlyList model is not by itself an immutable confirmation snapshot; publication must bind/revalidate canonical reviewed bytes/hash.
- The validation context lists valid level and stream codes separately. Review whether actual level/stream association constraints need additional context before publication; independently valid codes can still be an invalid pair.
- Default policy parity tests do not prove runtime calculations use package policies yet. No claim of a working no-build policy update is made at this stage.
- Full solution gates and the final integrated historical correction paths remain pending; the138-test selection is bounded evidence only.
