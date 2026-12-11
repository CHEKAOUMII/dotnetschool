# ImportCenter.Fet

## Overview

FET timetable import integration, handling timetable validation, section mapping, teacher resolution with Arabic name similarity matching, subject aliases, and commit orchestration (`Pencil2.Application.ImportCenter.Fet`).

## Interface

- `[ArabicNameSimilarity.cs:ArabicNameSimilarity]` — `public static class ArabicNameSimilarity` providing Arabic string normalization (`Normalize`), Jaro-Winkler (`JaroWinkler`), and combined similarity scoring (`Score`, `Compute`).
- `[FetCycleClassifier.cs:FetCycleClassifier]` — `public static class FetCycleClassifier` (`Classify`, `ClassifyDetailed`, `FetCycleClassification`) for explicit per-set cycle inference (`Known`/`Unknown`/`Conflict`) based on Massar year codes, FET groups, or level labels; conflict requires two credible contradictory signals, and a shape-valid Massar year governs an unrecognized group.
- `[FetMappingCorrection.cs:FetMappingCorrection]` — Correction plan identity (`TeacherOperation`, `SectionOperation`, `IsMappingOperation`, `ForTeacher`, `ForSection`) and request records (`FetTeacherMappingEntry`, `FetTeacherCorrectionRequest`, `FetSectionMappingEntry`, `FetSectionCorrectionRequest`).
- `[FetMappingReadData.cs:FetMappingReadData]` — `public sealed record FetMappingReadData(string SchoolYear, string CycleCode, TimetableDataRow? Timetable, IReadOnlyList<Teacher> Teachers)`.
- `[FetSectionMappingService.cs:FetSectionMappingService]` — `public sealed class FetSectionMappingService` managing section mapping reviews and persistence (`GetAllAsync`, `SaveAsync`, `CaptureCorrectionAsync`, `CorrectHistoricalMappingsAsync`, `FetSectionOption`, `FetSectionItem`, `FetSectionMappingReport`, `FetSectionReview`).
- `[FetSectionNames.cs:FetSectionNames]` — `public static class FetSectionNames` (`ExtractBaseClassName`) for extracting base class names from FET section/subgroup labels.
- `[FetSectionResolution.cs:FetSectionResolution]` — `public sealed record FetSectionResolution(string SourceName, string? SectionCode, string MatchStatus, string? SuggestedCode, IReadOnlyList<string> CandidateSectionCodes)` (`IsMatched`).
- `[FetSectionResolver.cs:FetSectionResolver]` — `public static class FetSectionResolver` (`Resolve`) resolving FET section identifiers against canonical sections, aliases, and confirmed mappings.
- `[FetSubjectMappingService.cs:FetSubjectMappingService]` — `public sealed class FetSubjectMappingService` managing subject candidate resolution and alias persistence (`GetAllAsync`, `SaveAsync`, `FetSubjectCatalogOption`, `FetSubjectItem`, `FetSubjectMappingReport`).
- `[FetSubjectResolver.cs:FetSubjectResolver]` — `public static class FetSubjectResolver` (`Resolve`, `StripTrailingDigits`, `FetSubjectResolution`).
- `[FetTeacherMappingService.cs:FetTeacherMappingService]` — `public sealed class FetTeacherMappingService` providing candidate matching, conflict detection, mapping persistence, and historical corrections (`GetUnresolvedAsync`, `GetReviewAsync`, `SaveAsync`, `CaptureCorrectionAsync`, `CorrectHistoricalMappingsAsync`, `FetSubjectOption`, `FetTeacherCandidate`, `FetUnresolvedTeacher`, `FetTeacherReview`, `FetTeacherMappingReport`, `FetTeacherMappingConflictException`).
- `[FetTeacherResolver.cs:FetTeacherResolver]` — `public static class FetTeacherResolver` (`Resolve`, `CreateDirectory`, `FetTeacherResolution`) and `[FetTeacherDirectory]` indexing one operation's freshly loaded teachers by CIN, alias, and name.
- `[FetTimetableCommitter.cs:FetTimetableCommitter]` — `public sealed class FetTimetableCommitter : IKindImportCommitter` committing validated timetable records (`Kind`, `CommitAsync`, `FetSubjectMetadata`).
- `[FetTimetableSummary.cs:FetTimetableSummary]` — `public sealed record FetTimetableSummary`.
- `[FetTimetableValidator.cs:FetTimetableValidator]` — `public sealed class FetTimetableValidator : IKindImportValidator` (`Kind`, `ValidateAsync`, `FetTimetableErrorCodes`).
- `[IFetMappingCorrectionPlanScope.cs:IFetMappingCorrectionPlanScope]` — Correction scope abstraction (`FetTeacherMappingPlanItem`, `FetSectionMappingPlanItem`, `NullFetMappingCorrectionPlanScope`).
- `[IFetSectionMappingStore.cs:IFetSectionMappingStore]` — `public interface IFetSectionMappingStore` (`ListByYearAndCycleAsync`, `UpsertAsync`).
- `[ISectionStore.cs:ISectionStore]` — `public interface ISectionStore` (`ListActiveByYearAndCycleAsync`, `ListAliasesByCycleAsync`).
- `[ISubjectAliasStore.cs:ISubjectAliasStore]` — `public interface ISubjectAliasStore` (`ListByCycleAsync`, `UpsertAsync`).

## Invariants

- `[FetTimetableValidator.cs:FetTimetableValidator.ValidateRow]` — Classifies every student set of every row up front (`FetTimetableRowRules.ClassifyRow`): skips pure foreign rows outside `context.CycleCode`, rejects cross-cycle/conflicting joint activities (`FET_CLASS_CYCLE_CONFLICT`) and unresolved sets in partially known joint activities or mixed-cycle files (`FET_CLASS_CYCLE_UNKNOWN`, order-invariant), and keeps wholly unknown rows of non-mixed files with the legacy warning; also rejects unknown Arabic days (`FET_DAY_UNKNOWN`), unsupported periods/slots (`FET_HOUR_OUT_OF_RANGE`), empty teacher (`FET_ACTIVITY_NO_TEACHER`), and duplicate teacher-day-period-slot keys (`FET_SLOT_CONFLICT`); emits warnings for class/room overlaps unless sharing a non-empty `activity_id`, and `ImportReviewReport.CanCommit` is true iff `ValidRows > 0`.
- `[FetTimetableCommitter.cs:FetTimetableCommitter.CommitCoreAsync]` — Defensively commits only unambiguous session-cycle rows (conflicting, partially known, and mixed-file unresolved rows are skipped like pure foreign rows), requires `context.ChangesConfirmed == true` to overwrite an existing timetable (`FetTimetableErrorCodes.ReplacesExisting`), rejects JSON payloads exceeding 5 MiB (`FetTimetableErrorCodes.TimetableTooLarge`), merges contiguous slots sharing `activity_id`/metadata into multi-slot `TimetableActivity` entries via an indexed merge scan that preserves activity IDs and disjoint intervals, and passes optimistic concurrency tokens (`Revision`, `GenerationId`) to `ITimetableDataStore.UpsertAsync`.
- `[FetTeacherMappingService.cs:FetTeacherMappingService]` & `[FetSectionMappingService.cs:FetSectionMappingService]` & `[FetSubjectMappingService.cs:FetSubjectMappingService]` — Reads require `Capability.PageView("settings-imports")` and `AccessPolicy.RequireCycle`; writes require `Capability.ImportWrite`, `AccessPolicy.RequireCycle`, and `_guard.Require(...)`. Mapping saves enforce optimistic concurrency (`Revision`, `GenerationId`) and conflict-free aliases (throwing `FetTeacherMappingConflictException` on teacher alias collisions); historical corrections additionally require a matching valid `ConfirmedCorrection.Current`, SHA-256 `ExpectedDataHash`, and unchanged destination before and after `_planScope` execution.

## Side Effects

- `[FetTimetableCommitter.cs:FetTimetableCommitter.CommitCoreAsync]` — Persists the serialized `TimetableDocument` JSON via `ITimetableDataStore.UpsertAsync` inside `IUnitOfWork.ExecuteAsync` and notifies `ITimetableWorkspaceSession.NotifyExternalModification`.
- `[FetSectionMappingService.cs:FetSectionMappingService.SaveMappingsWithinUnitOfWorkAsync]` — Persists confirmed section mappings via `IFetSectionMappingStore.UpsertAsync`, updates timetable JSON via `ITimetableDataStore.UpsertAsync`, and records audit events via `IImportLifecycleAuditSink` within `IUnitOfWork.ExecuteAsync`.
- `[FetSubjectMappingService.cs:FetSubjectMappingService.SaveMappingsWithinUnitOfWorkAsync]` — Persists subject aliases via `ISubjectAliasStore.UpsertAsync`, updates timetable JSON via `ITimetableDataStore.UpsertAsync`, and records audit events via `IImportLifecycleAuditSink` within `IUnitOfWork.ExecuteAsync`.
- `[FetTeacherMappingService.cs:FetTeacherMappingService.SaveMappingsWithinUnitOfWorkAsync]` — Retargets/upserts teacher aliases via `ITeacherImportStore`, updates timetable JSON via `ITimetableDataStore.UpsertAsync`, and records audit events via `IImportLifecycleAuditSink` within `IUnitOfWork.ExecuteAsync`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
