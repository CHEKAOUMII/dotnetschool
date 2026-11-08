# Parent integration review — metadata ledger

Date: 2026-11-04. Raw evidence remains disabled. No commit or PR created.

## Corrections after the delegated handoff

- The first focused run failed because the academic fixture referenced an
  unseeded cycle and section. The harness now seeds its synthetic cycle and the
  test/probe Student leaves its optional section unset. Foreign keys remain on;
  the production schema and persistence guards were not relaxed.
- The solution initially built the out-of-solution probe as Debug during a
  Release build. Added the probe under the solution's tools folder with the
  existing Any CPU configurations; removed unrelated platforms inserted by the
  CLI. The test copy target uses the test target framework instead of repeating
  its literal TFM. Actual copied executables were found in Debug and Release.
- Updated the new test expectations to the parent's existing stable
  ImportRollback metadata code and zero row count for a committer-level refusal
  without row diagnostics. No fabricated stage-wide rejected count is asserted.
- All probe crash points now terminate the child via Environment.Exit, including
  after data commit. Added a fourth point after the Started insert/SaveChanges
  but before its standalone transaction commit. Shared Started-only expectations
  use a data-driven test.
- Added a real-database regression for a committer writing a Student but
  returning positive committed work with NoneSaved. ImportBatchOutcomes refuses
  that contradictory result, so the data transaction rolls back and the attempt
  is Failed rather than Succeeded without an Imported event.
- A full-suite run timed out one probe under concurrent SQLCipher/build load.
  The crash test collection now excludes parallel fixtures in its assembly.
  The 30-second probe timeout is retained; timeout cleanup waits for the owned
  child with a separate bounded five-second token. All durable-state assertions
  remain enabled. The complete corrected Infrastructure rerun passed. Its
  definition follows the existing WPF collection naming convention; a CA1711
  naming error was fixed before the final zero-warning Release build.

## Disposition of the implementer's static findings

1. Cleanup can leave Started unresolved: retained deliberately when finalization
   fails; the original caller error is preserved. A conditional update returning
   false may also mean another terminal completion already won. No automatic
   failure or replay is inferred from Started.
2. Stage-wide rejection overcounting: corrected during parent integration before
   the handoff. Fresh refusal counts diagnostics; committer-level refusal does
   not invent rejected source rows.
3. Started persistence failure: intentionally aborts and propagates before data
   writes, releasing the stage. If no ledger write can commit, no durable attempt
   identity can be promised.
4. Generic DATABASE_ERROR: the parent already changed diagnostic metadata to
   ImportRollback. The original unexpected exception still propagates; the
   metadata code is not a replacement for its cause.
5. NoneSaved with positive commits: fixed and covered by the new SQLCipher
   regression described above.
6. Minimal claim/actor-mismatch refusals: deliberate privacy boundary. No staged
   metadata is borrowed from another actor or guessed from an expired token.
   Own exact-id history can expose a minimal result; scoped lists omit it.
7. Audit identity: preserved for compatibility, especially grade undo. The
   general ledger's typed query is the per-attempt lookup boundary; this wave
   does not redefine legacy audit EntityType/EntityId semantics.

## Executed gates and evidence

- [Focused SQLCipher log](wave2-infrastructure-focused.log): 26 passed after
  fixture/copy corrections, before the fourth crash point and collection change.
  Covers real data/audit/batch rollback, cancellation, retry and scoped history.
- [Release solution build](wave2-build.log): final source, zero warnings/errors
  after the fourth crash point and test collection correction.
- [Debug solution build](wave2-debug-build.log): zero warnings/errors at that
  same source stage. Copied probe executables checked in both configurations.
- [First full-suite log](wave2-full-tests.log): Domain 85, Application 1,721 and
  App 870 passed; Infrastructure passed 722/723 with the one crash probe timeout.
  [The corrected complete Infrastructure rerun](wave2-infrastructure-full-tests.log)
  passed all 723 with zero failures/skips, including all four child-process
  termination points. The other three project suites were not repeated after
  the test-only isolation/naming correction. Their existing full passes plus
  this corrected run total 3,399 passing tests across the four projects.

## Reproducibility and remaining scope

[Final source manifest](verified-source-final-manifest.json) and `verified-source-final.zip`
capture 1,049 source/test entries, each verified against its archived SHA-256.
This includes the test collection correction and analyzer rename. The earlier
`verified-source.zip` is an intermediate checkpoint. Like the baseline, it excludes
fixtures/fonts/runtime configuration, databases, keys and exports; it is not a
complete runtime or build reproduction. All production changes and unrelated
pre-existing work remain in the shared working tree.

Metadata history has a typed application boundary but WPF still uses its legacy
history view. No executor-exclusion proof was found, so Started is not
automatically marked Interrupted. Per-format throughput/memory benchmarking,
raw policy, evidence capture/expiry/purge, typed input migration and NotesCC/FET
UI decoupling remain separate pending work. Full project completion is not
claimed by these metadata checks.
