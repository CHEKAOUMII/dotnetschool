# Aliases

## Overview

Arabic and Latin name resolution engine, executing multi-step matching cascades (exact, token swap, honorific stripping, phonetic Latin skeletons, fuzzy Levenshtein distance, and alias lookups) for teacher and student identity reconciliation (`Pencil2.Application.Aliases`).

## Interface

- `[NameResolver.cs:NameCandidate]` — `public sealed record NameCandidate(int? Id, string Name)`.
- `[NameResolver.cs:NameAlias]` — `public sealed record NameAlias(string AliasNormalized, int CanonicalId)`.
- `[NameResolver.cs:FuzzyCandidateMatch]` — `public sealed record FuzzyCandidateMatch(int? CandidateId, double Confidence, string Name)`.
- `[NameResolver.cs:NameMatch]` — `public sealed record NameMatch(int? CandidateId, double Confidence, string MatchType, string? NormalizedName, bool NeedsReview, IReadOnlyList<FuzzyCandidateMatch>? Candidates)`.
- `[NameResolver.cs:NameMatchTypes]` — `public static class NameMatchTypes` constants (`Exact`, `Swapped`, `Stripped`, `Transliterated`, `Fuzzy`, `Unmatched`, `Alias`).
- `[NameResolver.cs:NameResolver]` — `public sealed class NameResolver` providing `NormalizeName`, `StripTitles`, `LevenshteinDistance`, `Similarity`, `LatinSkeleton`, `Resolve`, and `ResolveWithAliases`.

## Invariants

- `[NameResolver.cs:NameResolver.ResolveWithAliases]` — Evaluates pre-loaded alias matches (`MatchType = Alias`, `Confidence = 1.0`, `NeedsReview = false`) before delegating to `Resolve`, which cascades through: 1) `Exact` (`1.0`), 2) `Swapped` (`0.97`, exactly 2 tokens), 3) `Stripped` (capped at `0.93`, accepting only `Exact`/`Swapped`), 4) `Transliterated` (`0.88`, skeleton similarity `>= 0.88`), and 5) `Fuzzy` (when `allowFuzzy == true`, similarity `>= 0.85`); empty or null input returns `NameMatchTypes.Unmatched`.

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj`
