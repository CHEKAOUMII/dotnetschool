# 20 — Preview route & lifetime repairs (implementation report)

Date: 2026-11-05. Owner lane: opencode/pulse-alpha-free (this task). Sol review pending. Parent remains sole build/test owner; no dotnet build or test was launched in this task.

Status: ready-for-agent unchanged. No commit/push/PR/branch/reset/clean/stash; no dependency changes; no migrations; no schema changes. 18/22/23/24 lanes untouched. Only 20-lane files were created/modified (list below).

## Scope of this wave (delta vs `checkpoints/review-handoff-20261105-184937`)

New production file:

1. `dotnet/src/Pencil2.App/StudentProfile/ProfilePrintPreview.cs` —
   - `ProfilePrintPreviewViewer : FlowDocumentPageViewer` — overrides `OnPrintCommand()` and raises `PrintRequested`; the base `DocumentViewerBase` implementation (which for `FlowDocument` documents opens WPF's own `PrintQueue.CreateXpsDocumentWriter` dialog) is never called. Class `ApplicationCommands.Print` binding (Ctrl+P) and the public `viewer.Print()` both dispatch through this virtual method (verified in WPF main-branch sources `DocumentViewerBase.cs` and `SinglePageViewer.cs`), so every print route of the preview reaches the same recorded submission path.
   - `ProfilePrintPreviewController : IDisposable` — builds the real window/viewer/ طباعة button/history button used by `ShowPreviewAsync`; owns the `ProfilePreviewSubmissionGate`, the `_lifetimeCts` tied to the window's `Closed` event, and the single `RunSubmissionAsync` routine shared by the button, the routed command and `Print()`. `Window` lifetime cancel is linked (per submission) into the token handed to the coordinator; `Dispose()` (called by the service after `ShowDialog()` returns) cancels + disposes the lifetime source; already-issued tokens remain safe for `IsCancellationRequested` reads. No unmanaged fallback exists when the coordinator is missing. `LastSubmission` exposes the in-flight task for test determinism. Feedback (message boxes) routes through an optional `Action<string, string>` seam (production passes none → `MessageBox.Show`); tests record instead of showing modal dialogs.
   - Post-submit duplicate print requests from this preview are ignored (`_submitted`), matching the disabled button; a fresh preview re-arms printing.

Modified production files:

2. `StudentProfilePrintService.cs` — `ShowPreviewAsync` now delegates to `ProfilePrintPreviewController` (no local control tree); `ProfilePreviewSubmissionGate` rewritten from `SemaphoreSlim` to a non-blocking `Interlocked` ticket (CA1001 eliminated without disposal-order hazard; serialization preserved; no suppression); `using Pencil2.App.StudentProfile.Views` retained (the two label converters still used) — see "parent compile findings" below.
3. `StudentProfilePrintCoordinator.cs` — explicit `ct.IsCancellationRequested` recheck immediately before opening the native dialog on the non-blank path (cancels the prepared record, returns "تم إلغاء عملية الطباعة.") and on the blank path (no record exists); comment marks the post-dialog full `ValidateContextAsync` as the mandatory recheck before the external handoff (it first observes the same linked token). No reordering of prior coordinator work; Pulse's prepared-key injection order untouched.
4. `StudentProfileIssuanceHistoryDialog.xaml` — the unverified-evidence `<StackPanel>` gained `x:Name="VerifiedEvidencePanel"` (no behavior change; visibility still `IsSnapshotVerified`-bound) so tests can assert the real rendered visibility.

Modified/new test files:

5. `ProfilePrintPreviewWindowTests.cs` (NEW, `[Collection(WpfUiCollectionDefinition.Name)]`) — exercises the REAL controller/window/viewer/button/command path with an in-memory fake printer; 15 facts: Ctrl+P command routing; public `viewer.Print()` routing; in-flight duplicates (button + command + Print()) submit exactly once with one record and one dialog; close during deferred preparation (printer never reached; record `Cancelled`; no feedback from a closed preview); caller-token cancellation during deferred preparation; two spooler-hook close-after-handoff tests (DB failure → stored record stays `Prepared`, uncertainty feedback suppressed because the preview closed; success → stored `Submitted` + destination retained); stale actor through the routed command refused before any dialog; post-submit DB failure through the button route (button shows the key, warning feedback shown, evidence stays `Prepared`); missing coordinator (no unmanaged fallback; honest warning; button re-enabled); preparation failure re-enables the button with honest failure feedback; blank template prints through the same recorded route and stores no issuance; historical legacy preview prints with its recorded policy identity (`IsLegacy`, `RuleSetId=10`); missing-policy preview stays provisional through the recorded route (`IsProvisional`, null RuleSetId/Algorithm); corrupt-selection history dialog hides the academic evidence panel (`VerifiedEvidencePanel` `Collapsed`) and reveals it for a hash/header-verified selection. No real OS print dialog or spooler is touched anywhere.
6. `StudentProfilePrintIssuanceIntegrationTests.cs` (NEW) — coordinator + REAL `EfCalculationIssuanceStore` on a migrated throwaway plain-SQLite database (chosen boundary; EF encryption plumbing exists in production via `Pencil2DbContextFactory` + `SqlitePragmaInterceptor`/`ApplyKeyAndPragmas` and is NOT replaced or bypassed), with a fake printer capturing at dialog time. Facts: preparation is committed BEFORE the external handoff (rows read from the DB inside the fake dialog are `Prepared`); success stores truthful `Submitted` evidence whose hash matches the stored payload (SHA-256 recompute), whose headers pass `AcademicGradingSnapshot.ValidateHeaderConsistency`, whose actor is the authenticated actor, and whose key appears in the captured printed document (never `(قيد التجهيز)`); dialog cancellation leaves `Cancelled` evidence with no spool; spooler exception leaves `Failed` evidence with the reason recorded, no submission claim. Temp files deleted in `finally`; no live databases.
7. `StudentProfilePrintCoordinatorTests.cs` — the `InMemoryIssuanceStore` double gained `PreparationGate` (awaits before persisting; simulates a slow DB round trip) — additive only; existing tests unchanged.
8. `Views/StudentProfileIssuanceHistoryDialog.xaml.cs` — NOT modified; auto-load on `DataContextChanged` is unchanged by design.

Report: this file (replacing the stale wave contents; the old report inaccuracies are corrected below).

## Parent compile findings from this task and fixes (no suppression)

Parent's normal solution build reached App and reported exactly two 20-lane findings:

1. `StudentProfilePrintService.cs` used `ProfileStatusLabelConverter`/`ProfileRegistrationLabelConverter` while `using Pencil2.App.StudentProfile.Views` had been dropped in this wave — restored it; the converters themselves (`Views/ProfileConverters.cs`) were verified byte-identical to the review-handoff snapshot and their behavior is unchanged. Nothing else from the Views namespace is referenced by the print service.
2. `ProfilePrintPreviewController` ctor had `CancellationToken` ahead of later parameters (CA1068) — reordered to `feedback = null, CancellationToken callerCt = default` as the last parameter; the single production call site and the test `CreateController` helper updated to match (positional order unchanged for the other arguments).

No analyzer was suppressed, no file was reordered for style, and no other lane's files were edited.

## WPF print-route verification (primary sources, read only)

- `DocumentViewerBase` static ctor registers class command bindings via `CommandHelpers.RegisterCommandHandler(typeof(DocumentViewerBase), ApplicationCommands.Print, ..., new KeyGesture(Key.P, ModifierKeys.Control))` → `CommandManager.RegisterClassCommandBinding(...)`; the executed handler dispatches to the virtual `OnPrintCommand()`.
- `FlowDocumentPageViewer.OnPrintCommand()` (FlowDocument path) calls `PrintQueue.CreateXpsDocumentWriter` and `WriteAsync` — i.e. the unmanaged dialog+spool route previously reachable with a preview focused.
- `DocumentViewerBase.Print()` calls the same virtual method.
- Our subclass override therefore covers Ctrl+P (class input binding), `ApplicationCommands.Print.Execute(...)` from any UI, the public viewer `Print()`, and context-menu print items bound to the same command. `ApplicationCommands.CancelPrint` was left untouched and is inert because no `_documentWriter`/`_printingState` is ever created on our viewer.
- A parent-only bubbling `CommandBinding` on the Window would indeed lose to the child's class handler; that is why the fix lives in the viewer subclass itself. Framework behavior was read, not exercised against a live printer.

## Documentation corrections (requested by Sol)

- EF encryption plumbing DOES exist: `Pencil2DbContextFactory.cs` has `SqlitePragmaInterceptor` with `ApplyKeyAndPragmas`/`ApplyKeyAndPragmasAsync` and an `encryptionEnabled` constructor parameter (used by encrypted grade-correction tests). The issuance integration test deliberately uses a plain migrated temporary SQLite as its boundary; that is a chosen test boundary, NOT missing production encryption. No new encryption engine is requested or added.
- Store-level `DocumentSchoolYear == DataSchoolYear` remains enforced only at the actual App preview boundary (`HasMatchingSchoolYear`/frame validation), not inside `EfCalculationIssuanceStore.PrepareAsync`. This wave does NOT invent a second document/data-year policy and does NOT rewrite any legacy evidence; the store-level guard is unchanged.
- This wave (like the previous one) changes no unrelated production paths, storage schema, migrations, entitlements, or other lanes' code; the coordinator order and history masking were preserved.
- "Submitted to printer" wording is retained; nothing claims physical delivery. Post-spool DB failure remains `PostSubmitDbFailure` with honest "وصل المستند إلى قائمة انتظار الطباعة..." semantics, never a rollback conflation.
- Legacy/historical/blank/provisional printing stays supported and is covered through the recorded UI route.
- No unrecorded fallback printing exists: missing coordinator → honest warning, zero printing.

## Tests NOT RUN (explicit)

No `dotnet build`/`dotnet test` was launched in this task. Everything below is source + tests delivered for parent/Sol validation:

Suggested commands for the parent (after18/22 lanes land or alongside the App validation):

```powershell
dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q
dotnet test dotnet/tests/Pencil2.App.Tests -c Release --no-restore --filter "StudentProfile"
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests -c Release --no-restore --filter "CalculationIssuanceMigrationAndStorageTests"
```

The `StudentProfile` filter includes `ProfilePrintPreviewWindowTests`, `StudentProfilePrintIssuanceIntegrationTests`, `StudentProfilePrintCoordinatorTests`, `StudentProfilePrintServiceTests`, `ProfilePreviewSessionTests`, `StudentProfileIssuanceHistoryTests`.

## Not verified end-to-end

- The new WPF harness paths (window/command/close) have never executed; binding visibility is asserted via `UpdateLayout()` + `FindName`, not via rendering.
- The integration test's "preparation precedes handoff" capture runs against a real migrated SQLite — never run.
- xUnit analyzer compliance of the new files (await/CA analyzer rules) is by review only; the Release `-warnaserror` build is the arbiter.
- The history dialog auto-load is `async void` (pre-existing); tests are deterministic because all stub store tasks complete synchronously.
- `PrintQueue`/XPS paths were read, not executed; no real OS printer interaction is claimed anywhere.

## Concrete remaining gaps

1. Parent must run the build + the two filters and report actual counts (this task claims no pass).
2. `.scratch/academic-policy/checkpoints` regeneration for this wave's parent handoff (parent owns checkpoint bookkeeping).
3. Sol review of the new controller/viewer seam, the XAML `x:Name` panel, and the CA1068/CA1001 resolutions; parent owns the final "submitted-to-printer wording" copy check.
4. Whole-feature acceptance still open for20 (blocked on24/final gates and parent integration validation).
5. The `ApplicationCommands.CancelPrint` route remains intentionally unhardened (inert); if it is ever wired to anything, it must also flow through the recorded path.
6. Test hygiene: `ProfilePrintPreviewWindowTests` intentionally opens real windows in the STA UI collection; keep it in the WPF collection and do not parallelize.
7. `CloseAndDispose` suppresses post-close feedback by design; any future product requirement to notify after close must be an explicit product decision, not silently added.

## Acceptance mapping (issue20 bullets → state)

- Unrecorded WPF print route → closed: all preview print paths funnel through the recorded coordinator/gate (viewer override), verified by new routing tests (NOT RUN).
- Window lifetime ↔ pending submission → tied (`Closed` → lifetime CTS cancel; per-submission linked token; rechecks before dialog and before handoff; post-spool close keeps honest stored records).
- Missing coordinator → no unmanaged printing; honest warning.
- Production-path UI/integration tests → delivered (15 UI-route facts + 3 migrated-EF integration facts); NOT RUN; claims only after parent/Sol run.
- Double-click serialization without disposal hazard → retained + simplified gate (CA1001 resolved; no serialization removed).
- Exact prepared key in submitted document → asserted through the UI route and the EF integration boundary.
- Post-submit DB failure/uncertain evidence → asserted through button route and spooler-hook close (record stays `Prepared`; no fabricated rollback).
- Cancellation evidence (caller token, OCE-style store cancel) → truthful `Cancelled` records, no handoff.
- Historical/blank/legacy/provisional printing → exercised through the recorded UI route.
- History invalid-selection evidence hiding → real dialog test asserts panel visibility (hash-mismatch corrupt selection → Collapsed; verified selection → Visible).
- Enc migration boundary: plain migrated SQLite chosen; encryption plumbing documented as existing, not reimplemented.

## Files changed in this wave (exact)

- `dotnet/src/Pencil2.App/StudentProfile/ProfilePrintPreview.cs` (new)
- `dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintService.cs` (edit)
- `dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintCoordinator.cs` (edit)
- `dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileIssuanceHistoryDialog.xaml` (edit)
- `dotnet/tests/Pencil2.App.Tests/StudentProfile/ProfilePrintPreviewWindowTests.cs` (new)
- `dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfilePrintIssuanceIntegrationTests.cs` (new)
- `dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfilePrintCoordinatorTests.cs` (additives only)
- `dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfilePrintServiceTests.cs` — NOT touched this wave
- This report; issue20 Delivery/Comments updated.

No other files were created or modified by this task.
