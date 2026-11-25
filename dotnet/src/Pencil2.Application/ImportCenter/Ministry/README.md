# ImportCenter.Ministry

## Overview

Official ministry reference catalogs and label translations for teacher cadres, grades, marital statuses, and discipline codes used during ministry data imports (`Pencil2.Application.ImportCenter.Ministry`).

## Interface

- `[MinistryDisciplines.cs:MinistryDisciplines]` — `public static class MinistryDisciplines` exposing `ByCode` dictionary and `GetLabels(string?)` lookup.
- `[MinistryLabels.cs:MinistryLabels]` — `public sealed record MinistryLabels(string French, string Arabic)`.
- `[MinistryLabels.cs:MinistryLabelTranslator]` — `public static class MinistryLabelTranslator` exposing `TranslateGrade(string?)`, `TranslateCadre(string?)`, and `TranslateMaritalStatus(string?)`.

## Invariants

- `[MinistryDisciplines.cs:MinistryDisciplines.NormalizeCode]` — Normalizes codes via `ImportNormalizer.ToLatinDigits(code).Trim()` and pads ASCII digit-only codes of length 1..3 with leading zeros (e.g., `"11"` to `"0011"`); unknown codes return `null` without speculative inference, and `[MinistryDisciplines.cs:MinistryDisciplines.FromSubject]` requires `SubjectCatalog.GetLabel` to be non-null.
- `[MinistryLabels.cs:MinistryLabelTranslator.Normalize]` — Normalizes French lookup strings via canonical decomposition (`FormD`), strips `NonSpacingMark` characters and punctuation (`.`, `'`, `\u2019`, `` ` ``), uppercases invariants, and collapses whitespace; `[MinistryLabels.cs:MinistryLabelTranslator.Build]` retains the first entry on normalized-key collisions via `TryAdd`.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
