# Absences

## Overview

Idempotent SQL backfill migration utility populating normalized daily absence records (`absence_days`) from legacy dated absences after import or on startup (`Pencil2.Infrastructure.Data.Absences`).

## Interface

- `[AbsenceDayBackfill.cs:AbsenceDayBackfill]` — `public static class AbsenceDayBackfill` exposing `RunAsync(Pencil2DbContext db, CancellationToken ct = default)`.

## Invariants

- `[AbsenceDayBackfill.cs:AbsenceDayBackfill.RunAsync]` — Enforces non-null `db` argument via `ArgumentNullException.ThrowIfNull(db)` and executes idempotent SQL migration statements defined by migration `_0012_AbsenceDaysAndClassSessionStatus`.

## Side Effects

- `[AbsenceDayBackfill.cs:AbsenceDayBackfill.RunAsync]` — Mutates the database by executing raw SQL migration scripts via `db.Database.ExecuteSqlRawAsync`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
