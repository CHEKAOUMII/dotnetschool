# Expose offline package review, publication, export and restore
Status: ready-for-agent
Delivery: implementation returned with worker evidence; parent fixed normalized-summary and export-cancellation findings, final rerun blocked by concurrent15 compilation; see validation/14-agy-package-ui.md
Owner: AGY-CHEKAOUMI-PRO gemini-3.8-flash, thinking_level high (owner-authorized replacement)
Related: 04, 12

Integrate the registered IRulePackageService into the real StageRules settings UI: bounded local JSON read, validated diff/diagnostics, explicit reason/confirmation and atomic publication, read-only revision selection/export, and restore selected prior values through a new preview/publication. Reuse existing styles, dialogs/error handling and providers. Warn about whole-cycle replacement and empty rule categories. Show year/cycle/revision/source/applicability and honest legacy policy unavailability. Display only user-relevant details, not implementation plumbing.

Cancellation, deactivation, destination/session changes and errors must discard pending tokens; never publish after a stale preview. Viewer can read/export allowed data but cannot publish. Historical package writes stay explicitly denied until their separate exact correction adapter is implemented, even though individual historical rule edits are supported. No raw/unsupported absence-risk claim. No new dependencies.

Own package-specific StageRules settings component/viewmodel and actual StageRulesView/ViewModel integration, package file-dialog boundary and ReferenceDataComposition. May add a read-only revision-list API to IRulePackageService/EfRulePackageService for real UI selection; preserve all publication checks. Parallel13 owns RuleSetPayload, EfStageRuleSetStore and grading/results/profile runtime; do not touch them, migrations or main guards. Keep full global AppHostFactory/composition changes minimal and additive if actually required.

Completion requires reachable production DI/XAML commands and behavioral App tests for review/publish/reason/cancel, invalid input, stale context and token disposal, read-only/historical export and restore as new publication. Include a real service-backed integration case where practical. Record validation/14-rule-package-ui.md with exact actual tests and acceptance gaps; no claim of whole04 completion before runtime/historical adapters.

## Comments

Use validation/12-rule-package-publication.md for the actual callable API. Do not accept a fake successful UI-only path as publication. Pure codec checks already pass127 tests; avoid redoing the codec as this task's delivery.

AGY-CHEKAOUMI-PRO completed implementation and verified with 15 focused App tests (all passed) + 44 StageRules regression tests (all passed) + 127 Application package tests (all passed) + 30 Infrastructure publication tests (all passed). Hardened token disposal, empty category warnings, diff formatting, diagnostics localization, and non-current/viewer permissions. See validation/14-agy-package-ui.md.
