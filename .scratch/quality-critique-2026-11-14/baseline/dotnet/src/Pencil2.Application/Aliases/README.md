# Aliases

## Overview

Arabic and Latin name resolution engine, executing multi-step matching cascades (exact, token swap, honorific stripping, phonetic Latin skeletons, fuzzy Levenshtein distance, and alias lookups) for teacher and student identity reconciliation (`Pencil2.Application.Aliases`).

## Interface

- `[NameResolver.cs:NameCandidate]` — `public sealed record NameCandidate(int? Id, string Name)`.
- `[NameResolver.cs:NameAlias]` — `public sealed record NameAlias(string AliasNormalized, int CanonicalId)`.
- `[NameResolver.cs:FuzzyCandidateMatch]` — `public sealed record FuzzyCandidateMatch(int? CandidateId, double Confidence, string Name)`.
- `[NameResolver.cs:NameMatch]` — `public sealed record NameMatch(int? CandidateId, double Confidence, string MatchType, string? NormalizedName, bool NeedsReview, IReadOnlyList<FuzzyCandidateMatch>? Candidates)`.
- `[NameResolver.cs:NameMatchTypes]` — `public static class NameMatchTypes` constants (`Exact`, `Swapped`, `Stripped`, `Transliterated`, `Fuzzy`, `Unmatched`, `Alias`).
- `[NameResolver.cs:NameResolver]` — `public sealed class NameResolver` providing `NormalizeName`, `StripTitles`, `LevenshteinDistance`, `Similarity`, `LatinSkeleton`, and `Resolve` overloads.

## Invariants

- `[NameResolver.cs:NameResolver.Resolve]` — Evaluates candidates through a strict sequential cascade: 1) exact normalized match, 2) swapped tokens (first/last name inversion), 3) title-stripped match, 4) Latin skeleton transliteration, 5) fuzzy Levenshtein comparison (`allowFuzzy` defaults to `false` and requires explicit opt-in), and pre-loaded alias map lookups; empty or null input immediately returns `NameMatchTypes.Unmatched`.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
