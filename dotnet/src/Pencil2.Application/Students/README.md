# Students

## Overview

Student register operations, student card queries, advanced multi-criteria roster filtering, movement tracking, student file compliance status, and historical correction lifecycles (`Pencil2.Application.Students`).

## Interface

- `[StudentCommands.cs:StudentCommandService]` — `public sealed class StudentCommandService : IStudentYearClear` handling writes (`CreateAsync`, `BulkUpsertAsync`, `DeleteAsync`, `DeleteByYearAsync`, `UpdateAsync`, `AddMovementAsync`, `DeleteMovementAsync`, `SetDocumentStatusAsync`, `BulkUpsertFilesAsync`, `CorrectHistoricalStudentFileAsync`).
- `[StudentCommands.cs:IStudentYearClear]` & `[StudentCommands.cs:StudentCorrectionRequest]`.
- `[StudentQueries.cs:StudentQueryService]` — `public sealed class StudentQueryService` managing student read queries.
- `[StudentListQuery.cs:IStudentListQueryService]` & `[StudentListQuery.cs:StudentListQueryService]` — Multi-criteria roster filtering (`StudentListFilter`, `StudentListFilterOptions`, `StudentListFiltering`, `StudentGradeBand`, `StudentGender`, `ISectionLevelProvider`).
- `[StudentCardQuery.cs:IStudentCardQuery]` & `[StudentCardQuery.cs:StudentCardQuery]` — Student card and KPI compilation (`StudentCardDto`, `StudentCardGradeChip`, `StudentCardSemesterGroup`, `StudentCardSubject`).
- `[StudentFileCorrection.cs:StudentFileCorrection]` — File correction records and store (`StudentFileCorrectionRequest`, `StudentFileCorrectionSnapshot`, `IStudentFileCorrectionStore`).
- `[StudentMovementCorrection.cs:StudentMovementCorrection]` — Movement corrections (`StudentMovementCorrectionRequest`, `StudentMovementCorrectionSnapshot`, `IStudentMovementCorrectionStore`, `StudentMovementCorrectionService`).
- `[StudentPorts.cs:IStudentRepository]` & `[StudentPorts.cs:IStudentStatusExcelExporter]`.
- `[StudentDtos.cs:StudentDto]` — Data transfer records (`CreateStudentRequest`, `StudentBulkUpsert`, `BulkUpsertResult`, `StatusSummary`, `StudentWithStatus`, `StudentsByStatusResult`, `CodeIndexEntry`, `StudentMovementRow`, `StudentFileRow`, `FileUpsertItem`, `FilesBulkResult`, `StudentMapper`).

## Invariants

- `[StudentCommands.cs:StudentCommandService.BulkUpsertAsync]` — Imposes a hard limit of 5,000 records per batch (`Student.MaxBulkBatch = 5000`); requires `Capability.StudentsWrite` and open school year verified by `_guard.Require(AcademicWriteIntent.ForYear(...))`.
- `[StudentCommands.cs:StudentCommandService.CreateAsync]` — Requires non-empty `code`, `full_name`, and valid `school_year`; validates status codes using `StudentStatusCodes.IsValid`.
- `[StudentCommands.cs:StudentCommandService.CorrectHistoricalStudentFileAsync]` — Strictly limited to prior closed school years (`string.CompareOrdinal(year, currentYear) < 0`); requires `Capability.YearReopen`, `Capability.StudentFilesWrite`, and matching `ConfirmedCorrection` token.

## Side Effects

- `[StudentCommands.cs:StudentCommandService]` — Modifies student roster records, movements, and administrative file tracking in `IStudentRepository`, `IStudentFileCorrectionStore`, and `IStudentMovementCorrectionStore`.
- `[StudentQueries.cs:StudentQueryService]`, `[StudentListQuery.cs:StudentListQueryService]`, `[StudentCardQuery.cs:StudentCardQuery]` — None (read-only queries).

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
