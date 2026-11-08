# Parent verification notes

These are incremental notes, including earlier pending states and discarded hypotheses. The final consolidated_review_report.md, traceability_matrix.md, and test-evidence.md are authoritative for the completed review.

## R3 imports (reviewer finished; verification in progress)

The raw reviewer report is preserved in R3-imports-raw.md. Its descriptions of AGENTS.md, domain.md, and GLOSSARY.md contain details that those files do not contain. It also marks ADR-0002 approved although that ADR is proposed. Several source paths, method signatures, and quoted snippets are inaccurate. Treat the raw report as leads to verify, not established facts.

- R3-F1: The actual subject SaveAsync accepts only mapping tuples and a token. It reads the current document inside IUnitOfWork, updates that fresh document, then passes both its Revision and GenerationId to UpsertAsync. Thus the reported overwrite of unrelated structural changes made before the transaction is unsupported. The absence of a review-bound destination/generation may still allow stale mapping intent; the root must establish a reachable trigger before promoting that narrower concern.
- R3-F2: Confirmed at ImportCenterViewModel.Batch.cs:763-785. The UI stores a linked CTS in _batchCts; CancelBatch cancels it, and the loop checks it between files, but the active pipeline CommitAsync receives the outer ct. GuardedSyncCommand is being checked to verify Cancel remains executable during the batch. Severity and final verification remain to be consolidated.
- R3-F3: Source search confirms no production assignment of ImportBatchStatus.Interrupted. The quoted four-value enum and quoted ADR sentence are inaccurate: the enum has eight values; ADR-0002 is proposed, and recovery must prove executor termination and absence of a terminal commit. Do not adopt the suggested unconditional Started-to-Interrupted sweep. Check delivery scope before calling this a defect rather than an explicit partial-delivery gap.
- R3-F4: Section error constants exist but do not alone establish a behavioral defect. Preserve unresolved source groups if that is the intended post-import mapping workflow; no finding for unused constants alone.

The root started one solution-wide dotnet test command with --no-restore. Its exec session is 32416. Results and any failure will be recorded separately; no passing tests are assumed.

R3 follow-up checks:

- GuardedSyncCommand at PageViewModel.cs:111 delegates CanExecute to the supplied predicate and does not impose IsBusy. CancelBatchCommand uses IsBatchRunning; the cancel action is reachable while the import runs.
- ImportCenterBatchTests.cs:243 cancels in the committer's AfterCommit hook and verifies stopping between files. This does not cover cancelling the active commit token.
- Import-boundary delivery status explicitly says: "no proof of cross-process executor exclusion means Started stays unresolved" and "No automatic interruption marking or replay is implemented." The spec similarly requires leaving an attempt unresolved without exclusivity proof. R3-F3 is an acknowledged delivery limitation, not a new verified defect. The proposed unconditional recovery fix is unsafe.
- R3-F1 is rejected as stated: the saved JSON is freshly loaded inside the unit of work, so unrelated edits preceding that read are preserved. A review-bound subject mapping contract may be worth evaluating separately, but no concrete reachable overwrite of unrelated structural state has been demonstrated.
- R3-F4 is excluded from actionable findings: unused diagnostic constants do not prove that the intentionally unresolved section-mapping workflow is broken.

## Test evidence so far

## R1 / R4 / R5 verification in progress

Raw reports are preserved separately. R1 reports that its persona and standard reads were denied outside the workspace; under EGM this is incomplete protocol coverage, not a clean EGM stage. No replacement agent has been started. Several summaries also invent contents of GLOSSARY.md and use incorrect source paths; the root is checking actual code.

- R1-F4 rejected: repository search finds a single AddCorrectionStores invocation, in AppHostFactory.cs:163; AppComposition does not invoke it.
- R4-F1 rejected: both correction entry points already wrap their work in _unitOfWork.ExecuteAsync (FetTeacherMappingService.cs:350, FetSectionMappingService.cs:285), before ExecuteAtomicallyAsync. AmbientDbScope.Lease borrows an active unit context with ownsContext:false. The alleged independently committed/disposed contexts do not occur on these entry paths.
- R1-F2 and R4-F2 are duplicate claims about the same incomplete plan snapshot. The root confirmed the missing FET sublist but is checking plan disposal and rollback reachability before deciding whether the claimed residual failure is real.
- R4-F3 not established: LookupSeeder explicitly queries the lookup catalogs with IgnoreQueryFilters. The proposed user delete/recreate paths were not demonstrated; natural-key constraints alone do not prove a defect.
- R4-F4 source fact confirmed: AuditReader.RestoreAsync returns false for composite keys. Actual supported caller/entity coverage still needs checking before deciding severity.
- R4-F5 source fact confirmed: CompensationSession has CycleCode but lacks ICycleScoped, so ordinary compensation audit plans get null cycle. The asserted cycle-filtered query impact is not established because AuditReader's current API has no cycle filter.
- R5-F1 as a null-input NRE does not respect the declared contract: StaffAttendanceSaveRequest.TeacherName is non-nullable. Empty names with IDs remain an edge case to trace; do not label an invalid null argument as a proven UI crash.
- R5-F2: production EF backstop rejects historical compensation changes. The missing earlier application guard does not establish an authorization bypass or production data corruption. Evaluate it only as an early-validation concern if a concrete user-facing failure is shown.
- R5-F3: DailyReportService includes TeacherId-only absence rows in the initial grouping but then skips groups whose first TeacherName is empty. This source-backed omission requires checking legacy/import and service input reachability.
- R5-F4 rejected: TagNoteService.DeleteAsync already validates noteGroup and requires Capability.StaffWrite.
- R5-F5 rejected: ResolveScopeAsync explicitly documents and implements session-year and actor-cycle precedence, per D-RF21. The proposed reversal would alter the intended read-scope contract.

Additional source checks:

- R1-F1 has a real underlying path despite inaccurate quoted code/path: Data/Grades/GradeAssessmentBackfill.cs loads all uncanonicalized grade rows across years and calls SaveChangesAsync after mutating them. The production factory installs the calendar snapshot accessor; ClosedYearBackstop does not allowlist GradeRecord. StartupCoordinator catches backfill exceptions as best effort. Evaluate as a backfill compatibility defect, not the quoted missing Subject property or alleged interceptor class.
- R4-F4 is a limitation of the public IAuditReader restore contract, which claims all soft-deletable entity types. No current WPF audit restore caller was found, so the raw report's administrator UI scenario is not established. Keep this distinction explicit if included.
- R5-F3 can occur with a valid non-nullable input: StaffAttendanceService.Validate permits TeacherId > 0 with TeacherName == string.Empty; SaveAsync stores that empty name unchanged. No-timetable manual entry can be acknowledged, and timetable queries support ID lookup. The daily report then drops the absence. Do not require invalid null arguments to show this omission.

## Test evidence so far (continued)

## R2 / R6 verification in progress

- R2-F1 duplicates R1-F2/R4-F2. Failed service calls normally unwind the owning EfUnitOfWork and dispose the context; unfinished FET plans remove themselves in Dispose. No existing recover-and-reuse caller has been demonstrated, so the snapshot omission is a hardening opportunity, not a proven production rollback failure.
- R2-F2: CanCorrectHistoricalYear alone does not check session scope, but the cited year fields are read-only and page activation takes the session school year. Context changes cancel editors, and CorrectionExecution.Prepare refuses mismatches before the confirmation dialog. No current UI path matching the raw report's claimed sequence is established.
- R2-F3: cross-cycle staff policy was asserted without proving it. Migration decision Q9 explicitly retains no cycle filter on performance teachers/tags/compensation, and D-SA2 explicitly permits ID-only compensation SetDoneAsync to retain capability checks with the database backstop. Do not call the missing early year guard a new bypass. A broader staff policy change needs an explicit contract, not assumptions.
- R2-F4: self-comparison still calls confirmation validity checks; the raw report acknowledges downstream exact-target verification. No reachable incorrect write was demonstrated. Do not promote code shape alone to an authorization vulnerability.
- R2-F5 duplicates the earlier application-guard concern; no bypass of the production backstop or unauthorized real caller was established.
- R6-F1 source-backed: teacher-tab PreviewEmptyTarget checks occupied grid cells without excluding the moving activity, even though Workspace.PreviewMove replaces that activity in its candidate list. A two-slot activity at H2-H3 shifted to H1-H2 has an empty target start but self-overlap at H2; the UI blocks a move the workspace can allow.
- R6-F2: screen lookup supports raw key and Teacher identity key/name aliases; print lookup uses raw key only. The claimed teacher-ID matching is absent from GetTeacherLessons. Check whether the richer identity scenario can actually arise from supported serialized documents before promoting it.
- R6-F3 rejected as stated. An offscreen WPF ContentPresenter with an explicit DataTemplate produced one visual child and the template TextBlock for both null and non-null Content. This directly contradicts the claim that WPF suppresses explicit ContentTemplate evaluation on null content. An initial standalone unstyled ContentControl produced no visual children, which is not a valid proof of missing application headers.
- R6-F4 source confirmed: OnClearSelected uses MessageBox.Show without RTL/right-alignment options or the shared confirmation service. Downgrade to a presentation consistency nit; modal confirmation is intentional and no dispatcher failure is shown.
- R6-F5: the session stores one workspace, not a cache of old workspaces. An unhooked event between otherwise unrooted old objects does not establish a memory leak. No retained-root path was demonstrated; exclude the asserted permanent leak.

## Final verification

All six requested tasks completed. R1 and R4 reported inaccessible persona/standard reads; those EGM rubric checks remain incomplete. No additional/replacement reviewers were launched.

The complete solution run exited 1 with 4,633 passed, 2 failed, and 0 skipped. Infrastructure passed 1,133 tests; App passed 1,212 and failed its XAML design-rule assertion. Application's sole failure was the independently diagnosed CRLF byte-hash mismatch. Full details are in test-evidence.md.

C04 was reproduced against local application objects: WorkspaceAllows=true, UiAllows=false, with the consecutive-empty-slots error and DraftDirty=false. The isolated WPF ContentPresenter probe contradicted the R6-F3 null-content premise. Results are preserved in runtime-probes.json.

The final seven retained source items are C01–C04 (behavior) and C05–C07 (limited API/metadata/presentation nits). All 29 raw IDs are accounted for in traceability_matrix.md. No raw security/data-corruption allegation is adopted without a demonstrated path.

- Domain: 239 passed, no failures or skips.
- Application: 2,049 passed, one failure, no skips. GoldenManifestTests.ManifestPinsEveryFixtureBySha256 fails for student-averages.json.
- Independent byte-hash check shows this is checkout line endings: working-tree SHA-256 is 0eeee3be48d59304f5a2322d34f883dfc12679987d310e64a5b00dbcf80c6245; the expected/HEAD SHA-256 is d5b9c037f358905b7bdb8e18cd44a08dbf1636b622b6cb73af13621ea915a4fe. Normalizing CRLF to LF in memory produces the expected hash. This is not evidence that grade outputs changed. No fixture or manifest was modified.
- Infrastructure and App are still pending in the single full-solution command; do not infer their outcome from the earlier project results.
