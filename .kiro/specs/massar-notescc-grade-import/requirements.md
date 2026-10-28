# Requirements — Massar NotesCC grade import (مركز الاستيراد)

## Introduction

The Import Center's «نقط المراقبة المستمرة» card is disabled today: no grade validator or committer exists, and the
generic reader would parse a grade file as a student list. This feature imports the continuous-assessment workbooks
that Massar exports from *تصدير و استيراد النقط* (`ImportNotesCC`), one file per class × subject, containing one or more
assessments.

The file describes itself (school, year, cycle, class, subject, semester, assessments), so the user never types that
context. When the file's year or cycle differs from the active one, the app offers a one-click switch.

Evidence used: `massar-notes-import-analysis.md`, a scan of 400 real exports (school `14007Z`, 2025/2026, 39 classes,
16 subjects, 13,430 student rows, 44,794 mark cells), and `legacy/grades-import-parser.js`.

### Observed file contract (summary)

| Cell / area | Meaning | Source |
|---|---|---|
| Sheet `NotesCC` (visible) + `Data` (hidden, `" "` / `مبرر`) | workbook fingerprint | 400/400 files |
| Row 2 `sgs` tags, row 15 `#N#` markers | template fingerprint | 400/400 |
| `C5` | school code | 400/400 |
| `M5` | Massar year id (`18` = 2025/2026, `19` = 2026/2027) | 400/400 + report |
| `O5` | level code (`nefstat`); prefix `2A` = collège, `3A` = qualifiant | 400/400 + report |
| `G5` | teaching type (`1` = عام, `5` = مهني) | 400/400 = `1` |
| `K5` | Massar subject code (`#0019#` = الرياضيات, …), constant per subject | 400/400, 1:1 with `O11` |
| `I5` | unknown; **not** the session (`0` here, `1` in the report, same session) | — |
| `D9`, `I9`, `O9`, `D11`, `O11`, `D13` | level, class, teacher, session, subject, year labels | 400/400 |
| Row 15 `#N#` | assessment **type** id, not position | see design §3.2 |
| Rows 16–17 | two-row header | 400/400 |
| Rows 18+ | students; `B` = Massar internal id, `C` = Massar code, `D` = name, `F` = birth date | 400/400 |
| Mark / absence | numeric `0..20` (data validation) / `" "`, `مبرر` or empty | 400/400 |

## Requirements

### Requirement 1 — Recognise NotesCC workbooks only

**User story:** As a school administrator, I want the Grades card to accept only Massar NotesCC exports, so that a wrong
file can never be parsed as grades.

1. WHEN a file is chosen for the Grades card THEN the system SHALL read it with a NotesCC-specific reader and SHALL NOT
   fall back to the student-list template.
2. The system SHALL treat a workbook as NotesCC only WHEN it has a `NotesCC` sheet, the `sgs` tag row (row 2) and at least
   one `#N#` marker in row 15.
3. IF the workbook is not NotesCC THEN the system SHALL fail the file with `TEMPLATE_UNKNOWN` and save nothing.
4. The system SHALL accept `.xlsx` only, and SHALL ignore Excel lock files (`~$*`).

### Requirement 2 — Read the file identity and grid

**User story:** As an administrator, I want the destination read from the file, so that I never select class, subject,
semester or assessment by hand.

1. The system SHALL read school code (`C5`), year id (`M5`), year label (`D13`), level code (`O5`), level label (`D9`),
   teaching type (`G5`), class (`I9`), teacher (`O9`), session (`D11`), subject code (`K5`) and subject label (`O11`).
2. The system SHALL resolve each assessment column from its row-15 marker id, never from its position.
3. The system SHALL read student rows from row 18 while column `C` holds a Massar code, and SHALL report every finding
   with the Excel row number.
4. The system SHALL read marks as numbers at full precision, independent of the cell's display format and the OS culture.
5. The system SHALL ignore the `#100#` (ملاحظات الأستاذ) block.
6. IF the subject cannot be resolved from `K5` or, as a fallback, from `O11` THEN the file SHALL fail with `SUBJECT_UNRESOLVED`.
7. IF the session label is neither الدورة الأولى nor الدورة الثانية THEN the file SHALL fail with `SEMESTER_UNRESOLVED`.
8. IF a row-15 marker is not a known assessment id THEN the file SHALL fail with `ASSESSMENT_UNRESOLVED`.

### Requirement 3 — File self-consistency

**User story:** As an administrator, I want edited or damaged files caught, so that marks never land in the wrong place.

1. IF the `O5` cycle prefix and the cycle implied by the `D9` level label disagree THEN the file SHALL fail with
   `NOTESCC_INCONSISTENT`.
2. IF the `O5` prefix is not `2A` or `3A` THEN the cycle SHALL be treated as unknown and the file SHALL be blocked. This
   includes primary files, which are out of scope for now.
3. IF `M5` does not match the year id expected for `D13` THEN the system SHALL show a review warning (`YEAR_ID_MISMATCH`)
   and SHALL use `D13` as the year.
4. IF `G5` is not `1` (عام) THEN the system SHALL show a review warning (`TEACHING_TYPE_UNSUPPORTED`).
5. IF `C5` differs from the configured school code THEN the file SHALL be blocked (`INSTITUTION_CODE_MISMATCH`).
   IF no school code is configured THEN the system SHALL show a review warning instead.

### Requirement 4 — Destination year and cycle, with one-click switch

**User story:** As an administrator, I want the app to switch to the file's year and cycle when I ask, so that I can
import files from another year or cycle without hunting for the selectors.

1. WHEN the file's year and cycle equal the active ones THEN the preview SHALL proceed.
2. WHEN they differ THEN the preview SHALL be blocked (`SCHOOL_YEAR_MISMATCH` / `CYCLE_MISMATCH`) and SHALL show the file's
   year and cycle with a «التبديل إلى …» button.
3. The button SHALL be offered only IF the user is allowed the target cycle; otherwise the message SHALL say the cycle is
   not allowed for this user.
4. WHEN the user clicks the button THEN the system SHALL switch year and/or cycle through the existing session providers,
   reload the page once, and preview the same file(s) again without asking the user to pick them again.
5. IF the switch is cancelled (dirty-page guard) or fails THEN nothing SHALL change and the pending files SHALL be discarded.
6. IF the target year/cycle has no students THEN the banner SHALL say so before the switch (`STUDENTS_REQUIRED`).
7. The system SHALL NOT switch year or cycle without an explicit click, and one commit SHALL never write to more than one
   year or cycle.

### Requirement 5 — Several files and folders

**User story:** As an administrator, I want to import a whole folder of exports at once, so that I don't repeat the
same steps hundreds of times.

1. The Grades card SHALL accept several files (picker multi-select, drag-and-drop) and a folder.
2. The system SHALL group the files by (year, cycle). The group matching the active context SHALL be previewed; every other
   group SHALL be listed with its file count and a switch button (Requirement 4).
3. IF two files target the same (school, year, class, subject, semester) THEN the system SHALL keep the newest export
   (timestamp in the file name, else file modification time) and mark the others `DUPLICATE_FILE`.
4. Each file SHALL be committed in its own transaction and SHALL get its own result (saved, skipped or failed).
5. The user SHALL be able to cancel a running batch. Files already committed SHALL stay committed and SHALL be reported.

### Requirement 6 — Student matching

**User story:** As an administrator, I want each mark attached to the right student.

1. The system SHALL match rows on the Massar code (column `C`) within the active year and cycle.
2. IF the code is unknown THEN that row SHALL be rejected (`UNKNOWN_STUDENT_CODES`), and the rest of the file SHALL still
   be importable.
3. The system SHALL store the Massar internal id (column `B`) with each grade.
4. IF the name in column `D` differs from the stored name THEN the system SHALL warn (`STUDENT_NAME_MISMATCH`).
5. IF the file's class differs from the student's stored section THEN the system SHALL warn (`STUDENT_SECTION_MISMATCH`).
6. IF the file's class matches no known section THEN the system SHALL warn (`SECTION_UNKNOWN`).
7. IF the same code appears twice in one file THEN the last row SHALL win with a warning (`DUPLICATE_GRADE`).

### Requirement 7 — Mark and absence rules

1. A mark SHALL be a number in `0..20`; otherwise only that cell SHALL be rejected (`INVALID_GRADE`).
2. An empty mark cell SHALL never overwrite or clear a stored mark.
3. An empty absence cell, or a single space `" "`, SHALL mean the student was present. `مبرر` SHALL mean a justified
   absence. Any other value SHALL reject the cell (`INVALID_ABSENCE`). The sheet cannot express an unjustified absence,
   so the importer SHALL never record one.
4. A cell pair with both a mark and `مبرر` SHALL be rejected (`ABSENCE_WITH_MARK`).
5. A justified absence SHALL be stored with no mark and SHALL be excluded from averages.
6. Importing SHALL NOT clear a teacher identity a manager already resolved on the stored grade.

### Requirement 8 — Preview and confirmation

**User story:** As an administrator, I want to see what will change before anything is saved.

1. The preview SHALL show the resolved destination: class · subject · session · assessments · year · cycle.
2. The preview SHALL count, per file: new marks, changed marks, unchanged marks, stored marks kept because the cell is
   empty, and rejected cells/rows.
3. The preview SHALL list each changed mark as old → new.
4. IF any stored mark would change THEN commit SHALL require an explicit confirmation («أؤكد تعديل N نقطة»).
5. The rejects report (CSV/clipboard) SHALL use Excel row numbers and name the assessment.

### Requirement 9 — Storage

1. Each grade SHALL record its subject code, assessment code, absence status, Massar student id, source file name and
   source file hash.
2. The uniqueness key SHALL be (school year, student code, subject code, assessment, semester).
3. Existing grade rows SHALL be backfilled with subject and assessment codes where they can be resolved; unresolvable rows
   SHALL be left untouched and counted in the backfill log.
4. Existing consumers (averaging, student card, teacher performance) SHALL keep working without behavioural change for
   assessments they already handle.

### Requirement 10 — Commit, audit and undo

1. A commit SHALL re-validate inside its transaction and SHALL save all of a file's accepted cells or none of them.
2. Each committed file SHALL produce an import batch record (file, hash, destination, actor, time, counts) and an audit entry.
3. The system SHALL record each inserted and updated cell's previous value in the batch.
4. The user SHALL be able to undo the latest batch for a destination. Undo SHALL refuse cells changed since the batch and
   list them.
5. A commit SHALL require the import-write and grades-write capabilities.

### Requirement 11 — Import Center UI

1. The Grades card SHALL be enabled when its validator and committer are registered and students exist for the active
   year and cycle.
2. The card description SHALL read «ملفات نقط الفروض المصدرة من مسار (NotesCC)»; averages SHALL not be advertised.
3. The card SHALL show the number of imported marks and its status for the active year and cycle.
4. Recent imports SHALL include grade imports.
5. A validator failure SHALL be reported with a code that fits the kind (not `STUDENTS_UNAVAILABLE` for grades).
6. All new strings SHALL be in `Strings.resx` (Arabic) and `Strings.fr.resx`; the UI SHALL stay RTL and keyboard-accessible.

### Requirement 12 — Tests and data protection

1. Tests SHALL use generated NotesCC workbooks that reproduce the observed structure, with synthetic names and codes.
2. No real student data SHALL be committed to the repository.
3. A local-only verification SHALL run the reader over a folder of real exports and report counts without printing PII.

## Out of scope

- Writing marks back into Massar workbooks (export) — follow-up feature.
- Moving the averaging, student card and teacher performance code from the legacy subject suffix to the new assessment
  column (design §6.3, follow-up).
- Semester average files, and the Absences card.
- Primary-cycle NotesCC files (no sample yet; they are blocked as an unknown cycle).
