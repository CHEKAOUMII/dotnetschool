# Wave 7 agent 2 — exceptional school adopt cases

**Status: implemented and verified on a local isolated PostgreSQL 19.0 lab with synthetic data only (`DEMO-A`, `pencil2_schema_*` fixture databases). No D01–D08 decision is granted or claimed, no reviewer signature, batch 13 is not opened, features 14/15 are untouched and remain disabled by default. No publish, no production connection, no real data, no connection strings or secrets in this report. `Pencil2.App/appsettings.json` was not modified. No git writes were performed.**

## Files changed (owned files only)

| File | Change |
|---|---|
| `dotnet/src/Pencil2.Migrator/Schools/Adoption/SchoolAdoptionService.cs` | (b) post-reserve winner check, (c) quarantine on final-verify failure + manual `QuarantineDestinationAsync` + clear on successful resume, `IsQuarantined`/`WasQuarantined` result fields, new `adopt-quarantined` code |
| `dotnet/src/Pencil2.Migrator/Schools/SchoolCommand.cs` | (a) explicit legacy `databaseName`+`ownerRole` manifest extraction for `adopt` only; fix of the `--plan` argument-count guard (5 → 4, see below); effective names used for connection and request |
| `dotnet/src/Pencil2.Migrator/Program.cs` | usage line for `school adopt` mentions the optional explicit legacy names |
| `dotnet/tests/Pencil2.Migrator.Tests/SchoolAdoptionExceptionalCasesTests.cs` (new) | 10 tests covering (a)–(d) |
| this report | `.scratch/multi-school/wave-7/agent-reports/agent-2-adopt-exceptions.md` |

No other file was edited by this track. In particular `SchoolRegistry.cs`, `RegistrySchema.cs`, `SchoolManifest.cs`, `TenantRouter.cs`, `LoginViewModel.cs`, csproj files and `appsettings.json` were not touched (see integration notes for the two places where the coordinator may want follow-up there).

## Design decisions

### (a) Legacy database/owner names

- The database name is never derived from the login code. `SchoolAdoptionRequest.DatabaseName`/`ExpectedOwnerRole` were already explicit at the service level; the gap was the CLI, where `SchoolManifest` derives `p2_school_<tenantId>` / `p2_owner_<tenantId>`.
- `school adopt` manifests may now carry the explicit pair **`databaseName` + `ownerRole`** (aliases `legacyDatabaseName` + `legacyOwnerRole`). `SchoolCommand.ExtractLegacyAdoptionNames` validates the pair (all-or-nothing, plain PostgreSQL identifiers ≤63 chars, no conflicting aliases, no duplicates), strips the two properties, and hands the stripped JSON to the unchanged strict `SchoolManifest.Parse`. Absent names keep the derived defaults, so existing manifests and all other actions are unchanged.
- Both the connection (`-c role=<owner>`) and the `SchoolAdoptionRequest` use the effective (explicit or derived) names for `adopt --plan` and for execution.
- Mismatches are refused before writes: at the service level a wrong explicit database yields `adopt-database-mismatch` and a wrong explicit owner yields `adopt-owner-mismatch` (plan blockers, nothing stamped/registered); at the CLI level a wrong owner (an existing role the maintenance login may assume) yields a blocked `--plan` preview with `adopt-owner-mismatch` in `Blockers`. A nonexistent CLI database name surfaces as `adopt-baseline-unavailable` because the CLI connects to the manifest name itself; the named mismatch code is proven at the service level where connection and expectation are independent (honest limitation, documented in the test).
- **Bug found and fixed:** the wave-6 `--plan` guard required `args.Length == 5` for `adopt --manifest <path> --plan`, which has 4 elements after `school` is stripped, so `adopt --plan` always returned `SCHOOL_INVALID_COMMAND` (exit 2). Fixed to 4. The first full run below caught this.

### (b) Concurrent different-operation race

- Two operations with different `OperationId`s, same tenant/payload/destination, run truly concurrently (`Task.Run` + `Task.WhenAll`, separate service instances and connections; a barrier at `AfterIdentityStamp` overlaps the window deterministically, with a 10 s timeout so a one-sided start cannot hang).
- Registry semantics alone would replay the loser (`ReserveAsync` treats an identical payload under a new operation id as a replay). The adoption layer therefore now verifies after reserving that the recorded succeeded `Reserve` step attempt belongs to *this* operation. Exactly one `AdoptAsync` succeeds; the loser throws `adopt-already-registered-other-operation` and — checked before any quarantine action — never touches the winner's destination.
- Assertions: 1 succeeded `Reserve` step, 1 `registry.tenants` row, 1 identity row (`[tenantId]`), directeur fingerprint byte-identical, §4.1 baseline preserved. Honest nuance: the registry still records the loser's replay receipt in `registry.provisioning_operations`; "one registry row" is proven for `registry.tenants` (and the succeeded Reserve step count is 1).

### (c) Final-verify failure → quarantine, resume after fix, manual path

- When final verification fails after stamp+reserve (tested by injecting one extra student record at `AfterRegistryReserve`, drifting the §4.1 counts), the service throws `adopt-verify-failed` (blockers `[adopt-verify-failed, adopt-quarantined]`) **after** quarantining the destination: registry status `Provisioning → Maintenance` under the same login-code advisory lock the registry uses, revision-checked, with an append-only `registry.audit_events` row (`AdoptQuarantine`, error `adopt-verify-failed`). `Maintenance` is not routable (routing admits only `Active`) and not activatable (activation requires `Provisioning`/`AwaitingActivation`; the test proves `SchoolActivationBlockedException` with blocker `status:Maintenance`).
- **No auto-rollback:** identity stamp and registry row remain; asserted explicitly. There is no stamp deletion anywhere in this service.
- Resume: the operator fixes the cause and calls `ResumeAsync` with the same operation id/payload. The plan accepts `Maintenance` only for that same operation with matching fields (`IsQuarantined=true`, not a blocker); a successful run clears the quarantine (`Maintenance → Provisioning`, audit `AdoptQuarantineCleared`, `WasQuarantined=true`) with no duplicate identity row, tenant row or directeur change. Resume re-baselines from the live database, so fixing the cause first is the operator's documented duty (stated in the XML docs and the exception message).
- Manual path: new public `QuarantineDestinationAsync(request)` performs the same locked/audited transition for the registering operation only, idempotent when already quarantined (no second audit row). Tested: adopt → manual quarantine → activation blocked, routing-view status `Maintenance` → resume clears it.

### (d) Resume at every checkpoint + rollback rehearsal

- Injected interruption at `AfterIdentityStamp` (stamped, unregistered → resume inserts registration once, `AlreadyPresent`), at `AfterRegistryReserve` (both committed → resume replays, no duplicates), and at `AfterSchemaUpgrade` on a 0006 older-prefix database (upgrade committed, nothing stamped → resume completes adoption at head, all 13 seeded legacy users preserved, `hash-101`/`directeur` intact).
- Rollback rehearsal: `pg_dump --format=custom` taken **before** any adoption write (pre-stamp), adoption succeeds on the original database, `pg_restore --single-transaction` into an alternate fixture database; restored baseline matches the pre-adoption snapshot exactly (`TenantId` null, directeur fingerprint identical) while the adopted database remains `Provisioning` and untouched.

## Commands run and real results

Lab: PostgreSQL 19.0 binaries from the prescribed isolated install, cluster initialised by this agent under `%TEMP%/opencode/wave7-agent2-pg19`, loopback `127.0.0.1:55439`, trust auth, synthetic fixture databases only (`pencil2_schema_<guid>`, `p2_test_registry_<guid>`). The prescribed binaries were not deleted. Tests were run with `PENCIL2_REQUIRE_POSTGRES_TESTS=1` and `PENCIL2_TEST_PG_BIN` pointing at those binaries. No O06 load was run.

| # | Command | Real result |
|---|---|---|
| 1 | `dotnet build dotnet/tests/Pencil2.Migrator.Tests/Pencil2.Migrator.Tests.csproj --nologo -v q` | Succeeded, 0 warnings, 0 errors, 13.75 s |
| 2 | `dotnet test … --no-build --filter FullyQualifiedName~LegacyManifestExtraction` | Passed 1/1 (75 ms) |
| 3 | `dotnet test … --no-build --filter FullyQualifiedName~SchoolAdoptionExceptionalCasesTests` (first full run) | **9/10 passed**, 1 failed (CLI test, exit 2 instead of 1 — exposed the `--plan` length-5 bug above); total 2 min 10.0 s. Per-test: ManualQuarantine 24 s ✓, ResumeAfterIdentityStamp 13 s ✓, ResumeAfterSchemaUpgrade 13 s ✓, ResumeAfterRegistryReserve 12 s ✓, RollbackRehearsal 16 s ✓, ConcurrentRace 11 s ✓, LegacyExtraction 14 ms ✓, LegacyService 13 s ✓, FinalVerifyQuarantine 14 s ✓, CLI ✗ |
| 4 | same filter, CLI test only, after the `--plan` fix | Failed on a test assertion bug (blocked `--plan` writes the preview JSON to stdout, exit 1, not to stderr); fixed the assertion to read `Blockers` from stdout |
| 5 | `dotnet test … --no-build --filter FullyQualifiedName~SchoolAdoptionExceptionalCasesTests` (final run, after both fixes) | **Passed 10/10**, total 1 min 49.75 s measured by the runner (1.8388 min). Per-test: ManualQuarantine 16 s, CLI legacy 13 s, ResumeAfterIdentityStamp 11 s, ResumeAfterSchemaUpgrade 9 s, ResumeAfterRegistryReserve 10 s, RollbackRehearsal 14 s, ConcurrentRace 10 s, LegacyExtraction 3 ms, LegacyService 11 s, FinalVerifyQuarantine 12 s |
| 6 | `dotnet test … --no-build --filter SchoolAdoptionCommandRehearsalTests\|SchoolAdoptionRehearsalTests\|SchoolCommandTests` (wave-6 regression) | **Passed 14/14**, total 1.2293 min (AdoptingExistingSchool… 19 s, PlanWritesNothing… 10 s, and the remaining 12 cases 1 ms–9 s each) |
| 7 | `dotnet build …` immediately before run 5 (incremental) | Succeeded, 0 warnings, 0 errors, 2.24 s |

Note on contention: parallel wave-7 tracks share this checkout; two intermediate builds failed only with MSB3027/MSB3021 file-copy locks from other tracks' `testhost` processes (not code errors), and one early build showed transient compile errors in another track's new invitation files that its owner fixed. Final numbers above are from runs where the build/testhost owned the output cleanly; the coordinator should re-run the whole class solo on the final lab as usual.

## Honest skips and gaps

1. **Typed manifest fields (coordinator merge):** `SchoolManifest.cs` is not an owned file, so the legacy pair is extracted in `SchoolCommand` and stripped before the strict parse. If the coordinator prefers typed fields on `SchoolManifest`, that is a small follow-up in that file (plus removing the extraction). Operator manifests must contain the constructor fields once; a JSON document produced by serialising the `SchoolManifest` record (which emits computed `DatabaseName`/`OwnerRole` getters) plus legacy fields is rejected as a duplicate-property manifest.
2. **No dedicated quarantine status:** `Maintenance` is reused because `RegistrySchema`'s status check admits no other non-routable, non-activatable value that lacks an `Active`-ward transition (`Suspended` would be wrong: `ReactivateAsync` goes straight to `Active`). If the coordinator wants a first-class quarantine status/reason column, that is a `RegistrySchema` change outside this track.
3. **Quarantine transition lives in the adoption layer** (locked SQL + audit on the provisioner connection) because `SchoolRegistry` exposes no `Provisioning → Maintenance` API. Suggested coordinator follow-up: add such a transition to `SchoolRegistry` and call it from here. Privileges are the same provisioner connection `ReserveAsync` already uses for tenant updates/audit inserts.
4. **CLI wrong-database naming:** a nonexistent manifest database fails at connect/baseline (`adopt-baseline-unavailable`) before any plan comparison, because the CLI builds its connection from the same manifest name. The named `adopt-database-mismatch` refusal is proven at service level. The CLI test also needs an admin that can create a role and grant `SET ROLE` membership (true in the disposable lab pattern used project-wide); a least-privilege lab admin without `CREATEROLE` would fail that one case's arrange step.
5. **Resume re-baselines:** after a verify-failure quarantine, resume compares against a freshly captured live baseline. It cannot distinguish "cause fixed" from "cause still present but now baseline" — the operator procedure (fix first, then resume) is documented in code; persisting the original baseline for a stricter comparison is out of scope here.
6. **Routing proof is at the registry layer:** tests assert `registry.routing` status `Maintenance` and activation blockers; the HTTP `TenantRouter` itself (Server project, not owned) was not modified or re-tested by this track.
7. Rollback test returns without asserting when `PENCIL2_TEST_PG_BIN` is unset (existing local pattern); it executed fully in the runs above because the variable was set.

## Integration notes for the coordinator

- Merge order: `SchoolAdoptionService.cs`, `SchoolCommand.cs`, `Program.cs` (usage line only) and the new test file are self-contained; no shared-file edits are required from this track. `Program.cs` diff is one usage string.
- New public surface: `SchoolAdoptionErrorCodes.Quarantined` (`adopt-quarantined`), `SchoolAdoptionPlanResult.IsQuarantined`, `SchoolAdoptionResult.WasQuarantined`, `SchoolAdoptionService.QuarantineDestinationAsync`. Both records gained a positional parameter — the only constructions are inside the service, and CLI JSON gains additive fields.
- `school adopt --plan` now actually matches (length-4 guard). Any external script that relied on the old exit-2 behaviour for `--plan` will now get the preview; execute-form `adopt` is unchanged.
- Suggested (not done, not owned): typed `databaseName`/`ownerRole` on `SchoolManifest`; a `SchoolRegistry` maintenance-transition API; a dedicated quarantine status in `RegistrySchema` if `Maintenance` reuse is considered too implicit.
- Server notice per `AGENTS.md`: `Pencil2.Migrator` changed (build output only for the tool). No `Pencil2.Server`/`Pencil2.App` files were changed by this track, so no server redeploy is triggered by this track alone; if the coordinator merges other tracks' server files, the usual rebuild/redeploy notice for `https://nibras.flashhub.net/` applies. `appsettings.json` untouched (`ServerPilot.Enabled` stays `true`).

## ADR / decision conflicts

- **ADR-0003:** no conflict claimed or introduced. The ADR's single shared school database assumption is the known proposed amendment (wave-1 decision, unadopted); this work follows that proposal direction with synthetic data only and does not silently override the ADR.
- **ADR-0004:** no conflict. Adoption never creates/modifies accounts; the existing directeur credential is asserted byte-identical in every test, and role changes only ever come from the existing four-roles migration on the older-schema path.
- **D01–D08 / D03:** none granted, judged or claimed. All timings above are recorded measurements on a small synthetic lab, not acceptance evidence. Batch 13 was not opened.
