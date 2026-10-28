# Design — Massar NotesCC grade import

Requirements: [requirements.md](requirements.md).

## 1. Overview

The feature reuses the existing Import Center pipeline (read → preflight → validate → stage → commit). It adds:

- a NotesCC reader that returns rows **and** file metadata;
- mapping tables for subject (`K5`), assessment (row-15 markers), cycle (`O5`) and semester (`D11`);
- preflight checks for file self-consistency, plus a destination-switch suggestion when year or cycle differ;
- a Grades validator (per-cell rules and a diff against stored grades) and a Grades committer (batch record, undo);
- a grades schema change (option B: explicit columns), with the legacy subject suffix kept as a compatibility shim;
- multi-file/folder batches and a one-click year/cycle switch in the view-model.

```mermaid
flowchart LR
    F[NotesCC .xlsx files] --> P[NotesCcIdentityProbe]
    P --> G{group by year+cycle}
    G -- active group --> R[NotesCcReader]
    G -- other group --> S[Switch banner]
    S -- click --> SW[IDestinationSwitcher] --> RS[ImportResumeSlot] --> G
    R --> PF[ImportPreflight + NotesCC checks]
    PF --> V[GradesValidator: cells + diff]
    V --> ST[ImportStageStore]
    ST --> C[GradesCommitter] --> GS[GradeService/EfGradeStore]
    C --> B[(grade_import_batches/changes)]
    C --> A[EfImportAuditSink]
```

## 2. Reader

### 2.1 Kind-specific reader selection

`ImportPipeline` picks `_readers.FirstOrDefault(r => r.CanRead(path))`, so the generic `XlsxReader` would win. Change:

```csharp
public interface IKindImportReader : IImportReader
{
    ImportKind Kind { get; }
    Task<ImportReadResult> ReadWithMetadataAsync(string path, CancellationToken ct = default);
}

public sealed record ImportReadResult(
    IReadOnlyList<ImportRow> Rows,
    IReadOnlyDictionary<string, string?> Metadata);
```

Selection: first `IKindImportReader` with `Kind == kind && CanRead(path)`. IF the kind has a kind-specific reader
registered, the generic readers are never used for it, so Grades never falls back to the student template (R1.1).
`ReadAsync` on the NotesCC reader delegates to `ReadWithMetadataAsync(...).Rows`.

The pipeline builds `SheetMetadata` from `ImportReadResult.Metadata` when present, instead of the first row's values.
`SheetMetadata` gets an optional `IReadOnlyDictionary<string,string?> Extra` for the NotesCC keys below.

### 2.2 `NotesCcReader` (Infrastructure, ClosedXML)

- Fingerprint (R1.2): sheet `NotesCC` exists; row 2 has ≥ 10 `sgs` cells; row 15 has ≥ 1 `^#\d+#$` cell. Otherwise
  throw `InvalidDataException` mapped to `TEMPLATE_UNKNOWN`. That means adding a new mapping in the pipeline: today it is
  `FILE_READ_ERROR`. The reader throws an `ImportTemplateException : InvalidDataException`, and the pipeline maps it.
- Reads hidden rows/columns (they hold the contract); reads only the `NotesCC` sheet.
- Metadata keys (`massar.*`, trimmed strings):

  | Key | Cell | Key | Cell |
  |---|---|---|---|
  | `massar.schoolCode` | C5 | `massar.section` | I9 |
  | `massar.classId` | E5 | `massar.teacher` | O9 |
  | `massar.teachingType` | G5 | `massar.session` | D11 |
  | `massar.subjectCode` | K5 | `massar.subjectLabel` | O11 |
  | `massar.yearId` | M5 | `massar.yearLabel` | D13 |
  | `massar.levelCode` | O5 | `massar.levelLabel` | D9 |
  | `massar.schoolName` | O7 | `massar.markers` | row 15, `col:#N#` list |

  The existing preflight keys are also set: `schoolYear` = D13, `level` = D9, `section` = I9, `school_name` = O7.
- Rows: for r = 18.., stop at the first row whose `C` is empty and whose next 5 rows are empty too (formatted
  rows run to 204). Keep a row when `C` matches `^[A-Z]\d{9}$` after trim/upper. `RowNumber` = Excel row number (R2.3).
- Row values: `code` (C), `massar_id` (B, invariant integer text), `full_name` (D), `birth_date` (F, as text),
  and per marker block at column k (mark) / k+1 (absence):
  - `mark.{ASSESSMENT}`: `cell.TryGetValue<double>` when `DataType == Number`. Otherwise the raw text goes through
    `ImportNormalizer.ParseStrictNumber`. Invalid text is kept raw under `mark.{A}.raw` so the validator can reject it.
    Mark values are formatted as round-trip text (`"R"`, invariant culture), so no precision is lost (R2.4).
  - `absence.{ASSESSMENT}`: raw string.
- `#100#` blocks are skipped (R2.5).

### 2.3 `NotesCcIdentityProbe`

`ReadIdentityAsync(path)` returns the identity cells only (school, year label/id, level code/label, section, subject code,
session) without parsing rows. It is used for batch grouping and duplicate detection before a full preview. It shares the
fingerprint and cell constants with the reader (`NotesCcLayout` static class).

## 3. Mapping tables (Application, `ImportCenter/NotesCc/`)

### 3.1 Subject (`K5` → `SubjectCatalog` code)

| K5 | Code | K5 | Code |
|---|---|---|---|
| 0011 | ARABIC | 0024 | ISLAMIC_EDUCATION |
| 0012 | FRENCH | 0026 | PHYSICAL_EDUCATION |
| 0013 | ENGLISH | 0030 | COMPUTER_SCIENCE |
| 0018 | SOCIAL_STUDIES | 0036 | PHILOSOPHY |
| 0019 | MATH | 0095 | LAW |
| 0020 | EARTH_SCIENCES | 0131 | ACCOUNTING_FINANCE |
| 0023 | PHYSICS_CHEMISTRY | 0132 | ECONOMICS_STATS |
| | | 0133 | ECONOMICS_MANAGEMENT |
| | | 0134 | MANAGEMENT_COMPUTER_SCIENCE |

- Stored as an embedded JSON resource `massar-subject-codes.json` so new codes don't need a code change.
- Fallback: `SubjectCatalog.ResolveCode(O11)`. Before matching, the label is normalized: trim, and `" و "` joined to `" و"`.
  That fixes the 3 economics labels that miss today.
- After resolving, the code is cross-checked with `O11`. A disagreement gives warning `SUBJECT_LABEL_MISMATCH`, and K5 wins.
- Neither resolves → `SUBJECT_UNRESOLVED` (blocks).
- The stored base label is `SubjectCatalog.GetLabel(code)`. It is never the file name, which has proved unreliable.

### 3.2 Assessment (row-15 marker → code)

| Marker | Header | Code | Kind | Legacy subject suffix |
|---|---|---|---|---|
| `#1#` | الفرض الأول | `EXAM_1` | exam | ` (فرض 1)` |
| `#2#` | الفرض الثاني | `EXAM_2` | exam | ` (فرض 2)` |
| `#3#` | الفرض الثالث | `EXAM_3` | exam | ` (فرض 3)` |
| `#5#` | الفرض الرابع | `EXAM_4` | exam | ` (فرض 4)` |
| `#6#` | الفرض الشفهي | `ORAL` | exam | ` (الفرض الشفهي)` |
| `#4#` | الأنشطة المندمجة | `ACTIVITIES` | activity | ` (الأنشطة المندمجة)` |
| `#100#` | ملاحظات الأستاذ | — | ignored | — |

- The row-16 header is cross-checked against the expected text for the marker. A mismatch gives warning
  `ASSESSMENT_LABEL_MISMATCH`, and the marker wins.
- An unknown marker → `ASSESSMENT_UNRESOLVED` (blocks, R2.8).

### 3.3 Cycle (`O5` prefix)

| Prefix | Cycle | Evidence |
|---|---|---|
| `2A` | `secondary_collegial` | report (`CyclesEtab`) |
| `3A` | `secondary_qualifiant` | report + 400 files |
| other | unknown → blocked | primary is out of scope for now (no sample) |

Cross-check: `ImportPreflight.DetectCyclesFromRows` logic applied to `D9`. A disagreement → `NOTESCC_INCONSISTENT` (R3.1).

### 3.4 Semester and year

- `D11`: normalized key contains `الاولي`/`الاولى` → `"1"`; contains `الثانيه`/`الثانية` → `"2"`. Anything else →
  `SEMESTER_UNRESOLVED`. The stored format stays the existing string `"1"`/`"2"`.
- Year = `ImportNormalizer.NormalizeSchoolYear(D13)`. `M5` is checked against `start − 2007`, which is inferred from two
  data points (18 ↔ 2025/2026, 19 ↔ 2026/2027). Because the formula is unproven, a mismatch is a review warning, not a
  block (R3.3).

## 4. Preflight

`ImportPreflight.Evaluate` gets a NotesCC branch when `metadata.Extra` has `massar.*` keys:

| Check key | Status → decision (Grades is high-risk) | Code |
|---|---|---|
| `notesccConsistency` | mismatch → Block | `NOTESCC_INCONSISTENT` |
| `institutionCode` | mismatch → Block; context code blank → review | `INSTITUTION_CODE_MISMATCH` |
| `schoolYear` | mismatch (explicit) → Block + switch suggestion | `SCHOOL_YEAR_MISMATCH` |
| `cycle` | mismatch → Block + switch suggestion; unknown → Block | `CYCLE_MISMATCH` |
| `yearId` | mismatch → review warning | `YEAR_ID_MISMATCH` |
| `teachingType` | ≠ 1 → review warning | `TEACHING_TYPE_UNSUPPORTED` |
| `subject` / `semester` / `assessment` | unresolved → Block | existing codes |

The existing `Decide` already blocks `semester`/`subject` for Grades; this branch makes `Evaluate` actually emit them.
The name-based `institutionName` check is skipped when `institutionCode` was evaluated.

### 4.1 Destination switch suggestion

```csharp
public sealed record DestinationSwitch(
    string? TargetSchoolYear,   // null = unchanged
    string? TargetCycleCode,    // null = unchanged
    string TargetCycleLabelAr);
```

- `ImportFailure` gets `DestinationSwitch? Switch { get; init; }`, set when the only blocking checks are
  `schoolYear` and/or `cycle` mismatches.
- The pipeline never switches. Whether the user may switch is decided in the App layer (§7).

## 5. Validation (`GradesValidator`)

Inputs: rows, metadata, context. One query loads the active-year/cycle students by code. A second loads the stored grades
for (year, cycle, codes in file, subject code, semester).

Per row:
- unknown code → row reject `UNKNOWN_STUDENT_CODES` (row scope);
- name or section mismatch → warnings;
- duplicate code in the file → warning `DUPLICATE_GRADE`, last row wins.

Per cell (cell scope, R7):

| Mark | Absence | Result |
|---|---|---|
| empty | empty/`" "` (present) | nothing to write. If a mark is stored → counted as **kept** |
| number 0..20 | empty/`" "` (present) | write mark (new / changed / unchanged); clears a stored justified absence → **changed** |
| number out of range or text | any | reject `INVALID_GRADE` |
| empty | `مبرر` | write justified absence, no mark. A stored mark → **changed** |
| number | `مبرر` | reject `ABSENCE_WITH_MARK` |
| any | other text | reject `INVALID_ABSENCE` |

### 5.1 Row-scope vs cell-scope rejects

`RowReject` gets `string? Field { get; init; }`, the assessment code for a cell reject. `CommitValidatedAsync` excludes a
row only for rejects with `Field is null`. The committer applies the same cell rules, so rejected cells are skipped. One bad
cell no longer drops a student's other marks.

### 5.2 Diff

`ImportReviewReport` gets `GradeDiff? Diff { get; init; }`:

```csharp
public sealed record GradeDiff(
    string Destination,                 // "1BACSEF-1 · الرياضيات · الدورة الأولى · 2025/2026 · الثانوي التأهيلي"
    IReadOnlyList<string> Assessments,  // Arabic labels in sheet order
    int New, int Changed, int Unchanged, int Kept, int RejectedCells,
    IReadOnlyList<GradeChange> Changes);
public sealed record GradeChange(int RowNumber, string StudentCode, string StudentName,
    string Assessment, double? OldGrade, string? OldAbsence, double? NewGrade, string? NewAbsence);
```

`CanCommit` = no blocking checks, and at least one new or changed cell. The «تأكيد التعديل» gate (R8.4) is enforced in the
view-model and again in the committer: `ImportContext` gets `bool ChangesConfirmed`. The committer refuses
`Changed > 0 && !ChangesConfirmed` with `GRADE_CHANGES_UNCONFIRMED`.

## 6. Storage

### 6.1 Schema (migration `0010_GradeAssessments`)

`grades` new columns:

| Column | Type | Notes |
|---|---|---|
| `subject_code` | TEXT NULL | `SubjectCatalog` code |
| `assessment` | TEXT NULL | `EXAM_1..4`, `ORAL`, `ACTIVITIES` |
| `absence` | TEXT NULL | `justified` or NULL |
| `massar_student_id` | INTEGER NULL | column B |
| `source_file_name` | TEXT NULL | exists in the legacy schema, not yet mapped |
| `source_sha256` | TEXT NULL | |
| `import_batch_id` | INTEGER NULL | FK → `grade_import_batches.id` |

Unique index (filtered: `subject_code IS NOT NULL AND assessment IS NOT NULL`):
`(school_year, student_code, subject_code, assessment, semester)`.

New tables:
- `grade_import_batches(id, school_year, cycle_code, section, subject_code, semester, file_name, source_sha256,
  actor_user_id, created_at, inserted, updated, undone_at NULL)`
- `grade_import_changes(id, batch_id, grade_id, action 'insert'|'update', old_grade, old_absence, new_grade, new_absence)`

### 6.2 Backfill (one-time, idempotent)

`GradeAssessmentBackfill` (Infrastructure, static `RunAsync(Pencil2DbContext, ct)`) follows the existing `LookupSeeder`
pattern:
- It is called from `StartupCoordinator.SeedLookupsAsync`, right after `LookupSeeder.SeedAsync`. That method already runs
  after `MigrateAsync` at every startup.
- It is also called at the end of the legacy database import (`Pencil2.Infrastructure/Importer`), because that import
  brings in suffix-style grade rows.
- It is idempotent: it only touches rows whose `subject_code IS NULL`, so it needs no settings marker.
- It is best-effort: a failure is logged and never blocks startup.

For rows with NULL `subject_code`:

- base = `SubjectAveraging.BaseSubject(subject)`;
- code = `SubjectCatalog.ResolveCode(base)`, else a French alias table ported from `legacy/ma-education-labels.js`
  `SUBJECT_LABELS` (e.g. `MATHEMATIQUES`, `LANGUE ANGLAISE`), because legacy imports stored the file-name subject;
- assessment from the suffix: `(فرض N)` → `EXAM_N` (N ≤ 4), `(الأنشطة المندمجة)` → `ACTIVITIES`. No suffix → `EXAM_1`
  only when it is the student's sole row for that subject/semester; otherwise left NULL.
- If the new unique key would collide, the row is left untouched and counted.
- Logs counts: resolved / unresolved / collisions. Unresolved rows keep working through the legacy key.

### 6.3 Compatibility with current consumers

`SubjectAveraging`, `StudentCardQuery` and `TeacherPerformanceService` read the assessment from the subject suffix. To keep
them unchanged (R9.4), the committer writes `Subject = label + legacy suffix` (table §3.2) as well as the new columns. The
only consumer change: `SubjectAveraging.BaseSubject` also strips ` (الفرض الشفهي)`, so oral marks average as exams under
the right subject. `ExtractExamNumber` returns null for them, so the teacher trend ignores oral marks, which is the intended
behaviour. Moving the consumers to the `assessment` column is a follow-up.

### 6.4 `EfGradeStore` changes

- Owners are resolved in one query for all codes (the current loop is N+1).
- Key: the new key when `SubjectCode` and `Assessment` are set, otherwise the legacy key. For a new-key record whose new
  key has no stored row, the store also looks for a legacy-key row (same year, code, semester, and a subject resolving to
  the same code + assessment, using the backfill resolver). That row is updated in place, and its `Subject`/codes are
  normalized. This prevents duplicates next to old legacy-spelled rows.
- Update rules:
  - `Grade` and `Absence` are written only for cells the record carries (`GradeRecord` gets a transient
    `[NotMapped] bool HasCellValue`). An empty cell is never sent.
  - `TeacherId` and `TeacherResolution` are kept when the stored row is resolved and the incoming `TeacherName`
    normalizes to the same name (R7.6).
  - Cycle-drifted rows are no longer skipped silently: the store throws, and the validator pre-checks for this, so the
    throw is a safety net.
- `SaveManyAsync` returns `IReadOnlyList<GradeWriteResult(int GradeId, action, old, new)>` for the batch record. A new
  overload keeps the existing signature.

## 7. Destination switch (App)

### 7.1 Seams

```csharp
// Pencil2.App/Common/Session/SessionContracts.cs
public interface IDestinationSwitcher
{
    /// <summary>Switches year and/or cycle with one dirty-check and one page refresh. False when cancelled.</summary>
    Task<bool> SwitchAsync(string? schoolYear, string? cycleCode, CancellationToken ct = default);
}

public sealed class ImportResumeSlot   // singleton
{
    public void Put(ImportKind kind, IReadOnlyList<string> paths);
    public (ImportKind Kind, IReadOnlyList<string> Paths)? Take(TimeSpan maxAge); // one-shot
    public void Clear();
}
```

- `ShellViewModel.SwitchDestinationAsync(year, cycle)`: `CanLeaveAsync` once → `ISchoolYearProvider.SetActiveAsync` if the
  year differs → `ICycleProvider.SetActiveAsync` if the cycle differs → `LoadSchoolYearsAsync` + `LoadCyclesAsync` → one
  `RefreshCurrentPageAsync`. The existing `SwitchSchoolYearAsync` and `SwitchCycleAsync` are refactored onto it.
- `ShellViewModel` is created in `App.xaml.cs`, after DI is built. So `IDestinationSwitcher` is a singleton
  `DestinationSwitchBridge`, and `App.xaml.cs` calls `bridge.Attach(shellViewModel)`. Until it is attached, `SwitchAsync`
  returns false.

### 7.2 Flow

```mermaid
sequenceDiagram
    actor U as User
    participant VM as ImportCenterViewModel
    participant SL as ImportResumeSlot
    participant SW as IDestinationSwitcher (Shell)
    participant VM2 as new ImportCenterViewModel
    VM->>VM: preview → failure with Switch(2024/2025, collegial)
    VM->>VM: CanSwitch = cycle ∈ ICycleProvider.ListAsync(); students count for target
    U->>VM: «التبديل إلى 2024/2025 – الثانوي الاعدادي»
    VM->>SL: Put(Grades, paths)
    VM->>SW: SwitchAsync(year, cycle)
    alt cancelled / failed
        SW-->>VM: false
        VM->>SL: Clear()
    else switched
        SW->>VM2: re-navigate (fresh VM)
        VM2->>VM2: ActivateAsync → RefreshStateAsync
        VM2->>SL: Take(5 min)
        VM2->>VM2: select Grades card, load paths, preview
    end
```

- The students-in-target check uses `IStudentRepository.CountTotalAsync(targetYear, targetCycle)`. Zero → the banner adds
  «لا يوجد تلاميذ في … استورد لائحة التلاميذ أولاً». The switch is still allowed, because the student list must be
  imported in that context anyway.
- A cycle the user is not allowed → no button, text «هذا السلك غير مسموح به لحسابك».

## 8. Batch (several files / folder)

View-model state: `ObservableCollection<BatchFileItem>` with `Path, Identity, GroupKey, Status`
(Pending/Ready/Blocked/Duplicate/Committed/Failed), plus `Review`, `Token` and `Result`.

1. Collect: picker `Multiselect = true`; drop takes all files; «اختيار مجلد» uses `Microsoft.Win32.OpenFolderDialog`
   (net10.0-windows), top folder only by default with a «تضمين المجلدات الفرعية» toggle. Keep `*.xlsx`, skip `~$*`.
2. Probe identities (sequential, cancellable, progress). Probe failures → item Failed (`TEMPLATE_UNKNOWN`).
3. Duplicates: key (school, year, section, subject code, semester). Newest wins; the timestamp comes from the
   `_(\d{14})\.xlsx$` / `-(\d{14})\.xlsx$` suffix (`ddMMyyyyHHmmss`), else mtime. The others → Duplicate.
4. Group by (year, cycle). The active group previews each file; other groups → one banner each with count + switch
   button (§7). Switching puts **all** batch paths into the slot, so the new page re-groups.
5. Review panel: list of files with destination, counts and status; selecting a file shows its diff/rejects. «اعتماد
   الكل» commits Ready files one by one (each its own unit of work), honouring the change-confirmation gate per file or a
   single «أؤكد كل التعديلات (N)» checkbox. Cancelling stops before the next file.
6. A single file is just a batch of one, so there is one code path.

The pipeline is unchanged by batching: one `PreviewWithRowsAsync` and one `CommitAsync` per file. `ImportStageStore`
already supports several live tokens; the task verifies its capacity and lifetime (30 min) for large batches.

## 9. Commit, audit, undo

- `GradesCommitter.CommitAsync`: maps rows to `GradeRecord`s (one per accepted cell) → `GradeService.SaveManyAsync` →
  inserts the `grade_import_batches` row and the `grade_import_changes` rows, all in the pipeline's unit of work, so audit,
  batch and grades commit or roll back together.
- Audit summary: `EfImportAuditSink` with entity type `Grade`. `RecentImports` lists `Student` and `Grade` entries
  (`IAuditReader` gets an `entityTypes` overload).
- Undo (`GradeImportUndoService`):
  - allowed for the latest non-undone batch of its (year, cycle, section, subject, semester);
  - for each change, the current row must still equal `new_*`, otherwise it is listed and the whole undo refused;
  - inserts are deleted and updates restored, in one transaction; `undone_at` is set;
  - requires `GradesWrite`;
  - the UI shows «تراجع عن آخر استيراد» on the batch entry in recent imports.

## 10. Errors and strings

New `ImportErrorCodes`:
- blocking: `NOTESCC_INCONSISTENT`, `GRADE_CHANGES_UNCONFIRMED`, `GRADES_UNAVAILABLE`;
- cell/row rejects: `INVALID_ABSENCE`, `ABSENCE_WITH_MARK`, `DUPLICATE_FILE`;
- warnings: `YEAR_ID_MISMATCH`, `TEACHING_TYPE_UNSUPPORTED`, `SUBJECT_LABEL_MISMATCH`, `ASSESSMENT_LABEL_MISMATCH`,
  `STUDENT_NAME_MISMATCH`, `STUDENT_SECTION_MISMATCH`, `SECTION_UNKNOWN`, `DUPLICATE_GRADE`.

The validator-failure mapping becomes kind-aware: Students → `STUDENTS_UNAVAILABLE`, Grades → `GRADES_UNAVAILABLE`,
others → `IMPORT_UNAVAILABLE`. Every code gets `Import_Error_*` strings in `Strings.resx` (ar) and `Strings.fr.resx`.

## 11. Testing

- `NotesCcWorkbookBuilder` (tests, ClosedXML) reproduces the observed layout: hidden rows 1/2/5/8/15, hidden columns,
  `Data` sheet, protection, merged header, data validation, configurable markers/students/marks/absences, synthetic codes
  `Z000000001…` and names `تلميذ 1…`.
- Reader tests:
  - fingerprint;
  - every identity key;
  - marker order `#1#,#2#,#3#,#5#,#4#,#100#`;
  - decimals at full precision under `fr-FR` culture;
  - trailing formatted rows;
  - Excel row numbers;
  - non-NotesCC → `TEMPLATE_UNKNOWN`.
- Mapping tests: all 16 K5 codes, the 3 economics labels via fallback, all markers, `2A`/`3A`/unknown, semester labels,
  year-id check.
- Preflight tests: each check/decision row in §4, and a switch suggestion only when year/cycle are the sole blockers.
- Validator tests: every row of the §5 table, unknown code, duplicates, the diff counts, cell-scope rejects that keep the
  other cells.
- Store tests (SQLite): new key, legacy-row adoption, empty cell never clears, teacher resolution kept, one-query owner
  resolution, backfill cases, and the oral suffix with `BaseSubject`.
- Committer/undo tests: batch rows, the rollback on failure, the confirmation gate, undo refused after an edit.
- App tests:
  - Grades card enabled;
  - switch flow with a fake `IDestinationSwitcher` (cancel clears the slot; success resumes and previews);
  - not-allowed cycle has no button;
  - batch grouping/duplicates;
  - the existing "Grades disabled" test is updated.
- Local-only check (not in CI): `tools/notescc-scan` console or test with `[Trait("Category","Local")]`. It reads a
  folder through `NotesCcReader` and prints only counts and codes (no names/codes of students). Run it against the
  400-file folder.

## 12. Decisions

No open points remain.

| # | Decision |
|---|---|
| D1 | Storage option **B** (explicit `assessment`/`subject_code` columns), plus the legacy suffix dual-write for current consumers. |
| D2 | Year/cycle mismatch → one-click switch; never automatic; one commit = one destination. |
| D3 | Match on column C; store column B; ignore `I5`; take the year from `D13` (M5 only warns). |
| D4 | Empty or `" "` = present; `مبرر` = justified absence (stored with no mark, excluded from averages). The sheet cannot express an unjustified absence. |
| D5 | Primary cycle is out of scope: any `O5` prefix other than `2A`/`3A` is blocked as an unknown cycle. |
| D6 | The backfill follows the `LookupSeeder` pattern: idempotent, run from `StartupCoordinator.SeedLookupsAsync` and after the legacy DB import. |
