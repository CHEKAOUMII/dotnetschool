# Parent implementation review

## W2 — first completed implementation

Actual completion was read through t3_thread_read and preserved in W2-result.md. The parent compared the three owned files against baseline/files, not HEAD, to preserve pre-existing user changes.

Production review: forwarding cts.Token is the required propagation fix. The parent removed redundant cancellation flag writes while retaining the catch/finally snapshot used after CTS disposal. AuditReader changes are documentation-only and match the selected C05 scope.

Test review found a meaningful gap: the new test named rollback asserted an in-memory CommittedFiles list on a fake committer and constructed ImportPipeline without a unit of work. It therefore did not prove database rollback. Several explanatory comments simply restated assertions, and synchronization waits were unbounded.

Parent corrections: the scenario now performs synthetic sentinel writes through the real student repository inside the production unit of work, cancels the active second file, and checks persisted rows to prove only the first remains. It also retries the remaining ready files and checks all three persisted once, proving the released preview can be retried. Waits are bounded. The redundant in-memory success list and assertion narration were removed.

Preview semantics were checked in actual source: ImportPipeline calls ImportStageStore.Release on failed/cancelled attempts; Release returns a claim to Pending only when its context revision is still current. The active token is not automatically consumed by a rolled-back attempt. No change to stage ownership/replay rules was necessary.

Compilation and test execution are pending until the other three workers finish, per the shared-build rule. No passing verification is assumed.

## W1 / W3 / W4 review and parent corrections

All four implementations reached completed status and were read through t3_thread_read. W1/W3/W4 reports are preserved. The baseline comparison initially found 18 modified files and the new .gitattributes, all in assigned ownership. No production schema or general closed-year guard was modified.

W1: the supplied ADO maintenance path began its transaction after reading candidates/collisions and ignored affected-row counts. It also joined an existing transaction without a savepoint, allowing partial metadata updates if the caller caught an error and committed the outer transaction. Parent moved transaction ownership ahead of all reads, added rollback-to-savepoint isolation for caller-owned transactions, and counted actual affected rows. The SQL remains restricted to SubjectCode and Assessment on live eligible rows, with a single reasoned D-GB1 allowance. Added a real SQLite trigger failure after one update; a theory verifies rollback both with an owned transaction and with a caller transaction that subsequently commits unrelated work. Corrected the historical-closed-year expectation to YEAR_CLOSED. The pre-cancelled test was renamed to describe its actual coverage rather than claiming mid-operation rollback.

W3: verified DI can supply ITeacherRepository through the existing ActivatorUtilities registration. Parent extracted teacher-name resolution and kept a missing-name display label separate from the name passed to timetable identity lookup, avoiding fuzzy/name fallback using a placeholder. The name must come from the same ID group or a live same-year teacher; no attendance row is mutated. Existing administrative report no-write behavior remains. CompensationSession only adds the existing ICycleScoped marker. The persisted audit regression uses real temporary database infrastructure.

W4: verified SetLesson delegates to SetLessons, which establishes Lesson as the first item or null. Parent removed impossible fallback branches from the new occupancy helper and checks the actual Lessons collection for other IDs. Tests cover allowed self-overlap with Undo and rejection of another activity including mixed occupancy. The clear dialog uses owner/default No and explicit RTL alignment. XAML edits are limited to approved spacing and relocating the roster border style into the shared dictionary; the design-rule allowlist is unchanged.

Docs guard: corrected the audit header so it promises a Restored audit only for audited entity types. D-GB1 was updated to describe read/transaction and savepoint ownership accurately.

Independent fixture hash verification: all ten pinned JSON payloads match the existing manifest without expected-hash regeneration. permissions.json intentionally keeps its pinned CRLF bytes through a scoped override.

The first targeted build found analyzer CA1859 on the new private teacher-name helper's concrete List caller. Parent changed its parameter type to List and restarted the targeted command. No test result is assumed until the run completes.

Targeted retry: Application passed 30 tests (daily-report regressions and golden manifest). Infrastructure test compilation exposed a missing Domain.Grading import for CycleCodes in the new audit regression; parent added it. App passed 106/107 targeted tests, with the retry phase of the new cancellation scenario timing out. Investigation showed the test used cancellation-registration ordering to release its gate, which is not guaranteed: the wait can observe cancellation before that registration runs. Parent replaced this with an explicit completion gate released before the retry, preserving cancellation as the first attempt's only exit and real persisted-row rollback assertions. No production timeout workaround was added. The failed groups are being rerun after these test fixes.

Final targeted reruns passed: 31 Infrastructure tests covering backfill, its bulk-write policy and persisted compensation audit; 7 App batch tests including active cancellation, real rollback and successful retry. The other 106 App targeted tests previously passed, including timetable interaction, design rules, resources and composition. Application's 30 targeted tests passed. Full solution validation started against the compiled final source, using --no-build --no-restore; outcome is pending.

The first broad validation passed Domain (239) and Application (2,055), then exposed ImportReportsGradeBackfillFailure: the new direct write surfaced SqliteException where the existing importer diagnostic contract expected DbUpdateException. The parent stopped that identified validation process tree after the confirmed failure, preserved the existing regression unchanged, and wrapped only ADO write DbException in DbUpdateException while retaining its inner cause. Cancellation remains OperationCanceledException. The new rollback theory now asserts the wrapper and original database cause. A focused backfill/importer compatibility run precedes a fresh complete solution run; the interrupted run is not reported as passed.

## Final verification and disposition

The focused compatibility run passed 31 tests. A fresh full solution command then rebuilt all projects and completed all four test projects: Domain 239, Application 2,055, Infrastructure 1,141, App 1,217. Total: 4,652 passed, zero failed, zero skipped. All original TRX files report Completed, with no errors, timeouts, aborted or unexecuted tests. The interrupted first broad run is excluded from this total.

The final source/configuration hashes were rechecked after testing and all 19 match the pre-run snapshot. Comparing all 1,223 captured baseline files still gives exactly 18 modified existing files and zero new deletions; .gitattributes is the sole new implementation file. The user's pre-existing edits were retained.

Disposition: the authorized plan is implemented and reviewed, and automated validation passes. C05 is explicitly a documentation correction: composite-key restore is still unsupported. The native RTL confirmation has source review, not a manual GUI sign-off. No further worker, commit, push or PR was created. See [implementation report](implementation-report.md) and [validation evidence](validation/test-evidence.md).
