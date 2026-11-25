# Close Fail-Open Audit Exemption in ClosedYearBackstop

- **Slug**: `closed-year-backstop-audit-gating`
- **Source finding**: [codebase-design-review-2026-11-22.md](../../docs/reviews/codebase-design-review-2026-11-22.md#5-close-the-fail-open-audit-exemption-in-the-closed-year-persistence-backstop) (Priority 2, Finding 5)
- **Status**: Build-ready specification
- **Domain vocabulary**: `historical school year`, `confirmed correction` ([GLOSSARY.md](../../GLOSSARY.md))

---

## 1. Problem Statement

`ClosedYearBackstop` is the EF Core save-time defense-in-depth backstop executed inside [`Pencil2DbContext.SaveChanges`](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L118) and [`SaveChangesAsync`](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L135). Whenever `ConfirmedCorrection.Current` is active, it rejects any tracked entity change outside the confirmed operation's exact scope.

Today, [`ClosedYearBackstop.ThrowIfBlocked`](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L86-L103) exempts `AuditLogEntry` fail-open unless the active operation is on a hardcoded opt-in list of 11 operation names:

```csharp
if (ConfirmedCorrection.Current is { } correction
    && (entry.Entity is not AuditLogEntry
        || correction.Operation.Name == RuleCorrection.Operation
        ... // 11 explicit plan names
        || correction.Operation.Name == AssignmentCorrection.Operation)
    && !IsConfirmedEffect(context, entry, correction))
```

Two of the 13 confirmed-correction operations are omitted from that opt-in list:

1. `TeacherCorrection.Operation` ([`EfTeacherCorrectionStore.cs`](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherCorrectionStore.cs#L20-L49), checked via [`TeacherCorrectionEffects.cs`](../../dotnet/src/Pencil2.Infrastructure/Data/TeacherCorrectionEffects.cs#L31-L48))
2. `StudentCommandService.CorrectStudentOperation` (`"student.update"`, [`StudentCommands.cs`](../../dotnet/src/Pencil2.Application/Students/StudentCommands.cs#L35), checked via [`ClosedYearBackstop.cs`](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L233-L269))

Because neither is on the opt-in list—and any future `IAudited` historical correction omitted from the list would share the same gap—extra `AuditLogEntry` inserts, modifications, or deletions staged in the same `SaveChangesAsync` or in a second `SaveChangesAsync` within the same transaction silently bypass `ClosedYearBackstop`.

Both `Teacher` and `Student` (plus `Section`, and `EducationLevel` via `correctionAudit`) already receive atomic two-pass audit recording from [`AuditSaveChangesInterceptor`](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L88-L162) using the historical-year reason format asserted by [`TeacherCorrectionTests.cs`](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TeacherCorrectionTests.cs#L41-L48) and [`HistoricalCorrectionTests.cs`](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/HistoricalCorrectionTests.cs#L38-L46):

```text
تصحيح تاريخي {correction.Operation.SchoolYear} ({correction.Operation.Name}): {correction.Reason}
```

Duplicating a bespoke `*CorrectionPlan` class (such as `GradeCorrectionPlan`) for `Teacher` and `Student` would add hundreds of lines of boilerplate, require new interceptor skip rules, risk double-audit self-rejection, break the audited reason format, and still leave future `IAudited` historical corrections vulnerable if forgotten in an opt-in list.

---

## 2. Goals & Non-Goals

### Goals

1. Remove the fail-open `AuditLogEntry` opt-in list from `ClosedYearBackstop.ThrowIfBlocked` so **every** `ConfirmedCorrection.Current` fails closed on `AuditLogEntry` writes by default.
2. Track pass-2 audit row ownership inside `AuditSaveChangesInterceptor.SaveWithAudit` and `SaveWithAuditAsync` via an `AsyncLocal` pass-2 scope bound to the exact `(DbContext, ConfirmedCorrection, HashSet<AuditLogEntry>)` (using reference equality) created by `AddAuditRows`.
3. Expose `AuditSaveChangesInterceptor.IsOwnedPassTwoAudit(DbContext, EntityEntry, ConfirmedCorrection)` so `TeacherCorrectionEffects.IsConfirmed`, `ClosedYearBackstop`'s `"student.update"` branch, and future `IAudited` confirmed corrections admit **only** pass-2 `AuditLogEntry` rows created by the interceptor for validated pass-1 domain changes.
4. Keep all 11 existing explicit `*CorrectionPlan` operations routing `AuditLogEntry` checks through their existing plan verifiers without weakening any field/digest checks (including `RuleCorrectionPlan` and `StudentFileCorrectionPlan`).
5. Add regression tests proving that rogue `AuditLogEntry` inserts/updates/deletes—both in the same `SaveChangesAsync` and in a second `SaveChangesAsync` within the same transaction—are rejected and roll back both domain mutations and all audit writes for both `TeacherCorrection` and `"student.update"`, while valid corrections continue committing the exact expected audit row(s) with the historical-year reason format.

### Non-Goals

- Do **not** alter the existing 11 `*CorrectionPlan` classes (`RuleCorrectionPlan`, `RulePackageCorrectionPlan`, `GradeCorrectionPlan`, `GradeTeacherCorrectionPlan`, `StudentMovementCorrectionPlan`, `AbsenceCorrectionPlan`, `StudentFileCorrectionPlan`, `ProfileCorrectionPlan`, `AffiliationCorrectionPlan`, `AssignmentCorrectionPlan`, `FetMappingCorrectionPlan`).
- Do **not** change ordinary (non-`ConfirmedCorrection`) audit behavior or `AuditRetentionService.PurgeAsync`.
- Do **not** change the historical-year audit `Reason` string format.
- Do **not** introduce new `*CorrectionPlan` classes for `Teacher` or `Student`.

---

## 3. Proposed Architecture

### Execution Order & Pass-2 Ownership

```mermaid
sequenceDiagram
    participant Caller
    participant Db as Pencil2DbContext
    participant Backstop as ClosedYearBackstop
    participant Int as AuditSaveChangesInterceptor

    Caller->>Db: SaveChangesAsync()
    Db->>Backstop: ThrowIfBlocked (PassTwoScope == null)
    Note over Backstop: Rejects any caller-staged AuditLogEntry<br/>not explicitly owned by an active plan!
    Db->>Int: SavingChangesAsync()
    Int->>Int: Capture(context) on validated domain entries
    Int->>Db: Pass 1: SaveChangesAsync() (PassTwoScope == null)
    Db->>Backstop: ThrowIfBlocked (validates domain entries)
    Int->>Int: auditRows = AddAuditRows(context, plans)
    Int->>Int: EnterPassTwoAuditScope(context, correction, auditRows)
    Int->>Db: Pass 2: SaveChangesAsync()
    Db->>Backstop: ThrowIfBlocked (PassTwoScope active)
    Backstop->>Int: IsOwnedPassTwoAudit(context, entry, correction)
    Note over Int: Checks ReferenceEquals(context, correction),<br/>ReferenceEqualityComparer.Contains(audit),<br/>State == Added, Id == 0 + IsTemporary,<br/>ActorUserId, CycleCode, and exact Reason
    Int->>Int: Dispose PassTwoAuditScope (finally)
```

### Why This Fails Closed Against Every Attack Path

1. **Same `SaveChangesAsync` rogue `AuditLogEntry` (Added / Modified / Deleted)**:
   - Outer `Pencil2DbContext.SaveChanges[Async]` runs `ClosedYearBackstop.ThrowIfBlocked` *before* `AuditSaveChangesInterceptor.SavingChanges[Async]` executes.
   - `PassTwoAuditScope` is `null` -> `IsOwnedPassTwoAudit` returns `false` -> `ClosedYearBackstop` throws `BusinessRuleException("يتجاوز التعديل نطاق التصحيح المؤكد.", AcademicWriteGuardErrorCodes.NonCurrentYear)` before any SQL runs.
2. **Second `SaveChangesAsync` in the same `EfUnitOfWork` transaction (Added / Modified / Deleted `AuditLogEntry`)**:
   - The first `SaveChangesAsync` completes pass 2 and disposes `PassTwoAuditScope` in `finally` (restoring `null`).
   - The second `SaveChangesAsync` enters outer `ClosedYearBackstop.ThrowIfBlocked` with `PassTwoAuditScope == null` -> throws `BusinessRuleException` -> `EfUnitOfWork` rolls back the entire transaction (first save's domain edit + its pass-2 audit row + the rogue audit write).
3. **Clone/extra `AuditLogEntry` during Pass 2**:
   - `PassTwoAuditScope` stores the exact `AuditLogEntry` object references returned by `AddAuditRows` in a `HashSet<AuditLogEntry>(ReferenceEqualityComparer.Instance)`. Even a field-for-field clone fails `Contains(audit)`.
4. **All 11 existing explicit `*CorrectionPlan` operations**:
   - `ClosedYearBackstop.IsConfirmedEffect` still dispatches those 11 operations directly to their existing `*Plan.IsConfirmed(context, entry, correction)` methods, preserving every existing plan invariant (`RuleCorrectionPlan.BindAuditRow`, `StudentFileCorrectionPlan.BindAuditRow`, manual-audit plans).
5. **Unknown or unimplemented confirmed correction operations**:
   - `ClosedYearBackstop.IsConfirmedEffect` returns `false` for all entries including `AuditLogEntry`—fail-closed by default.

---

## 4. Alternatives Considered

| Option | Approach | Trade-offs | Decision |
| --- | --- | --- | --- |
| **A (Selected)** | Remove the fail-open `AuditLogEntry` opt-in list in `ClosedYearBackstop`; track exact pass-2 `AuditLogEntry` references in `AuditSaveChangesInterceptor` via an `AsyncLocal` scope checked by `IsOwnedPassTwoAudit`. | ~50 lines total across 3 infrastructure files; fails closed by default for all operations; preserves exact `IAudited` historical-year reason format; works identically for sync `SaveChanges` and async `SaveChangesAsync`; keeps all 11 existing plan verifiers untouched. | **Selected** |
| **B** | Write new `TeacherCorrectionPlan` and `StudentCorrectionPlan` classes modeled on `GradeCorrectionPlan` with manual `AuditLogEntry` rows and interceptor skip rules. | Duplicates ~400–800 lines per entity, changes historical audit reason formatting (breaking `TeacherCorrectionTests.cs#L45` and `HistoricalCorrectionTests.cs#L43`), requires maintaining interceptor skip rules, and still forces every future `IAudited` historical correction to write a custom plan. | Rejected (unnecessary duplication & regression risk) |
| **C** | Check only `SavingWithAudit.Value == true` during pass 2 without tracking exact `AuditLogEntry` references, `DbContext`, or `ConfirmedCorrection`. | Coarser check: could admit an unrelated or modified `AuditLogEntry` already tracked on the context if pass 2 ever encountered one, and does not verify `ActorUserId`, `CycleCode`, or `Reason`. | Rejected (weaker guarantee for negligible savings) |

---

## 5. Risks & Limits

- **Defense-in-depth scope**: Consistent with `ClosedYearBackstop`'s documented design ([`ClosedYearBackstop.cs`](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L28-L30)), the backstop protects `SaveChanges`/`SaveChangesAsync` on contexts constructed with a `snapshotAccessor`; raw SQL or contexts built without a snapshot accessor bypass it.
- **No `AuditSaveChangesInterceptor` registered**: On a bare `Pencil2DbContext` constructed with a `snapshotAccessor` but without `AuditSaveChangesInterceptor`, `PassTwoAuditScope` is always `null`, so manual `AuditLogEntry` writes under `TeacherCorrection` or `"student.update"` fail closed rather than sneaking past the backstop.
- **Synchronous vs. asynchronous saves**: Both `SaveWithAudit` and `SaveWithAuditAsync` must enter and dispose `PassTwoAuditScope`; omitting the synchronous overload would break synchronous `SaveChanges()` inside confirmed corrections. Both overloads are explicitly updated in Phase 1.
- **Exception safety during Pass 2**: If Pass 2 throws (e.g., SQLite trigger failure in `HistoricalCorrectionTests.AuditFailureRollsBackHistoricalStudentMutation`), `using IDisposable passTwoScope` guarantees `PassTwoAuditScope` is restored to its prior value before unwinding.

---

## Detailed Implementation Plan

### Target Scope & File Boundary

**Create**: None (0 files).

**Modify (7 files)**

1. `dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs`
2. `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`
3. `dotnet/src/Pencil2.Infrastructure/Data/TeacherCorrectionEffects.cs`
4. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/TeacherCorrectionTests.cs`
5. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/HistoricalCorrectionTests.cs`
6. `dotnet/src/Pencil2.Infrastructure/Data/README.md`
7. `dotnet/src/Pencil2.Infrastructure/Audit/README.md`

**Delete**: None (0 files).

**Overlap check**: Zero files overlap with Findings 1, 2, 3, or 4 (and zero overlap with Finding 6).

---

### Phase 1: Interceptor Pass-2 Ownership Scope & Fail-Closed Backstop

#### Step 1.1 — Track Pass-2 audit ownership in `AuditSaveChangesInterceptor.cs`

In [`dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs`](../../dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs):

1. Add internal `AsyncLocal<PassTwoAuditScope?>` state and helper methods:
   ```csharp
   private static readonly AsyncLocal<PassTwoAuditScope?> ActivePassTwoAudit = new();

   private sealed record PassTwoAuditScope(
       DbContext Context,
       ConfirmedCorrection? Correction,
       HashSet<AuditLogEntry> OwnedAudits);

   private sealed class RestorePassTwoScope(PassTwoAuditScope? previous) : IDisposable
   {
       private bool _disposed;

       public void Dispose()
       {
           if (!_disposed)
           {
               ActivePassTwoAudit.Value = previous;
               _disposed = true;
           }
       }
   }

   internal static string ConfirmedCorrectionReason(ConfirmedCorrection correction) =>
       $"تصحيح تاريخي {correction.Operation.SchoolYear} ({correction.Operation.Name}): {correction.Reason}";

   private static IDisposable EnterPassTwoAuditScope(
       DbContext context,
       ConfirmedCorrection? correction,
       IReadOnlyList<AuditLogEntry> auditRows)
   {
       PassTwoAuditScope? previous = ActivePassTwoAudit.Value;
       var owned = new HashSet<AuditLogEntry>(ReferenceEqualityComparer.Instance);
       for (int i = 0; i < auditRows.Count; i++)
       {
           owned.Add(auditRows[i]);
       }

       ActivePassTwoAudit.Value = new PassTwoAuditScope(context, correction, owned);
       return new RestorePassTwoScope(previous);
   }

   internal static bool IsOwnedPassTwoAudit(
       DbContext context,
       EntityEntry entry,
       ConfirmedCorrection correction)
   {
       if (entry.Entity is not AuditLogEntry audit
           || entry.State != EntityState.Added
           || audit.Id != 0
           || !entry.Property(nameof(AuditLogEntry.Id)).IsTemporary)
       {
           return false;
       }

       PassTwoAuditScope? scope = ActivePassTwoAudit.Value;
       if (scope is null
           || !ReferenceEquals(scope.Context, context)
           || !ReferenceEquals(scope.Correction, correction)
           || !scope.OwnedAudits.Contains(audit))
       {
           return false;
       }

       return audit.ActorUserId == correction.ActorId
           && string.Equals(audit.CycleCode, correction.Operation.CycleCode, StringComparison.Ordinal)
           && string.Equals(audit.Reason, ConfirmedCorrectionReason(correction), StringComparison.Ordinal);
   }
   ```
2. Update `Capture` (`#L209-L211`) to use `ConfirmedCorrectionReason(correction)`:
   ```csharp
   string? reason = correction is null
       ? AmbientReason.Value
       : ConfirmedCorrectionReason(correction);
   ```
3. Change `AddAuditRows(DbContext context, List<AuditPlan> plans)` (`#L294-L336`) to return `List<AuditLogEntry>` (returning `[]` when `plans.Count == 0`, and returning `rows` after `context.AddRange(rows)`).
4. Wrap Pass 2 in **both** `SaveWithAudit` (`#L98-L102`) and `SaveWithAuditAsync` (`#L134-L138`):
   ```csharp
   int entityCount = context.SaveChanges();
   List<AuditLogEntry> auditRows = AddAuditRows(context, plans);
   int auditCount;
   using (EnterPassTwoAuditScope(context, ConfirmedCorrection.Current, auditRows))
   {
       auditCount = context.SaveChanges();
   }
   ConfirmedCorrection.Current?.RequireValid();
   ```
   (and the equivalent `await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false)` in `SaveWithAuditAsync`).

#### Step 1.2 — Remove the fail-open exemption in `ClosedYearBackstop.cs`

In [`dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs):

1. Replace lines 86–103 with the single fail-closed check (zero `AuditLogEntry` exemption):
   ```csharp
   if (ConfirmedCorrection.Current is { } correction
       && !IsConfirmedEffect(context, entry, correction))
   {
       throw new BusinessRuleException(
           "يتجاوز التعديل نطاق التصحيح المؤكد.", AcademicWriteGuardErrorCodes.NonCurrentYear);
   }
   ```
2. Update the `StudentCommandService.CorrectStudentOperation` branch in `IsConfirmedEffect` (`#L233-L270`) to accept interceptor-owned pass-2 audit rows right after checking operation/capability/target (`#L238`):
   ```csharp
   if (entry.Entity is AuditLogEntry)
   {
       return AuditSaveChangesInterceptor.IsOwnedPassTwoAudit(context, entry, correction);
   }
   ```
3. Update the XML `<remarks>` bullet for `AuditLogEntry` (`#L37-L39`) to clarify that ordinary non-correction saves do not carry `SchoolYear` on `AuditLogEntry`, whereas confirmed historical corrections fail closed on every `AuditLogEntry` unless authorized by an explicit correction plan or pass 2 of `AuditSaveChangesInterceptor`.

#### Step 1.3 — Authorize pass-2 audit rows in `TeacherCorrectionEffects.cs`

In [`dotnet/src/Pencil2.Infrastructure/Data/TeacherCorrectionEffects.cs`](../../dotnet/src/Pencil2.Infrastructure/Data/TeacherCorrectionEffects.cs#L31-L48), check operation/capability first, then accept interceptor-owned pass-2 audit rows for `TeacherCorrection`:

```csharp
public static bool IsConfirmed(DbContext context, EntityEntry entry, ConfirmedCorrection correction)
{
    if (correction.Operation.Name != TeacherCorrection.Operation
        || correction.Operation.Capability != Capability.TeachersWrite)
    {
        return false;
    }

    if (entry.Entity is AuditLogEntry)
    {
        return AuditSaveChangesInterceptor.IsOwnedPassTwoAudit(context, entry, correction);
    }

    if (entry.Entity is not Teacher teacher || entry.State != EntityState.Modified
        || entry.Properties.Any(property => !EditableProperties.Contains(property.Metadata.Name)
            && !Equals(property.OriginalValue, property.CurrentValue)))
    {
        return false;
    }

    var fields = new TeacherUpsert(teacher.FullName, teacher.SchoolYear, teacher.Ppr, teacher.Subject,
        teacher.FunctionCode, teacher.Phone, teacher.Email);
    var request = new TeacherCorrectionRequest(teacher.Id, fields,
        (DateTime)entry.Property(nameof(Teacher.UpdatedAt)).OriginalValue!,
        TeacherCorrection.CycleScope(Cycles(context, teacher.Id, teacher.SchoolYear)), correction.Reason);
    return correction.Matches(TeacherCorrection.For(request, correction.Operation.CycleCode));
}
```
(Add `using Pencil2.Infrastructure.Audit;` at top of `TeacherCorrectionEffects.cs`.)

**Phase 1 Checkpoint**:
```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~TeacherCorrectionTests|FullyQualifiedName~HistoricalCorrectionTests|FullyQualifiedName~ClosedYearBackstopTests|FullyQualifiedName~GradeCorrection|FullyQualifiedName~GradeTeacherCorrection|FullyQualifiedName~StudentFileCorrection|FullyQualifiedName~StudentMovementCorrection|FullyQualifiedName~AbsenceCorrection|FullyQualifiedName~AffiliationCorrection|FullyQualifiedName~AssignmentCorrection|FullyQualifiedName~ProfileCorrection|FullyQualifiedName~FetMappingCorrection|FullyQualifiedName~HistoricalRule"
```
Expected: All existing historical correction and backstop tests pass with zero regressions.

---

### Phase 2: Regression Test Matrix & Documentation Sync

#### Step 2.1 — Add teacher-correction audit-gating tests in `TeacherCorrectionTests.cs`

In [`dotnet/tests/Pencil2.Infrastructure.Tests/Data/TeacherCorrectionTests.cs`](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TeacherCorrectionTests.cs), add:

1. `ExtraAuditEntryInSameSaveIsRejectedAndRollsBackTeacherAndAudit`:
   - Captures a valid `TeacherCorrectionRequest`, opens `PendingCorrection` -> `ConfirmedCorrection`, runs inside `db.Unit.ExecuteAsync`.
   - Stages a valid `Teacher` field edit on `db.TeacherId` AND calls `lease.Context.AuditLog.Add(new AuditLogEntry { UtcAt = ..., ActorUserId = 7, Action = AuditAction.Updated, EntityType = nameof(Teacher), EntityId = db.TeacherId.ToString(), CycleCode = Cycle, Reason = "Forged" })` in the **same** `SaveChangesAsync`.
   - Asserts `BusinessRuleException` with `AcademicWriteGuardErrorCodes.NonCurrentYear`.
   - Verifies in a fresh `Pencil2DbContext`: `Teacher.FullName == "Historical"` and `AuditLog` contains **zero** `Updated` rows (and zero `"Forged"` rows).
2. `ExtraAuditEntryInSecondSaveWithinSameTransactionRollsBackTeacherAndValidAudit`:
   - Inside `confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner => ...))`:
     1. Calls `await db.Service.CorrectHistoricalTeacherAsync(request with { Reason = "Verified reason" }, inner);` (which succeeds on its own pass 1 + pass 2 inside the open transaction).
     2. Stages a rogue `AuditLogEntry` (via `lease.Context.AuditLog.Add(...)`) and calls `await lease.Context.SaveChangesAsync(inner);`.
   - Asserts `BusinessRuleException` with `AcademicWriteGuardErrorCodes.NonCurrentYear`.
   - Verifies in a fresh `Pencil2DbContext`: `Teacher.FullName == "Historical"` and `AuditLog` contains **zero** new audit rows (both the valid pass-2 audit row from save 1 and the rogue audit row from save 2 were rolled back).
3. `MutatingOrDeletingExistingAuditRowDuringTeacherCorrectionIsRejectedAndRollsBack`:
   - `[Theory]` (`"modify"`, `"delete"`): inside the same transaction after `CorrectHistoricalTeacherAsync`, mutates `Reason` on or removes an existing `AuditLogEntry` and calls `SaveChangesAsync`.
   - Asserts `BusinessRuleException(NonCurrentYear)` and verifies both `Teacher` and existing `AuditLogEntry` remain untouched in SQLite.
4. `ValidTeacherCorrectionCommitsExactlyOneAuditRowWithHistoricalReasonFormat` (or strengthen existing `ConfirmedTeacherEditChangesOnlyAnnualRowAndAuditsOldNewAndScope`):
   - Explicitly asserts `Assert.Equal(priorAuditCount + 1, finalAuditCount)` and exact `audit.Reason == $"تصحيح تاريخي {HistoricalYear} ({TeacherCorrection.Operation}): Verified reason"`.

#### Step 2.2 — Add student-correction audit-gating tests in `HistoricalCorrectionTests.cs`

In [`dotnet/tests/Pencil2.Infrastructure.Tests/Data/HistoricalCorrectionTests.cs`](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/HistoricalCorrectionTests.cs), add:

1. `ExtraAuditEntryInSameSaveDuringStudentCorrectionIsRejectedAndRollsBack`:
   - Inside `confirmed.ExecuteAsync` for `StudentCommandService.CorrectionFor(request, Cycle)`, edits the confirmed `Student`'s `FullName` AND stages an extra `AuditLogEntry` in the same `SaveChangesAsync`.
   - Asserts `BusinessRuleException(NonCurrentYear)`, `Student.FullName == "Historical"`, and zero new `AuditLogEntry` rows persisted.
2. `ExtraAuditEntryInSecondSaveDuringStudentCorrectionRollsBackStudentAndValidAudit`:
   - Inside `confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner => ...))`:
     1. Executes `await db.Service.CorrectHistoricalStudentAsync(request, inner)` (succeeds inside ambient transaction).
     2. Adds an extra `AuditLogEntry` on `lease.Context` and calls `await lease.Context.SaveChangesAsync(inner)`.
   - Asserts `BusinessRuleException(NonCurrentYear)`, `Student.FullName == "Historical"`, and zero `AuditAction.Updated` audit rows for `Student` (plus zero forged audit rows) persisted in a fresh `Pencil2DbContext`.
3. `ValidStudentCorrectionCommitsExactlyOneAuditRowWithHistoricalReasonFormat`:
   - Captures prior `AuditLog.CountAsync()`, runs `db.CorrectAsync(request)` for a plain `full_name` edit, asserts `finalCount == priorCount + 1`, and asserts exact `audit.Reason == $"تصحيح تاريخي {HistoricalYear} ({StudentCommandService.CorrectStudentOperation}): Verified record"`.

#### Step 2.3 — Sync Directory READMEs

- [`dotnet/src/Pencil2.Infrastructure/Data/README.md`](../../dotnet/src/Pencil2.Infrastructure/Data/README.md): Update the `ClosedYearBackstop.ThrowIfBlocked` invariant bullet to document that during `ConfirmedCorrection.Current`, `AuditLogEntry` writes also fail closed by default and are admitted only when owned by an explicit correction plan or pass 2 of `AuditSaveChangesInterceptor`.
- [`dotnet/src/Pencil2.Infrastructure/Audit/README.md`](../../dotnet/src/Pencil2.Infrastructure/Audit/README.md): Update `AuditSaveChangesInterceptor` invariant bullet to note pass-2 `AuditLogEntry` instance-level ownership tracking (`IsOwnedPassTwoAudit`) for `ClosedYearBackstop`.

---

### Final Verification Commands

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~TeacherCorrectionTests|FullyQualifiedName~HistoricalCorrectionTests|FullyQualifiedName~ClosedYearBackstopTests"
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj
```
