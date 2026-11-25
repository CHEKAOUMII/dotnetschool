# Grading

## Overview

Academic stage rules, coefficient and exam-count models, grade band classification, grade coercion and half-up rounding, mention and class-report comment scales, canonical subject catalog, and grade import provenance ledgers (`Pencil2.Domain.Grading`).

## Interface

- `[ArabicText.cs:ArabicText]` — `public static class ArabicText` exposing `Normalize(string?)` and `NormalizeKey(string?)` (delegating to `LookupNormalizer.Normalize`).
- `[CycleCodes.cs:CycleCodes]` — `public static class CycleCodes` exposing constants `Qualifiant` (`"secondary_qualifiant"`), `Collegial` (`"secondary_collegial"`), `Primary` (`"primary"`), and `IsKnown(string?)`.
- `[GradeBands.cs:GradeBand]` — `public enum GradeBand` (`Poor`, `Pass`, `Average`, `Good`, `Excellent`).
- `[GradeBands.cs:GradeBands]` — `public static class GradeBands` exposing constants `Excellent = 16.0`, `Good = 14.0`, `Average = 12.0`, `Pass = 10.0`, and `Classify(double)`.
- `[GradeImportEntities.cs:GradeImportBatch]` — `public sealed class GradeImportBatch` (`Id`, `SchoolYear`, `CycleCode`, `Section`, `SubjectCode`, `Semester`, `FileName`, `SourceSha256`, `ActorUserId`, `CreatedAt`, `Inserted`, `Updated`, `UndoneAt`).
- `[GradeImportEntities.cs:GradeImportChangeActions]` — `public static class GradeImportChangeActions` exposing `Insert` (`"insert"`), `Update` (`"update"`), and `All`.
- `[GradeImportEntities.cs:GradeImportChange]` — `public sealed class GradeImportChange` (`Id`, `BatchId`, `GradeId`, `Action`, `OldGrade`, `OldAbsence`, `NewGrade`, `NewAbsence`).
- `[GradeValues.cs:GradeValues]` — `public static class GradeValues` exposing `AveragePlaceholder` (`"—"`), `MinGrade = 0`, `MaxGrade = 20`, `JustifiedAbsence` (`"justified"`), `IsGradeEntered(object?)`, `CoerceEntered(object?)`, `Round2(double)`, `IsInRange(double)`, `FormatAverage(double?)`, and `GradeHex` overloads.
- `[RuleSource.cs:RuleSource]` — `public enum RuleSource` (`Official`, `Custom`).
- `[RuleSource.cs:RuleSourceExtensions]` — `public static class RuleSourceExtensions` exposing `ToResultLabel(this RuleSource)` and `Parse(string?)`.
- `[StageRuleEntities.cs:StageRuleSet]` — `public sealed class StageRuleSet` (`Id`, `SchoolYear`, `Revision`, `Status`, `CreatedBy`, `Reason`, `IsActive`).
- `[StageRuleEntities.cs:RuleSetStatuses]` — `public static class RuleSetStatuses` exposing constants `Active` (`"active"`) and `Closed` (`"closed"`).
- `[StageRuleEntities.cs:CoefficientRuleRow]` — `public sealed class CoefficientRuleRow` (`Id`, `RuleSetId`, `CycleCode`, `LevelCode`, `StreamCode`, `SubjectCode`, `Coefficient`, `Source`, `UpdatedBy`, `Reason`).
- `[StageRuleEntities.cs:ExamCountRuleRow]` — `public sealed class ExamCountRuleRow` (`Id`, `RuleSetId`, `CycleCode`, `LevelCode`, `SubjectCode`, `ExamCount`, `Source`, `UpdatedBy`, `Reason`).
- `[StageRuleEntities.cs:SubjectWeightRuleRow]` — `public sealed class SubjectWeightRuleRow` (`Id`, `RuleSetId`, `CycleCode`, `SubjectCode`, `ExamWeightBps`, `ActivityWeightBps`, `Source`, `UpdatedBy`, `Reason`).
- `[StageRuleEntities.cs:CycleProfile]` — `public sealed class CycleProfile` (`CycleCode`, `ProfileVersion`, `UsesCoefficients`).
- `[StageRuleEntities.cs:CycleProfileAssignment]` — `public sealed class CycleProfileAssignment` (`SchoolYear`, `CycleCode`, `ProfileVersion`, `RuleSetId`).
- `[StageRuleEntities.cs:GradeRecord]` — `public sealed class GradeRecord : IAudited, ISoftDeletable, ICycleScoped` (`Id`, `SchoolYear`, `CycleCode`, `StudentId`, `StudentCode`, `Section`, `Subject`, `Grade`, `Semester`, `SubjectCode`, `Assessment`, `Absence`, `MassarStudentId`, `SourceFileName`, `SourceSha256`, `ImportBatchId`, `TeacherId`, `TeacherName`, `CreatedAt`, `UpdatedAt`, `DeletedAt`, `HasCellValue`, `TeacherResolution`).
- `[StageRuleErrorCodes.cs:StageRuleErrorCodes]` — `public static class StageRuleErrorCodes` exposing error code constants, `GetMessage(string?)`, and `Create(string, object?)`.
- `[StageRuleErrorCodes.cs:StageRuleError]` — `public sealed record StageRuleError(string Code, string Message, object? Details = null)`.
- `[StageThresholds.cs:ThresholdBandResult]` — `public sealed record ThresholdBandResult(bool Ok, string? Code, string Stage, string? Key = null, string? Label = null, double Min = 0, double Max = 0)`.
- `[StageThresholds.cs:StageThresholds]` — `public static class StageThresholds` exposing `PassMark = 10`, `ScaleMax = 20`, `MentionUnavailableNotice`, `MentionBandsQualifiant`, `GradeCommentBandsQualifiant`, `IsValidAverage(double)`, `IsPassingAverage(double)`, `ResolveMentionBand(double, string?)`, and `ResolveGradeComment(double, string?)`.
- `[SubjectCatalog.cs:SubjectCatalog]` — `public static class SubjectCatalog` exposing `CodeToLabel`, `NonExamSubjects`, `IsNonExamSubject(string?)`, `ResolveCode(string?)`, and `GetLabel(string?)`.

## Invariants

- `[GradeValues.cs:GradeValues.Round2]` — Implements half-up rounding parity: `Math.Floor(value * 100 + 0.5) / 100`.
- `[GradeValues.cs:GradeValues.IsGradeEntered]` — Distinguishes explicit `0` or `"0"` as entered marks; rejects null, whitespace, NaN, and infinity.
- `[GradeBands.cs:GradeBands.Classify]` — Uses `Round2` and classifies into `Excellent` (`>= 16.0`), `Good` (`>= 14.0`), `Average` (`>= 12.0`), `Pass` (`>= 10.0`), and `Poor` (`< 10.0`).
- `[StageThresholds.cs:StageThresholds.ResolveMentionBand]` — Fails closed for non-qualifiant cycles (`collegial` and `primary` return `Ok = false` with `MissingRule` or `RulesUnavailable`); only `secondary_qualifiant` resolves bands.
- `[SubjectCatalog.cs:SubjectCatalog.ResolveCode]` — Resolves known codes directly or via normalized reverse lookup with `LookupNormalizer.Normalize`; never guesses unmapped subject names (returns `null`).
- `[SubjectCatalog.cs:SubjectCatalog.NonExamSubjects]` — Exempts `"CONDUCT"` (`"المواظبة والسلوك"`) from exam count requirements.
- `[CycleCodes.cs:CycleCodes.IsKnown]` — Matches only `"secondary_qualifiant"`, `"secondary_collegial"`, or `"primary"`; all other cycle codes fail closed.
- `[StageRuleEntities.cs:GradeRecord]` — Implements `IAudited`, `ISoftDeletable`, and `ICycleScoped`; `HasCellValue` is marked `[NotMapped]` for transient import calculation only.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Domain.Tests/Pencil2.Domain.Tests.csproj`
