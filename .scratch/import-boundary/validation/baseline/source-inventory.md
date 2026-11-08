# Implementation baseline

Captured 2026-11-04 before first-wave production edits. Source archive contains 1,016 verified entries; see manifest.json and tracked-changes.patch. Scope intentionally excludes fixtures/fonts/runtime configuration and is not a complete runtime reproduction.

## Build and behavior checks

- .NET SDK: 10.0.403.
- Release solution build, warnings as errors: passed, zero warnings/errors; build.log.
- Filtered baseline: Application 401 passed; Infrastructure 124 passed; App 106 passed; no skipped/failed tests in those three projects. Domain had no matching tests for this import-specific filter. import-tests.log retains exact output and the executing shell's exit code.
- Filter covers ImportCenter, CompositionTests, ClosedYearBackstop and ApplicationAuthorizationArchitecture.
- Baseline performance is limited to recorded runner durations; it is not a per-format throughput/memory benchmark. Ticket 01's detailed benchmark work remains outstanding.

## Source boundaries and stable evidence

| Kind | Reader / format | Application validation/commit | Current persistence identity |
| --- | --- | --- | --- |
| MassarStudents | XlsxReader, XlsReader, CsvReader / source template | StudentsValidator, StudentsCommitter | Student domain records + import audit; no general batch |
| StudentStatus | Generic spreadsheet readers / status template | StudentStatusValidator, StudentStatusCommitter | Status updates + audit; no general batch |
| Grades | NotesCcReader / NotesCC XLSX | GradesValidator, GradesCommitter | GradeImportBatch + GradeImportChange; grade-only BatchId |
| Absences | MassarAbsenceReader / monthly XLSX | AbsencesValidator, AbsencesCommitter | Monthly aggregate records + committer-owned import audit |
| PprTeachers | PprXmlReader / personnel XML | PprTeachersValidator, PprTeachersCommitter | Teacher/assignment records + import audit |
| FetTimetable | FetReader / supported FET/XML bundles | FetTimetableValidator, FetTimetableCommitter | Timetable JSON and mapping/revision metadata + import audit |

AppComposition registers these paths; ImportPipeline owns preview/token/hash/fresh validation/data unit. ImportStageStore is process-memory staging with expiry and context revision. Absence audit ownership differs from the other committers. ImportBatchPlanner interprets NotesCC identities in the App assembly. ImportCenterViewModel.ReadFetCardsAsync / ReadFetTeacherCounts / FindSkippedCycle consume stored JSON/source row keys. These are the primary reviewed symbols; use the archive rather than moving line numbers as evidence.

ElectronDbImporter and the separate AttadbirImportService are outside the ImportCenter implementation wave. Orientation is an enum value without a wired implementation. Current academic-context changes and timetable-rebuild code are pre-existing dirty source and are preserved.

## Recovery and closed-year constraints

ClosedYearBackstop checks entity SchoolYear properties and has a narrow explicit allowlist. Diagnostic batch metadata needs a documented exception without changing actual academic entity guards. AmbientDbScope/EfUnitOfWork use one async-flow context/transaction, so failure finalization must occur after the data unit unwinds. No proven cross-process exclusivity was established during this baseline; unresolved Started records must not be auto-failed or replayed.
