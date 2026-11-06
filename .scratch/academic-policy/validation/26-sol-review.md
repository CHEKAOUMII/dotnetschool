# Sol review: historical profile correction not accepted

Date: 2026-11-06. Completed Gemini result read/cancelled. Parent preserved76 source/test files in checkpoints/26-gemini-return-20261106 before edits. Findings below are based on source; no runtime exploit reproduction or26 backend/UI pass is claimed.

## Persisted effect and evidence findings (P1)

1. ProfileCorrectionPlan.RequireCompletedAsync reads storedUpdatedBy/CreatedAt/UpdatedAt (returned lines258-260), checks identity/content/deletion and a time window, then copies these values into savedRow (301-311). UpdatedBy is not compared with the confirmed actor; new CreatedAt is not validated against an independently permitted stamp. Allows omits them for added rows and skips actor/timestamp equality for modified rows. Completion-time SQL/trigger changes can become expected final state. Derive business expectations from frozen trusted before-state/request/actor, validate every scalar before freezing only legitimately generated metadata, and exercise SQL plus tracker-reload mutations.

2. The plan computes postStateHash from profileData.Id before a new row is added (lines65-77): that Id is0, but the final audit fingerprint includes it. AfterJson cannot describe the actual inserted row. Reconcile generated identity and truthful frozen evidence atomically. Do not remove identity from old-state fingerprints or learn unchecked business values. If genuine identity materialization needs narrow multiple-save phases, document that justified implementation adjustment and retain exact phase checks/rollback instead of claiming a false one-save hash.

3. Completion/final verification reads only the target row and its own audit ID. It does not freeze/compare a before-scope to detect extra same-type audits or other profile tabs changed/inserted by SQL/trigger after the pending gate. Require exact promised scope, other-tab/risk preservation and no unrelated pending writes; do not build a generic database-diff engine or copy sensitive scope data into logs/audit.

## Actual UI findings (P1)

ProfileTabCorrectionEditorView.xaml37 binds ContentControl to ProposedTab, but no implicit DataTemplate for any of the five tab ViewModels exists in App XAML. Programmatically changing typed properties in tests does not establish rendered fields. The only new StudentProfileView button has no tab parameter/selector; BeginHistoricalCorrectionAsync defaults to economic, leaving the other four tabs unreachable from that action.

Deliver real typed controls for all five tabs and a human selection surface. Show authorized previous/proposed values with Arabic field labels plus student/year/cycle/tab and consequences. Count-only DescribeChanges is not that review. Ordinary historical fields/SaveAll remain read-only; no raw JSON/hash editor or weakened printing/history. Verify actual WPF rendered controls and bindings.

## Backend validation and test-phase findings

EfProfileCorrectionStore.ApplyAsync ignores the old sanitizer failure before comparing sanitizedOld, as does the plan. UI invalid-tab state cannot protect direct calls or corruption after loading. Refuse corrupt persisted old tabs without including payloads in errors/logs.

FinalCommitReReadsAndRejectsDatabaseTamper starts another SQLite writer while the outer transaction is active and disposes confirmation before outer commit. It can fail on locking or confirmation lifetime rather than the intended effect gate. NestedSavepointRollbackRestoresStateAndAllowsRetry also disposes its successful confirmation before commit. Keep the successful confirmation active THROUGH commit, tamper via the actual ambient context/transaction, assert hostileReached and the intended failure phase, and verify rollback plus preserved caller work. Add meaningful audit failure/extra effect/actor-role-cycle/session drift/replay/corrupt-old and generated-hash cases. Do not assert an arbitrary earlier exception as coverage.

## Parent changes and actual gate

Parent merged ONLY optional AcademicWriteIntent.ProfileTabKey and structural DbContext.ProfileCorrectionPlans tracking/final loop plus RuleRevisionPublisher rollback restoration of that collection. Profile authorization, ClosedYearBackstop dispatch and DI activation remain unmerged pending repair. Preserve parent-owned shared files and provide revised narrow hooks as a patch.

Parent fixed three captured.Year references to CorrectionContext.SchoolYear, aligned SavedAuditState.ActorUserId with the entity's nullable type and removed empty RegisterAudit/calls (CA1822). No business validation was relaxed.

Latest normal Release solution build (--no-restore -m:1 -warnaserror) failed15 errors across26/active27: pending structural teacher-plan lists, nonexistent TeacherTeachingAssignments DbSet, nullable audit state and empty-method analyzers.26's nullable/no-op errors were repaired after that run;27 received live compile coordination. No stale no-build test, source substitution or analyzer suppression was used. Normal build and guarded26/package/printing regressions remain required after actual repair/integration. The earlier28 normal Application78/64 overlapping passes do not validate these paths.
