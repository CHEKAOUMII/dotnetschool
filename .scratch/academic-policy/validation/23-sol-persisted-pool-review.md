# Sol review: package completion consumes validation pools twice

Date: 2026-11-05. Pulse terminal result fully read; finished handle cancelled. Package source is not accepted from the completed wrapper or its unexecuted test report.

## Reproduced P1

RulePackageCorrectionPlan.AllowsNewRow consumes the per-type `_coefficientPool`, `_examCountPool`, `_weightPool` and `_policyPool` as pending effects are successfully validated. This is useful validation bookkeeping. However, VerifySuccessorType selects those same mutated dictionaries as `newPool` and calls ConsumeNewRow again for independently read persisted rows. A legitimate row now has zero remaining count and is rejected. RequireCompletedAsync later checks these same counters for zero, so using fresh local expectations also needs an explicit missing-row check; counts must be verified in both directions.

After integrating the three narrow guard hooks and correcting mechanical test compile slips, parent ran:

```powershell
dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~HistoricalRulePackageTests.HistoricalPublishCreatesSuccessorAndPreservesHistory' --logger 'console;verbosity=normal' -v:q
```

Build passed **0 warnings/errors**. The positive historical publication failed at VerifySuccessorType line937 / RequireCompletedAsync line711: **The confirmed package successor contains an unreviewed row.** The real guarded service reached persisted verification. This is a production bug, not missing hooks or a wrong-phase fixture failure.

Keep immutable, independently derived expected multiplicities separate from consumed validation bookkeeping. Each persisted verification must use a fresh local expected multiset, reject extra/altered rows, and require all reviewed entries consumed. Repeated checks must not mutate permanent expectations. Preserve exact old source/clones/tombstones/other cycles/assignments/policy/audit, identity/session binding, closed-only source and normal publication. Do not restore cached unconditional acceptance or replace expected values with tracker/DB state.

The next free-model task owns this cohesive repair and meaningful positive/negative regressions. Parent owns normal build/tests. Full backend/UI/individual-rule filters still need execution after the positive path works.

## Parent integration mechanics retained

The supplied23-guard-hooks.patch was malformed (git apply --check failed at line46; --recount also failed at line99). Parent captured the three originals in checkpoints/package-hooks-20261105, manually merged only the reviewed academic-intent/backstop/policy-plan hunks, regenerated the artifact from actual source diff and passed git apply --reverse --check. No broader historical permission was added.

The rewritten tests had reintroduced the illegal nested extension helper despite the report's preservation claim. Parent restored an ordinary static helper call, the missing Encryption import, a long timestamp-ticks variable, actual transaction RollbackAsync calls, and static isolated trigger SQL without interpolated IDs. Those are compile/analyzer fixes; exact hostile/rollback assertions remain. No suppression/skip/compile substitution was used. Avoid overwriting them in the repair.

Package service opens its own DbContext and immediately validates its private publication transaction; do not describe confirmation-only final validation as a general persisted-effect gate for arbitrary externally owned units. Preserve the actual owned transaction boundary or provide a precise final hook if a real supported caller requires it. A real commit failure's state cannot be universally asserted uncommitted merely from an exception; report limitations honestly.

No live DB, dependency/schema change, commit/push/PR or full feature acceptance. Profile26/teacher-relationship27 own separate future files and may only supply shared-hook patches. Absence22 has returned and is under parent validation; no guard owner remains writing concurrently.
