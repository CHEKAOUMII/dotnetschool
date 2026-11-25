# Enforce Education-Cycle Affiliation During Timetable Grade Reassignment

- **Slug**: `timetable-grade-reassignment-affiliation`
- **Source finding**: [codebase-design-review-2026-11-22.md](../../docs/reviews/codebase-design-review-2026-11-22.md#3-enforce-education-cycle-affiliation-during-timetable-grade-reassignment) (Priority 1, Finding 3)
- **Status**: Build-ready specification
- **Domain vocabulary**: `data school year`, `education cycle`, `section`, `grade record`, `timetable activity`, `confirmed correction` ([GLOSSARY.md](../../GLOSSARY.md))

---

## 1. Problem Statement

Timetable redistribution allows reassigning a subject's timetable activities for a `section` from one teacher to another and, when opted in, synchronizing matching `grade record` teacher attribution inside `TimetableSaveService`'s single unit-of-work transaction.

Today, education-cycle affiliation and active status are inconsistent across the three layers of that workflow:

1. **Candidate selection**: [`TimetableCandidateTeachersProvider.cs`](../../dotnet/src/Pencil2.Application/Timetable/TimetableCandidateTeachersProvider.cs#L100-L134) does not take an `education cycle` code (`cycleCode`). It calls `ITeacherRepository.List(schoolYear)` and filters only `DeletedAt is null && Id > 0 && !string.IsNullOrWhiteSpace(FullName)`, omitting both `Teacher.Active` and `TeacherCycleAffiliation.IsActive`. Furthermore, [`TimetableRedistributionViewModel.RefreshFromWorkspace`](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L432-L456) queries `_candidateProvider.GetCandidateTeachers(...)` once per grid row (N+1 queries) and retains a stale `_pendingAssignments` teacher via `?? pendingTeacher` even if that teacher disappears from the candidate list.
2. **Review**: [`GradeReassignmentReviewService.EvaluateCandidateAsync`](../../dotnet/src/Pencil2.Application/Timetable/GradeReassignmentReviewService.cs#L72-L257) verifies semesters, `Capability.GradesWrite`, `IAcademicWriteGuard`, subgroup ambiguity, and matching `grade record`s via `PreviewReassignmentAsync`, but performs no check that `newTeacherId` is active in the `data school year` or actively affiliated with `cycleCode`. [`EfGradeStore.PreviewReassignmentAsync`](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs#L241-L246) ignores `request.NewTeacherId`.
3. **Commit**: [`EfGradeStore.ReassignTeacherAsync`](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs#L248-L306) checks only `t.Id == request.NewTeacherId && t.SchoolYear == request.SchoolYear && t.Active` without verifying an active `TeacherCycleAffiliation` for `(TeacherId, SchoolYear, CycleCode)`. In addition, line 266 checks `request.ExpectedGradeIds` only when non-null (`if (request.ExpectedGradeIds is not null)`), allowing direct callers to overwrite matched grade rows without a reviewed ID snapshot.

By contrast, historical grade-teacher correction ([`EfGradeTeacherCorrectionStore.cs`](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeTeacherCorrectionStore.cs#L78-L109), [`L206-L222`](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeTeacherCorrectionStore.cs#L206-L222)) already requires both an active `Teacher` in the `data school year` and an active `TeacherCycleAffiliation` (`IsActive == true`) in the target `education cycle`.

### Verified Precondition: Teacher Affiliation Persistence Across Importers and Manual Creation

Code inspection establishes how `TeacherCycleAffiliation` rows are populated today:

- **PPR ministry XML imports** ([`PprXmlReader.cs`](../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/PprXmlReader.cs#L397-L407), [`PprTeachersCommitter.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/Ppr/PprTeachersCommitter.cs#L258-L281)): `PprXmlReader.BuildCycleValues` extracts `cycle_codes` from ministry activity records, and `PprTeachersCommitter.ApplyMinistryAffiliationsAsync` persists active `TeacherCycleAffiliation` rows (`Source = AffiliationSource.Ministry`, `IsActive = true`) via `AffiliationService.ApplyMinistryImportAsync` for every recognized institution cycle. When a PPR row carries no recognized institution cycle code, lines 263–268 intentionally skip affiliation writes rather than guessing a cycle.
- **FET timetable imports** ([`FetTimetableCommitter.cs`](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs#L166-L185)): Never create `Teacher` or `TeacherCycleAffiliation` rows; they resolve timetable names against existing teachers and aliases.
- **Manual teacher creation** ([`TeacherService.cs`](../../dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L147-L170), [`TeachersViewModel.cs`](../../dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs#L1008-L1017), [`TeacherDetailViewModel.cs`](../../dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.cs#L528)): `TeacherService.Add` inserts a `Teacher` row without automatically creating an affiliation; administrators explicitly assign cycle affiliations via `AffiliationService.AddManualAsync`.
- **Database schema** ([`20261116223500_0026_CompositeAnnualForeignKeys.cs`](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261116223500_0026_CompositeAnnualForeignKeys.cs#L1256-L1271), [`L1698`](../../dotnet/src/Pencil2.Infrastructure/Migrations/20261116223500_0026_CompositeAnnualForeignKeys.cs#L1698)): Enforces the composite `(teacher_id, school_year)` foreign key and unique index `IX_teacher_cycle_affiliations_teacher_id_school_year_cycle_code` with no automatic backfill for unaffiliated teachers.

**Policy decision**: Enforce active `TeacherCycleAffiliation` as a hard gate with **no silent fallback or auto-backfill**. This matches `EfGradeTeacherCorrectionStore`'s established policy. Teachers created manually or imported from PPR without a recognized institution cycle must receive an explicit cycle affiliation on the Teachers / Teacher Detail page (`AffiliationService.AddManualAsync`) before becoming reassignment targets in that cycle.

### Policy Decision: Timetable-Only Redistribution (`SyncGrades == false`)

- **Candidate dropdown (`TimetableCandidateTeachersProvider`)**: Enforces the same active-teacher + active-education-cycle-affiliation filter regardless of whether `SyncGrades` is checked. The redistribution page builds one candidate list per `(schoolYear, cycleCode)` before `SyncGrades` is toggled; exposing inactive or wrong-cycle teachers in the redistribution dropdown is itself a domain error and would cause dropdown churn when toggling `SyncGrades`.
- **Timetable-only saves (`TimetableSaveService` with empty `GradeSyncIntents`)**: Remain unaffected for existing timetable activities (including unresolved/legacy FET teacher keys where `TeacherId` is null). Transaction-time affiliation and mandatory `ExpectedGradeIds` revalidation runs inside `EfGradeStore.ReassignTeacherAsync` whenever grade sync executes.

---

## 2. Goals & Non-Goals

### Goals

1. Define a single persistence-layer active-teacher + active-education-cycle-affiliation query (`TeacherCycleEligibilityQueries`) shared by `EfTeacherRepository`, `EfGradeStore`, and `EfGradeTeacherCorrectionStore`.
2. Require `cycleCode` in `ICandidateTeachersProvider` / `TimetableCandidateTeachersProvider` so redistribution candidates include only non-deleted, active teachers with an active `TeacherCycleAffiliation` in `(schoolYear, cycleCode)`, and eliminate the N+1 candidate query in `TimetableRedistributionViewModel.RefreshFromWorkspace`.
3. Drop stale pending redistribution selections on workspace refresh if the previously chosen target teacher is no longer in the cycle's eligible candidate list.
4. Enforce target-teacher eligibility upfront in `GradeReassignmentReviewService.EvaluateCandidateAsync` so unaffiliated or inactive target teachers fail review (`CanSync = false`) before matching grade records are queried or offered for sync.
5. Revalidate active-teacher + active-education-cycle-affiliation inside `EfGradeStore.ReassignTeacherAsync` within `TimetableSaveService`'s ambient unit-of-work transaction, throwing `GradeReassignmentConcurrencyException` (mapped to `TimetableSaveStatus.ConcurrencyConflict`) and rolling back grade writes, timetable changes, and audit entries atomically if eligibility was revoked after review.
6. Make `ReassignGradeTeacherRequest.ExpectedGradeIds` mandatory (non-null, non-empty, positive, deduplicated, exact set match) in `EfGradeStore.ReassignTeacherAsync`.

### Non-Goals

- Do **not** modify `EfGradeStore.ResolveTeacherAsync` (tracked separately under `Adjacent follow-ups` in the design review).
- Do **not** modify `TimetableSaveRequest.Participant` permission enforcement (tracked separately under `Adjacent follow-ups`).
- Do **not** auto-create or backfill `TeacherCycleAffiliation` rows during PPR import, manual teacher creation, or EF migrations.
- Do **not** introduce a new standalone application service or DI-registered eligibility repository port when existing ports (`ITeacherRepository` and `IGradeStore`) already serve the two application consumers.

---

## 3. Proposed Architecture

### Single Source of Truth for Eligibility

All persistence checks converge on one internal static EF Core helper class in `Pencil2.Infrastructure.Repositories`:

```mermaid
flowchart TD
    Q["TeacherCycleEligibilityQueries (single EF predicate)"]
    T["EfTeacherRepository.ListActiveForCycle"] --> Q
    G1["EfGradeStore.IsTeacherEligibleForCycleAsync"] --> Q
    G2["EfGradeStore.ReassignTeacherAsync"] --> Q
    C["EfGradeTeacherCorrectionStore (ListEligible & Apply)"] --> Q

    P["TimetableCandidateTeachersProvider"] --> T
    R["GradeReassignmentReviewService.EvaluateCandidateAsync"] --> G1
    S["TimetableSaveService -> GradeReassignmentSaveParticipant"] --> G2
    VM["TimetableRedistributionViewModel.RefreshFromWorkspace"] --> P
```

The single eligibility predicate on `Pencil2DbContext` is:
- `Teacher` row exists with `t.SchoolYear == normalizedYear && t.Active` (soft-deleted teachers are already excluded by `ModelBuilderExtensions` global query filter `e.DeletedAt == null`), **and**
- `TeacherCycleAffiliation` row exists with `a.TeacherId == t.Id && a.SchoolYear == normalizedYear && a.CycleCode == normalizedCycle && a.IsActive`.

### End-to-End Enforcement Sequence

1. **Candidate listing** (`TimetableRedistributionViewModel.RefreshFromWorkspace` -> `ICandidateTeachersProvider.GetAllCandidateTeachers(schoolYear, cycleCode, document)` -> `ITeacherRepository.ListActiveForCycle(schoolYear, cycleCode)`):
   - Fetches eligible teachers once per workspace refresh (instead of once per grid row), then ranks specialty matches vs. alternative specialties per row in memory using `TimetableCandidateTeachersProvider.OrderCandidatesForSubject`.
   - If a previously selected teacher in `_pendingAssignments` is no longer present in `candidates`, removes that pending assignment, clears the row selection, and invalidates grade review.
2. **Grade-sync review** (`GradeReassignmentReviewService.EvaluateCandidateAsync`):
   - Runs after input shape, `Capability.GradesWrite`, `IAcademicWriteGuard`, and ambiguous-subgroup checks, and **before** `PreviewReassignmentAsync`.
   - Calls `await _gradeStore.IsTeacherEligibleForCycleAsync(newTeacherId.Value, schoolYear.Trim(), cycleCode.Trim(), ct)`.
   - On `false`, returns `GradeSyncReviewItem` with `CanSync = false`, `IsSubgroupAmbiguous = false`, `IsPermissionDenied = false`, `MatchedRecordsCount = 0`, `PreviewedGradeIds = []`, and Arabic `Reason = "الأستاذ المستهدف غير نشط أو غير منتسب لهذا السلك في هذه السنة الدراسية."`.
3. **Transaction-time commit** (`TimetableSaveService.SaveAsync` -> `IUnitOfWork.ExecuteAsync` -> `GradeReassignmentSaveParticipant.ExecuteAsync` -> `EfGradeStore.ReassignTeacherAsync`):
   - Validates `request.NewTeacherId is > 0`, non-blank `SchoolYear`/`CycleCode`, and calls `TeacherCycleEligibilityQueries.FindActiveAffiliatedTeacherAsync(context, request.NewTeacherId.Value, year, cycle, ct)`. If `null`, throws `GradeReassignmentConcurrencyException`.
   - Validates `request.ExpectedGradeIds` is non-null, non-empty, contains only positive IDs, has no duplicates, and equals the set of matched grade record IDs queried in the transaction. If not, throws `GradeReassignmentConcurrencyException`.
   - Because `GradeReassignmentConcurrencyException` inherits from `TimetableConcurrencyException` ([`TimetableExceptions.cs`](../../dotnet/src/Pencil2.Application/Timetable/TimetableExceptions.cs#L102)), `TimetableSaveService.SaveAsync` ([`TimetableSaveService.cs`](../../dotnet/src/Pencil2.Application/Timetable/TimetableSaveService.cs#L319-L325)) catches it outside `IUnitOfWork.ExecuteAsync`, causing `EfUnitOfWork` to roll back all grade updates (including earlier intents in a multi-intent batch), leaving timetable revision/document untouched, committing zero `AuditLog` entries, keeping `TimetableWorkspace.IsDirty == true`, and returning `TimetableSaveResult.ConcurrencyConflict(...)`.

---

## 4. Alternatives Considered

| Option | Approach | Trade-offs | Decision |
| --- | --- | --- | --- |
| **A (Selected)** | Extract one internal EF Core helper (`TeacherCycleEligibilityQueries`) in `Pencil2.Infrastructure.Repositories`; add fail-closed default interface methods `ListActiveForCycle` on `ITeacherRepository` and `IsTeacherEligibleForCycleAsync` on `IGradeStore`. | Zero new DI services or constructor changes on `GradeReassignmentReviewService` or `TimetableCandidateTeachersProvider`; zero breakage across 30+ unrelated test fakes; keeps `ApplicationAuthorizationArchitectureTests` allowlist unchanged; single SQL predicate across all 4 call sites. | **Selected** |
| **B** | Introduce a new `ITeacherCycleEligibilityQuery` port in `Pencil2.Application` + `EfTeacherCycleEligibilityQuery` in `Pencil2.Infrastructure` and inject it into `TimetableCandidateTeachersProvider`, `GradeReassignmentReviewService`, and `EfGradeStore`. | Adds new interface, class, DI registration (`ServiceCollectionExtensions.cs`), and constructor parameters on 3 types plus test harnesses for a two-method read query already served by `ITeacherRepository` and `IGradeStore`. | Rejected (unnecessary wrapper) |
| **C** | Check eligibility only at commit (`EfGradeStore.ReassignTeacherAsync`), leaving candidate dropdown and review unfiltered. | Users could select an unaffiliated teacher, review "ready to sync", apply batch edits, and fail only when clicking Save, losing work or triggering confusing concurrency errors. | Rejected (poor UX & late failure) |
| **D** | Auto-create `TeacherCycleAffiliation` or allow teachers with zero affiliations to pass as a legacy fallback. | Silently bypasses institution cycle boundaries and contradicts `EfGradeTeacherCorrectionStore`'s strict affiliation requirement. | Rejected (violates cycle isolation) |

---

## 5. Risks & Limits

- **Manually created or cycle-less PPR teachers missing from redistribution dropdown**: Teachers without an active `TeacherCycleAffiliation` row for the active cycle will no longer appear in the redistribution candidate dropdown. Mitigation: documented policy directs managers to add the manual cycle affiliation on the Teachers / Teacher Detail page (`AffiliationService.AddManualAsync`), matching the existing historical grade-teacher correction flow.
- **Existing test fixtures lacking affiliation rows**: Integration tests such as [`TimetableGradeSyncIntegrationTests.cs`](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TimetableGradeSyncIntegrationTests.cs#L316-L318) currently seed `Teacher` rows without `TeacherCycleAffiliation` rows. Mitigation: explicitly updated in Phase 4 alongside new negative regression tests.
- **Default interface methods on `ITeacherRepository` and `IGradeStore`**: Both new interface methods default to fail-closed (`[]` and `false`) so unrelated test doubles compile cleanly without silently allowing unaffiliated teachers in any new test. Any test double exercising candidate listing or grade review must explicitly opt in by returning eligible teachers / `true`.
- **Direct callers of `GradeService.ReassignTeacherAsync` without `ExpectedGradeIds`**: Making `ExpectedGradeIds` mandatory rejects any caller passing `ExpectedGradeIds: null`. Verified via codebase search that zero production callers pass null (`GradeReassignmentSaveParticipant.BuildRequests` always populates `ExpectedGradeIds` from `intent.PreviewedGradeIds`).
- **Concurrency between dropdown render and save**: An administrator in another session (or on the Teachers page) may deactivate a teacher or remove an affiliation after candidate loading or review. Mitigation: review re-queries eligibility immediately before preview, and `EfGradeStore.ReassignTeacherAsync` re-queries eligibility inside the save transaction, rolling back cleanly on drift.

---

## Detailed Implementation Plan

### Target Scope & File Boundary

**Create (2 files)**

1. `dotnet/src/Pencil2.Infrastructure/Repositories/TeacherCycleEligibilityQueries.cs`
2. `dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableCandidateTeachersProviderTests.cs`

**Modify (13 files)**

1. `dotnet/src/Pencil2.Application/Teachers/TeacherService.cs`
2. `dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRepository.cs`
3. `dotnet/src/Pencil2.Application/Grades/GradeStore.cs`
4. `dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs`
5. `dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeTeacherCorrectionStore.cs`
6. `dotnet/src/Pencil2.Application/Timetable/TimetableCandidateTeachersProvider.cs`
7. `dotnet/src/Pencil2.Application/Timetable/GradeReassignmentReviewService.cs`
8. `dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs`
9. `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs`
10. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/TimetableGradeSyncIntegrationTests.cs`
11. `dotnet/src/Pencil2.Application/Timetable/README.md`
12. `dotnet/src/Pencil2.Infrastructure/Repositories/README.md`
13. `dotnet/src/Pencil2.Application/Grades/README.md`

**Delete**: None (0 files).

**Overlap check**: Zero C# source or test files overlap with `.scratch/checked-page-navigation/spec.md` (Finding 1), `.scratch/council-approval-cohort-fingerprint/spec.md` (Finding 2), or `.scratch/import-preview-staged-memory-and-typed-results/spec.md` (Finding 4). Only `dotnet/src/Pencil2.Application/Grades/README.md` (documentation sync) also appears in Finding 2.

---

### Phase 1: Shared Persistence Eligibility Helper & Store Enforcement

#### Step 1.1 — Create `dotnet/src/Pencil2.Infrastructure/Repositories/TeacherCycleEligibilityQueries.cs`

Create an internal static helper encapsulating the single active-teacher + active-education-cycle-affiliation EF Core query:

```csharp
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Grades;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

internal readonly record struct EligibleTeacherMatch(
    Teacher Teacher,
    TeacherCycleAffiliation Affiliation);

internal static class TeacherCycleEligibilityQueries
{
    internal static IQueryable<Teacher> QueryActiveAffiliatedTeachers(
        Pencil2DbContext context,
        string schoolYear,
        string cycleCode)
    {
        ArgumentNullException.ThrowIfNull(context);
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (year.Length == 0 || cycle.Length == 0)
        {
            return context.Teachers.AsNoTracking().Where(_ => false);
        }

        return context.Teachers
            .AsNoTracking()
            .Where(t =>
                t.SchoolYear == year
                && t.Active
                && context.TeacherCycleAffiliations.Any(a =>
                    a.TeacherId == t.Id
                    && a.SchoolYear == year
                    && a.CycleCode == cycle
                    && a.IsActive))
            .OrderBy(t => t.FullName)
            .ThenBy(t => t.Id);
    }

    internal static async Task<List<EligibleTeacherOption>> ListEligibleTeacherOptionsAsync(
        Pencil2DbContext context,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (year.Length == 0 || cycle.Length == 0)
        {
            return [];
        }

        return await (
            from teacher in context.Teachers.AsNoTracking()
            join affiliation in context.TeacherCycleAffiliations.AsNoTracking()
                on new { TeacherId = teacher.Id, teacher.SchoolYear }
                equals new { affiliation.TeacherId, affiliation.SchoolYear }
            where teacher.SchoolYear == year
                && teacher.Active
                && affiliation.CycleCode == cycle
                && affiliation.IsActive
            orderby teacher.FullName, teacher.Id
            select new EligibleTeacherOption(
                teacher.Id,
                teacher.FullName,
                teacher.SpecialtySubject ?? teacher.Subject,
                year,
                cycle,
                affiliation.Id))
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    internal static async Task<(Teacher? Teacher, TeacherCycleAffiliation? Affiliation)> InspectTeacherEligibilityAsync(
        Pencil2DbContext context,
        int teacherId,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (teacherId <= 0 || year.Length == 0 || cycle.Length == 0)
        {
            return (null, null);
        }

        Teacher? teacher = await context.Teachers
            .AsNoTracking()
            .SingleOrDefaultAsync(
                t => t.Id == teacherId && t.SchoolYear == year && t.Active,
                ct)
            .ConfigureAwait(false);
        if (teacher is null)
        {
            return (null, null);
        }

        TeacherCycleAffiliation? affiliation = await context.TeacherCycleAffiliations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                a => a.TeacherId == teacher.Id
                    && a.SchoolYear == year
                    && a.CycleCode == cycle
                    && a.IsActive,
                ct)
            .ConfigureAwait(false);

        return (teacher, affiliation);
    }

    internal static async Task<EligibleTeacherMatch?> FindActiveAffiliatedTeacherAsync(
        Pencil2DbContext context,
        int teacherId,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        (Teacher? teacher, TeacherCycleAffiliation? affiliation) =
            await InspectTeacherEligibilityAsync(context, teacherId, schoolYear, cycleCode, ct)
                .ConfigureAwait(false);

        return teacher is not null && affiliation is not null
            ? new EligibleTeacherMatch(teacher, affiliation)
            : null;
    }
}
```

#### Step 1.2 — Extend `ITeacherRepository` and `EfTeacherRepository`

- In [`dotnet/src/Pencil2.Application/Teachers/TeacherService.cs`](../../dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L69-L78), add a fail-closed default interface method to `ITeacherRepository`:
  ```csharp
  IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) =>
      [];
  ```
- In [`dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRepository.cs`](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRepository.cs#L26-L36), implement:
  ```csharp
  public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default)
  {
      using DbContextLease lease = _db.Lease();
      return TeacherCycleEligibilityQueries
          .QueryActiveAffiliatedTeachers(lease.Context, schoolYear, cycleCode)
          .ToList();
  }
  ```

#### Step 1.3 — Extend `IGradeStore` and update `EfGradeStore`

- In [`dotnet/src/Pencil2.Application/Grades/GradeStore.cs`](../../dotnet/src/Pencil2.Application/Grades/GradeStore.cs#L201-L217), add a fail-closed default interface method to `IGradeStore`:
  ```csharp
  /// <summary>
  /// Returns true when <paramref name="teacherId"/> refers to a live, active teacher in
  /// <paramref name="schoolYear"/> with an active <c>TeacherCycleAffiliation</c> in
  /// <paramref name="cycleCode"/>.
  /// </summary>
  Task<bool> IsTeacherEligibleForCycleAsync(
      int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
      Task.FromResult(false);
  ```
- In [`dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs`](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs#L241-L306):
  1. Implement `IsTeacherEligibleForCycleAsync`:
     ```csharp
     public async Task<bool> IsTeacherEligibleForCycleAsync(
         int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
     {
         await using DbContextLease lease = _db.Lease();
         EligibleTeacherMatch? match = await TeacherCycleEligibilityQueries
             .FindActiveAffiliatedTeacherAsync(lease.Context, teacherId, schoolYear, cycleCode, ct)
             .ConfigureAwait(false);
         return match is not null;
     }
     ```
  2. Replace lines 256–276 in `ReassignTeacherAsync` with strict affiliation + mandatory `ExpectedGradeIds` validation:
     ```csharp
     if (request.NewTeacherId is not > 0
         || string.IsNullOrWhiteSpace(request.SchoolYear)
         || string.IsNullOrWhiteSpace(request.CycleCode))
     {
         throw new GradeReassignmentConcurrencyException(
             "The target teacher is no longer active or affiliated with this education cycle in this school year. Renewed review required.");
     }

     if (request.ExpectedGradeIds is null || request.ExpectedGradeIds.Count == 0)
     {
         throw new GradeReassignmentConcurrencyException(
             "Grade reassignment requires previewed grade record IDs. Renewed review required.");
     }

     var expectedIds = new HashSet<int>();
     foreach (int expectedId in request.ExpectedGradeIds)
     {
         if (expectedId <= 0 || !expectedIds.Add(expectedId))
         {
             throw new GradeReassignmentConcurrencyException(
                 "Grade reassignment previewed grade record IDs are invalid or duplicated. Renewed review required.");
         }
     }

     EligibleTeacherMatch? targetMatch = await TeacherCycleEligibilityQueries
         .FindActiveAffiliatedTeacherAsync(
             context,
             request.NewTeacherId.Value,
             request.SchoolYear,
             request.CycleCode,
             ct)
         .ConfigureAwait(false);
     if (targetMatch is null)
     {
         throw new GradeReassignmentConcurrencyException(
             "The target teacher is no longer active or affiliated with this education cycle in this school year. Renewed review required.");
     }

     Teacher target = targetMatch.Value.Teacher;
     List<GradeRecord> matched = await QueryReassignmentCandidatesAsync(context, request, ct, trackChanges: true)
         .ConfigureAwait(false);

     var matchedIds = new HashSet<int>(matched.Select(r => r.Id));
     if (!matchedIds.SetEquals(expectedIds))
     {
         throw new GradeReassignmentConcurrencyException(
             $"Grade reassignment preview is stale: expected {expectedIds.Count} matching records, but found {matchedIds.Count}. Renewed review required.");
     }
     ```
  3. Keep lines 278–306 (expected old teacher check, teacher metadata-only updates, `SaveChangesAsync`, and `ReassignGradeTeacherResult`) unchanged.

#### Step 1.4 — Reuse `TeacherCycleEligibilityQueries` in `EfGradeTeacherCorrectionStore`

- In [`dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeTeacherCorrectionStore.cs`](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeTeacherCorrectionStore.cs#L78-L109), replace `ListEligibleTeachersAsync` body with:
  ```csharp
  public async Task<IReadOnlyList<EligibleTeacherOption>> ListEligibleTeachersAsync(
      string schoolYear, string cycleCode, CancellationToken ct = default)
  {
      await using DbContextLease lease = _ambientScope.Lease();
      return await TeacherCycleEligibilityQueries
          .ListEligibleTeacherOptionsAsync(lease.Context, schoolYear, cycleCode, ct)
          .ConfigureAwait(false);
  }
  ```
- In [`dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeTeacherCorrectionStore.cs`](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeTeacherCorrectionStore.cs#L205-L223), replace the two inline queries in `ApplyAsync` with `TeacherCycleEligibilityQueries.InspectTeacherEligibilityAsync` while keeping the exact existing Arabic error messages:
  ```csharp
  (Teacher? targetTeacher, TeacherCycleAffiliation? affiliation) =
      await TeacherCycleEligibilityQueries
          .InspectTeacherEligibilityAsync(
              context, request.ProposedTeacherId, request.SchoolYear, request.CycleCode, ct)
          .ConfigureAwait(false);

  if (targetTeacher is null || !string.Equals(targetTeacher.FullName, request.ProposedTeacherName, StringComparison.Ordinal))
  {
      throw Conflict("المدرس المستهدف غير متاح أو بياناته غير متطابقة.");
  }

  if (affiliation is null)
  {
      throw Conflict("المدرس المستهدف غير منتسب لهذا السلك في هذه السنة.");
  }
  ```

**Phase 1 Checkpoint**:
```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~GradeTeacherCorrectionIntegrationTests"
```
Expected: All existing historical grade-teacher correction integration tests compile and pass with zero behavior regressions.

---

### Phase 2: Candidate Selection & Grade Review Enforcement

#### Step 2.1 — Require `cycleCode` in `ICandidateTeachersProvider` and `TimetableCandidateTeachersProvider`

In [`dotnet/src/Pencil2.Application/Timetable/TimetableCandidateTeachersProvider.cs`](../../dotnet/src/Pencil2.Application/Timetable/TimetableCandidateTeachersProvider.cs#L13-L135):

1. Update `ICandidateTeachersProvider`:
   ```csharp
   public interface ICandidateTeachersProvider
   {
       IReadOnlyList<RedistributionCandidateTeacher> GetCandidateTeachers(
           string schoolYear,
           string cycleCode,
           TimetableDocument document,
           string subjectCode,
           string subjectName);

       IReadOnlyList<RedistributionCandidateTeacher> GetAllCandidateTeachers(
           string schoolYear,
           string cycleCode,
           TimetableDocument document);
   }
   ```
2. Update `TimetableCandidateTeachersProvider`:
   - `GetAllCandidateTeachers(string schoolYear, string cycleCode, TimetableDocument document)` delegates to `BuildMasterCandidateList(schoolYear, cycleCode, document)`.
   - `GetCandidateTeachers(string schoolYear, string cycleCode, TimetableDocument document, string subjectCode, string subjectName)` calls `OrderCandidatesForSubject(BuildMasterCandidateList(schoolYear, cycleCode, document), subjectCode, subjectName)`.
   - Extract `public static IReadOnlyList<RedistributionCandidateTeacher> OrderCandidatesForSubject(IReadOnlyList<RedistributionCandidateTeacher> masterList, string subjectCode, string subjectName)` containing the existing specialty-matching and Arabic-sorting logic (lines 61–97).
   - Update `BuildMasterCandidateList(string schoolYear, string cycleCode, TimetableDocument document)`:
     - Guard `if (_teacherRepository is null || string.IsNullOrWhiteSpace(schoolYear) || string.IsNullOrWhiteSpace(cycleCode)) return [];`.
     - Replace `_teacherRepository.List(schoolYear)` with `_teacherRepository.ListActiveForCycle(schoolYear.Trim(), cycleCode.Trim())`.
     - Strengthen the defensive filter to:
       ```csharp
       .Where(teacher => teacher.DeletedAt is null
           && teacher.Active
           && teacher.Id > 0
           && !string.IsNullOrWhiteSpace(teacher.FullName))
       ```

#### Step 2.2 — Enforce Target-Teacher Eligibility in `GradeReassignmentReviewService`

In [`dotnet/src/Pencil2.Application/Timetable/GradeReassignmentReviewService.cs`](../../dotnet/src/Pencil2.Application/Timetable/GradeReassignmentReviewService.cs#L176-L217), add step 5 right after the ambiguous-subgroup check (line 199) and before building `previewRequest` (line 201):

```csharp
// 5. Verify target teacher is active in the data school year and actively affiliated with the education cycle
bool isTargetEligible = await _gradeStore.IsTeacherEligibleForCycleAsync(
    newTeacherId.Value,
    schoolYear.Trim(),
    cycleCode.Trim(),
    ct).ConfigureAwait(false);
if (!isTargetEligible)
{
    return new GradeSyncReviewItem(
        ClassName: className,
        SubjectCode: subjectCode ?? string.Empty,
        SubjectName: subjectName,
        OldTeacherKey: oldTeacherKey ?? string.Empty,
        OldTeacherId: oldTeacherId,
        OldTeacherName: oldTeacherName,
        NewTeacherKey: newTeacherKey ?? string.Empty,
        NewTeacherId: newTeacherId,
        NewTeacherName: newTeacherName,
        SelectedSemesters: semesters,
        MatchedRecordsCount: 0,
        PreviewedGradeIds: [],
        CanSync: false,
        IsSubgroupAmbiguous: false,
        IsPermissionDenied: false,
        Reason: "الأستاذ المستهدف غير نشط أو غير منتسب لهذا السلك في هذه السنة الدراسية.");
}
```

#### Step 2.3 — Pass `CycleCode`, Eliminate N+1 Queries, and Drop Stale Pending Targets in `TimetableRedistributionViewModel`

In [`dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs`](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L426-L463), update `RefreshFromWorkspace()`:

```csharp
IReadOnlyList<TimetableRedistributionRow> domainRows = TimetableRedistributionRow.BuildRows(Workspace.DraftDocument);
string schoolYear = Workspace.SchoolYear;
string cycleCode = Workspace.CycleCode;
IReadOnlyList<RedistributionCandidateTeacher> masterCandidates =
    _candidateProvider.GetAllCandidateTeachers(schoolYear, cycleCode, Workspace.DraftDocument);

// Build item view models while retaining only still-eligible pending selections
var newItems = new List<TimetableRedistributionRowItemViewModel>(domainRows.Count);
bool droppedStalePending = false;

foreach (var row in domainRows)
{
    IReadOnlyList<RedistributionCandidateTeacher> candidates =
        TimetableCandidateTeachersProvider.OrderCandidatesForSubject(
            masterCandidates,
            row.SubjectCode,
            row.SubjectName);

    var item = new TimetableRedistributionRowItemViewModel(row, candidates, OnRowSelectionChanged);

    if (_pendingAssignments.TryGetValue(row.RowKey, out var pendingTeacher))
    {
        var matched = candidates.FirstOrDefault(c =>
            string.Equals(c.TeacherKey, pendingTeacher.TeacherKey, StringComparison.OrdinalIgnoreCase));
        if (matched is not null)
        {
            item.SetSelectedWithoutNotify(matched);
        }
        else
        {
            _pendingAssignments.Remove(row.RowKey);
            droppedStalePending = true;
            item.SetSelectedWithoutNotify(null);
        }
    }
    else
    {
        item.SetSelectedWithoutNotify(null);
    }

    newItems.Add(item);
}

_allRowItems = newItems;

if (droppedStalePending)
{
    InvalidateGradeReview();
    OnPropertyChanged(nameof(PendingChangesCount));
    NotifyCommandsCanExecute();
}
```

**Phase 2 Checkpoint**:
```powershell
dotnet build dotnet/Pencil2.sln --no-restore
```
Expected: Solution builds cleanly after updating the `CandidateProvider` stub signature in `TimetableRedistributionInteractionTests.cs` (Step 3.2).

---

### Phase 3: Regression Test Matrix & Documentation Sync

#### Step 3.1 — Create `dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableCandidateTeachersProviderTests.cs`

Add focused unit tests covering:

1. `GetAllCandidateTeachers_ReturnsOnlyActiveCycleAffiliatedTeachersAndExcludesInactiveOrDeleted` — Verifies `TimetableCandidateTeachersProvider` passes `(schoolYear, cycleCode)` to `ITeacherRepository.ListActiveForCycle`, excludes `Active == false` and `DeletedAt != null` defensively, and maps `TeacherKey` from document metadata or `dbteacher:{id}`.
2. `GetAllCandidateTeachers_BlankCycleCode_ReturnsEmpty` — Verifies fail-closed empty result when `cycleCode` is empty or whitespace.
3. `GetCandidateTeachers_OrdersMatchingSpecialtyBeforeAlternativeSpecialty` — Verifies specialty grouping and `Warning` formatting stay intact through `OrderCandidatesForSubject`.
4. `EvaluateCandidateAsync_IneligibleTargetTeacher_ReturnsCannotSyncWithoutQueryingGrades` — Uses a stub `IGradeStore` whose `IsTeacherEligibleForCycleAsync` returns `false` and `PreviewReassignmentAsync` throws if invoked; asserts `review.CanSync == false`, `review.MatchedRecordsCount == 0`, `review.PreviewedGradeIds` is empty, `review.IsSubgroupAmbiguous == false`, `review.IsPermissionDenied == false`, and `review.Reason` contains `"غير نشط أو غير منتسب"`.
5. `EvaluateCandidateAsync_EligibleTargetTeacher_QueriesPreviewAndReturnsCanSyncTrue` — Stub returns `true` for `(newTeacherId, schoolYear, cycleCode)` and 1 `GradeRecord`; asserts `CanSync == true` and `PreviewedGradeIds` matches.

#### Step 3.2 — Update `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs`

1. Update `CandidateProvider` (`#L216-L220`) to accept `string cycleCode` on both `GetAllCandidateTeachers` and `GetCandidateTeachers` (supporting mutable candidate list for refresh tests).
2. Update `PreviewGrades` (`#L260-L271`) to override `IsTeacherEligibleForCycleAsync` (returning `true` for eligible IDs by default, configurable per test).
3. Add two regression tests:
   - `ReviewGradesRejectsIneligibleTargetTeacherAndPreventsSyncIntent` — Sets `PreviewGrades` eligibility to `false` for candidate 2; runs `ReviewGradesCommand`; asserts `GradeReviewItems` single item has `CanSync == false`, `ApplyBatchCommand` applies timetable edit without recording any `GradeSyncIntents`.
   - `RefreshDropsPendingSelectionWhenTargetTeacherLosesCycleEligibility` — Selects candidate 2, removes candidate 2 from `CandidateProvider`, triggers workspace refresh (`Undo`/`Redo` or draft change), and asserts `PendingChangesCount == 0`, `PagedRows[0].SelectedTargetTeacher` is `null`, and `CanApplyBatch == false`.

#### Step 3.3 — Update `dotnet/tests/Pencil2.Infrastructure.Tests/Data/TimetableGradeSyncIntegrationTests.cs`

1. Update `TestDatabase.CreateAsync()` (`#L316-L319`) to seed active `TeacherCycleAffiliation` rows for Teacher 1 and Teacher 2 in `(Year, Cycle)` (`Source = AffiliationSource.Ministry, IsActive = true`) so existing happy-path and audit-rollback tests continue passing under the enforced gate.
2. Add four SQLite end-to-end integration tests:
   - `ReviewRejectsUnaffiliatedInactiveAndWrongCycleTargetTeachersUpfront`:
     - Seeds Teacher 3 (active, affiliated only with `CycleCodes.Collegial`), Teacher 4 (active, zero affiliations), and Teacher 5 (`Active = false`, affiliated with `Cycle`).
     - Calls `GradeReassignmentReviewService.EvaluateCandidateAsync` for each targeting `Cycle`; asserts `CanSync == false`, `MatchedRecordsCount == 0`, `PreviewedGradeIds` empty for all three.
   - `RevokingTargetTeacherAffiliationAfterReviewRollsBackGradesTimetableAndCommitsZeroAuditRows`:
     - Seeds two sections (`TCSF-1` and `TCSF-2`) with grade records and two reviewed intents (intent 1 targets Teacher 2 who stays affiliated; intent 2 targets Teacher 3 who is initially actively affiliated with `Cycle`).
     - Reviews both intents via `GradeReassignmentReviewService` (`CanSync == true` for both), applies lessons and records both intents in `TimetableWorkspace`.
     - Revokes Teacher 3's affiliation (`IsActive = false`, and in a companion `[Theory]` case deletes the affiliation row completely) in SQLite.
     - Executes `await workspace.SaveAsync(service)` using real `EfUnitOfWork`, `EfTimetableDataStore`, `EfGradeStore`, and `EfTimetableAuditSink`.
     - Asserts:
       - `result.Status == TimetableSaveStatus.ConcurrencyConflict` and `result.Success == false`.
       - `workspace.IsDirty == true` and `workspace.GradeSyncIntents.Count == 2`.
       - Persisted timetable row remains at `Revision == 1` with original teacher keys on both activities.
       - Persisted grade rows for **both** `TCSF-1` (intent 1 rolled back!) and `TCSF-2` retain `TeacherId == 1` and `TeacherName == "Old"`.
       - `context.AuditLog` has **zero** rows for the failed save.
   - `ReassignTeacherAsyncRejectsNullEmptyInvalidOrDuplicateExpectedGradeIds`:
     - Calls `EfGradeStore.ReassignTeacherAsync` directly with `ExpectedGradeIds` = `null`, `[]`, `[0]`, and `[gradeId, gradeId]`.
     - Asserts each call throws `GradeReassignmentConcurrencyException` and leaves the database grade record untouched.
   - `CandidateTeachersProviderReturnsOnlyActiveCycleAffiliatedTeachersFromDatabase`:
     - Instantiates real `TimetableCandidateTeachersProvider(new EfTeacherRepository(db.Factory, db.Scope))`.
     - Seeds active+affiliated, inactive+affiliated, active+disabled-affiliation (`IsActive = false`), active+other-cycle-only, and soft-deleted teachers.
     - Asserts `GetAllCandidateTeachers(Year, Cycle, doc)` returns **only** the active teachers with `IsActive == true` affiliation in `(Year, Cycle)`.

#### Step 3.4 — Sync Directory READMEs

Update invariant/interface bullets in:
- [`dotnet/src/Pencil2.Application/Timetable/README.md`](../../dotnet/src/Pencil2.Application/Timetable/README.md) — Note `cycleCode` parameter on `ICandidateTeachersProvider` / `TimetableCandidateTeachersProvider` and target-teacher cycle affiliation verification in `GradeReassignmentReviewService`.
- [`dotnet/src/Pencil2.Infrastructure/Repositories/README.md`](../../dotnet/src/Pencil2.Infrastructure/Repositories/README.md) — Note `TeacherCycleEligibilityQueries` shared across `EfTeacherRepository.ListActiveForCycle`, `EfGradeStore` (`IsTeacherEligibleForCycleAsync`, `ReassignTeacherAsync` with mandatory `ExpectedGradeIds`), and `EfGradeTeacherCorrectionStore`.
- [`dotnet/src/Pencil2.Application/Grades/README.md`](../../dotnet/src/Pencil2.Application/Grades/README.md) — Note `IGradeStore.IsTeacherEligibleForCycleAsync` and mandatory `ExpectedGradeIds` invariant on `ReassignTeacherAsync`.

---

### Final Verification Commands

Run all affected test suites after completing Phases 1–3:

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~Timetable|FullyQualifiedName~ApplicationAuthorizationArchitectureTests|FullyQualifiedName~GradeTeacherCorrection"
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~TimetableRedistribution"
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~TimetableGradeSyncIntegrationTests|FullyQualifiedName~GradeTeacherCorrectionIntegrationTests|FullyQualifiedName~TimetableSaveServiceIntegrationTests"
```

Then run full test suites to ensure zero regressions across all projects:

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj
```
