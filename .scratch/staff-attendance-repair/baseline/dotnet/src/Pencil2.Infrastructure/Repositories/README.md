# Repositories

## Overview

Entity Framework Core repository and historical correction store implementations for domain aggregates, students, grades, timetables, attendances, staff, issuance, and identity records (`Pencil2.Infrastructure.Repositories`).

## Interface

- `[EfAbsenceCorrectionStore.cs:EfAbsenceCorrectionStore]` — `public sealed class EfAbsenceCorrectionStore : IAbsenceCorrectionStore`.
- `[EfAbsenceRepository.cs:EfAbsenceRepository]` — `public sealed class EfAbsenceRepository : IAbsenceRepository`.
- `[EfAffiliationCorrectionStore.cs:EfAffiliationCorrectionStore]` — `public sealed class EfAffiliationCorrectionStore : IAffiliationCorrectionStore`.
- `[EfAffiliationRepository.cs:EfAffiliationRepository]` — `public sealed class EfAffiliationRepository : IAffiliationRepository`.
- `[EfAssignmentCorrectionStore.cs:EfAssignmentCorrectionStore]` — `public sealed class EfAssignmentCorrectionStore : IAssignmentCorrectionStore`.
- `[EfAssignmentReviewRepository.cs:EfAssignmentReviewRepository]` — `public sealed class EfAssignmentReviewRepository : IAssignmentReviewRepository`.
- `[EfCalculationIssuanceStore.cs:EfCalculationIssuanceStore]` — `public sealed class EfCalculationIssuanceStore : ICalculationIssuanceStore`.
- `[EfCompensationRepository.cs:EfCompensationRepository]` — `public sealed class EfCompensationRepository : ICompensationRepository`.
- `[EfCorrespondenceRepository.cs:EfCorrespondenceRepository]` — `public sealed class EfCorrespondenceRepository : ICorrespondenceRepository`.
- `[EfFetSectionMappingStore.cs:EfFetSectionMappingStore]` — `public sealed class EfFetSectionMappingStore : IFetSectionMappingStore`.
- `[EfGradeCorrectionStore.cs:EfGradeCorrectionStore]` — `public sealed class EfGradeCorrectionStore : IGradeCorrectionStore`.
- `[EfGradeImportStore.cs:EfGradeImportStore]` — `public sealed class EfGradeImportStore : IGradeImportStore`.
- `[EfGradeStore.cs:EfGradeStore]` — `public sealed class EfGradeStore : IGradeStore`.
- `[EfGradeTeacherCorrectionStore.cs:EfGradeTeacherCorrectionStore]` — `public sealed class EfGradeTeacherCorrectionStore : IGradeTeacherCorrectionStore`.
- `[EfIdentityStores.cs:EfUserStore]` / `[EfIdentityStores.cs:EfRoleStore]` — `public sealed class EfUserStore : IUserStore`, `public sealed class EfRoleStore : IRoleStore`.
- `[EfImportBatchHistoryReader.cs:EfImportBatchHistoryReader]` — `public sealed class EfImportBatchHistoryReader : IImportBatchHistoryReader`.
- `[EfImportBatchStore.cs:EfImportBatchStore]` — `public sealed class EfImportBatchStore : IImportBatchStore`.
- `[EfInspectorRepository.cs:EfInspectorRepository]` — `public sealed class EfInspectorRepository : IInspectorRepository`.
- `[EfProfileCorrectionStore.cs:EfProfileCorrectionStore]` — `public sealed class EfProfileCorrectionStore : IProfileCorrectionStore`.
- `[EfProfileRepository.cs:EfProfileRepository]` — `public sealed class EfProfileRepository : IProfileRepository`.
- `[EfSectionStore.cs:EfSectionStore]` — `public sealed class EfSectionStore : ISectionStore`.
- `[EfStaffAttendanceRepository.cs:EfStaffAttendanceRepository]` — `public sealed class EfStaffAttendanceRepository : IStaffAttendanceRepository`.
- `[EfStudentFileCorrectionStore.cs:EfStudentFileCorrectionStore]` — `public sealed class EfStudentFileCorrectionStore : IStudentFileCorrectionStore`.
- `[EfStudentMovementCorrectionStore.cs:EfStudentMovementCorrectionStore]` — `public sealed class EfStudentMovementCorrectionStore : IStudentMovementCorrectionStore`.
- `[EfStudentRepository.cs:EfStudentRepository]` — `public sealed class EfStudentRepository : IStudentRepository`.
- `[EfSubjectAliasStore.cs:EfSubjectAliasStore]` — `public sealed class EfSubjectAliasStore : ISubjectAliasStore`.
- `[EfSupportSessionReader.cs:EfSupportSessionReader]` — `public sealed class EfSupportSessionReader : ISupportSessionReader`.
- `[EfTagNoteRepository.cs:EfTagNoteRepository]` — `public sealed class EfTagNoteRepository : ITagNoteRepository`.
- `[EfTeacherCorrectionStore.cs:EfTeacherCorrectionStore]` — `public sealed class EfTeacherCorrectionStore : ITeacherCorrectionStore`.
- `[EfTeacherImportStore.cs:EfTeacherImportStore]` — `public sealed class EfTeacherImportStore : ITeacherImportStore`.
- `[EfTeacherRepository.cs:EfTeacherRepository]` — `public sealed class EfTeacherRepository : ITeacherRepository`.
- `[EfTimetableDataStore.cs:EfTimetableDataStore]` — `public sealed class EfTimetableDataStore : ITimetableDataStore`.
- `[JsonStaffTimetableReader.cs:JsonStaffTimetableReader]` — `public sealed class JsonStaffTimetableReader : IStaffTimetableReader`.
- `[SectionLevelProvider.cs:SectionLevelProvider]` — `public sealed class SectionLevelProvider : ISectionLevelProvider`.

## Invariants

- `[EfStudentRepository.cs:EfStudentRepository.ListPagedAsync]` — Employs global query filters to exclude soft-deleted entities; synchronizes context leases with active `AmbientDbScope` units of work.
- `[EfCalculationIssuanceStore.cs:EfCalculationIssuanceStore.AuthorizedPrepareAsync]` — Enforces cycle-specific authorization via `IssuanceEntitlement.RequireWrite(actor, record.CycleCode)` before writing calculation issuance records.
- `[EfGradeStore.cs:EfGradeStore.UpsertAsync]` — Replaces or updates assessment records atomically while maintaining student identity linkage.

## Side Effects

- Executes queries, inserts, updates, and soft-deletes across SQLite tables (`students`, `grades`, `timetables`, `attendances`, `calculation_issuances`, `users`, `roles`) via `Pencil2DbContext`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
