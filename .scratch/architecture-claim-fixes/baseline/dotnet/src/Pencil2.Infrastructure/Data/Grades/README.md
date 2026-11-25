# Grades

## Overview

Idempotent backfill migration utility populating canonical subject codes and assessment types (`grades.subject_code`, `grades.assessment`) on legacy grade records (`Pencil2.Infrastructure.Data.Grades`).

## Interface

- `[GradeAssessmentBackfill.cs:GradeAssessmentBackfillResult]` — `public sealed record GradeAssessmentBackfillResult(int Resolved, int Unresolved, int Collisions)`.
- `[GradeAssessmentBackfill.cs:GradeAssessmentBackfill]` — `public static class GradeAssessmentBackfill` exposing `RunAsync(Pencil2DbContext db, CancellationToken ct = default)`.

## Invariants

- `[GradeAssessmentBackfill.cs:GradeAssessmentBackfill.RunAsync]` — Enforces non-null `db` argument via `ArgumentNullException.ThrowIfNull(db)`; rolls back to a named savepoint (`grade_backfill_<guid>`) if an outer transaction exists (throwing `AggregateException` if rollback also fails).
- `[GradeAssessmentBackfill.cs:GradeAssessmentBackfill.BackfillWithinTransactionAsync]` — Operates idempotently on rows where `SubjectCode == null` (`subject_code IS NULL AND deleted_at IS NULL`); resolves canonical codes via `MassarSubjectAliases.ResolveCode(SubjectAveraging.BaseSubject(row.Subject))`; defaults `assessment` to `"EXAM_1"` only when the candidate has no assessment suffix and is the student's unique row for that subject and semester; excludes candidates colliding with stored keys or duplicate batch keys to preserve legacy access.

## Side Effects

- `[GradeAssessmentBackfill.cs:GradeAssessmentBackfill.RunAsync]` — Begins and commits a database transaction via `db.Database.BeginTransactionAsync` when no current transaction exists, or creates/releases a savepoint on `db.Database.CurrentTransaction`.
- `[GradeAssessmentBackfill.cs:GradeAssessmentBackfill.BackfillWithinTransactionAsync]` — Executes raw SQL `UPDATE` commands on `grades` modifying `subject_code` and `assessment` for resolved rows.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
