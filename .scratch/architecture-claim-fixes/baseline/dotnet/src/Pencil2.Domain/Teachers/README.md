# Teachers

## Overview

Teacher roster entities, cycle affiliations, ministry function classifications, annual personal-form profile data, staff attendance and absence records, compensation and support sessions, timetable rows, and auxiliary school operations entities (`Pencil2.Domain.Teachers`).

## Interface

- `[Teacher.cs:Teacher]` — `public sealed class Teacher : AuditableEntity, IAudited` (identity, ministry cadre/grade/echelon, function, assignment flags, and `Active`).
- `[Teacher.cs:AffiliationSource]` — `public enum AffiliationSource` (`Ministry`, `Manual`).
- `[Teacher.cs:TeacherCycleAffiliation]` — `public sealed class TeacherCycleAffiliation` (`Id`, `TeacherId`, `SchoolYear`, `CycleCode`, `Source`, `IsActive`, `Reason`, `Note`).
- `[Teacher.cs:TeacherScopeType]` — `public enum TeacherScopeType` (`TeachingAssignment`, `InstitutionWide`) and `[Teacher.cs:MinistryFunctionClassification]` (`public sealed record MinistryFunctionClassification(TeacherScopeType ScopeType, bool NeedsReview)`).
- `[Teacher.cs:AffiliationErrors]` — `public static class AffiliationErrors` exposing affiliation error constants (`UnknownCycle`, `CycleNotInInstitution`, `TeacherNotFound`, `SchoolYearMismatch`, `AffiliationNotFound`, `AffiliationNotManual`) and `ManualNoteMaxLength = 500`.
- `[SmallDomains.cs:Inspector]` — `public sealed class Inspector : AuditableEntity` (with computed `FullName`), `[SmallDomains.cs:SchoolEvent]` (`public sealed class SchoolEvent`), `[SmallDomains.cs:SystemTag]` (`public sealed class SystemTag : AuditableEntity`), and `[SmallDomains.cs:Notification]` (`public sealed class Notification`).
- `[StaffOperations.cs:StaffAttendanceRecord]` — `public sealed class StaffAttendanceRecord : AuditableEntity` (using `Pencil2.Domain.Staff` `AttendanceType` and `AbsencePeriod`).
- `[StaffOperations.cs:CompensationSession]` — `public sealed class CompensationSession : AuditableEntity` and `[StaffOperations.cs:SupportSession]` (`public sealed class SupportSession`).
- `[StaffRecords.cs:TeacherAbsence]` — `public sealed class TeacherAbsence` (`Id`, `TeacherId`, `SchoolYear`, `Date`, `Hours`, `Justified`, `Reason`, `CertificateRef`).
- `[TimetableDataRow.cs:TimetableDataRow]` — `public sealed class TimetableDataRow` (`Id`, `SchoolYear`, `CycleCode`, `DataJson`, `UpdatedAt`, `Revision`, `GenerationId`, `PolicyJson`).
- `[TeacherProfileDetails.cs:TeacherProfileDetails]` — Annual personal-form aggregate (`TeacherId`, `SchoolYear`, nullable personal/professional/family/evaluation fields, manual weekly support/activity hours, optional reference workload) with ordered qualifications and service-history children.
- `[TeacherProfileDetails.cs:TeacherQualification]` / `TeacherPostingRecord` — Plain child rows for further qualifications and service/postings history.
- `[TeacherProfileDetails.cs:TeacherWorkloadReference]` — `PreparatoryWeeklyHours = 24`, `QualifyingWeeklyHours = 21`, `ForCycle`, and `IsValid`.

## Invariants

- `[Teacher.cs:Teacher]` — Implements `IAudited` alongside `AuditableEntity`; defaults `Active` to `true`. `[TeacherProfileDetails.cs:TeacherProfileDetails]` is also audited and keeps nullable answers distinct from `0`/`false`.
- `[Teacher.cs:TeacherCycleAffiliation]` — Defaults `IsActive` to `true`; `[Teacher.cs:AffiliationErrors]` fixes `ManualNoteMaxLength = 500`.
- `[SmallDomains.cs:Inspector.FullName]` — Computed read-only concatenation `string.Concat(LastName, " ", FirstName)`; `Status` defaults to `"نشط"`.
- `[StaffOperations.cs:StaffAttendanceRecord]` — Defaults `Type` to `AttendanceType.Absence` and `AbsencePeriod` to `AbsencePeriod.FullDay`; `[StaffOperations.cs:SupportSession]` defaults `AttendanceStatus` to `"full"`.
- `[TimetableDataRow.cs:TimetableDataRow]` — Defaults optimistic-concurrency `Revision` to `1`.

## Side Effects

- `[TimetableDataRow.cs:TimetableDataRow.GenerationId]` — Invokes `Guid.NewGuid().ToString()` (OS CSPRNG) on each `TimetableDataRow` instantiation; no I/O, persistence, or shared-state mutations occur in this package.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
