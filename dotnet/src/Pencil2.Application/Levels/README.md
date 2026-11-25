# Levels

## Overview

Educational cycle inference (Primary, Collegial, Qualifiant) from section codes and Arabic level names, and canonical 41-level Qualifiant track matching (`Pencil2.Application.Levels`).

## Interface

- `[EducationCycles.cs:EducationPlacement]` — `public sealed record EducationPlacement(string? Section, string? Level)`.
- `[EducationCycles.cs:EducationCycles]` — `public static class EducationCycles` providing cycle classification (`InferCycleFromSection`, `InferCycleFromLevel`, `InferEducationPlacement`).
- `[QualifiantLevels.cs:QualifiantLevels]` — `public static class QualifiantLevels` exposing the 41-level catalog (`Levels`) and section classifier (`MatchLevelFromSection`).

## Invariants

- `[EducationCycles.cs:EducationCycles.InferCycleFromSection]` — Matches `ApicSection` before `PrimarySection` so `'1APIC'` classifies as `Collegial` rather than `Primary`.
- `[EducationCycles.cs:EducationCycles.InferEducationPlacement]` — Fails closed: if inferred cycle from section conflicts with inferred cycle from level, returns `null` without guessing; passing a `null` `EducationPlacement` instance throws `ArgumentNullException.ThrowIfNull`.
- `[QualifiantLevels.cs:QualifiantLevels.MatchLevelFromSection]` — Never returns `null`; strips trailing numeric suffixes, evaluates longest catalog prefix match first, then coarse prefix fallbacks (`tc`, `1bac`, `2bac`), defaulting to `("other", section, 99)`.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
