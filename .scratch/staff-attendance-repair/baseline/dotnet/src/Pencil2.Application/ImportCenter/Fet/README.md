# ImportCenter.Fet

## Overview

FET timetable import integration, handling timetable validation, section mapping, teacher resolution with Arabic name similarity matching, subject aliases, and commit orchestration (`Pencil2.Application.ImportCenter.Fet`).

## Interface

- `[ArabicNameSimilarity.cs:ArabicNameSimilarity]` — `public class ArabicNameSimilarity` providing Arabic string normalization, Jaro-Winkler, Levenshtein, and token-set similarity matching.
- `[FetCycleClassifier.cs:FetCycleClassifier]` — `public class FetCycleClassifier` for cycle inference based on FET subjects, sections, or activities.
- `[FetMappingCorrection.cs:FetMappingCorrection]` — Correction request records (`FetTeacherMappingEntry`, `FetTeacherCorrectionRequest`, `FetSectionMappingEntry`, `FetSectionCorrectionRequest`).
- `[FetMappingReadData.cs:FetMappingReadData]` — `public sealed record FetMappingReadData(IReadOnlyList<FetSectionMappingEntry> Sections, IReadOnlyList<FetTeacherMappingEntry> Teachers)`.
- `[FetSectionMappingService.cs:FetSectionMappingService]` — `public sealed class FetSectionMappingService` managing section mapping reviews, candidate matching, and persistence (`FetSectionOption`, `FetSectionItem`, `FetSectionMappingReport`, `FetSectionReview`).
- `[FetSectionNames.cs:FetSectionNames]` — `public static class FetSectionNames` for parsing and formatting FET section and subgroup names.
- `[FetSectionResolution.cs:FetSectionResolution]` — `public sealed record FetSectionResolution(string FetSectionName, string? SectionCode, bool IsResolved, string? Reason)`.
- `[FetSectionResolver.cs:FetSectionResolver]` — `public sealed class FetSectionResolver` resolving FET section identifiers against catalog sections.
- `[FetSubjectMappingService.cs:FetSubjectMappingService]` — `public sealed class FetSubjectMappingService` managing subject candidate resolution and alias persistence (`FetSubjectCatalogOption`, `FetSubjectItem`, `FetSubjectMappingReport`).
- `[FetSubjectResolver.cs:FetSubjectResolver]` — `public sealed class FetSubjectResolver` resolving FET subject names (`FetSubjectResolution`).
- `[FetTeacherMappingService.cs:FetTeacherMappingService]` — `public sealed class FetTeacherMappingService` providing candidate matching, conflict detection, and mapping persistence (`FetTeacherCandidate`, `FetUnresolvedTeacher`, `FetTeacherReview`, `FetTeacherMappingReport`, `FetTeacherMappingConflictException`).
- `[FetTeacherResolver.cs:FetTeacherResolver]` — `public sealed class FetTeacherResolver` resolving teacher names (`FetTeacherResolution`).
- `[FetTimetableCommitter.cs:FetTimetableCommitter]` — `public sealed class FetTimetableCommitter : IKindImportCommitter` committing validated timetable records (`FetSubjectMetadata`).
- `[FetTimetableSummary.cs:FetTimetableSummary]` — `public sealed record FetTimetableSummary`.
- `[FetTimetableValidator.cs:FetTimetableValidator]` — `public sealed class FetTimetableValidator : IKindImportValidator` validating timetable rows (`FetTimetableErrorCodes`).
- `[IFetMappingCorrectionPlanScope.cs:IFetMappingCorrectionPlanScope]` — Correction scope abstraction (`FetTeacherMappingPlanItem`, `FetSectionMappingPlanItem`, `NullFetMappingCorrectionPlanScope`).
- `[IFetSectionMappingStore.cs:IFetSectionMappingStore]` — `public interface IFetSectionMappingStore` for persisting section mappings.
- `[ISectionStore.cs:ISectionStore]` — `public interface ISectionStore` for section lookups.
- `[ISubjectAliasStore.cs:ISubjectAliasStore]` — `public interface ISubjectAliasStore` for subject alias persistence.

## Invariants

- `[FetTimetableValidator.cs:FetTimetableValidator.ValidateAsync]` — Requires non-null rows and context. Validates required activity attributes (teacher, subject, day, hour, duration), checks for room and teacher collisions, validates cycle consistency, and reports unmapped teachers or sections as blocking rejects or warnings.
- `[FetTeacherMappingService.cs:FetTeacherMappingService]` — Enforces unambiguous mapping; conflicting manual overrides throw `FetTeacherMappingConflictException`.
- `[FetTimetableCommitter.cs:FetTimetableCommitter.CommitAsync]` — Requires `Capability.TimetableWrite`, persists activities via `ITimetableDataStore` within `IUnitOfWork.ExecuteAsync`.

## Side Effects

- `[FetTimetableCommitter.cs:FetTimetableCommitter.CommitAsync]` — Persists timetable activities and teacher/section assignments via `ITimetableDataStore` inside `IUnitOfWork.ExecuteAsync`.
- `[FetSectionMappingService.cs:FetSectionMappingService.SaveSectionMappingsAsync]` — Persists section mappings via `IFetSectionMappingStore`.
- `[FetSubjectMappingService.cs:FetSubjectMappingService.SaveSubjectAliasesAsync]` — Persists subject aliases via `ISubjectAliasStore`.
- `[FetTeacherMappingService.cs:FetTeacherMappingService.SaveTeacherMappingsAsync]` — Persists teacher mappings via mapping storage.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
