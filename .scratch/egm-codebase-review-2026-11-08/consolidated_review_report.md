# Code review: Pencil2 current codebase

## Summary

Needs work before release. The verified findings are four behavior issues and three smaller API, audit-metadata, and presentation items. Test verification also has failures; see [test evidence](test-evidence.md) for the final project results and causes.

Six Gemini 3.8 Flash high-thinking reviews completed, three per requested provider. Two reviewers could not read their EGM persona/standard files, so their rubric coverage is incomplete. This is a codebase adaptation of EGM, not a completed formal design-document pipeline. See [method and coverage](review-method.md).

## Critical findings

No claimed security bypass, data-corruption blocker, or permanent leak survived parent verification as submitted. This is not a certification that such defects are absent. Do not implement the raw report's unconditional import-recovery sweep or broad historical-grade bypass.

## Important findings

### C01 — Startup grade canonicalization conflicts with historical-year protection (Major)

**Location:** [GradeAssessmentBackfill.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Grades/GradeAssessmentBackfill.cs:22), [save](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Grades/GradeAssessmentBackfill.cs:137). Source: R1-F1, corrected by the parent.

The backfill loads every grade with a null SubjectCode, across school years, fills canonical fields, and saves them together. The production context has a calendar snapshot accessor; ClosedYearBackstop rejects historical GradeRecord changes without an approved correction. StartupCoordinator catches and logs that exception, so eligible historical grades remain unconverted on every startup. A batch containing historical and current candidates can fail as a whole.

**Trigger:** start an existing/imported database containing an eligible historical grade without canonical fields. **Counterargument:** backfill is explicitly best effort and legacy fallback remains available; this limits impact but does not make repeated failure successful canonicalization. No destructive write or startup crash is claimed.

**Fix direction:** give this narrowly defined data conversion an explicit, controlled migration path that preserves year protections for ordinary edits. Do not broadly allowlist GradeRecord. **Verify:** exercise historical and mixed-year candidates with the production calendar accessor installed; assert conversion behavior and that unrelated historical edits remain blocked. Existing backfill tests do not establish that combination. **Confidence:** high from the source path; no new runtime backfill reproduction was run.

### C02 — Batch Cancel does not reach the file currently being committed (Major)

**Location:** [ImportCenterViewModel.Batch.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs:785). Source: R3-F2.

CommitAllAsync creates a linked CTS, exposes it to CancelBatch, and checks it between files, but passes the outer ct to pipeline.CommitAsync. Cancelling the batch therefore stops subsequent files while the active hash/validation/transaction continues without that cancellation signal. GuardedSyncCommand permits the cancel action while IsBatchRunning.

**Counterargument:** the existing regression deliberately cancels in AfterCommit and verifies stopping before the next file. It does not require mid-file interruption. If completing the active file is the intended contract, state that explicitly in the UI; otherwise forward cts.Token, as the absence-batch path forwards its linked token. Do not undo already committed files.

**Verify:** cancel while a controlled active pipeline operation is awaiting work and inspect the token it received; assert rollback/cancel behavior and preservation of earlier results. **Confidence:** high for token propagation and its effect; intended mid-file UX should be made explicit.

### C03 — Daily reports omit valid teacher-ID-only absence records (Major)

**Location:** [DailyReportService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Staff/DailyReportService.cs:128). Source: R5-F3.

The initial filter accepts an absence with TeacherId > 0 regardless of name, but the group loop skips it when the first record's TeacherName is blank. The absence row, affected sections, and lost-hour/session calculations for that group disappear. This does not require an invalid null request: StaffAttendanceService.Validate accepts an ID with an empty non-null name, and SaveAsync stores that name unchanged. Stored attendance names are also nullable.

**Counterargument:** the normal dropdown fills the name. That reduces frequency, but the accepted service/storage shape still permits the omitted record. Do not claim the unrelated null-input exception from R5-F1.

**Fix direction:** consistently resolve/populate the canonical teacher name from the ID at the write/read boundary, and avoid discarding a valid ID solely for a missing display name. **Verify:** an absence with a real teacher ID and empty name, and a group whose first record lacks a name while another has one, must remain represented with the applicable timetable impact. **Confidence:** high from source and the accepted input shape; no new runtime report reproduction was run.

### C04 — Teacher-grid moves collide with the moving lesson's old span (Major)

**Location:** [TimetableTeacherTabViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableTeacherTabViewModel.cs:606). Source: R6-F1.

PreviewEmptyTarget checks occupied grid cells without excluding MovingActivity. For a two-slot Monday lesson at H2–H3, moving to H1–H2 has an empty start cell but intersects its own old H2 cell. Workspace.PreviewMove replaces the original activity in its candidate list and allows the move; the UI overrides that result and blocks it.

**Runtime evidence:** an offscreen probe using the local application assemblies returned WorkspaceAllows=true, UiAllows=false, the consecutive-empty-slots error, and DraftDirty=false. See runtime-probes.json. No application window was opened.

**Fix direction:** distinguish other activities from the moving activity when checking the destination span; keep genuine collisions blocked. **Verify:** same-day H2–H3 to H1–H2 is allowed, while a different activity occupying the target remains blocked. **Confidence:** high; reproduced.

## Nits

### C05 — Generic audit restore does not support composite keys (Nit; API limitation)

[AuditReader.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Audit/AuditReader.cs:178) returns false whenever the EF primary key has more than one property. The public implementation comment promises any soft-deletable entity, while EducationLevel and StreamMaster have composite keys. Source: R4-F4.

Support typed composite keys or narrow the documented contract. A focused restore round trip should cover a composite-keyed entity. No current WPF audit-restore caller was found, so the raw report's administrator-screen failure is not established.

### C06 — Compensation audit rows discard a known cycle (Nit; metadata quality)

[StaffOperations.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Teachers/StaffOperations.cs:56) declares CompensationSession as IAudited with a CycleCode property, but without ICycleScoped. [AuditSaveChangesInterceptor.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs:283) reads ordinary entity cycle data through ICycleScoped, so these audit rows receive null even when the session cycle is known. Source: R4-F5.

Include the entity in the existing cycle contract if those audits should retain the known value, and assert the saved audit metadata. The current AuditReader API has no cycle filter; no permission bypass or disappearing filtered screen is claimed.

### C07 — Clear-lessons confirmation bypasses shared RTL presentation (Nit)

[TimetableView.xaml.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml.cs:61) calls MessageBox.Show with Arabic text but without RTL/right-alignment options or the shared confirmation service. Source: R6-F4.

Use the existing confirmation flow or supply the established RTL options. This is a presentation/localization inconsistency; a normal modal confirmation is not evidence of a deadlock or data corruption.

## Verification and readiness

See [test-evidence.md](test-evidence.md), [runtime-probes.json](runtime-probes.json), and [implementation readiness](implementation_readiness_report.md). The full test command, failures, and any limits are recorded there; neither previous delivery logs nor reviewer statements count as current passing checks.

## What's good

- Real teacher/section mapping correction entry points already run inside IUnitOfWork, and nested leases borrow its context. This refutes the reported independently committed correction writes.
- The production year backstop protects historical compensation updates; the migration decisions explicitly document that ID-only guard arrangement.
- Import delivery documentation explicitly preserves unresolved Started attempts when executor exclusion cannot be proved, rather than guessing a terminal state.

## Self-check coverage

- [x] Walked Section A (naming & functions) in the reviewed paths; no naming-only issues promoted.
- [x] Walked Section B (comments & formatting); only source-backed contract inconsistencies and existing test-rule failures retained.
- [x] Walked Section C (SOLID) at service, context, and guard boundaries.
- [x] Walked Section D (DRY/KISS/YAGNI); duplicate warnings consolidated, speculative redesigns excluded.
- [x] Walked Section E (AI failure modes); checked quoted APIs, caller guards, swallowed-failure claims, and plausible-but-wrong reviewer output.
- [ ] Exhaustive coverage of every source file, runtime state, GUI interaction, or security boundary.

## Traceability and follow-up

Every one of the 29 raw findings is mapped in the [traceability matrix](traceability_matrix.md). Follow-up should start with C01–C04 and the failing repository checks. C05–C07 can follow as smaller corrections. Unconfirmed hypotheses are separated from actionable findings; no issue tickets or implementation changes were created.

The five adapted stage reports are [initial zoom out](zoom_out_report.md), [comprehension](comprehension_report.md), [critic](critic_report.md), [intermediate zoom out](intermediate_zoom_out_report.md), and [implementation readiness](implementation_readiness_report.md).

