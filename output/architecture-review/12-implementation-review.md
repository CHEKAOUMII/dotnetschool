# Reviewed repairs — 2026-11-16

The claim assessment is in [11-claim-validation.md](11-claim-validation.md). It covers all 20 P1 findings and selected lower-priority claims, not all 113 original findings.

Eight bounded findings were implemented after source validation, followed by a repair of four XAML violations discovered by the full test run. OpenCode DeepSeek V4.1 Flash Free at high implemented the initial changes. Its free quota ended during the export task; the owner-authorized antipadar35 / Gemini 4 Hydrogen fallback completed that task and the later XAML extraction. The parent reviewed source and test diffs against a saved pre-delegation file baseline and independently ran verification. All changes remain uncommitted alongside the owner's earlier work.

Other work continued concurrently in this shared checkout, including typography and other page edits and a separate Debug test run. A baseline difference alone therefore does not establish authorship. This report attributes only the explicitly scoped repairs below; other changes were preserved.

## Changes accepted in review

| Finding | Result |
| --- | --- |
| 08 D-01 | Status recording after a successful profile-print spooler handoff uses a lifetime independent of preview cancellation. Pre-handoff cancellation and session/authorization checks remain; actual database failures still produce uncertain confirmation. |
| 08 D-02 | The profile printer adapter submits through the same accepted native dialog, preserving the selected printer queue, ticket and printable area. List printing was already correct and was left alone. |
| 10 OPS-01 | Ordinary window close uses the existing 30-second backup bound and cancels the backup token on timeout. Single-backup and restore/relaunch behavior remain. |
| 10 OPS-02 | Normal close awaits a localized backup-failure warning before closing. Error references use the existing safe error presenter; Windows session ending skips interactive presentation. |
| 03 P1-01 | The runtime factory no longer suppresses pending-model-change detection. A test checks the production model against the latest snapshot and applies the full migration sequence. No migration/model/snapshot changes were needed. |
| 10 OPS-04, precedence portion | The host uses its default configuration provider order; duplicate late JSON/CLI registration was removed. Production-host tests verify environment overrides JSON and CLI overrides both, while confirming JSON was actually loaded. |
| 06 A5 | Timetable saving translates the expected actor-provider `AuthorizationException` into unauthorized. Unexpected failures propagate to diagnostic handling. Grants and capability rules were unchanged. |
| 08 D-06 | XML/CSV/JSON timetable exports stage and flush bytes in the destination directory before atomic replacement/move. Cancellation before commit and failed replacement preserve an existing destination; cancellation after commit does not falsely report an unsaved export. A newly raced-in destination is not silently overwritten. |
| Additional verified XAML gate failure | Extracted the Dashboard label-pill defaults and three Teachers directory styles into loaded `Pencil2.UI` dictionaries. Kept existing setter values, bindings and trigger targets; did not alter the architecture allowlist. |

Documentation now describes DPAPI CurrentUser scope, explicit plaintext development configuration, the unavailable/hidden report renderer, accepted printer selection, post-handoff finalization, shutdown warning behavior and atomic exports. The original architecture reports remain unchanged.

## Review corrections

- Corrected the shutdown test's completion-order assertion to inspect completion of the warning task, rather than merely its start notification.
- Combined duplicate configuration-precedence setup into a theory and used JSON serialization for the temporary configuration file.
- Removed misleading/verbose new comments and corrected the adjacent README claim that plaintext configuration was impossible.
- Reviewed the export stage ownership fix: cleanup owns a stage only after successful file creation, so a failed create does not authorize deleting another file.
- Preserved a numeric-typography setter outside the requested extraction after detecting concurrent workspace activity. Its attribution is uncertain, so it is treated as an unowned change rather than part of these repairs.
- Reviewed tests before relying on their results. No regression assertions were weakened, no skips were added, and no allowlist was expanded.

## Independent verification

| Check | Result |
| --- | --- |
| Release solution build, serial MSBuild, warnings as errors | Passed: 0 warnings, 0 errors |
| Full Domain suite | Passed: 254 tests, 0 failed, 0 skipped |
| Full Application suite | Passed: 2,088 tests, 0 failed, 0 skipped |
| Repair-focused App tests | Passed: 105 tests, 0 failed, 0 skipped |
| New production model/migration-parity test | Passed: 1 test |
| EF `migrations has-pending-model-changes` | No pending model changes |
| Full App suite, before the additional XAML resource repair | 1,372 passed, 1 failed, 0 skipped; the only failure is the XAML architecture rule below |
| Full Infrastructure suite | 1,150 passed, 1 failed, 0 skipped; the only failure is the import-finalization case below |
| Import-finalization case rerun in isolation | Passed: 1 test, 0 failed |
| Entire import-pipeline integration class without competing full suites | Passed: 12 tests, 0 failed, 0 skipped |
| Architecture/theme/view checks and repair regressions after the XAML repair | Passed: 356 tests, 0 failed, 0 skipped |

The initial full App run reported `XamlDesignRulesTests.AppXamlStaysWithinTheDesignRuleAllowlist`: Dashboard had one off-scale padding value and Teachers had three view-local keyed styles. Both XAML files matched the pre-delegation baseline byte-for-byte when the failure was diagnosed. The additional resource extraction is reviewed and the architecture, theme-loading and view-smoke checks now pass in the 356-test post-repair run. The test allowlist was not weakened. The entire 1,373-test App suite was not rerun after this extraction; its initial result and the later focused result are reported separately.

The full Infrastructure run reports `ImportBatchPipelineIntegrationTests.CompletionRefusalInsideTheUnitFinalizesFailedOutsideIt`: expected Failed, actual Started. The import pipeline has a five-second cleanup budget. The case passed alone, and all 12 tests in its integration class passed without the competing full suites. This suggests timing sensitivity, but does not establish the full-run failure's cause or erase it. All results are retained. Import pipeline behavior and its cleanup budget have not been changed.

TRX evidence is in [validation](validation/), including the original claim-check runs and `final-*` / `final-repair-*` verification runs.

The full-suite invocation was not clean: the original XAML failure was repaired and rechecked, while the intermittent import-finalization failure remains an explicit verification caveat. Neither failure was removed from the recorded results.

## Limits and deferred work

- No physical printer was exercised. Tests cover the accepted-dialog handoff and preview/coordinator behavior, not actual paper output.
- Printer submission and database status recording cannot be made atomic. A real database failure after spooler acceptance remains an uncertain confirmation; no physical-print guarantee was introduced.
- Hard crashes or failed cleanup can leave an export stage file in the chosen directory. No crash-residue cleanup journal was added.
- Import mismatch/duplicate policy, raw evidence retention, academic-year permissions, page override authority, key-protocol redesign, branding persistence, broad schema changes, release signing and hidden-module activation were not changed automatically.
- The remaining P2/P3 findings need their own verification before implementation. Passing focused checks is not an endorsement of all claims in the original review.
