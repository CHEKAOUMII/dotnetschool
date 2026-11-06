# Crouton App lane: safe print error presentation — 2026-11-06

Scope: App/StudentProfile print error presentation only. No dotnet/build/test/
format was run by this lane; parent runs the fresh Release build, print/
preview tests and full App suite after the three disjoint lanes settle.

## Baseline addressed

- `MvvmArchitectureTests.NoRawExceptionMessagesInUserFacingRecords`
  (`StudentProfilePrintCoordinator.cs: 5`)
- `MvvmArchitectureTests.NoRawExceptionMessagesInTheUi`
  (`ProfilePrintPreview.cs: 1`, `StudentProfilePrintCoordinator.cs: 13`)

Other baseline offenders listed in `review-fixes-app.log` (issuance-history
view-model, teacher correction files, direct command constructions, async-void
handler) belong to sibling lanes and are untouched here.

## Changes (actual)

### Production (2 files)

- `dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintCoordinator.cs`
  - New required `ICommandErrorSink errors` constructor parameter (after
    `printerAdapter`, before the optional year/clock parameters), null-checked
    and stored as `_errors`. No other signature change.
  - All native `ex.Message` / `lookupException.Message` accesses removed.
    Every catch site now forwards the full exception via `_errors.Describe`
    (classify + log through the real `ErrorPresenter`; `CommandErrorSink`
    delegates to it) and surfaces only `SafeFailureMessage`: the described
    localized safe text/reference, never native text. A cancelled failure,
    which yields no safe text, falls back to the stable Arabic
    "تعذر إتمام الطباعة." line.
  - Ordering/outcome semantics preserved exactly:
    - blank-template spool failure -> safe text, no issuance record;
    - preparation failure -> stable `فشل حفظ تجهيز سجل الإصدار...` prefix plus
      safe text, no dialog/spool, no record;
    - preparation cancellation (`OperationCanceledException`) -> exception
      classified through the sink, then the original stable Arabic cancelled
      copy only (`أُلغيت عملية حفظ التجهيز...`); technical suffix dropped,
      uncertain-preparation lookup/cancelled cleanup unchanged;
    - dialog-open and spool failures -> safe text, `TryMarkFailedAsync`
      failure reason is `فشل ...: {safe}` (no native text in durable reasons);
    - post-spool `MarkSubmitted` failure including cancellation ->
      `SubmittedToPrinter: true`, `PostSubmitDbFailure: true`, uncertainty
      prefix plus safe text. No fake rollback.
    - `TryMarkCancelledAsync` / `TryMarkFailedAsync` now return the safe text
      for cleanup failures instead of native text.
  - Guardrails, frozen frame/hash validation, capability/session checks,
    issuance-key injection only after revalidation, and the printing
    algorithms are unchanged. Internal `throw new InvalidOperationException`
    guards for missing snapshots remain (not user-facing records; still
    classified safely by upstream catches).

- `dotnet/src/Pencil2.App/StudentProfile/ProfilePrintPreview.cs`
  - New required `ICommandErrorSink errorSink` constructor parameter (after
    `actor`, before the optional feedback/caller tokens), null-checked.
  - The escaped-coordinator catch in `SubmitAsync` now describes through the
    sink and notifies only `presented.Message` when the preview is active and
    the kind is not `Cancelled`. No native text reaches the preview; the
    button is still re-enabled and lifetime cancellation is preserved.
  - No change to the routed print/button paths, submission gate, managed
    preview boundary (base `Print` still never called), or closed-preview
    no-feedback rule.

### Tests (3 owned files, real sink harness)

All three use the real `CommandErrorSink` over a real `ResxLocalizer` with a
fixed error id (`TESTID01`) and a collecting Serilog sink (same shape as
`CommandErrorSinkTests`). Existing coordinator constructions route through a
local `CreateCoordinator` helper; the preview `CreateController` helper takes
an optional sink (defaults to the real sink) and its coordinator parameter was
widened to `IStudentProfilePrintCoordinator?`. No existing atomicity/refusal
assertions were weakened; only raw-text expectations were replaced.

- `StudentProfilePrintCoordinatorTests.cs`
  - `PrinterExceptionRecordsFailedStateAndReturnsFailure` renamed/updated to
    `PrinterExceptionRecordsFailedStateAndReturnsSafeFailure`: asserts native
    "Paper jam" withheld from result + stored `FailureReason`, localized safe
    text + reference present, status `Failed` kept, logged `Error` event
    carries the full exception.
  - New `PreparationDbFailureShowsSafeReferenceWithoutTechnicalTextAndNeverSpools`,
    `PostSubmitDbFailureKeepsUncertainSubmissionWithSafeReferenceOnly`,
    `CancelledPreparationKeepsCancelledCopyWithoutTechnicalText` (also asserts
    no log event for cancellation),
    `ExpectedUserFacingSpoolFailureKeepsItsDesignedLocalizedMessage`
    (`AuthorizationException`/`Errors.FORBIDDEN`, no reference id, `Information`
    log), and `BlankPrintFailureShowsSafeTextAndStoresNoIssuance`.
  - `FakePrinterAdapter` gained an optional `PrintException` override.
- `ProfilePrintPreviewWindowTests.cs`
  - New `EscapedCoordinatorFailureShowsSafeTextAndReenablesButton` using a
    throwing `IStudentProfilePrintCoordinator` stub: feedback withheld native
    text, shows safe text + reference, button re-enabled, full exception
    logged.
- `StudentProfilePrintIssuanceIntegrationTests.cs`
  - `SpoolerFailureLeavesTruthfulFailedEvidenceAndNoSubmissionClaim` now
    asserts native "Spooler rejected the document" withheld from result and
    stored `FailureReason`, safe text + reference present, status `Failed`
    and `SubmittedAt` null kept, full exception logged.

## Wiring / parent patch

- Coordinator: no composition edit needed. `AppHostFactory` already registers
  `ICommandErrorSink` (singleton), so the existing transient
  `IStudentProfilePrintCoordinator` registration resolves the new parameter.
- Preview controller: its only production call site
  (`StudentProfilePrintService.ShowPreviewAsync`, not owned by this lane)
  must pass the sink. Narrow parent patch supplied at
  `.scratch/academic-policy/validation/review-fixes-app-print-error-hooks.patch`:
  adds an optional `ICommandErrorSink? errorSink = null` primary-constructor
  parameter to `StudentProfilePrintService` and forwards a real
  `CommandErrorSink` (DI-injected in production; real fallback for unwired
  callers). Nothing else in `AppHostFactory`/`AppComposition` changes.

## Risks and NOT RUN

- NOT RUN by this lane (parent owns all dotnet): no build, no print/preview
  test run, no full App run, no architecture-scan run. No green claim.
- Parent should expect the two print architecture scans to pass for the owned
  files (coordinator 13->0 and 5->0, preview 1->0 raw accesses); the scans
  will still fail until sibling lanes clear their files.
- Behavior notes: `UserFacingException` (`Expected`) messages are still shown
  by design via the classifier (including the `Errors.{Code}` resx path);
  ordinary technical failures now show the localized unexpected/known text +
  reference instead of native text, and stored `FailureReason` no longer
  keeps native detail (the logged exception linked by reference id does).
- Known unknowns: whether the sibling lint/format lane or a stale
  `StudentProfilePrintCoordinator`/`ProfilePrintPreviewController` construction
  exists outside the three owned test files (grep found none; re-verify at
  parent build, and check the parent hook patch hunks for drift before
  applying).
