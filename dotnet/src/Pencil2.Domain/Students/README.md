# Students

## Overview

Student roster entities, document checklist items, enrollment movements, status/movement code parsers, validation exceptions, and age calculation utilities (`Pencil2.Domain.Students`).

## Interface

- `[Student.cs:StudentStatus]` — `public enum StudentStatus` (`Active`, `Dropout`, `Expelled`, `NotEnrolled`, `TransferredIn`, `Inactive`).
- `[Student.cs:StudentStatusCodes]` — `public static class StudentStatusCodes` exposing slug constants (`Active`, `Dropout`, `Expelled`, `NotEnrolled`, `TransferredIn`, `Inactive`), `Valid`, `NonActive`, `ToCode(StudentStatus)`, `Parse(string?)`, and `IsValid(string?)`.
- `[Student.cs:Student]` — `public sealed class Student : AuditableEntity, IAudited` (`Code`, `FullName`, `FamilyName`, `NormalizedFullName`, `NormalizerVersion`, `BirthDate`, `BirthPlace`, `Gender`, `Section`, `Level`, `SchoolName`, `SchoolYear`, `Status`, `RegistrationType`, `CycleCode`, `UpdatableFields`, `MaxBulkBatch = 5000`, `MaxStatusBulkBatch = 500`).
- `[Student.cs:StudentValidationException]` — `public sealed class StudentValidationException : UserFacingException` with optional error `Code`.
- `[Student.cs:StudentAge]` — `public static class StudentAge` exposing `AgeAt(DateOnly birthDate, DateOnly on)`.
- `[StudentFile.cs:StudentFile]` — `public sealed class StudentFile : AuditableEntity, IAudited` (`StudentId`, `DocKey`, `IsPresent`, `SchoolYear`, `CycleCode`).
- `[StudentMovement.cs:MovementType]` — `public enum MovementType` (`Arrival`, `Departure`, `Internal`, `Dropout`, `Expulsion`, `NotEnrolled`, `TransferredIn`).
- `[StudentMovement.cs:MovementTypeCodes]` — `public static class MovementTypeCodes` exposing slug constants, `StatusEvidence`, `ToCode(MovementType)`, and `Parse(string?)`.
- `[StudentMovement.cs:StudentMovement]` — `public sealed class StudentMovement : AuditableEntity, IAudited` (`StudentId`, `MovementType`, `FromSection`, `ToSection`, `MovementDate`, `Notes`, `SchoolYear`, `CycleCode`).

## Invariants

- `[Student.cs:StudentStatusCodes.IsValid]` — Accepts trimmed codes in `StudentStatusCodes.Valid` (`"active"`, `"dropout"`, `"expelled"`, `"not_enrolled"`, `"transferred_in"`); legacy `"inactive"` is excluded from `Valid` and `NonActive`.
- `[Student.cs:StudentStatusCodes.Parse]` — Trims input and parses all six status slugs (including `"inactive"`), throwing `StudentValidationException` on `null` or unrecognized codes.
- `[Student.cs:Student.UpdatableFields]` — Restricts field-level edits to `{"code", "full_name", "family_name", "birth_date", "birth_place", "gender", "section", "school_name", "status", "registration_type"}`, excluding `"cycle_code"`, `"school_year"`, and derived `"level"`.
- `[Student.cs:Student]` — Defaults `Status` to `StudentStatus.Active` and `RegistrationType` to `"new"`; defines batch limits `MaxBulkBatch = 5000` and `MaxStatusBulkBatch = 500`.
- `[Student.cs:StudentAge.AgeAt]` — Returns `0` when `birthDate > on`; otherwise computes full elapsed years (`on.Year - birthDate.Year`, decremented when `birthDate` month/day exceeds `on` month/day).
- `[StudentMovement.cs:MovementTypeCodes.Parse]` — Trims input and maps the seven movement slugs to `MovementType`, throwing `StudentValidationException` on `null` or unrecognized codes; `MovementTypeCodes.StatusEvidence` restricts status-evidence movements to `{"dropout", "expulsion", "not_enrolled", "transferred_in"}`.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
