# Students

## Overview

Student register operations, student card queries, advanced multi-criteria roster filtering, movement tracking, student file compliance status, and historical correction lifecycles (`Pencil2.Application.Students`).

## Interface

- `[StudentCommands.cs:StudentCommandService]` — `public sealed partial class StudentCommandService : IStudentYearClear` handling writes (`CreateAsync`, `BulkUpsertAsync`, `UpdateAsync`, `CorrectHistoricalStudentAsync`, `CorrectionFor`, `DeleteAsync`, `DeleteByYearAsync`, `UpdateStatusBulkAsync`, `AddMovementAsync`, `SetDocumentStatusAsync`, `UpsertFilesBulkAsync`, `CorrectHistoricalStudentFileAsync`).
- `[StudentCommands.cs:IStudentYearClear]` & `[StudentCommands.cs:StudentCorrectionRequest]`.
- `[StudentQueries.cs:StudentQueryService]` — `public sealed class StudentQueryService` managing student read queries (`ListPagedAsync`, `ListByYearAsync`, `GetActiveCodesAsync`, `GetByCodeAsync`, `SearchAsync`, `GetByStatusAsync`, `ListMovementsAsync`, `GetMovementStatsAsync`, `ListFilesByYearAsync`, `ListCodeIndexAsync`).
- `[StudentListQuery.cs:IStudentListQueryService]` & `[StudentListQuery.cs:StudentListQueryService]` — Multi-criteria roster filtering (`StudentListSortColumns`, `StudentListFilter`, `StudentListFilterOptions`, `StudentListFiltering`, `StudentGradeBand`, `StudentGradeBands`, `StudentGender`, `ISectionLevelProvider`).
- `[StudentCardQuery.cs:IStudentCardQuery]` & `[StudentCardQuery.cs:StudentCardQuery]` — Student card and KPI compilation (`StudentCardDto`, `StudentCardGradeKpis`, `StudentCardGradeChip`, `StudentCardSemesterGroup`, `StudentCardSubject`).
- `[StudentGradeGrouping.cs:StudentGradeGrouping]` — Shared grade deduplication and semester header policy (`Deduplicate`, `ShowSemesterHeaders`).
- `[StudentValidation.cs:StudentValidation]` — Validation and pagination helpers (`RequireFields`, `RequireSchoolYear`, `NormalizeYear`, `RequireDate`, `OptionalDate`, `NormalizePagination`, `BuildPaged<T>`, `NormalizeAliases`).
- `[StudentFileCorrection.cs:StudentFileCorrection]` — File correction helpers (`Operation`, `For`, `Fingerprint`, `FingerprintAbsent`, `Validate`) and contracts (`StudentFileCorrectionRequest`, `StudentFileCorrectionSnapshot`, `IStudentFileCorrectionStore`).
- `[StudentMovementCorrection.cs:StudentMovementCorrection]` — Movement corrections (`StudentMovementCorrectionRequest`, `StudentMovementCorrectionSnapshot`, `IStudentMovementCorrectionStore`, `StudentMovementCorrectionService`, `StudentMovementCorrection`).
- `[StudentPorts.cs:IStudentRepository]` & `[StudentPorts.cs:IStudentStatusExcelExporter]`.
- `[StudentDtos.cs:StudentDto]` — Data transfer records (`PagedResult<T>`, `CreateStudentRequest`, `SkippedRow`, `StudentBulkUpsert`, `BulkUpsertResult`, `StatusSummary`, `StudentWithStatus`, `StudentsByStatusResult`, `CodeIndexEntry`, `StudentMovementRow`, `MovementStats`, `AddMovementRequest`, `StudentFileRow`, `FileUpsertItem`, `FilesBulkResult`, `StudentMapper`).

## Invariants

- `[StudentCardQuery.cs:StudentCardQuery.BuildAsync]` — Requires non-null student and `AccessPolicy.RequireCycle`; computes annual general and subject averages via the semester-first policy (compute semesters independently, then average available semesters), filters out non-finite grades, keeps incomplete calculations marked incomplete, and degrades gracefully on non-cancellation store failures (`AbsencesAvailable`/`GradesAvailable`).
- `[StudentCommands.cs:StudentCommandService.BulkUpsertAsync]` — Imposes a hard limit of 5,000 records per batch (`Student.MaxBulkBatch = 5000`); requires `Capability.StudentsWrite` and open school year verified by `_guard.Require(...)`, and forces `Level = string.Empty` on insert.
- `[StudentCommands.cs:StudentCommandService.CreateAsync]` — Requires non-blank `code`, `full_name`, and valid `YYYY/YYYY` `school_year`, plus `Capability.StudentsWrite` write guard; forces `Level = string.Empty`.
- `[StudentCommands.cs:StudentCommandService.CorrectHistoricalStudentFileAsync]` & `[StudentCommands.cs:StudentCommandService.CorrectHistoricalStudentAsync]` & `[StudentMovementCorrection.cs:StudentMovementCorrectionService.CorrectHistoricalMovementAsync]` — Strictly limited to prior closed school years (`string.CompareOrdinal(year, currentYear) < 0`); require `Capability.YearReopen`, domain write capability (`StudentFilesWrite` or `StudentsWrite`), matching `ConfirmedCorrection.Current`, and SHA-256 fingerprint/timeline verification (movement corrections additionally require `EnrollmentExplicitlyReviewed == true` and movement-type/status consistency).
- `[StudentListQuery.cs:StudentListFiltering]` — Searches name/code case-insensitively with `BirthDate` fallback only when no name/code matches, sorts via Arabic (`"ar"`) case-insensitive collation, and resolves `EffectiveLevel` as `sectionsDerived ?? row.Level ?? sectionToLevel`.

## Side Effects

- `[StudentCommands.cs:StudentCommandService]` & `[StudentMovementCorrection.cs:StudentMovementCorrectionService]` — Modifies student roster records, movements, and administrative file tracking in `IStudentRepository`, `IStudentFileCorrectionStore`, and `IStudentMovementCorrectionStore` (using `IUnitOfWork.ExecuteAsync` for deletes and movements).
- `[StudentQueries.cs:StudentQueryService]`, `[StudentListQuery.cs:StudentListQueryService]`, `[StudentCardQuery.cs:StudentCardQuery]` — None (read-only queries).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
