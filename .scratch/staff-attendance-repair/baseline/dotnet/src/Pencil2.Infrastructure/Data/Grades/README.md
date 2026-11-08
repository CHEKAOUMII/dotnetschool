# Grades

## Overview

Idempotent backfill migration utility populating canonical subject codes and assessment types (`grades.subject_code`, `grades.assessment`) on legacy grade records (`Pencil2.Infrastructure.Data.Grades`).

## Interface

- `[GradeAssessmentBackfill.cs:GradeAssessmentBackfillResult]` — `public sealed record GradeAssessmentBackfillResult(int Resolved, int Unresolved, int Collisions)`.
- `[GradeAssessmentBackfill.cs:GradeAssessmentBackfill]` — `public static class GradeAssessmentBackfill` exposing `RunAsync(Pencil2DbContext db, CancellationToken ct = default)`.

## Invariants

- `[GradeAssessmentBackfill.cs:GradeAssessmentBackfill.RunAsync]` — Enforces non-null `db` argument via `ArgumentNullException.ThrowIfNull(db)`; operates idempotently on rows where `SubjectCode == null`; resolves canonical codes via `MassarSubjectAliases.ResolveCode(SubjectAveraging.BaseSubject(row.Subject))`; defaults assessment to `EXAM_1` only when the candidate is the student's unique row for that subject and semester; bypasses key collisions to preserve legacy access.

## Side Effects

- `[GradeAssessmentBackfill.cs:GradeAssessmentBackfill.RunAsync]` — Mutates `GradeRecord` entities and commits updates to the database via `db.SaveChangesAsync`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
