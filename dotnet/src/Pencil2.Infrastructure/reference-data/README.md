# reference-data

## Overview

Static national reference data CSV files providing official seed definitions for cycles, education levels, streams, exam counts, coefficients, and subject weights (`Pencil2.Infrastructure/reference-data`).

## Interface

- `[coefficients.csv:coefficients.csv]` — Baseline official subject coefficients indexed by cycle, level, and stream.
- `[exam-counts.csv:exam-counts.csv]` — Baseline official exam and continuous assessment count rules.
- `[levels.csv:levels.csv]` — Baseline official education level definitions by academic cycle.
- `[streams.csv:streams.csv]` — Baseline official stream and branch definitions by academic cycle.
- `[weights.csv:weights.csv]` — Baseline official subject weight matrices.

## Invariants

- `[levels.csv:levels.csv]` — Each cycle defines a catch-all wildcard entry (`level_code = "*"`, `sort_order = 9999`, `is_wildcard = true`).
- `[streams.csv:streams.csv]` — Each cycle defines a catch-all wildcard entry (`stream_code = "*"`, `is_wildcard = true`).

## Side Effects

- None

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
