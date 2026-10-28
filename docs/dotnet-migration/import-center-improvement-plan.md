# Import Center (مركز الاستيراد) — Improvement Plan

Status: proposal. Inputs compared: Attadbir `DATA_IMPORT_LOGIC.md` (domain logic),
`gestionScholaire3/settings-imports.html` (UX + safe pipeline), current .NET code in
`dotnet/src/Pencil2.{App,Application}/ImportCenter/*`.

## 0. Starting point (facts from the repo)

- `AppComposition.cs:79`: `new ImportPipeline([], [], [])` → every Preview ends in `IMPORT_UNAVAILABLE`.
- `ImportCenterViewModel.CommitAsync` is a stub: sets `Import_Committed`, writes nothing. (User-facing lie.)
- `ImportContext` is never populated; preflight (year / institution / cycle) exists only as error codes.
- View: path typed by hand, `Kind` shown as raw enum text, status shown as raw resx key, hard-coded Arabic strings.
- Only 4 kinds (`MassarStudents, PprTeachers, FetTimetable, Grades`); missing absences, student status, orientation.
- Ready to reuse: `IStudentRepository.UpsertBulkAsync` (cycle-guarded, reports skipped cross-cycle codes),
  `ListCodesAnyCycleAsync`, `UpdateStatusBulkAsync`, `StudentStatusCodes`, `ImportErrorCodes`, `ImportSaveState`,
  `Strings.resx` / `Strings.fr.resx`, audit interceptor.
- Not ready: `IGradeStore`, `ITeacherRepository`, `ITimetableQuery` are `UnavailablePort<T>` (see `status.md`) →
  grades / teachers / FET committers are blocked until those adapters land.
- `ClosedXML` is in `Directory.Packages.props` but no project references it yet. It reads `.xlsx` only.

## 1. Goals

1. Preview → review → commit actually persists data, atomically, with honest save-state.
2. A card-per-type UI (status, count, import, clear) with recommended order and prerequisites.
3. Carry over Attadbir's domain safeguards (stale file, departed students, folder import, decimal comma).
4. Everything user-visible comes from resx (ar default, fr), accessible, testable.

Non-goals (this plan): printing PDF PIN cards (renderer not built), council decision engine, cloud sync.

## 2. Decisions needed before starting

| # | Decision | Recommendation |
|---|---|---|
| D1 | Legacy `.xls` support? ClosedXML cannot read it. | Add `ExcelDataReader` (+ `System.Text.Encoding.CodePages`) for `.xls`; ClosedXML for `.xlsx`; own CSV reader. Massar exports `.xls`, so this is needed. |
| D2 | Where do Massar layout coordinates live? | JSON embedded resource (`massar-templates.json`) = port of `listes_import`: sheet name, header row, column titles → field. Not hard-coded. |
| D3 | Does Commit re-read the file or keep parsed rows? | Keep validated rows in the VM/session from Preview; verify file hash + mtime unchanged at commit. |
| D4 | Confirm-on-stale-file policy | Warn if file mtime < last import timestamp of that kind for the year; require explicit checkbox, audit it. |
| D5 | Delete ("حذف") per type | Reuse soft-delete + audit; admin or write role only; confirmation dialog showing count. |

## 3. Phases

Each phase ships independently and is green on `dotnet test` before the next.

### Phase A — Make the pipeline real (students end to end) · P0

Scope: students are the prerequisite for everything else.

1. **Readers** (`Pencil2.Infrastructure/ImportCenter/Readers`): `XlsxReader` (ClosedXML), `XlsReader` (ExcelDataReader),
   `CsvReader`. All return `ImportRow` with **string** values (Massar codes never numeric-coerced); trim, NBSP/Arabic-digit
   normalization, `,`→`.` only in numeric fields. Port logic from `normalize.js`, `students-import-parser.js`.
2. **Template matcher**: load layout JSON (D2); detect header row by title match; unknown → `TEMPLATE_UNKNOWN`,
   missing columns → `TEMPLATE_MISMATCH` with the missing titles listed.
3. **Preflight** (`ImportPreflight`, called inside `PreviewAsync` before validate): school year, institution code,
   cycle → `SCHOOL_YEAR_MISMATCH`, `INSTITUTION_CODE_MISMATCH`, `CYCLE_MISMATCH`. Port `import-preflight-policy.js`
   and its tests.
4. **`StudentsValidator`**: required fields, duplicate codes in file, code format, cross-cycle code
   (`ListCodesAnyCycleAsync`), per-row `RowReject`. Rejects are reported, never auto-fixed.
5. **`StudentsCommitter`**: map valid rows → `Student`, `UpsertBulkAsync` inside one transaction; return
   `ImportCommitResult` (committed / skipped / rejects / `ImportSaveState`); on exception → `IMPORT_ROLLBACK`, `NoneSaved`.
6. **Context**: build `ImportContext` from school identity + session `ActorContext` (no empty context). Fail closed if
   unavailable (`DESTINATION_CONTEXT_UNAVAILABLE`).
7. **VM**: `CommitAsync` calls `ImportPipeline.CommitAsync` with kept rows (D3); real status; remove stub.
8. Register readers / validator / committer in `AppComposition`; delete the empty-pipeline line.

Exit criteria: import a real Massar students file → rows in DB, re-run is idempotent, rejects shown, rollback test passes,
audit rows written.

### Phase B — Card UI + localization · P1

1. Replace the form with an `ItemsControl` of **type cards** (`ImportTypeCardViewModel`): icon, name, optional badge,
   status (`NotImported / Imported / NeedsAttention`), last-import date, record count, Import / Clear buttons.
2. **Order + prerequisites**: hint "التلاميذ ← ملف الوزارة ← FET ← النقط ← الغياب"; "N من 5 أساسية" progress;
   grades/absences disabled with reason until students exist (`STUDENTS_REQUIRED`).
3. **File selection**: `OpenFileDialog` (multi-select where applicable) + drag-and-drop; remove the path TextBox.
   Show chosen file name(s) before preview.
4. **Review panel** (replaces current bare grids): summary chips (total / valid / rejected), rejects `DataGrid` with
   code filter, localized messages via `ImportErrorCodes.MessageKey`, "export report" (CSV/xlsx via ClosedXML) and
   "copy" buttons; commit button enabled only when `CanCommit`.
5. **Progress**: `IProgress<ImportProgress>` + Cancel; busy overlay; no UI-thread work.
6. **Localization**: move every string to `Strings.resx` / `Strings.fr.resx` (keys `Import_*`); status keys → text converter.
7. **Accessibility / keyboard**: `AutomationProperties.Name`, tab order, Ctrl+1..4 shortcuts, live status text,
   RTL check.
8. **Import log**: recent imports table (kind, file, counts, user, date) from audit log; paged.

Exit criteria: no raw enum/resx key visible; UI automation smoke test opens page, picks fixture, previews, commits.

### Phase C — Attadbir safeguards · P2

1. **Stale-file warning** (D4) for students (and later grades).
2. **Departed-students panel** after a students commit: diff DB active students vs file; list missing ones; bulk set
   `dropout / expelled / not_enrolled` through `UpdateStatusBulkAsync`; "skip" keeps them unchanged.
3. **Folder import** (one file per class) for students and grades: enumerate folder, preview each, aggregate report
   with per-file result.
4. **Multi-file batches** with per-file save-state (partial success is explicit, never silent).
5. **Student status import** (`ImportKind.StudentStatus`) using `UpdateStatusBulkAsync`; invalid statuses rejected, not skipped silently.
6. **Name matching panel** for `*_UNMAPPABLE` codes (teacher aliases, subjects): suggestions + manual mapping + "save
   mappings"; replaces the read-only `UnmappableCodes` list.

### Phase D — Remaining kinds (blocked on adapters) · P2

| Kind | Blocked by | Notes |
|---|---|---|
| Grades ✅ | — | **Done** — NotesCC grade import: reader, K5/assessment/cycle/semester/year mappings, preflight + destination switch, validator (`SEMESTER_UNRESOLVED`, `,`→`.`, `INVALID_GRADE`, `UNKNOWN_STUDENT_CODES`, `ASSESSMENT_UNRESOLVED`), commit/audit/undo. See `.kiro/specs/massar-notescc-grade-import/`. |
| PPR / ministry teachers (XML) ✅ | — | **Done** — PPR XML reader, validation and teacher/alias/affiliation commit; see `ppr-fet-import-plan.md` §4. |
| FET timetable (XML) ✅ | — | **Done** — FET parsing, validation, cycle-scoped replacement and manual teacher mapping; see `ppr-fet-import-plan.md` §§5–8. |
| Absences | absence repository (exists) | Add `ImportKind.Absences`; reuse student-code resolution. |
| Orientation | `IOrientationRepository` | Add `ImportKind.Orientation`; port `import-context.js`. |
| Post-grades indicators | Grades | max / min / mean / count-without-mark preview (Attadbir `lbl_4h..8h`) — stats only. |

Add a `Kind` enum member + validator + committer + template JSON per type; the UI cards need no change.

### Phase E — Operations and hardening · P3

- Backup / restore card (backup service already exists; expose it, separate from import).
- Massar PIN import (`pass_massar`) + printable cards once the report renderer lands.
- Per-type clear with confirmation + count + audit.
- Distinguish naming: "Import Electron DB" (`ElectronDbImporter`, admin migration tool) vs. "Import data files".
- Telemetry-free diagnostics: log technical detail (`ImportFailure.TechnicalDetail`) to Serilog only.

## 4. Testing strategy

- **Unit** (`Pencil2.Application.Tests`): preflight policy matrix, validators, normalization, error-code mapping.
  Port cases from the web repo's `tests/import-center/` (16 fixtures) and `import-preflight-policy.test.js`.
- **Integration** (`Pencil2.Infrastructure.Tests`, real SQLCipher like `ElectronImportEndToEndTests`): commit, idempotent
  re-run, cross-cycle skip, rollback → `NoneSaved`, audit rows.
- **Reader fixtures**: real Massar `.xls` / `.xlsx` / `.csv` samples with leading-zero codes, comma decimals,
  merged header cells, empty trailing rows, wrong template. Place under `fixtures/import/`.
- **VM tests** (`Pencil2.App.Tests`): command enablement, status transitions, no commit without `CanCommit`, busy state.
- Guard: a test that fails if `AppComposition` registers an empty `ImportPipeline`.
- Review changed tests with `test-guard`, changed code with `clean-code-guard`.

## 5. Risks

| Risk | Mitigation |
|---|---|
| `.xls` parsing differences vs. ACE/OLEDB `IMEX=1` | Read every cell as text; fixtures from real exports; D1 decision first |
| Massar changes template | Layout in JSON (D2), clear `TEMPLATE_MISMATCH` message with missing columns |
| Partial commit confusion | Single transaction per file; explicit `ImportSaveState` in UI and audit |
| Grades/teachers adapters slip | UI cards show "not available yet" via `ModuleNotAvailableException`, not a fake success |
| Large files freeze the UI | Reader and validator on background thread, `IProgress`, cancellation |
| Date/timestamp semantic drift | Reuse importer timestamp normalization (`timestamps.md`) |

## 6. Suggested order and size (rough)

| Phase | Effort | Depends on |
|---|---|---|
| A — students end to end | ~1–1.5 weeks | D1, D2 |
| B — card UI + resx | ~1 week | A |
| C — safeguards | ~1 week | A, B |
| D — other kinds | ~0.5–1 week per kind | adapters |
| E — ops | ~0.5 week | B |

First PR: Phase A items 1–8 for students only, with tests. Nothing else merges before the stub commit is removed.
