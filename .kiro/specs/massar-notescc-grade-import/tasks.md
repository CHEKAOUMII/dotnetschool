# Implementation plan — Massar NotesCC grade import

Design: [design.md](design.md) · Requirements: [requirements.md](requirements.md).
Run `dotnet build dotnet/` and `dotnet test dotnet/` after each top-level task.

- [x] 1. Test fixtures
  - [x] 1.1 Add `NotesCcWorkbookBuilder` under `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/NotesCc/`. It
    reproduces the observed layout (design §11): hidden rows/columns, the `Data` sheet, protection, merged header, data
    validation, configurable markers/students/marks/absences/identity cells, and synthetic codes and names only.
    - _Requirements: 12.1, 12.2_
  - [x] 1.2 Add a builder self-test that reopens the generated file with ClosedXML and asserts the hidden rows, the
    markers and the identity cells.
    - _Requirements: 12.1_

- [x] 2. Storage (option B)
  - [x] 2.1 Add `SubjectCode`, `Assessment`, `Absence`, `MassarStudentId`, `SourceFileName`, `SourceSha256` and
    `ImportBatchId` to `GradeRecord`, plus a `[NotMapped] HasCellValue` flag. Add the `GradeImportBatch` and
    `GradeImportChange` entities, and their EF configuration next to the `grades` mapping in
    `LookupChildEntityConfigurations.cs`.
    - _Requirements: 9.1, 10.2, 10.3_
  - [x] 2.2 Add migration `0010_GradeAssessments`: the columns, the filtered unique index and the two tables. Update the
    snapshot and test up/down on a copy of a populated DB.
    - _Requirements: 9.1, 9.2_
  - [x] 2.3 Port the French subject alias table from `legacy/ma-education-labels.js` (`SUBJECT_LABELS`) into a
    `MassarSubjectAliases` resolver. Implement `GradeAssessmentBackfill.RunAsync`, idempotent on
    `subject_code IS NULL` (design §6.2). Call it from `StartupCoordinator.SeedLookupsAsync` after
    `LookupSeeder.SeedAsync`, and at the end of the legacy DB import. It is best-effort: log the resolved, unresolved and
    collision counts, and never block startup.
    - _Requirements: 9.3_
  - [x] 2.4 Extend `SubjectAveraging.BaseSubject` to strip ` (الفرض الشفهي)`. Add tests showing that averaging, the
    student card and `ExtractExamNumber` behave the same as before for the existing suffixes, and as designed for oral
    marks.
    - _Requirements: 9.4_
  - [x] 2.5 Rework `EfGradeStore.SaveCoreAsync`:
    - resolve owners in one query;
    - use the new key with legacy-row adoption;
    - write only cells that carry a value;
    - keep a resolved teacher identity;
    - throw on cycle drift instead of skipping silently;
    - add a `SaveManyAsync` overload that returns per-cell write results.

    Add SQLite store tests.
    - _Requirements: 6.2, 7.2, 7.6, 9.2, 10.3_

- [x] 3. NotesCC reading
  - [x] 3.1 Add `IKindImportReader` and `ImportReadResult`. Change `ImportPipeline` to prefer kind-specific readers,
    build `SheetMetadata` (with `Extra`) from reader metadata, and map `ImportTemplateException` to `TEMPLATE_UNKNOWN`.
    Keep the existing reader tests green.
    - _Requirements: 1.1, 1.3_
  - [x] 3.2 Add `NotesCcLayout` constants, and implement `NotesCcReader`:
    - check the fingerprint;
    - read the identity keys and the markers;
    - read rows from 18, stopping at the trailing formatted rows;
    - use Excel row numbers;
    - read marks numerically at full precision;
    - skip the `#100#` notes block;
    - read only `.xlsx`, and ignore `~$` lock files.
    - _Requirements: 1.2, 1.4, 2.1–2.5_
  - [x] 3.3 Implement `NotesCcIdentityProbe`, sharing `NotesCcLayout` with the reader.
    - _Requirements: 5.2, 5.3_
  - [x] 3.4 Write reader and probe tests with the builder (design §11), including one under `fr-FR` culture.
    - _Requirements: 2.3, 2.4_

- [x] 4. Mapping tables
  - [x] 4.1 Add `massar-subject-codes.json` as an embedded resource with the 16 K5 codes. Add `NotesCcSubjectResolver`
    (K5 first, then O11 with `" و "` normalization, then the label cross-check). Add `NotesCcAssessments` (marker → code,
    Arabic label, kind, legacy suffix, header cross-check).
    - _Requirements: 2.2, 2.6, 2.8_
  - [x] 4.2 Add `NotesCcCycle` (`2A`/`3A`/unknown, plus the D9 cross-check), `NotesCcSemester` (D11) and
    `NotesCcYear` (D13 normalization, M5 = start − 2007 check). Write table-driven tests.
    - _Requirements: 2.7, 3.1–3.3_

- [x] 5. Preflight and switch suggestion
  - [x] 5.1 Add the NotesCC branch to `ImportPreflight.Evaluate`: consistency, institution code, year, cycle, year id,
    teaching type, subject, semester and assessment (design §4). Skip the name check when the code was evaluated.
    - _Requirements: 3.1–3.5, 4.1, 4.2_
  - [x] 5.2 Add `DestinationSwitch`, and `ImportFailure.Switch`. Set it only when the year and/or cycle mismatch are the
    sole blockers.
    - _Requirements: 4.2_
  - [x] 5.3 Add the new error codes, and make the validator-failure mapping kind-aware (`GRADES_UNAVAILABLE`). Add the
    `Import_Error_*` strings (ar + fr). Write preflight policy tests.
    - _Requirements: 11.5, 11.6_

- [x] 6. Validation
  - [x] 6.1 Add `RowReject.Field` (cell scope). Make `CommitValidatedAsync` exclude rows only for row-scope rejects, and
    test it.
    - _Requirements: 7.1_
  - [x] 6.2 Implement `GradesValidator`:
    - load students and stored grades in bulk;
    - add row rejects and warnings;
    - apply the cell rules table (design §5);
    - build `GradeDiff`;
    - set `CanCommit`.
    - _Requirements: 6.1, 6.2, 6.4–6.7, 7.1–7.5, 8.1–8.3_
  - [x] 6.3 Write validator tests for every row of the cell table, unknown and duplicate codes, the diff counts, and
    cell rejects that keep sibling cells.
    - _Requirements: 6, 7, 8_

- [x] 7. Commit, audit, undo
  - [x] 7.1 Implement `GradesCommitter`:
    - map the rows to records, with the dual-written legacy subject;
    - enforce the confirmation gate through `ImportContext.ChangesConfirmed`;
    - call `GradeService.SaveManyAsync`;
    - write the batch and change rows in the unit of work;
    - write the audit entry (entity type `Grade`).
    - _Requirements: 7.5, 8.4, 9.4, 10.1–10.3, 10.5_
  - [x] 7.2 Register `NotesCcReader`, `GradesValidator` and `GradesCommitter` in `AppComposition`.
    - _Requirements: 11.1_
  - [x] 7.3 Implement `GradeImportUndoService` (latest batch only, refused on drift, one transaction). Write committer,
    rollback and undo tests.
    - _Requirements: 10.4_

- [x] 8. One-click destination switch
  - [x] 8.1 Add `IDestinationSwitcher` and `DestinationSwitchBridge` (singleton), plus
    `ShellViewModel.SwitchDestinationAsync` (one dirty-check, one refresh). Refactor `SwitchSchoolYearAsync` and
    `SwitchCycleAsync` onto it, and attach the bridge in `App.xaml.cs`. Write shell tests: one navigation per switch, and
    cancel changes nothing.
    - _Requirements: 4.4, 4.5, 4.7_
  - [x] 8.2 Add the `ImportResumeSlot` singleton. Make `ImportCenterViewModel.ActivateAsync` consume the slot, select the
    card, load the paths and preview.
    - _Requirements: 4.4_
  - [x] 8.3 Add the view-model banner for the switch:
    - `CanSwitch` comes from `ICycleProvider.ListAsync()`;
    - the target student-count note;
    - the button command;
    - the not-allowed text;
    - XAML in `ImportCenterView.xaml` (RTL, `AutomationProperties.Name`, keyboard focusable).
    - _Requirements: 4.2, 4.3, 4.6, 11.6_
  - [x] 8.4 Write App tests with fake switcher/providers: success resumes and previews, cancel clears the slot, and a
    not-allowed cycle has no button.
    - _Requirements: 4_

- [x] 9. Several files and folders
  - [x] 9.1 Add multi-select in the picker, all dropped files, and the «اختيار مجلد» button (`OpenFolderDialog`, with a
    subfolder toggle). Filter `*.xlsx` and skip `~$*`.
    - _Requirements: 5.1, 1.4_
  - [x] 9.2 Add `BatchFileItem`s: probe, find duplicates (newest by file-name timestamp, else mtime), group by
    (year, cycle), preview the active group with progress and cancel, and show one banner per other group. Switching
    resumes the whole batch through the slot.
    - _Requirements: 5.2, 5.3, 5.5_
  - [x] 9.3 Build the review panel:
    - the file list with destination, counts and status;
    - the selected file's diff and rejects;
    - «اعتماد الكل» with per-file commits and results;
    - the confirmation checkbox.

    Check that `ImportStageStore` capacity and lifetime are enough for large batches.
    - _Requirements: 5.4, 8.1–8.5_
  - [x] 9.4 Write App tests for grouping, duplicates, cancel mid-batch and per-file results.
    - _Requirements: 5_

- [x] 10. Import Center polish
  - [x] 10.1 Grades card:
    - new description text;
    - enabled when registered and students exist;
    - mark count and status for the active context.

    Recent imports include `Grade` (`IAuditReader` entity-types overload), and undo is offered on the latest batch.
    Update `ImportCenterViewModelTests` (the Grades card is no longer disabled).
    - _Requirements: 10.4, 11.1–11.4_
  - [x] 10.2 Make the rejects CSV/clipboard use Excel row numbers and an assessment column.
    - _Requirements: 8.5_

- [ ] 11. Verification and docs
  - [x] 11.1 Add the local-only scan (`[Trait("Category","Local")]`, folder path from an env var). It runs the reader,
    the mappings and preflight over a real export folder and prints counts and codes only (no PII). Run it against the
    400-file folder and record the results in the PR.
    - _Requirements: 12.3_
  - [ ] 11.2 Manual check:
    - on a fresh DB, import students, then a NotesCC file;
    - import a file from another year/cycle and use the switch;
    - import a folder with duplicates;
    - re-import with one changed mark (confirmation);
    - undo.
    - _Requirements: 4, 5, 8, 10_
  - [x] 11.3 Update `massar-notes-import-analysis.md`:
    - K5 is the subject code;
    - `#N#` is the assessment type;
    - `I5` is not the session;
    - the data validation is `0..20`;
    - an empty or `" "` absence means present (not "not justified").

    Mark the Grades row of Phase D done in `docs/dotnet-migration/import-center-improvement-plan.md`.
    - _Requirements: —_
