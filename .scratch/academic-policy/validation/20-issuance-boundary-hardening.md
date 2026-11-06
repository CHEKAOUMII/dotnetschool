# 20 — Issuance boundary hardening (implementation report)

Date: 2026-11-05. Owner lane: opencode/pulse-alpha-free (this task). Sol review pending. 22 self-reports its CA1716 repair (absenceDate) as done; its retained source was not edited by this lane. 18's retained source was not edited by this lane.

Status: ready-for-agent unchanged. No commit/push/PR/branch/reset/clean/stash; no dependency changes; no migrations. 18/22 own their files; only 20-lane files were edited: the StudentProfile print service/coordinator/history/view model/dialog were touched, plus the two 20-lane App test files. No absence/FET/grade files were modified.

## What changed in this wave (session delta vs free-handoff checkpoint)

Working tree was identical to `.scratch/academic-policy/checkpoints/free-handoff-20261105-162613` before this wave (verified byte-level on all 18 20-lane files). This wave changed exactly five files:

1. `dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintCoordinator.cs` — the prepared issuance key is now injected into the submitted FlowDocument only after every pre-spool failure/cancellation path (post-preparation revalidation, native dialog, post-dialog revalidation) has cleared, immediately before the OS spooler call. Previously it was injected before the post-preparation "re-check", so a cancelled/failed pre-spool attempt left the preview document carrying a cancelled record's key. Cancellation keeps the neutral `(قيد التجهيز)` placeholder; the submitted document carries exactly the record that was prepared.
2. `dotnet/src/Pencil2.App/StudentProfile/StudentProfileIssuanceHistoryViewModel.cs` — new `IsSnapshotVerified` (`SelectedSnapshot is not null`) with `[NotifyPropertyChangedFor]` on the snapshot property. The history dialog now binds evidence visibility to this property.
3. `dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileIssuanceHistoryDialog.xaml` — the academic evidence panel (document year, rule review, algorithm, reference date, general/term averages, passing/mention, the subject averages panel) is wrapped in a panel collapsed unless `IsSnapshotVerified`; مرجع الإصدار / حالة الإرسال rows and the stored hash remain visible, along with the crimson `SnapshotErrorMessage`. Blank records selected now also hide the evidence panel (previously they silently showed record headers as if they were verified evidence).
4. `dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfilePrintCoordinatorTests.cs` — removed a stray `[Fact]` duplicated over a `[Theory]`. Extended the double-click/gate suite and the two fakes it needs: `InMemoryIssuanceStore.PreparationStarting` (simulates context drift during the DB-preparation await; used by the new preparation-drift test) and `FakePrinterAdapter.ShowDialogHook` (drift during the native print dialog; used by the new dialog-drift test). New facts: preparation-time drift aborts before printer/dialog and cancels the prepared record; dialog-time drift aborts before `PrintDocument` and cancels the record; a document built from a different frozen capture is refused with the key/document mismatch; active school-year drift between frame capture and submission refuses before the printer with zero records; two forged-frame forgeries (tampered snapshot `GeneralAverage`; invalid 64-char hex `GradingSnapshotHash`) refuse with the dedicated content/fingerprint messages before the printer. Existing `DialogCancellationRecordsCancelledStateNoSubmitted` now also asserts the visible preview keeps `(قيد التجهيز)` and never contains the cancelled record's key after my injection-order change. `ExactPrintedAcademicSnapshotMatchesPrintedValuesAndOmitsSensitiveData` now asserts the submitted document text contains the prepared key and does NOT contain `(قيد التجهيز)`.
5. `dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfileIssuanceHistoryTests.cs` — added `CorruptSnapshotPayloadWithMatchingCorruptHashIsNotVerified` (deserialize-failure branch; previously only hash-mismatch and header-mismatch paths were tested) and `BlankRecordSelectedShowsNoAcademicEvidence`; extended the verified-selection, hash-mismatch and header-mismatch tests with `IsSnapshotVerified` assertions. History tests still only exercise the `Authorized*` store seam with an actor provider.

No production code paths, storage schema, migrations, menus, entitlements, or other lanes' files were changed.

## Commands actually run and results

1. `dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q` (before any edit) → **FAILED**, 48 errors (unique 47+1 duplicated), all in other lanes' Infrastructure files:
   - 18 — `Data/FetMappingCorrectionPlan.cs`: IDE0011 (braces) at lines 136, 147, 154, 175, 187, 194, 217, 235, 244, 253, 266, 273, 284, 290, 305, 307, 314, 320, 333, 341, 345, 356, 378, 433, 435, 451, 465, 475, 498, 513, 514, 528, 537, 540, 547, 571, 581, 582, 583; CA1859 at 207 (`Register` returns `IDisposable`).
   - 18 — `Data/EfFetMappingCorrectionPlanScope.cs`: CS1503 at 53/54 and 94/95 (`DateTime` vs `IEnumerable<FetTeacherMappingPlanItem>` / `FetSectionMappingPlanItem`); first run also CS0120 at 111 (`FetMappingCorrectionPlan.RequireCompletedAsync` called statically instead of as an instance).
   - 22 — `Repositories/EfAbsenceCorrectionStore.cs`: CS0103 at 147/207 (`AuditLogEntry` not in scope — type is `Pencil2.Infrastructure.Audit.AuditLogEntry`; no `using Pencil2.Infrastructure.Audit`); CS0246 at 205 (`EntityEntry` not found — type is `Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry`; no `using Microsoft.EntityFrameworkCore.ChangeTracking`). CA1716 `absenceDate` repair itself passed (Application compiled — see below).
   - Application project passed with zero errors (this is how the build progressed into Infrastructure).
   -0 `Pencil2.App`, all test projects never reached: nothing was built or test-run this wave.
2. Same command again after my edits → **FAILED IDENTICALLY** at the same other-lane Infrastructure files (47 errors; CA0120 unchanged from first log at EfFetMappingCorrectionPlanScope.cs:111 absent — incremental difference only). Zero new errors from any 20-lane file. No third launch was performed.
3. `git diff --no-index` of my five touched files against the free-handoff checkpoint — only the intended hunks (listed above).
4. XAML well-formedness check of the dialog via PowerShell `[xml]` parse → OK.
5. Roslyn `csc.dll` syntax-only parse of the four changed App source files and the two changed test files → only CS0246/CS0234/CS0103/CS0518 (missing references), zero syntax errors. This is NOT a semantic/build verification; App cannot build until Infrastructure builds.

## Not run (explicitly)

- `dotnet test` filters for App `StudentProfile|ProfilePreviewSessionTests` and Infrastructure `CalculationIssuanceMigrationAndStorageTests` — blocked: test assemblies cannot build while Infrastructure does not. Expected under parent-22/18 ownership pending their repairs.
- No build reuse, no `--no-build` outputs, no caching used as verification.

## Acceptance mapping (issue20 bullet -> state)

- Immutable frame before any await/window: retained from Luna/parent (capture before identity await; preview-side re-checks). Untouched.
- Validate actor/roles/cycle/login/context generations after identity await/preparation/native dialog and immediately before submission: pre-seeded `ValidateContextAsync` (post-identity in preview prep; pre-submit; post-preparation; post-dialog) — retained; immediately-before-spool is the post-dialog check with no intervening await.
- Bind nonblank student/data/document year and grading payload: `ValidateAcademicContent` (unchanged this wave).
- No wrong-year heading/fake missing algorithm or revision: FlowDocument heading/data-year rows come from `FrozenPrintContent.DocumentSchoolYear`; provisional/missing policy rows add no rule/algorithm/revision (retained). Unchanged.
- Key/document equality: `ReferenceEquals(document.Tag, frame.Frozen)` refused submission retained; new test `DocumentFromADifferentFrozenCaptureIsRefusedBeforePrinter`.
- Prepared key/values appear on submitted FlowDocument: retention via injection at step 8 (new) + `ExactPrintedAcademicSnapshotMatchesPrintedValuesAndOmitsSensitiveData` extended (`Contains(key)`, `DoesNotContain("(قيد التجهيز)")`).
- Double-click serialization: retained gate; prior tests (`Produced double click` behavior) untouched.
- Pre-spool DB failure/OCE does not submit: retained + new `SessionDriftDuringDatabasePreparationAbortsSubmissionAndCancelsRecord` (OCE-driven preparation path previously `DbFailureOrCancellationBeforePreparationPreventsPrinterHandoff`).
- Post-submit DB failure/OCE surfaces honest uncertainty, keeps Prepared evidence, no rollback conflation: retained; tested via `PostSubmitRecordingDbFailureOrCancellationKeepsSubmissionUncertain`.
- Storage immutability of frozen headers incl. forged OriginalValues/IsModified, soft/hard delete, reopen/invalid/concurrent transitions, hash/header-consistency of payload headers: retained parent/Luna guard + existing 7-case migrated storage tests (not executed this wave — build blocked).
- Corrupt/hash-invalid snapshot never shown as verified evidence: history VM now masks academic panel in XAML unless verified (IsSnapshotVerified); deserialize-failure branch now covered; blank selection masked.
- Every production history caller uses cycle/role-scoped authorized seams: both callers (print-service history button and student-profile view model history command) instantiate `StudentProfileIssuanceHistoryViewModel`, whose only list call is `AuthorizedListByStudentAsync(actor)`. No unscoped issuance reads in `src` remain (grep over `src` for issuance store call sites: only authorized calls).
- Authorized preparation attributes the actual authenticated actor: retained on `EfCalculationIssuanceStore.AuthorizedPrepareAsync` (record ActorUserId/ActorName overwritten from actor).
- Useful historical/blank/legacy/provisional printing: retained; existing tests cover provisional (missing policy -> null algorithm/revision, IsProvisional=true), legacy policy identity retained, blank template bypass.
- No raw health/social/academic tabs persisted in issuance: unchanged (`AcademicGradingSnapshot` excludes tabs; coordinator asserts `DoesNotContain` tab secrets in snapshot JSON).

## Explicit gaps / honest limits this wave

- NOTHING COMPILED beyond Application; no tests ran. App Layer (coordinator/VM/dialog/tests) semantic correctness rests on hand review + the syntax-only parse; it is NOT verified end-to-end. First person to build after 18/22 land must re-run the listed build and the two test filters and confirm results before Sol accepts.
- UI hit-test wording (button caption "تم الإرسال للطابعة ({key})", the post-submit MessageBox, the disabled-button state) is verified by reading the handler only; no automated WPF harness asserts it. Uncertain-state MessageBox text unchanged from parent checkpoint (honest wording retained).
- Dialog-masking verified at XAML well-formedness + binding path review only; no WPF window test exists; VM behavior is unit-tested.
- No coordinator-plus-EF-store integration test (would require App.Tests -> Infrastructure project reference; deliberately not added this wave).
- Storage tests use plain migrated temporary SQLite (same as the passing parent baseline), not SQLCipher-keyed temp files; the EF options plumbing for per-connection key via `SqliteConnectionFactory` does not exist yet for EF contexts and was out of scope.
- Store-level `DocumentSchoolYear == DataSchoolYear` is NOT enforced inside `EfCalculationIssuanceStore.PrepareAsync`; equality is enforced only at the preview/App boundary. Deliberate choice (avoid a second source of truth and to keep working for legitimate historical evidence); flagged for Sol.
- Session drift observed strictly between the final post-dialog check and the synchronous `PrintDocument` call cannot exist (no await between them and WPF dispatches on one thread); if `PrintDocument` were ever made async, the post-dialog invariant would need re-examination.
- `ExactPrintedAcademicSnapshot` mention coverage for "`2026/2027` current school year" remains whatever Luna/parent already had; no date-epoch change in this wave.
- No 23/24 work attempted (out of scope).

## Validation environment & breakage notes

- 18's CA1859 (`Register: IDisposable`) suggests18's own `FetMappingCorrectionPlan` visibility mismatch (returns IDisposable but plan is the type); fix is18's, not20's.
- 22's store needs two usings (`Microsoft.EntityFrameworkCore.ChangeTracking` and `Pencil2.Infrastructure.Audit`); the missing `EntityEntry`/`AuditLogEntry` resolves with those imports. Not edited per ownership instruction.
- 18's `EfFetMappingCorrectionPlanScope.cs` constructor argument order vs `FetMappingCorrectionPlan` signature mismatches (lines 53, 54, 94, 95) —18's to fix.
- Pre-Luna "Application 229 / App 167 / Infrastructure 27" pass counts remain the last real green; they are NOT evidence for this wave.

## Next step

After18 and22 land their Infrastructure repairs, run the two `dotnet test` filters and the Release solution build; update this file with actual results before any acceptance claim. Sol reviews diff and signs off.
