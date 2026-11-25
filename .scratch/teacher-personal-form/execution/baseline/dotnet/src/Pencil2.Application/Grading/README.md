# Grading

## Overview

Legacy assessment suffix extraction and subject alias resolution for historical grade records and Massar compatibility (`Pencil2.Application.Grading`).

## Interface

- `[LegacyAssessmentSuffix.cs:LegacyAssessmentSuffix]` — `public static class LegacyAssessmentSuffix` parsing assessment identifiers from legacy subject text (`Parse`).
- `[MassarSubjectAliases.cs:MassarSubjectAliases]` — `public static class MassarSubjectAliases` resolving legacy French and Arabic aliases to catalog subject codes (`ResolveCode`, internal `NormalizeKey`).

## Invariants

- `[LegacyAssessmentSuffix.cs:LegacyAssessmentSuffix.Parse]` — Recognizes trailing Arabic assessment suffixes (`(فرض N)` with ASCII or Arabic-Indic digits `1..4` mapping to `EXAM_1..EXAM_4`, `(الفرض الشفهي)` mapping to `ORAL`, `(الأنشطة المندمجة)` mapping to `ACTIVITIES`); returns `null` for unknown, out-of-range, or non-matching suffixes.
- `[MassarSubjectAliases.cs:MassarSubjectAliases.ResolveCode]` — Resolves subject codes against `SubjectCatalog` first directly, then falls back to normalized French/Arabic alias dictionaries (first entry wins on collision via `TryAdd`) without fuzzy or partial guessing.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
