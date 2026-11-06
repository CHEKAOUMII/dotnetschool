# 31 — Gemini final-effects repair: historical student movement and enrollment correction

Date: 2026-11-06. Substantive repair per `validation/31-sol-final-audit-review.md` and runtime coordination findings.
ALL TESTS PROPOSED NOT RUN (implementer executes no dotnet/build/test/format; parent Sol runs normal
Release `-warnaserror` gates after applying additive parent hooks). No pass/acceptance claim;
issue `Status:` unchanged (`ready-for-agent`).

## Substantive findings repaired

### 1. P1 — Audit expectations derived independently and frozen through final commit
- **Root cause**: `StudentMovementCorrectionPlan.MatchesAudit` previously compared `UtcAt`, `BeforeJson`, and `AfterJson` to mutable `_audit` entity fields tracked in the EF change tracker. A hostile persisted change plus EF Reload could mutate those fields and redefine expectations.
- **Repair**:
  - Audit expected content is now derived independently and frozen in private immutable fields: `frozenAuditUtcAt`, `expectedAuditEntityId`, `expectedAuditReason`, `expectedAuditBeforeJson`, and `expectedAuditAfterJson`.
  - `expectedAuditBeforeJson` is computed deterministically from the trusted baseline `savedTargetMovement` and `savedStudent` records with truthful `beforePairedEvidenceHash`.
  - `expectedAuditAfterJson` is computed deterministically from verified post-state records stamped with validated UTC-ms timestamps (`savedMovementUpdatedAt`, `savedStudentUpdatedAt`) and truthful `afterPairedEvidenceHash`.
  - `Allows` during `InsertingAudit` validates that the added entry matches these immutable expectations (not mutable `_audit` fields).
  - `RequireCompletedAsync` validates that the persisted audit entry retrieved from database matches `MatchesExpectedAudit`, then records `savedAudit` (`SavedAuditState`).
  - `RequireFinalCommit` independently queries the audit log by `savedAudit.Id`, enforcing exact equality across all fields (`Id`, `UtcAt`, `ActorUserId`, `Action`, `EntityType`, `EntityId`, `CycleCode`, `Reason`, `BeforeJson`, `AfterJson`) against both `savedAudit` and `MatchesExpectedAudit`.

### 2. Runtime Coordination — Synchronous plan scope activation in caller
- **Root cause**: `Ambient.Value` assigned inside `async EnterAsync` does not flow up to the awaiting store caller in .NET `AsyncLocal<T>` semantics. Consequently, `IsConfirmed` and `IsManagedCorrectionEffect` saw `null` on the first `SaveChangesAsync` in `ApplyAsync`.
- **Repair**:
  - Removed `Ambient.Value` assignment from inside `async EnterAsync`.
  - Added synchronous `plan.Activate()` method on `StudentMovementCorrectionPlan` that checks `Ambient.Value is null`, verifies `ReferenceEquals(ConfirmedCorrection.Current, confirmation)`, validates confirmation, and sets `Ambient.Value = this`.
  - `EfStudentMovementCorrectionStore.ApplyAsync` awaits `EnterAsync` and immediately calls `plan.Activate()` synchronously in the caller, ensuring `Ambient.Value` is present on the caller's execution context before `SaveChangesAsync`.

### 3. P1/P2 — Plan disposal and outer commit lifetime
- **Root cause**: `StudentMovementCorrectionPlan.Dispose` previously failed to remove uncompleted/failed plans from `context.StudentMovementCorrectionPlans`.
- **Repair**:
  - `Dispose()` now removes only uncompleted plans:
    ```csharp
    if (!completed)
    {
        context.StudentMovementCorrectionPlans.Remove(this);
    }
    ```
  - Completed plans remain in `context.StudentMovementCorrectionPlans` through the outer unit commit, where `RequireFinalCommit()` executes and re-verifies the entire protected scope.

### 4. P1/P2 — Strict guard caller descriptor in patch
- **Root cause**: Guard patch previously used `movementCorrection.Matches(movementCorrection.Operation)` shortcut rather than building the caller descriptor from intent fields.
- **Repair**:
  - Updated `validation/31-guard-hooks.patch` to construct the exact caller descriptor:
    ```csharp
    movementCorrection.Matches(new CorrectionOperation(
        StudentMovementCorrection.Operation,
        year,
        actor.CycleCode,
        Capability.StudentsWrite,
        new CorrectionTarget(
            nameof(Domain.Students.StudentMovement),
            movementId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            RelatedSection: intent.Section,
            InputDigest: intent.TargetDigest)))
    ```
  - Enforces positive IDs (`movementStudentId > 0`, `movementId > 0`), non-blank digest, `intent.CycleCode == actor.CycleCode`, `Capability.YearReopen`, and `year < currentYear`.
  - Aligned against CURRENT parent shared files (with lanes 29 and 30 integrated).

### 5. Gate — Fixture validity (sections.level_code NOT NULL)
- **Root cause**: Previous test setups seeded `Section` with `SectionCode` only; real migrated SQLite schema enforces `sections.level_code NOT NULL` with foreign key to `education_levels(level_code)`.
- **Repair**:
  - Every fixture and test setup in `StudentMovementCorrectionIntegrationTests.cs` explicitly seeds `EducationLevel` (`LevelCode = "1BAC", CycleCode = Cycle, LabelAr = "1BAC Level"`) and assigns `Section.LevelCode = "1BAC"`.

### 6. Hostile tests & Nested savepoint retry under real ambient transaction
- Added `NestedSavepointFailurePreservesOuterCallerWorkAndAllowsRetry`: a phase-two audit failure (simulated via SQLite trigger aborting insert) preserves outer caller work created before confirmation, and allows retry with a fresh confirmation inside the SAME real ambient transaction.
- Added comprehensive post-completion hostile tampering tests via `PostCompletionMutationFailsAtFinalCommitAsync` with `Assert.True(hostileReached)`:
  - 10 mapped columns of `StudentMovement` (type, from_section, to_section, date, notes, school_year, cycle_code, created_at, updated_at, deleted_at).
  - 5 mapped columns of `Student` (full_name, section, status, updated_at, deleted_at).
  - Audit log tampering (reason, timestamp, payload, extra audit insertion).
- Added `DirectStoreRefusesCurrentOrFutureSchoolYear`: direct store execution on current/future year throws `BusinessRuleException(NonCurrentYear)`.
- Added `NestedActiveConfirmationIsRefused` and `ReusingConsumedConfirmationFails`.

## Files owned and modified

1. `dotnet/src/Pencil2.Infrastructure/Data/StudentMovementCorrectionPlan.cs`
   - Added `frozenAuditUtcAt`, `expectedAuditBeforeJson`, `expectedAuditAfterJson`, `expectedAuditReason`, `expectedAuditEntityId`.
   - Added synchronous `Activate()` method.
   - Preserves completed plans in `context.StudentMovementCorrectionPlans` on `Dispose()`; removes only uncompleted plans.
   - Enforces frozen audit expectations in `Allows`, `RequireCompletedAsync`, `VerifyFullScopeAsync`, and `RequireFinalCommit`.
2. `dotnet/src/Pencil2.Infrastructure/Repositories/EfStudentMovementCorrectionStore.cs`
   - Calls `plan.Activate()` synchronously after awaiting `EnterAsync`.
3. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentMovementCorrectionIntegrationTests.cs`
   - Seeded real `EducationLevel` and `Section.LevelCode` in all test setups.
   - Added schema-valid hostile pre-completion and post-completion final-commit tests with `hostileReached`.
   - Added nested savepoint retry preserving outer caller work under real ambient transaction.
   - Added direct store past-year refusal, single-use, and non-nesting confirmation tests.
4. `.scratch/academic-policy/validation/31-guard-hooks.patch`
   - Regenerated minimal additive patch against CURRENT shared source with strict caller descriptor.
5. `.scratch/academic-policy/issues/31-historical-student-movement-correction.md`
   - Updated Delivery and Comments sections; status `ready-for-agent` retained.

## Remaining limits

- Owner policy strictly preserved: corrects only the single latest live movement and explicitly reviewed annual `Student.Section` and `Student.Status`. No replay engine, no inferred status inversion, no modifications to older movements or historic documents.
- Shared hooks in `AcademicWriteGuard.cs`, `ClosedYearBackstop.cs`, `AuditSaveChangesInterceptor.cs`, `ServiceCollectionExtensions.cs`, and `AppHostFactory.cs` are supplied as a patch for Sol integration; no shared files were edited directly.
- All tests are PROPOSED NOT RUN. Implementer executes no dotnet/build commands.

## Proposed parent commands

To review, apply patch, build, and test lane 31:

```bash
# 1. Apply additive parent hooks patch
git apply .scratch/academic-policy/validation/31-guard-hooks.patch

# 2. Build solution with Release and warnings as errors
dotnet build -c Release -warnaserror

# 3. Run lane 31 test suites
dotnet test tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter "FullyQualifiedName~StudentMovementCorrectionTests"
dotnet test tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter "FullyQualifiedName~StudentMovementCorrectionIntegrationTests"
dotnet test tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~StudentMovementsCorrectionUiTests"
```
