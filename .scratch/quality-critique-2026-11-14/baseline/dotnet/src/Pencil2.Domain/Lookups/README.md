# Lookups

## Overview

Canonical lookup normalization, catalog masters (cycles, education levels, subjects, streams), alias entities, grading profiles and rules, reference data change audit logging, section groupings, teaching assignments, and unresolved import references (`Pencil2.Domain.Lookups`).

## Interface

- `[FetSectionMapping.cs:FetSectionMapping]` — `public sealed class FetSectionMapping : AuditableEntity` (`SchoolYear`, `CycleCode`, `SourceName`, `SectionCode`).
- `[LookupAliases.cs:LevelAlias]` — `public sealed class LevelAlias : AuditableEntity` (`CycleCode`, `RawAlias`, `NormalizedAlias`, `LevelCode`, `Source`, `NormalizerVersion`).
- `[LookupAliases.cs:SubjectAlias]` — `public sealed class SubjectAlias : AuditableEntity` (`CycleCode`, `RawAlias`, `NormalizedAlias`, `SubjectCode`, `Source`, `NormalizerVersion`).
- `[LookupAliases.cs:TeacherAlias]` — `public sealed class TeacherAlias : AuditableEntity` (`TeacherId`, `AliasName`, `AliasNormalized`, `Source`, `SchoolYear`, `NormalizerVersion`).
- `[LookupCatalogs.cs:Cycle]` — `public sealed class Cycle : ISoftDeletable` (`Code`, `LabelAr`, `LabelFr`, `SortOrder`, `IsActive`, `Source`, `SeedVersion`, `CreatedAt`, `UpdatedAt`, `DeletedAt`).
- `[LookupCatalogs.cs:EducationLevel]` — `public sealed class EducationLevel : ISoftDeletable` (`LevelCode`, `CycleCode`, `LabelAr`, `LabelFr`, `SortOrder`, `IsActive`, `IsWildcard`, `Source`, `SeedVersion`, `CreatedAt`, `UpdatedAt`, `DeletedAt`).
- `[LookupCatalogs.cs:EducationSubject]` — `public sealed class EducationSubject : ISoftDeletable` (`SubjectCode`, `LabelAr`, `LabelFr`, `SortOrder`, `IsActive`, `Source`, `SeedVersion`, `CreatedAt`, `UpdatedAt`, `DeletedAt`).
- `[LookupCatalogs.cs:StreamMaster]` — `public sealed class StreamMaster : ISoftDeletable` (`CycleCode`, `StreamCode`, `LabelAr`, `IsActive`, `IsWildcard`, `Source`, `SeedVersion`, `CreatedAt`, `UpdatedAt`, `DeletedAt`).
- `[LookupNormalizer.cs:LookupNormalizer]` — `public static class LookupNormalizer` exposing `Version = 1`, `Normalize(string?)`, `IsJsWhitespace(int)`, and `CollapseWhitespace(string)`.
- `[LookupProfiles.cs:CycleProfile]` — `public sealed class CycleProfile : AuditableEntity` (`CycleCode`, `ProfileVersion`, `UsesCoefficients`, `AssessmentModel`, `IsOfficial`).
- `[LookupProfiles.cs:CycleProfileAssignment]` — `public sealed class CycleProfileAssignment : AuditableEntity` (`SchoolYear`, `CycleCode`, `ProfileVersion`, `RuleSetId`).
- `[LookupRules.cs:RuleSet]` — `public sealed class RuleSet : AuditableEntity` (`SchoolYear`, `Revision`, `Status`, `CreatedBy`, `Reason`, `SeedVersion`).
- `[LookupRules.cs:CoefficientRule]` — `public sealed class CoefficientRule : AuditableEntity` (`RuleSetId`, `CycleCode`, `LevelCode`, `StreamCode`, `SubjectCode`, `Coefficient`, `Source`, `UpdatedBy`, `Reason`).
- `[LookupRules.cs:ExamCountRule]` — `public sealed class ExamCountRule : AuditableEntity` (`RuleSetId`, `CycleCode`, `LevelCode`, `SubjectCode`, `ExamCount`, `Source`, `UpdatedBy`, `Reason`).
- `[LookupRules.cs:SubjectWeightRule]` — `public sealed class SubjectWeightRule : AuditableEntity` (`RuleSetId`, `CycleCode`, `SubjectCode`, `ExamWeightBps`, `ActivityWeightBps`, `Source`, `UpdatedBy`, `Reason`).
- `[RuleChangeLog.cs:RuleChangeLog]` — `public sealed class RuleChangeLog` (`Id`, `ChangedAt`, `ChangedBy`, `TableName`, `RuleSetId`, `EntityKey`, `Action`, `OldValue`, `NewValue`, `Reason`, `MemoRef`).
- `[RuleChangeLog.cs:RuleChangeActions]` — `public static class RuleChangeActions` exposing `UpsertCustom` (`"upsert_custom"`), `ResetOfficial` (`"reset_official"`), `SeedUpdate` (`"seed_update"`), `LabelUpdate` (`"label_update"`), `LabelReset` (`"label_reset"`), and `All`.
- `[Section.cs:Section]` — `public sealed class Section : AuditableEntity` (`SectionCode`, `RawName`, `NormalizedName`, `CycleCode`, `LevelCode`, `StreamCode`, `SchoolYear`, `IsActive`, `NormalizerVersion`).
- `[Section.cs:SectionAlias]` — `public sealed class SectionAlias : AuditableEntity` (`CycleCode`, `RawAlias`, `NormalizedAlias`, `SectionCode`, `Source`, `NormalizerVersion`).
- `[TeacherTeachingAssignment.cs:AssignmentConfidence]` — `public static class AssignmentConfidence` exposing constants `Confirmed` (`"confirmed"`), `ReviewRequired` (`"review_required"`), `Rejected` (`"rejected"`), and `IsValid(string?)`.
- `[TeacherTeachingAssignment.cs:AssignmentDecisionSource]` — `public static class AssignmentDecisionSource` exposing `ImportSuggestion` (`"import_suggestion"`), `PrincipalDecision` (`"principal_decision"`), `AdminDecision` (`"admin_decision"`), and `ManualAssignment` (`"manual_assignment"`).
- `[TeacherTeachingAssignment.cs:TeacherTeachingAssignment]` — `public sealed class TeacherTeachingAssignment` (`Id`, `TeacherId`, `SchoolYear`, `CycleCode`, `LevelCode`, `Section`, `SubjectCode`, `SubjectLabel`, `Source`, `SourceFileName`, `DecisionSource`, `DecidedByUserId`, `DecidedAt`, `Confidence`, `IsActive`).
- `[UnresolvedReference.cs:UnresolvedStatus]` — `public static class UnresolvedStatus` exposing constants `Pending` (`"pending"`), `Accepted` (`"accepted"`), `Rejected` (`"rejected"`), and `Withdrawn` (`"withdrawn"`).
- `[UnresolvedReference.cs:UnresolvedReference]` — `public sealed class UnresolvedReference : AuditableEntity` (`EntityType`, `EntityRowId`, `ColumnName`, `RawText`, `SuggestedCanonical`, `Score`, `Status`, `ReviewedBy`, `ReviewedAt`).

## Invariants

- `[LookupNormalizer.cs:LookupNormalizer.Normalize]` — Converts input to lowercase, strips Arabic diacritics and tatweel, folds alef variants (including wasla) to bare alef, taa marbuta to heh, alef maqsura to yeh, maps Arabic-Indic digits to ASCII, and collapses whitespace; returns empty string for null or empty input.
- `[LookupNormalizer.cs:LookupNormalizer.Version]` — Fixed at `1`; persisting entities stamp `NormalizerVersion` to detect version drifts.
- `[RuleChangeLog.cs:RuleChangeLog]` — Append-only record intentionally omitting `AuditableEntity` inheritance so reference data modification history survives rule set deletion without recursion.
- `[RuleChangeLog.cs:RuleChangeActions]` — Constrained to `upsert_custom`, `reset_official`, `seed_update`, `label_update`, and `label_reset`.
- `[TeacherTeachingAssignment.cs:AssignmentConfidence.IsValid]` — Restricts confidence statuses to `"confirmed"`, `"review_required"`, or `"rejected"`.
- `[UnresolvedReference.cs:UnresolvedReference]` — Defaults `Status` to `UnresolvedStatus.Pending` (`"pending"`).

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
