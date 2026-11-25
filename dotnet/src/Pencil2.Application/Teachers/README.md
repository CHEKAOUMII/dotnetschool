# Teachers

## Overview

Teacher master data management, cycle affiliations, assignment reviews, ministry function classification, annual personal-form profile data, weekly workload calculations, historical corrections, and name normalization keys (`Pencil2.Application.Teachers`).

## Interface

- `[TeacherService.cs:TeacherService]` — `public sealed class TeacherService` managing teacher CRUD, queries, and historical corrections (`List`, `Stats`, `ReviewQueue`, `Add`, `Update`, `Delete`, `AddAsync`, `UpdateAsync`, `DeleteAsync`, `SupportsHistoricalCorrection`, `CaptureCorrectionAsync`, `CorrectHistoricalTeacherAsync`, `TeacherListItem`, `TeacherGenderKind`, `TeacherUpsert`, `TeacherFailure`, `ITeacherRepository`, `TeacherQuery`, `TeacherStats`, `TeacherListPredicates`, `TeacherListPaging`).
- `[AffiliationService.cs:AffiliationService]` — `public sealed class AffiliationService` managing institutional and cycle affiliations (`SupportsHistoricalCorrection`, `CaptureCorrectionAsync`, `CorrectHistoricalAffiliationAsync`, `AddManualAsync`, `RemoveManualAsync`, `ApplyMinistryImportAsync`, `MinistryFunctionClassifier`, `AffiliationFailure`, `MinistryAffiliationImport`, `IAffiliationRepository`).
- `[AssignmentReview.cs:AssignmentReviewService]` — `public sealed class AssignmentReviewService` handling assignment decisions and grade link resolutions (`IsManager`, `CanReview`, `SupportsHistoricalCorrection`, `CaptureCorrectionAsync`, `CorrectHistoricalAssignmentAsync`, `GetForTeacherAsync`, `GetReviewQueueAsync`, `ReviewAsync`, `GetUnresolvedGradesAsync`, `ResolveGradesAsync`, `AssignmentReviewRow`, `IAssignmentReviewRepository`, `AssignmentDecisionRequest`, `AssignmentReviewResult`, `UnresolvedGradeGroup`, `ResolveGradeRequest`, `ResolveGradeResult`).
- `[TeacherCorrection.cs:TeacherCorrection]` — Teacher audit helper (`Operation`, `CycleScope`, `For`) and contracts (`TeacherCorrectionRequest`, `TeacherCorrectionSnapshot`, `ITeacherCorrectionStore`).
- `[AffiliationCorrection.cs:AffiliationCorrection]` — Affiliation audit helper (`Operation`, `For`, `Fingerprint`, `FingerprintAbsent`, `Validate`) and contracts (`AffiliationCorrectionRequest`, `AffiliationCorrectionSnapshot`, `IAffiliationCorrectionStore`).
- `[AssignmentCorrection.cs:AssignmentCorrection]` — Assignment audit helper (`Operation`, `For`, `Fingerprint`, `Validate`) and contracts (`AssignmentCorrectionRequest`, `AssignmentCorrectionSnapshot`, `IAssignmentCorrectionStore`).
- `[TeacherCode.cs:TeacherCode]` — CIN normalization (`TryNormalizeCin`).
- `[TeacherNameKey.cs:TeacherNameKey]` — Name key canonicalization (`StripTitlePrefix`, `TokenizeName`, `IsTitleToken`, `BuildNameVariants`, `NormalizeIdentityKey`).
- `[ITeacherImportStore.cs:ITeacherImportStore]` — Teacher import persistence contract (`ListByYearAsync`, `AddAsync`, `UpdateAsync`, `ListAliasesAsync`, `UpsertAliasAsync`, `RetargetAliasAsync`).
- `[TeacherProfileData.cs:TeacherProfileService]` — Loads and saves annual personal-form data (`TeacherProfileDetailsData`, `TeacherProfileSaveRequest`, `TeacherProfileSaveResult`, `ITeacherProfileDetailsRepository`); validates finite non-negative hours/scores, reference workload, and parent-year/capability guards.
- `[TeacherTeachingData.cs:TeacherTeachingDataService]` — Loads the saved timetable, roster counts, and annual profile for one teacher, school year, and cycle. `TeacherTeachingData` carries the matched lessons, derived sections, and workload.
- `[TeacherTeachingData.cs:TeacherWorkloadCalculator]` — Pure weekly arithmetic: distinct timetable periods + manual support/activity hours, remaining and numeric excess; blank manual values remain distinct from zero.

## Invariants

- `[TeacherService.cs:TeacherService.Add]` — Requires `AcademicWriteIntent.ForYear(Capability.TeachersWrite, upsert.SchoolYear)` via `_guard.Require`, validates non-whitespace `FullName` (`"INVALID_RECORD"`) and `SchoolYear` (`"INVALID_SCHOOL_YEAR"`), and excludes soft-deleted teachers (`DeletedAt is null`) from `List`.
- `[TeacherService.cs:TeacherService.Delete]` — Requires `Capability.TeachersDelete` via `AccessPolicy.Require`, verifies non-deleted target teacher exists, enforces `_guard.Require`, and soft-deletes via `SoftDelete`.
- `[AffiliationService.cs:AffiliationService.ApplyMinistryImportAsync]` — Requires `Capability.TeachersWrite`, `_guard.Require`, `CycleAccess.RequireActorCycle`, and known institution cycles; preserves existing `Manual` rows against Ministry overwrites and disables vanished Ministry rows (`IsActive = false`) rather than deleting them.
- `[AssignmentReview.cs:AssignmentReviewService]` — Restricts review queue, decisions (`ReviewAsync`), and unresolved grade resolution (`ResolveGradesAsync`) to manager roles (`Admin`, `Principal`, `Developer`); non-managers only see active `Confirmed` rows in `GetForTeacherAsync`.
- `[TeacherService.cs:TeacherService.CorrectHistoricalTeacherAsync]`, `[AffiliationService.cs:AffiliationService.CorrectHistoricalAffiliationAsync]`, `[AssignmentReview.cs:AssignmentReviewService.CorrectHistoricalAssignmentAsync]` — Enforce historical school years (`< currentYear`), `Capability.YearReopen`, `Capability.TeachersWrite`, `CycleAccess`, active matching `ConfirmedCorrection.Current`, and optimistic concurrency / SHA-256 fingerprint checks.
- `[TeacherProfileData.cs:TeacherProfileService.SaveAsync]` — Requires the teacher and request to share the annual row, rejects non-finite/out-of-range values, applies `AcademicWriteIntent.ForYear(Capability.TeachersWrite, year)`, and passes `ExpectAbsent` when the window loaded no profile row so concurrent creation cannot be overwritten.
- `[TeacherTeachingData.cs:TeacherWorkloadCalculator.Calculate]` — Counts each distinct `(cycle, day, period, slot)` once for joint groups and duplicate lesson copies. It adds manual support and activity totals separately. `HasUnrecordedManual` marks incomplete entry.

## Side Effects

- `[TeacherService.cs:TeacherService]` — Creates, updates, and soft-deletes teacher rows in `ITeacherRepository` (wrapping async writes in `IUnitOfWork.ExecuteAsync` via `Task.Run` when `_unit` is present) and applies historical corrections via `ITeacherCorrectionStore`.
- `[AffiliationService.cs:AffiliationService]` — Upserts/deletes cycle affiliations and records `"manual_upsert"`, `"manual_delete"`, or `"ministry_import"` audits in `IAffiliationRepository` inside `IUnitOfWork.ExecuteAsync`, and persists historical corrections via `IAffiliationCorrectionStore`.
- `[AssignmentReview.cs:AssignmentReviewService]` — Updates teaching assignments and inserts `"manager_review"` suggestions in `IAssignmentReviewRepository`, resolves grade teacher bindings via `IGradeStore.ResolveTeacherAsync`, and persists historical corrections via `IAssignmentCorrectionStore`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
