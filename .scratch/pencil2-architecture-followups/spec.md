# Pencil2 architecture implementation plan

Start with the session school year and cycle switch because a partial change can leave the selected destination out of step with the page displaying or editing school records. Follow with the Absences and FET fixes, document snapshots, and the shutdown deadline. Finish the remaining typed Absences and FET previews under ADR-0001 after characterizing their callers.

Each module should capture operation inputs before asynchronous work, use cancellation tied to the work's lifetime, and return a typed outcome where callers need to distinguish success, cancellation, or a business refusal. Keep these decisions in the module that owns the operation.

## Establish the baseline

1. Record the working revision and relevant local changes. The review covered `04e5274` and an active working tree, so preserve the current feature work when preparing changes.
2. Run the focused suites listed under each phase before editing it. Record failing test names and error output so you can distinguish baseline failures from regressions. Where a new regression test is specified, exercise it through the existing entry point before applying the production fix.
3. Run the same focused suites after each phase. Use test-controlled tasks for asynchronous interleavings, the existing fake clock for timeouts, and temporary databases or workbooks for persistence checks.

## 1. Prepare the session destination before publishing it

**Outcome.** The top bar and Import Center use the same transition. A successful switch publishes one immutable year-and-cycle pair and refreshes the page once. During preparation, readers still see the old pair, while old import tokens and actions tied to the outgoing page are unavailable.

### Cancellation and failure behavior

| Point of interruption | Result |
| --- | --- |
| Invalid or unauthorized destination, unchanged destination, declined dirty-page prompt, or cancellation before entering the switching state | Preserve the original pair, selectors, page, and preview eligibility. Discard only the import hand-off associated with that request. |
| Caller cancellation or calendar read failure during preparation | Keep the original pair and page, clear the switching state, and allow scoped work to resume. Return the reason. Import stages invalidated when the switch began require a fresh preview. |
| Caller cancellation after publication | Reconcile selectors and the page with the published destination using the session lifetime. |
| Sign-out or app shutdown | Cancel pending work for that session and discard its hand-off. Ignore delayed preparation or activation completions from the previous session. |
| Page recreation fails after publication | Show the published pair in the selectors and offer a retry of activation. Keep the outgoing page blocked from scoped work until it is replaced. |

### Implementation

1. Give AppSession ownership of a combined destination operation. Capture the requested pair and originating session. Normalize and validate both values, check cycle access, and detect no-op requests. Keep the dirty-page prompt in the shell and recheck session ownership and destination validity after it.
2. After validation and the prompt succeed, enter an explicit switching state and expire pending import stages before awaiting calendar work. Separate this signal from the committed context notification. Block new outgoing-context saves, imports, and document output at their normal entry points. Guard admission as well as command availability. An already-admitted write may complete in its original scope before publication or cancel with the existing transaction semantics. Verify this path at the operation interface. Expiring pending stages alone does not settle work that has already claimed a token.
3. Prepare the destination while the old pair is still published. On a year change, await the calendar refresh and target-year activation hooks. A calendar read failure stops the switch and surfaces a usable failure reason. Keep stage-rule provisioning best-effort as it is today. Calendar refresh can persist expired reopening records, and rule provisioning can write seed data. These operations have their own persistence semantics. Cancelling destination preparation leaves the old session selection in place.
4. Check session ownership and cancellation again before publication. Replace the complete pair and advance the committed context generation once. Notify context observers once for the successful destination change and close the old document preview when the destination is published. Delegate existing year-only and cycle-only entry points through the same rules and provide a single snapshot for callers that require both fields. Keep the session school year in memory and use the clock for the current school year.
5. Serialize transitions through page and selector reconciliation so old completions cannot refresh a newer destination. Preserve the route and its parameters. Refresh once, then allow scoped actions for the resulting page. Bind the one-shot import hand-off to the request, session, and destination, and consume it only when the new Import Center page activates.
6. Return a typed result from the transition for the shell and Import Center. Distinguish applied, unchanged, cancelled, rejected, and preparation failure. Present a reason where the user needs to act, such as choosing an allowed cycle or previewing the file again. After publication, report any refresh failure with the destination that took effect.

### Acceptance tests

- Drive the shell with a real AppSession and a controlled calendar. Across year-only, cycle-only, combined, and same-value requests, assert the correct pair, at most one dirty prompt and one refresh, and preservation of the route parameter.
- Reject an invalid or unauthorized cycle paired with a valid year, then test dirty-page refusal and cancellation before entering the switching state. Assert the original pair, page, selectors, and eligibility remain intact.
- Pause calendar preparation. Assert concurrent readers see the old pair, the old stage token cannot be claimed, and the outgoing page cannot start scoped actions. Release the calendar and assert one notification for the new pair and one page refresh. Verify an already-admitted write finishes in its original scope or cancels cleanly before publication.
- Interrupt the paused preparation with cancellation or a calendar failure. Verify the old page can resume, the old token requires re-preview, and no new context was published. Cover cancellation immediately after publication, overlapping switches, a failed page refresh and retry, and sign-out during preparation. Check the one-shot file hand-off throughout.
- Retain the existing year provisioning and early preview invalidation coverage. Assert that a session selection is independent of the clock-derived current school year.

```powershell
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter 'FullyQualifiedName~AppSessionTests|FullyQualifiedName~ShellViewModelTests|FullyQualifiedName~RuleYearActivationTests|FullyQualifiedName~ImportCenterViewModelTests'
```

[AppSession](../../dotnet/src/Pencil2.App/Services/Session.cs) · [Shell destination flow](../../dotnet/src/Pencil2.App/Shell/ShellViewModel.cs) · [School calendar](../../dotnet/src/Pencil2.Infrastructure/Data/SchoolCalendar.cs) · [Import stage store](../../dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs) · [Import hand-off](../../dotnet/src/Pencil2.App/Common/Session/ImportResumeSlot.cs) · [D-RF5](../../docs/dotnet-migration/review-fixes-plan.md)

## 2. Fix absence duplicates and FET destination suggestions

**Outcome.** Annual absence files cannot be silently discarded as monthly duplicates, and FET destination suggestions come from placements the validator actually skipped. Deliver and verify the two fixes independently.

### 2a. Distinguish annual coverage from one month

1. Add a failing test with an annual export whose first parsed month matches a monthly export for the same class. Assert that both remain reviewable. Keep the annual workbook's coverage out of the monthly duplicate key.
2. Use the Massar reader's existing layout and class metadata for this decision. Normalize months the same way as validation and commit. Use dependable class and destination identity when grouping. Leave files reviewable when their class or coverage is uncertain. Among comparable ready duplicates, preserve newest valid file first and the existing path tie-breaker.
3. When annual and monthly files overlap, retain their stages and show the conflict in batch review. Hold the conflicting group out of bulk commit and use single-file review to choose the file to apply. Keep unrelated files eligible. Once the operator chooses, keep the unchosen file out of bulk commit for that batch. The committer can write the same student, month, and absence type from both files, so letting both run would make the result depend on order.

### 2b. Return the FET destination from validation

1. Add a focused field to the existing review data for the candidate skipped cycle. Populate it when the validator classifies actual skipped placements. When multiple known other cycles are present, use the first actual skipped cycle in input order. Keep existing diagnostics and counts.
2. Consume the field in the existing destination banner and check the actor's access through the current permission flow. Remove the cycle inference from row dictionaries and warning presence. Keep the rest of the FET mapping and staging flow on its current contracts for this fix.

### Acceptance tests

- Cover the annual first-month collision, a true monthly duplicate, an unreadable newer file, and equal timestamps. Verify only confirmed duplicates lose their stages. For overlapping annual and monthly files, exercise the bulk hold, a single-file choice, an unrelated eligible file, and the resulting persisted values.
- Cover a FET file with no other cycle, one other cycle, several other cycles, and a disallowed destination. Verify which placements qualify for the suggestion, and exercise a successful switch and fresh preview in the new context.
- Preserve staging expiry, source fingerprint checks, closed-year checks, and commit-time revalidation.

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter 'FullyQualifiedName~MassarAbsenceReaderTests'
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter 'FullyQualifiedName~ImportPipeline|FullyQualifiedName~FetTimetableValidatorTests'
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter 'FullyQualifiedName~ImportCenterViewModelTests|FullyQualifiedName~ImportCenterFetMappingTests'
```

[Massar absence reader](../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/MassarAbsenceReader.cs) · [Absences batch](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.AbsencesBatch.cs) · [Absences committer](../../dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesCommitter.cs) · [FET validator](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableValidator.cs) · [FET preview](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs)

## 3. Freeze document inputs before loading school identity

**Outcome.** Teacher cards, teacher personal forms, and periodic grade sheets use one captured set of rows, document school year, and options for the initial output. An option change after capture affects the next request. A request still preparing output is cancelled when its page or data selection is replaced.

### Implementation

1. In the Teacher workspace, keep the existing saved-profile, teaching assignment, and timetable readiness checks. Capture the loaded teacher, profile, affiliations, assignments, lessons, document school year, and selected options together before the first await in document preparation. Use the existing snapshot copy helpers and compute the existing PDF input size from that snapshot.
2. Attach branding using the captured year and seal. Reuse `DocumentSnapshotFactory` where its existing contract fits, with the Teacher readiness checks, print adapter, and preview admission at their current seams. Read school identity for each request so newly saved settings reach subsequent documents.
3. Use the existing command busy state to guard against a second PDF or print request during preparation. Link pending preparation to the page lifetime. Check whether the loaded teacher and data scope were replaced before delivering output. A teacher reload can clear and refill the same view model, so a page disposal check alone does not cover that case. A seal or card option change alone should leave the captured request usable.
4. For Periodic Grade Sheets, keep the existing freshness and empty-class checks. Capture the resulting sheet and seal before requesting school identity. Use the same values for PDF metadata, branding, and initial rendering. Apply the same capture rule to print and reuse its existing printer adapter. Excel continues through its sheet, filename, and school-name workflow.
5. Apply PDF size checks at the existing document preparation or admission seam. Preserve the ability to toggle the seal inside an admitted preview. Keep Student Profile issuance and its frozen historical records outside this migration.

### Acceptance tests

- At the Teacher output command, hold the fake identity lookup open and change the seal and card options. The original values reach the PDF and print adapters and agree with the attached branding. A subsequent request sees the new options.
- Replace the teacher, begin a reload that temporarily clears the old data, or dispose the page while the lookup is pending. No PDF or print adapter receives the superseded request.
- Use a historical grade sheet with a delayed identity lookup. Its visible document school year and branding match the sheet's data school year, and the initial seal agrees in both payloads. Exercise a section or year change before requesting output and a separate empty-class attempt.
- While an output is pending, try another output command on the same page and verify a second request cannot reach the adapter. Retain coverage for unsaved teacher edits, missing timetable inputs, PDF input limits, and the Excel workbook for the selected section.

```powershell
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter 'FullyQualifiedName~TeacherWorkspaceOutputGatingTests|FullyQualifiedName~DocumentSnapshotFactoryTests|FullyQualifiedName~PeriodicGradeSheetsViewModelTests|FullyQualifiedName~PeriodicGradeSheetPdfDocumentTests'
```

[Shared document preparation](../../dotnet/src/Pencil2.App/Common/Documents/DocumentSnapshotFactory.cs) · [Teacher output commands](../../dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.Documents.cs) · [Grade-sheet output commands](../../dotnet/src/Pencil2.App/Grades/PeriodicGradeSheetsViewModel.cs) · [Grade-sheet print adapter](../../dotnet/src/Pencil2.App/Grades/Documents/PeriodicGradeSheetPrintService.cs)

## 4. Use one exit backup attempt and deadline

**Outcome.** Window close, Windows session end, and application exit share one routine backup attempt with one deadline. Restore-triggered restart launches the replacement after the old host has released its resources.

### Proposed deadline behavior

Start the existing 30-second budget when the first eligible callback starts the backup. Later callbacks join the same attempt and use the time remaining. Cancel cooperatively at the deadline and observe late completion or failure when a backup ignores cancellation. The budget applies to waiting for the backup. A normal close may still show its existing failure message. Windows session end and final exit never wait for a dialog.

### Implementation

1. Add a regression test around the close and final-exit callbacks. A backup that uses the full initial deadline currently gives `OnExit` another wait with the original timeout. Use the existing fake clock and a task that ignores cancellation.
2. Extend the existing shutdown coordinator to own a single attempt and deadline per process. Make it available before a shell exists so early exit and normal close use the same protocol. Keep WPF presentation and dispatcher access in the WPF adapters.
3. Funnel the three lifecycle entry points into the coordinator. Move early-exit eligibility checks for recovery mode, fatal startup, database presence, encryption key availability, and the database closing state into that protocol. Delete the app-level fallback only after its eligible and skipped paths are covered.
4. Keep the dirty-page guard before an interactive shutdown request. Ensure reentrant close callbacks and overlapping Windows session ending can join the same attempt without showing a second warning. Final synchronous WPF exit must wait only on work that can complete independently of its dispatcher.
5. Verify the existing restore and deferred restart sequence through the app lifecycle seam. Restore releases the exclusive DatabaseLifecycle gate before requesting restart. App exit stops and disposes the host, releases the data-folder mutex, and flushes logs before launching the replacement. Exercise one launch with existing process settings and observable error handling. Keep any change to the restart adapter limited to the wiring needed for that coverage.

### Acceptance tests

- Overlap window close with Windows session ending and final exit using a controlled backup and fake clock. Assert one routine backup and one shared deadline. Advance past the deadline with a backup that ignores cancellation. Verify exit can proceed and a later callback does not start another attempt or wait for a fresh budget.
- Test an interactive failure, a session-ending failure, and a failure in the presenter. Verify close continues and notices follow the initiating lifecycle path. Verify a declined dirty-page prompt starts no backup.
- Cover eligible exit before a shell exists, absent database, unprovisioned key, recovery, fatal startup, and successful restore. Assert the existing gate and eligibility rules for each case.
- For restore-triggered restart, assert backup is skipped, the host and mutex are released before launch, and repeated callbacks launch a single replacement. Exercise the real WPF close and restart wiring once against a disposable database and backup.

```powershell
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter 'FullyQualifiedName~ShutdownCoordinatorTests|FullyQualifiedName~ShutdownFailurePresenterTests|FullyQualifiedName~AppHostFactoryTests|FullyQualifiedName~DatabaseLifecycleTests|FullyQualifiedName~StartupFlowTests|FullyQualifiedName~AuditAndBackupTests'
```

[App lifecycle](../../dotnet/src/Pencil2.App/App.xaml.cs) · [Shutdown coordinator](../../dotnet/src/Pencil2.App/Shell/ShutdownCoordinator.cs) · [Window close](../../dotnet/src/Pencil2.App/Shell/ShellWindow.xaml.cs) · [Gated restore](../../dotnet/src/Pencil2.App/Services/GatedBackupService.cs) · [Process restart](../../dotnet/src/Pencil2.App/Services/AppRestart.cs) · [D-RF8](../../docs/dotnet-migration/review-fixes-plan.md)

## 5. Complete the typed Absences and FET preview slice

**Outcome.** Source adapters and validators interpret import evidence. The Import Center view model owns presentation and invokes import workflows using typed preview facts. Absence batch policy can be tested without constructing the WPF page.

### Implementation

1. Characterize remaining Absences and FET preview consumers under the existing ADR-0001 delivery sequence. Trace how they use source keys, warning codes, and any raw-row displays. Identify what each consumer needs for filenames, preview labels, mapping, duplicate and overlap decisions, and stage handling. Capture current behavior with fixtures first.
2. Extend the existing focused fields from Phase 2 into kind-specific preview facts only where other callers need them. For Absences, expose layout, normalized class and period coverage, and diagnostics from the reader and validator. For FET, expose mapped and skipped placement facts needed by its remaining preview workflow.
3. Move duplicate and overlap classification into Absences batch planning and source interpretation into their respective modules. Keep manual selection, labels, prompts, and navigation in WPF. Remove raw-row reads from each migrated path after the equivalent behavior is covered. The other consumers of `PreviewWithRowsAsync`, including Grades, keep their current interface until their own ADR-0001 work.
4. Preserve opaque tokens, expiry, source fingerprint and destination checks, actor permissions, fresh validation, and grade undo identity. Keep the import attempt ledger in its current metadata-only scope under ADR-0002.

### Acceptance tests

- Characterize supported Massar layouts, renamed workbooks, missing metadata, L2 filename and worksheet month conflicts, and unsupported school-level workbooks. Verify preview labels and decisions come from the typed facts.
- Exercise unknown class or period, two annual files with different coverage, unresolved FET mappings, and typed results after re-preview. Verify the Phase 2 duplicate and destination tests exercise the migrated paths.
- Use the Phase 2 suites for staging, changed sources, authorization, closed years, and batch persistence. Confirm remaining preview consumers still work on their current input contract.

[Import pipeline](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs) · [Import delivery plan](../import-boundary/plan.md) · [ADR-0001](../../docs/adr/0001-import-boundary-and-raw-row-provenance.md) · [ADR-0002](../../docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md)

## Final verification

Run `dotnet test dotnet/Pencil2.sln` after all five phases and compare failures to the recorded baseline. On a disposable school dataset, exercise a combined Import Center switch, annual and monthly absence batch review, a historical Teacher document and grade sheet, and a restore-triggered restart. Record the focused test results and observed outcomes per phase. The phases use existing database records and backup formats. The broader preview change builds on the fields added by the focused import fixes.

