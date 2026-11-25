# ImportCenter.Ministry

## Overview

Official ministry reference catalogs and label translations for teacher cadres, grades, marital statuses, and discipline codes used during ministry data imports (`Pencil2.Application.ImportCenter.Ministry`).

## Interface

- `[MinistryDisciplines.cs:MinistryDisciplines]` — `public static class MinistryDisciplines` exposing `ByCode` dictionary and `GetLabels(string?)` lookup.
- `[MinistryLabels.cs:MinistryLabels]` — `public sealed record MinistryLabels(string French, string Arabic)`.
- `[MinistryLabels.cs:MinistryLabelTranslator]` — `public static class MinistryLabelTranslator` exposing `TranslateGrade(string?)`, `TranslateCadre(string?)`, and `TranslateMaritalStatus(string?)`.

## Invariants

- `[MinistryDisciplines.cs:MinistryDisciplines.NormalizeCode]` — Normalizes codes to Latin digits and pads ASCII digit-only codes shorter than 4 digits with leading zeros (e.g., `"11"` to `"0011"`); unknown codes return `null` without speculative inference.
- `[MinistryLabels.cs:MinistryLabelTranslator.Normalize]` — Normalizes French lookup strings via canonical decomposition (`FormD`), strips diacritical non-spacing marks and punctuation (`.`, `'`, `\u2019`, `` ` ``), uppercases invariants, and collapses whitespace.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
