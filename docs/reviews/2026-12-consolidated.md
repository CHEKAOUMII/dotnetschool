# Pencil2 review and proposed fix order

**Cutover recommendation: hold Phase 4 Go/No-Go.** Four P0 findings survive independent review. Three expose records or mutations outside the selected education cycle or school year. The fourth permits a synchronous teacher write to rely on stale calendar state during a concurrent year closure. The review establishes reachable paths in source. No production incident was observed.

## Risk-ranked backlog and proposed order

Within each group, implement and verify one independently reversible finding at a time. The [integration report](2026-12-astra-integration-review.md) gives per-finding verdicts, code locations and four end-to-end traces.

| Order | Severity | Change and acceptance evidence | Findings |
| --- | --- | --- | --- |
| 1 | P0 | Bind teacher and assignment reads and writes to the authorized cycle and year. Derive decision attribution on the server. Two-cycle tests must protect existing records and verify the stored actor. The affiliation audit actor is already server-bound. | NEON-01 |
| 2 | P0 | Carry cycle into timetable document queries, archived student lookups and Massar code lookups. Verify a single-cycle operator receives only authorized results while legitimate duplicate-registration checks still work. | NEON-02, NEON-03 |
| 3 | P1 verification prerequisite | Set up a required synthetic PostgreSQL 19 CI job. Fail explicitly when the database is unavailable. Use it to verify the next two concurrency changes. | DB-04 |
| 4 | P0 | Route teacher saves through the PostgreSQL year-lock and authoritative re-read in the write transaction. Inventory other synchronous guarded saves. A two-session close/write test must leave zero late writes. | DB-01 |
| 5 | P1 | Carry the original grade-cell revision from the opened sheet into the update. Two staff editing the same cell must receive one accepted update and one recoverable conflict. | DB-03 |
| 6 | P1 | Bind the confirmation reason at preparation and enforce selected destination scope on departed-student bulk updates, correspondence and absence IDs. Align daily absence write-page checks with reads and constrain timetable audit events. Preserve the verified historical snapshot and reference-data guards. | NEON-04, NEON-05 |
| 7 | P1 | Make the mutation and replay result durable together, including Massar notes and council changes. Resolve repeated identical issuance terminal updates by returning the recorded result. Simulate lost responses without repeating a print or import. | BE-01, BE-02 |
| 8 | P1 | Tie the official calculation issuance to the exact preview the server authenticated. Verify its rule revision and academic values with synthetic data. Preserve ordinary historical issuance as an append operation. | INT-01 |
| 9 | P1 | Bound expanded workbook size and dimensions, minimize teacher personal fields in audit rows, and neutralize formula-leading untrusted text in TSV exports. Verify each independently using synthetic fixtures. | NEON-06, NEON-09, NEON-10 |
| 10 | P1 | Enforce the minimum client version on versioned business requests and test the upgrade experience. Use the school time zone for academic dates and test the local-midnight and August rollover boundaries. Clock impact depends on deployment. | NEON-08 / BE-04, BE-03 |
| 11 | P1 | Require meaningful schema and data checks in standalone restore verification. At acceptance, show the installed backup schedule, a recent encrypted backup and a reconciled restore. The repository alone cannot establish the live schedule. | DB-05 |
| 12 | Conditional P1 | Confirm whether staff should record ordinary document receipt on the student-file page. If yes, provide an authorized checklist action and verify persistence after reload. Existing tests deliberately keep the roster grid read-only. | H-FE-01 |
| 13 | P2 | Test the partial-failure case for password reset and session revocation, and improve grade-sheet load recovery with an on-page retry for the current scope. | NEON-07, H-FE-02 |

## Quick wins

- Bind assignment decision attribution to the current actor and add a regression assertion on the persisted identity (part of NEON-01).
- Require a nonblank reason at correction preparation and verify that consumption binds the same reason (NEON-04).
- Reject missing versions on versioned business routes while preserving bootstrap compatibility (BE-04 / NEON-08).
- Require a positive schema threshold in standalone restore verification and test an empty restore (part of DB-05).

## Findings removed or narrowed

DB-02 is removed. Both endpoint families opt into the idempotency filter's transaction, and their short leases reuse the ambient context. NEON-05's reference-data and historical snapshot subclaims are removed because downstream services enforce the relevant checks. NEON-07 moves to P2 because a successful administrator reset already revokes sessions. NEON-10 is retained for TSV only. The cited typed workbook writes do not establish formula execution. NEON-09 is confirmed for the teacher audit record; operational log exposure requires a deployment-configured synthetic capture. See the integration verdicts for remaining qualifications.

H-FE-02 moves to P2 because the grade-save path checks the loaded scope. Treat H-FE-03 as a visual verification task: the attendance command already checks busy state and refreshes CanExecute (DailyAbsencesViewModel.cs:381,693). A runtime check must establish a misleading enabled state before changing command behavior.

## Scope and verification

The four specialists reviewed the shared working tree based on `ceda51f9`, including uncommitted WPF, server and contract changes. Antigravity reported `gemini-4-neon-high` for the requested Neon model. MAI Code 2 filled the frontend role named Hydrogen in the brief. Source-level findings describe reachable code paths. Deployment settings, real office workflows, graphical output and production incident history require separate evidence.

The warnings-as-errors build passed. Of 6,567 tests, 6,555 passed, eight failed and four were skipped. Seven failures came from WPF architecture checks and one from the application authorization architecture check. The database report also identified PostgreSQL tests that can return early without a connection string. See the [recon baseline](2026-12-recon.md) for project totals and failing test names.

## Additional backlog from specialist reviews

These items retain their specialist priority pending implementation-time validation. Each report's finding table gives source locations and a proposed verification step.

| Priority | Work item | Source |
| --- | --- | --- |
| P2 | Separate liveness and readiness, include operational tables in readiness, and avoid repeated synchronous configuration-version reads on the request path. | BE-05, BE-10 |
| P2 | Standardize HTTP error contracts and decouple exposed payloads from backend object shapes. | BE-06, BE-07 |
| P2 | Page filtered rosters in SQL, narrow grade queries, and batch editable staff attendance reads. Measure representative synthetic queries before selecting indexes. | BE-08, BE-09, DB-07 |
| P2 | Inventory domain constraints, validate existing values before adding checks, and bound serialization/deadlock retries at transaction boundaries with a fresh context. | DB-06, DB-08 |
| P2 | Narrow runtime grants and settings reads, document container privileges, and bound operational retention, batch sizes and upload quotas. | DB-09, NEON-11–13 |
| P2 | Verify busy-state behavior with WPF command binding, localize primary actions and automation names, and enable retry when PDF preparation fails. | H-FE-03–05 |
| P3 | Establish the intended uniqueness lifetime for work-certificate numbers, label migration previews by provider, and clarify the historical-correction contract for timetable redistribution. | DB-10–11, NEON-14 |

## Architectural decisions requiring owner input

- ADR-0003 retains UTC millisecond text timestamps, updated-at concurrency tokens and C collation. A future native timestamp or xmin migration needs compatibility, backfill, validation and rollback plans. Grade conflict detection can use the existing token convention.
- Decide how outstanding corrections should behave across restarts and multiple server instances before adding durable nonce storage. Define the deployment trust boundary before changing proxy address handling.
- A change to grade precision or rounding requires an agreed academic policy and comparison against representative expected results. A change to raw import evidence retention requires the separate policy decision in proposed ADR-0002.
- PostgreSQL 19 has approval as a database target. Practical acceptance with both offices and explicit Phase 4 Go/No-Go remain separate rollout gates.

## Specialist reports

[Security and threat model](2026-12-neon-security-review.md) · [Database and synthetic query plans](2026-12-grok-database-review.md) · [Backend dependency graph and calculation coverage](2026-12-gpt-sol-backend-review.md) · [Five WPF screen walkthroughs](2026-12-hydrogen-frontend-review.md)

## Approval

The owner authorized Phase 3 for NEON-01, NEON-02, NEON-03, DB-01 and the DB-04 synthetic verification prerequisite. The student-file workflow and the lifetime of an authenticated calculation preview need product decisions.

## Phase 3 verification record

The figures in Scope and verification are the pre-change baseline. Phase 3 changed the shared working tree only. Nothing was deployed.

Cursor rejected the three requested Muse Spark 1.3 workers before execution because that model is outside the weekly entitlement. The owner then assigned the three database slices to OpenCode `muse-ember-1.1-free` at maximum effort. MAI Code 2 took the three cycle-scope slices. The coordinator finished the affiliation-audit follow-up on the shared tree after the delegated runs stopped.

**NEON-01.** Teacher and assignment reads and writes use the authorized cycle and school year. Assignment decision attribution ignores client-supplied actor, source and timestamp and stores the signed-in principal. A manual affiliation upsert records one server-authored audit inside the write transaction. The legacy follow-up `POST /affiliations/audit` for `manual_upsert` or `manual_delete` does not append a second row, a closed year is rejected, and an arbitrary audit kind is rejected. Ministry import can still record one summary, and only for cycles the teacher actually has. `TeacherAssignmentScopeAuthorizationTests` covers the two-cycle reads, the stored actor, the unreachable cross-cycle writes, and the single audit.

**NEON-02.** The timetable document endpoint passes its resolved year and cycle to the EF query. The server contract test uses synthetic documents across two cycles and two years and also checks the result for a supervisor with one cycle grant. `dotnet test dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj --no-restore --filter FullyQualifiedName~Timetable -p:TreatWarningsAsErrors=true` passed 14, skipped one and failed zero, including the three new contract tests.

**NEON-03.** Archived roster queries take the authorized cycle. The Massar lookup returns only the requested codes that exist in another cycle, not that cycle's name, and the code index for one cycle does not list the other cycle's rows. Duplicate-registration checks still see those codes. `Neon03StudentCodeIndexDoesNotExposeYearWideCycleData` and `Neon03MassarCodeCycleLookupReturnsOnlyRequestedSyntheticCodes` passed.

**DB-04 and DB-01.** The CI workflow runs the PostgreSQL test namespace and the four Phase 2 acceptance tests against `postgres:19.0-alpine` on Ubuntu. Required mode fails on a missing connection or an unexpected major version. A disposable native Windows PostgreSQL 19.0 cluster with C locale and UTF-8 passed the infrastructure filter 67/67, including the two-session teacher write, and the server acceptance filter 4/4. The same two commands on Ubuntu against the pinned Alpine image also passed 67/67 and 4/4; PostgreSQL reported 19.0 on x86_64-pc-linux-musl. The synthetic cluster and container were stopped after the runs. The hosted CI run and branch protection setting have not been verified.

**Solution checks after the affiliation follow-up.** `dotnet build dotnet/Pencil2.sln -c Release -p:TreatWarningsAsErrors=true` succeeded with zero warnings and zero errors. `dotnet test dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj -p:TreatWarningsAsErrors=true` then passed 86, skipped four and failed zero. The four skips are the Phase 2 PostgreSQL acceptance tests, which passed when a PostgreSQL 19 connection was present. In-process `ManualAffiliationWritesAndRemovalAreAudited` and `MinistryImportOwnsItsRowsAndManualRowsWin` passed.

**Earlier parallel Release run.** Before the affiliation audit follow-up, the full suite recorded the eight baseline failures and two additional WPF failures. The navigation test timed out and the daily absence test recorded the same database-unavailable exception twice. Both passed together in a focused rerun on the final build. Release discovers five fewer WPF tests because `AgentUiBridgeSourceGuardTests` is compiled only in Debug.

**Final Release build and PostgreSQL verification.** `dotnet build dotnet/Pencil2.sln -c Release -warnaserror --no-restore` passed with zero warnings and zero errors. With required mode enabled, PostgreSQL 19.0 on a disposable local Windows cluster passed 67 infrastructure checks and four server acceptance checks with zero skips. The cluster was stopped after the run.

**Final full solution suite.** `dotnet test dotnet/Pencil2.sln -c Release --no-build --no-restore -m:1 --logger trx` finished with 6,589 passed, eight failed and four skipped (6,601 total). The eight failing test names match the recon baseline exactly. The navigation and daily absence failures seen during the earlier parallel run did not recur. The four optional skips passed in the separate required PostgreSQL run above.

**Remaining database follow-up.** Three synchronous orientation repository methods still use the cached school-year guard. `BulkUpsert`, `ClearYear` and `Delete` are outside the teacher-write slice and require separate verification. See [EfOrientationRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfOrientationRepository.cs).

## Phase 3 P1 implementation

The first P1 batch assigns DB-03 grade record concurrency to OpenCode Muse Ember 1.1 Free at maximum effort and NEON-04 confirmed correction reason binding to MAI Code 2. MAI Code 2 then took NEON-05 selected destination scope. These assignments use the shared worktree.

**NEON-04.** Preparation now requires a nonblank reason. The server signs the normalized reason with the correction operation and requires the same reason at consumption. The coordinator ran `--filter FullyQualifiedName~Correction -p:TreatWarningsAsErrors=true` from the shared tree. All ten server and 133 WPF tests passed.

Two further shared-worktree assignments are underway. Muse Ember owns durable replay for Massar notes and class council changes (BE-01). MAI Code 2 owns repeatable terminal updates for calculation issuance (BE-02).

**DB-03.** The grade sheet sends the revision it opened and refreshes it from the successful response. A competing edit returns `CONCURRENT_CHANGE` and preserves the first committed value. The delegate verified 13 grade store checks, 109 WPF grade checks, two HTTP contract checks, and 69 required-mode PostgreSQL 19 checks (including both DB-03 tests). Integration review added monotonic grade revision stamping for updates within the same millisecond or after clock rollback. The coordinator ran the two live PostgreSQL 19 grade concurrency tests, including the fixed-clock case, and the 13 SQLite grade store tests from the shared tree. All 15 passed in Release with warnings as errors.

**NEON-05.** Departed student status, correspondence printing and weekly absence deletion enforce the selected year and cycle. Daily absence writes require the same page access as reads. Timetable audit writes require a writable year, and the reviewed academic read paths enforce matched request and session years while supporting historical-year reads. All 17 new synthetic contracts passed.

**BE-01.** Massar notes and class council writes record their successful replay outcome in the same transaction as their data effects. Synthetic HTTP tests verify rollback after a failed outcome write, retry with the same operation ID, and replay without another mutation. Both tests passed after failing before the fix. The coordinator's combined NEON-05, import, council and grade concurrency server filter passed 27 tests with warnings as errors. Live PostgreSQL commit interruption remains untested. An interrupted in-flight claim and correction nonce restoration are separate follow-ups. A rolled-back notes correction still requires a newly prepared token before retry.

**Integration checkpoint.** The shared solution passed the Release build with warnings as errors. The full server project then recorded 108 passes, zero failures and four optional PostgreSQL acceptance skips. BE-02 remained in progress at this checkpoint.

**BE-02.** Equivalent terminal requests return the already stored outcome. A different status or payload returns `409 CALCULATION_ISSUANCE_TERMINAL_CONFLICT`. The coordinator confirmed the two server contracts and three WPF print-issuance integration tests on the shared Release build, which succeeded with zero warnings and errors. The delegate additionally verified 11 storage/concurrency and 33 client/printing checks. PostgreSQL terminal-transition interleavings and printer hardware remain unverified.

**P1 solution verification.** The post-BE-02 build passed with warnings as errors. Required-mode PostgreSQL 19 passed 69 infrastructure tests and four server acceptance tests. The full Release suite exposed an architecture-check regression in the two NEON-05 absence-delete entry points. Both now check the capability directly before delegating to their shared year-scoped delete operation. The failing architecture check and the related absence service filter now pass (17 total). A full run on the integrated INT-01 tree will verify the final state.

**INT-01.** The owner approved authenticated previews for 15 minutes from issuance by the server, bounded by the issuing session. The server signs the canonical snapshot and persists that canonical representation after validation. The desktop preview carries the token for the displayed snapshot into preparation and prompts for a refresh before invoking the printer if the preview is missing, expired or mismatched. The coordinator reran 16 preview and terminal issuance server tests with warnings as errors. All passed. The desktop delegate reported 156 student profile and 83 pilot/composition checks passing. The final integrated solution verification is underway.

**Final integrated P1 verification.** A Release solution build with warnings as errors passed. All 16 focused server and ten focused desktop issuance tests passed. The complete Release solution suite ran sequentially with standard build output paths and recorded 6,651 passed, eight failed and four skipped (6,663 total). The eight failure names match the December recon baseline exactly. Required-mode PostgreSQL 19 checks passed 69 infrastructure tests and four server acceptance tests on this build. The temporary database was stopped after the run.

**Rollout status.** The P1 implementation through INT-01 has local verification. Hosted execution and branch protection for the PostgreSQL check, office acceptance, and the Phase 4 decision remain outstanding.
