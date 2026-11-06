# Sol review — historical package activation withheld

Date: 2026-11-05. Crouton's source/report and proposed shared-hook patch were read. Actual backend/UI/test work is retained. **Do not apply23-guard-hooks.patch yet.** The current unhooked historical path fails closed; the findings below concern the exact-effect contract that would protect publication after activation. No package backend/UI tests have run.

## Blocking exact-effect findings

1. **P1 — a previous validation turns into an unconditional allowance.** RulePackageCorrectionPlan.AllowsNewRow at314–356 returns true when `_newRows.Contains(entry.Entity)`, and adds the object to that set BEFORE checking its values. A new policy can be checked by both ClosedYearBackstop and RulePolicyWriteGuard, and retry/multi-save paths can revisit the same object. Later changed values or an initially rejected object can thus be accepted without validation. Store trusted exact expectations and revalidate every call, allowing legitimate managed identity/timestamp transitions. Track exact expected keys/counts per rule type, not only a total across rows; do not allow missing reviewed keys to be replaced by duplicated matching rows.

2. **P1 — completion does not verify the actual published rule/policy state.** RequireCompletedAsync at482–537 counts validated object sets, reads only source/draft Status, compares one audit, and checks for no RuleChangeLog. It never independently queries and compares source/draft coefficients, exam counts, weights, policies or rebound assignments against the confirmed package/source. It also returns successfully when `_draft is null`, rather than refusing missing required work. Missing or altered persisted rules after validation can therefore survive while the plan reports success; prior revision or other-cycle data can also be changed behind the tracker without detection. Freeze trusted expected post-state, compare all persisted fields and row identities/multiplicity using independent reads, including preserved source/other-cycle values and exact header/assignment state. Use provider precision for managed timestamps. Missing/extra/tampered effects must roll back. Complete before commit and retain the required final confirmation/effect checks.

3. **P1 — the plan is not bound to its confirmed instance.** The plan has no captured ConfirmedCorrection field. IsConfirmed at163 checks only operation/reason; completion fetches whichever Current instance exists then. Bind the exact valid instance at creation/entry, require ReferenceEquals at every effect/completion/final boundary, and reject swapped/reused confirmation rather than accepting equal descriptors. Keep existing session/roles/digest/token checks.

4. **P1 — trusted-source/audit expectations need explicit derivation.** Source is read independently, but header and assignment branches rely partly on tracked OriginalValues/OnlyChanged, and BindAudit merely freezes the supplied object's values. Derive allowed current scalar state and audit actor/action/type/draft-id/destination/reason/payload/time from the trusted source/request/confirmation; don't make a supplied audit self-authorizing by taking its snapshot. Verify all current/original/persisted values and preserve exact generated-id conventions. No permissive fallback.

## Historical source and test gaps

5. **A published closed-only historical source is still unusable.** Preview and historical publication use ActiveAsync (EfRulePackageService:405), requiring an Active revision. Export already supports Closed published revisions. Thus a historical year with valid published history but no active revision cannot stage/restore a correction. The closed-year test only marks the calendar closed and still seeds an Active source. Support the legitimate closed-only published-source case without seeding missing history or weakening ordinary current-year publication/individual-rule semantics. If source is already Closed it must remain unchanged; create a successor from a deterministic latest valid source, preserving/rebinding exact assignments. Cover both an active source in a closed calendar and a genuinely closed-only history.

6. **The white-box forged-row test can pass before exercising its assertion.** HistoricalRulePackageTests.PackagePlanRejectsForgedCloneAndExtraRow wraps the whole setup in an expected BusinessRuleException, then catches the intended SaveChanges exception inside that wrapper. Without guard hooks the initial draft save can fail before any forgery; with hooks the outer expected exception may never occur. It also issues raw SAVEPOINT without aligning EF's transaction tracking. Use the actual shared transaction/savepoint helper and prove draft setup succeeds before inducing the hostile effect. Add realistic repeated-validation mutation, missing/altered persisted rules/policies/assignments/source/header, exact confirmation replacement, same-type audit, and nested rollback/retry tests. Do not count a wrong-phase setup exception as guard coverage.

7. **Test syntax was invalid.** Parent's fresh normal Release build found CS1022 at HistoricalRulePackageTests.cs:563. After the completed task was cancelled/read, Sol removed exactly one trailing unmatched brace; Roslyn now reports zero syntax errors. This is a small review repair only; semantic compilation and test behavior remain unverified. Preserve it.

## Hook and validation disposition

The supplied patch's shape is narrow (academic intent branch, exact backstop dispatch including audit, policy guard call), but its safety depends on the plan above. Retain it un-applied while the plan is repaired; update it if new exact helper APIs require it. Do not introduce a broad YearReopen bypass or activate current unsafe policy allowance just to run a positive test.

Parent ran the normal Release solution build once after this delivery: FAILED9 errors,0 warnings,31.78s. Besides the now-fixed test brace, active22/20 edits have unresolved ICorrectionSessionEvents/converter types, editor braces and CA1068 in the new preview controller. No backend/UI tests executed. Those modules keep their own fixes.

Parent independently ran:

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~Packages|FullyQualifiedName~AcademicWriteGuard|FullyQualifiedName~CorrectionExecution' -v:q
```

Result:139 passed,0 failed/skipped. This is Application foundation coverage ONLY, not acceptance of historical package persistence, hook activation or UI.

New bounded implementation stays within the owner's authorized free-model set; Sol owns review/shared build checks. Preserve current-year package behavior, existing individual historical rule routes, immutable issuance and missing-history/no-seed behavior.24/final scope remains required.
