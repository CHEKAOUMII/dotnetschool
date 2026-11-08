# Teachers

## Overview

Teacher master data management, cycle affiliations, assignment reviews, ministry function classification, historical corrections, and name normalization keys (`Pencil2.Application.Teachers`).

## Interface

- `[TeacherService.cs:TeacherService]` — `public sealed class TeacherService` managing teacher CRUD and queries (`ListAsync`, `GetByIdAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `DeleteByYearAsync`, `TeacherListItem`, `TeacherGenderKind`, `TeacherUpsert`, `TeacherFailure`, `ITeacherRepository`, `TeacherQuery`, `TeacherStats`, `TeacherListPredicates`, `TeacherListPaging`).
- `[AffiliationService.cs:AffiliationService]` — `public sealed class AffiliationService` managing institutional and cycle affiliations (`MinistryFunctionClassifier`, `AffiliationFailure`, `MinistryAffiliationImport`, `IAffiliationRepository`).
- `[AssignmentReview.cs:AssignmentReviewService]` — `public sealed class AssignmentReviewService` handling assignment decisions and grade link resolutions (`AssignmentReviewRow`, `IAssignmentReviewRepository`, `AssignmentDecisionRequest`, `AssignmentReviewResult`, `UnresolvedGradeGroup`, `ResolveGradeRequest`, `ResolveGradeResult`).
- `[TeacherCorrection.cs:TeacherCorrection]` — Teacher audit records (`TeacherCorrectionRequest`, `TeacherCorrectionSnapshot`, `ITeacherCorrectionStore`).
- `[AffiliationCorrection.cs:AffiliationCorrection]` — Affiliation audit records (`AffiliationCorrectionRequest`, `AffiliationCorrectionSnapshot`, `IAffiliationCorrectionStore`).
- `[AssignmentCorrection.cs:AssignmentCorrection]` — Assignment audit records (`AssignmentCorrectionRequest`, `AssignmentCorrectionSnapshot`, `IAssignmentCorrectionStore`).
- `[TeacherCode.cs:TeacherCode]` — Formatting teacher codes (`Format`).
- `[TeacherNameKey.cs:TeacherNameKey]` — Name key canonicalization (`NormalizeIdentityKey`, `TokenizeName`, `StripTitlePrefix`).
- `[ITeacherImportStore.cs:ITeacherImportStore]` — Teacher import persistence contract.

## Invariants

- `[TeacherService.cs:TeacherService.CreateAsync]` — Requires `Capability.TeachersWrite`, verifies writability of the academic year via `_guard.Require`, validates required `FullName`, and enforces PPR uniqueness when present.
- `[TeacherService.cs:TeacherService.DeleteAsync]` — Requires `Capability.TeachersDelete` and executes soft-deletion by timestamping `DeletedAt`.
- `[AffiliationService.cs:AffiliationService.ApplyMinistryImportAsync]` — Verifies teacher presence in the target school year and restricts affiliations to valid institution cycles.
- `[TeacherCorrection.cs:TeacherCorrection]`, `[AffiliationCorrection.cs:AffiliationCorrection]`, `[AssignmentCorrection.cs:AssignmentCorrection]` — Enforces two-step confirmed operation match and fingerprint verification.

## Side Effects

- `[TeacherService.cs:TeacherService]` — Creates, updates, and soft-deletes teacher rows in `ITeacherRepository`.
- `[AffiliationService.cs:AffiliationService]` — Updates teacher cycle affiliations in `IAffiliationRepository`.
- `[AssignmentReview.cs:AssignmentReviewService]` — Updates teaching assignments and resolves grade teacher bindings in `IAssignmentReviewRepository`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
