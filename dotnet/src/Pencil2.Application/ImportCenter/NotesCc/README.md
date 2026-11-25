# ImportCenter.NotesCc

## Overview

Metadata, identity probe abstraction, and resolution rules for Massar continuous assessment workbooks (NotesCC), covering cycle, semester, year, subject, and assessment marker extraction (`Pencil2.Application.ImportCenter.NotesCc`).

## Interface

- `[INotesCcIdentityProbe.cs:INotesCcIdentityProbe]` — `public interface INotesCcIdentityProbe` (`ReadIdentityAsync(string, CancellationToken)`).
- `[NotesCcAssessments.cs:NotesCcAssessmentKinds]` — `public static class NotesCcAssessmentKinds` (`Exam`, `Activity`, `Ignored`).
- `[NotesCcAssessments.cs:NotesCcAssessment]` — `public sealed record NotesCcAssessment(string Marker, string Code, string HeaderAr, string Kind, string? LegacySuffix)` (`IsIgnored`, `IsActivity`).
- `[NotesCcAssessments.cs:NotesCcAssessments]` — `public static class NotesCcAssessments` (`All`, `IgnoredMarker`, `ResolveMarker(string?)`, `ResolveCode(string?)`, `HeaderMatches(string?, string?)`).
- `[NotesCcCycleSemesterYear.cs:NotesCcCycleResolution]` — `public sealed record NotesCcCycleResolution(string? CycleCode, string Prefix, string? LabelCycleCode, bool LabelMismatch)` (`IsKnown`).
- `[NotesCcCycleSemesterYear.cs:NotesCcCycle]` — `public static class NotesCcCycle` (`CollegialPrefix`, `QualifiantPrefix`, `Resolve(string?, string?)`, `IsKnownPrefix(string?)`).
- `[NotesCcCycleSemesterYear.cs:NotesCcSemester]` — `public static class NotesCcSemester` (`First`, `Second`, `Resolve(string?)`).
- `[NotesCcCycleSemesterYear.cs:NotesCcYearResolution]` — `public sealed record NotesCcYearResolution(string? SchoolYear, int? StartYear, int? YearId, bool? YearIdMatches)`.
- `[NotesCcCycleSemesterYear.cs:NotesCcYear]` — `public static class NotesCcYear` (`YearIdOffset`, `Resolve(string?, string?)`, `ParseYearId(string?)`).
- `[NotesCcIdentity.cs:NotesCcIdentity]` — `public sealed record NotesCcIdentity(...)` (`FromMetadata(IReadOnlyDictionary<string, string?>)`).
- `[NotesCcMetadata.cs:NotesCcAssessmentColumn]` — `public sealed record NotesCcAssessmentColumn(string Column, string Marker, string? Header)`.
- `[NotesCcMetadata.cs:NotesCcMetadata]` — `public static class NotesCcMetadata` (`IsNotesCc`, `ReadAssessmentColumns`, `ParsePairs`).
- `[NotesCcMetadataKeys.cs:NotesCcMetadataKeys]` — `public static class NotesCcMetadataKeys` defining metadata property constants.
- `[NotesCcSubjectResolver.cs:NotesCcSubjectResolution]` — `public sealed record NotesCcSubjectResolution(string? Code, string? Label, string? FileLabelCode, bool LabelMismatch)` (`IsResolved`).
- `[NotesCcSubjectResolver.cs:NotesCcSubjectResolver]` — `public static class NotesCcSubjectResolver` (`Resolve`, `ResolveK5`, `ResolveLabel`).

## Invariants

- `[NotesCcCycleSemesterYear.cs:NotesCcCycle.Resolve]` — Level code prefix (`O5`) is authoritative (`"2A"` maps to `CycleCodes.Collegial`, `"3A"` maps to `CycleCodes.Qualifiant`); other prefixes return null; mismatch with `levelLabel` (`D9`) sets `LabelMismatch = true`.
- `[NotesCcCycleSemesterYear.cs:NotesCcSemester.Resolve]` — Checks normalized Arabic substrings (`"الاولي"` / `"الاولى"` maps to `"1"`, `"الثانيه"` / `"الثانية"` maps to `"2"`), returning `null` when unrecognized.
- `[NotesCcCycleSemesterYear.cs:NotesCcYear.Resolve]` — `yearLabel` (`D13`) is authoritative for school year; `yearId` (`M5`) is validated against `startYear - YearIdOffset (2007)`.
- `[NotesCcAssessments.cs:NotesCcAssessments.HeaderMatches]` — Row-15 marker is authoritative over row-16 header; ignored notes block (`#100#`) always returns `true`.
- `[NotesCcMetadata.cs:NotesCcMetadata.ReadAssessmentColumns]` — Requires non-null `metadata` (`ArgumentNullException.ThrowIfNull`), keeps the first occurrence of duplicate columns, and returns empty if no valid marker pairs exist.
- `[NotesCcSubjectResolver.cs:NotesCcSubjectResolver.Resolve]` — Massar subject code `K5` is authoritative and normalized to 4 digits; `subjectLabel` (`O11`) is a fallback and generates `LabelMismatch` when differing from K5.

## Side Effects

- `[INotesCcIdentityProbe.cs:INotesCcIdentityProbe.ReadIdentityAsync]` — Contract reads identity metadata from the file at `path`.
- `[NotesCcSubjectResolver.cs:NotesCcSubjectResolver.K5Codes]` — Lazily loads embedded resource `Pencil2.Application.ImportCenter.NotesCc.massar-subject-codes.json` on first `ResolveK5` call (throwing `InvalidOperationException` if missing or empty); otherwise no persistent side effects.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
