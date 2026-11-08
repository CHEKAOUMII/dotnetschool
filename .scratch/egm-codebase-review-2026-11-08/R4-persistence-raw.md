# Reviewer R4 Report: Persistence, Transactions, Migrations, Soft Deletion, Audit, and Backup

## 1. Read Evidence

### Required Baseline Reads (Completed in Order)
1. [`D:/Projects/dotnetschool/AGENTS.md`](file:///D:/Projects/dotnetschool/AGENTS.md)
2. [`D:/Projects/dotnetschool/docs/agents/domain.md`](file:///D:/Projects/dotnetschool/docs/agents/domain.md)
3. [`D:/Projects/dotnetschool/GLOSSARY.md`](file:///D:/Projects/dotnetschool/GLOSSARY.md)
4. [`D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md`](file:///D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md)
5. [`D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md`](file:///D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md)
6. [`D:/Projects/dotnetschool/README.md`](file:///D:/Projects/dotnetschool/README.md)
7. [`D:/Projects/dotnetschool/dotnet/src/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/README.md)
8. Scope module READMEs:
   - [`D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/README.md)
   - [`D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/README.md)
   - [`D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Repositories/README.md)
   - [`D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Audit/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Audit/README.md)
   - [`D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Backup/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Backup/README.md)
   - [`D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Migrations/README.md`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Migrations/README.md)

### Persona and Standard Reads (Access Status)
- Persona path: `C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/agents/implementation_readiness.md` — **Unavailable**: Access denied by environment workspace boundary hook (`Access to path ... is denied. It is outside the allowed workspace directories`). Incomplete coverage noted per review brief rules.
- Standard path: `C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/resources/document_standards/implementation-readiness-standard.md` — **Unavailable**: Outside allowed workspace directories. Incomplete coverage noted.

### Important Source and Test Paths Inspected
- `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs`, `Pencil2DbContext.Modules.cs`, `Pencil2DbContextFactory.cs`
- `dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs`, `DbContextLease.cs`, `EfUnitOfWork.cs`
- `dotnet/src/Pencil2.Infrastructure/Data/ModelBuilderExtensions.cs`, `ClosedYearBackstop.cs`
- `dotnet/src/Pencil2.Infrastructure/Data/ICorrectionPlan.cs` (untracked), `*CorrectionPlan.cs`
- `dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs`
- `dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs`
- `dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs`, `AuditReader.cs`, `AuditRetentionService.cs`
- `dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs`, `BackupRetention.cs`
- `dotnet/src/Pencil2.Infrastructure/Repositories/EfStaffAttendanceRepository.cs`, `EfCompensationRepository.cs`, `EfStudentRepository.cs`, `EfTeacherRepository.cs`, `EfSectionStore.cs`
- Entity configurations in `dotnet/src/Pencil2.Infrastructure/Data/` (Student, Teacher, StaffAttendanceRecord, CompensationSession, Absence, AbsenceDay, ClassSessionStatus, LookupChildEntityConfigurations, LookupEntityConfigurations)
- Tests: `StaffAttendanceAndCompensationIntegrationTests.cs`, `StaffAttendanceMutationIntegrationTests.cs`, `FkMatrixTests.cs`, `RepositoryRoundTripTests.cs`

### Commands Used
- `git status`, `git status -s`, `git status -uno`
- `git diff dotnet/src/Pencil2.Infrastructure/`, `git diff dotnet/src/Pencil2.Infrastructure/Data/`, `git diff dotnet/src/Pencil2.Infrastructure/Repositories/`
- PowerShell file inspection via `Select-String` and `Get-ChildItem`

---

## 2. Initial Zoom Out

The `Pencil2.Infrastructure` persistence subsystem fulfills critical offline-first guarantees for Moroccan school administration:
1. **Encrypted SQLite Persistence**: Zero plaintext on disk via SQLCipher (`PRAGMA key`, WAL mode, busy timeout 5000ms, and strict cipher provider verification).
2. **Transaction and Connection Scoping**: `AmbientDbScope` and `EfUnitOfWork` coordinate single-transaction units of work across transient repositories without tying DbContext lifetime to the WPF UI thread.
3. **Soft Deletion and Audit Integrity**: `ISoftDeletable` entities employ EF Core global query filters (`DeletedAt == null`), with physical deletion intercepted by [`AuditSaveChangesInterceptor`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L1) and converted to timestamped soft deletions. Logical unique keys must be partial indexes (`WHERE deleted_at IS NULL`). Audited entities (`IAudited`) write structured delta records to `audit_log` inside the same commit transaction.
4. **Historical Guarding and Corrections**: [`ClosedYearBackstop`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L1) enforces write prevention for non-current school years at the EF `SaveChanges` boundary, requiring explicit [`ConfirmedCorrection`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Auth/ConfirmedCorrection.cs) tokens and correction plan validation (`RequireValidCorrections`).
5. **Durable Backup and Atomic Swap**: [`EncryptedBackupService`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Backup/EncryptedBackupService.cs#L1) creates hash-validated, vacuumed database snapshots, while restore validates external backups in isolated staging before atomic replacement under process-wide lifecycle gating.

Key risks to investigate:
- Concurrency and transaction boundaries between `AmbientDbScope`, `RuleRevisionPublisher`, and newly introduced correction plan scopes.
- Unfiltered unique constraints on soft-deletable lookup and catalog entities blocking code re-use.
- Interception and state tracking during multi-entity soft delete cascades.
- Audit synchronization and recovery capabilities for composite-keyed or newly audited entities.

---

## 3. Comprehension

The main execution path for persistence centers on [`Pencil2DbContext`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L1) instantiated via [`Pencil2DbContextFactory`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContextFactory.cs#L1). When application services initiate write operations:
1. An [`IUnitOfWork`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Application/Data/IUnitOfWork.cs) (decorated by `GatedUnitOfWork` to acquire `DatabaseLifecycle` shared lock) invokes [`EfUnitOfWork.ExecuteAsync`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs#L19).
2. `EfUnitOfWork` creates a `Pencil2DbContext`, begins an `IDbContextTransaction`, and enters [`AmbientDbScope`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/AmbientDbScope.cs#L9) via an `AsyncLocal` state token.
3. Repositories lease the active DbContext via `_db.Lease()`. Because `_db.HasActiveUnit` is true, the lease borrows the ambient context and suppresses standalone transaction starts.
4. When `SaveChangesAsync` is called, `ClosedYearBackstop` verifies that modified entities belong to the active school year unless authorized by an active `ConfirmedCorrection`.
5. [`AuditSaveChangesInterceptor`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L1) intercepts the write: hard `EntityState.Deleted` on `ISoftDeletable` entities is transformed to `EntityState.Modified` setting `DeletedAt = now`. If the entity is `IAudited`, delta snapshots are prepared. Entity writes occur in the first save, generated keys are captured, and audit entries are inserted in a second save within the same transaction.
6. `EfUnitOfWork` validates correction plans via `context.RequireValidCorrections()` before committing the transaction.

Invariants:
- All datetime values persist as canonical UTC ISO-8601 text.
- Live database reads exclude soft-deleted rows by default.
- Any write to historical or closed school years fails closed without confirmed correction authorization.

---

## 4. Critic Findings

### Finding R4-F1 (Blocker): `EfFetMappingCorrectionPlanScope` Bypasses `AmbientDbScope`, Breaking Transaction Ownership, Atomicity, and Rollback

- **File & Lines**: [`dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs#L18-L42`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs#L18-L42), [`L59-L83`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs#L59-L83), [`L99-L106`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs#L99-L106)
- **Quoted Evidence**:
```csharp
public async Task ExecuteAtomicallyAsync(Func<Task> operation, CancellationToken ct)
{
    ArgumentNullException.ThrowIfNull(operation);
    await using DbContextLease lease = _ambientScope.Lease();
    await RuleRevisionPublisher.InTransactionAsync(lease.Context, async () =>
    {
        await operation().ConfigureAwait(false);
        return true;
    }, ct).ConfigureAwait(false);
}
```
And inside `EnterTeacherPlan`:
```csharp
using DbContextLease lease = _ambientScope.Lease();
Pencil2DbContext context = lease.Context;
...
return FetMappingCorrectionPlan.EnterTeacherPlan(context, ...);
```
- **Reachable Trigger & Impact**:
A user confirms a FET teacher or section mapping correction in `ImportCenterViewModel.Fet.cs`, which invokes `FetTeacherMappingService.ApplyTeacherMappingsAsync` or `FetSectionMappingService.ApplySectionMappingsAsync`.
Because `ExecuteAtomicallyAsync` leases `lease.Context` and starts a transaction via `RuleRevisionPublisher.InTransactionAsync` without calling `_ambientScope.Enter(lease.Context, transaction)`, `_ambientScope.HasActiveUnit` remains `false`.
Consequently:
1. `EnterTeacherPlan` executes `using DbContextLease lease = _ambientScope.Lease()`. Because `HasActiveUnit` is false, `_ambientScope.Lease()` instantiates a separate `Pencil2DbContext` with `ownsContext = true`. `FetMappingCorrectionPlan.EnterTeacherPlan` adds the plan to this second context's `CorrectionPlans`. At the closing brace of `EnterTeacherPlan`, `lease.Dispose()` executes, immediately disposing this DbContext. The plan is attached to a disposed context.
2. Downstream calls inside `operation()` (`ApplyMappingsAsync`, `_timetableStore.UpsertAsync`, and `_auditSink`) call `_ambientScope.Lease()`. Each leases standalone, uncoordinated DbContext instances that commit directly to SQLite outside `lease.Context`'s transaction.
3. If an error occurs (e.g. in `_timetableStore.UpsertAsync`, audit recording, or validation), `RuleRevisionPublisher` catches the exception and rolls back `lease.Context`'s transaction. However, `lease.Context` performed zero writes; the actual alias mappings and timetable modifications have already committed independently. Rollback is completely ineffective, leaving partial, corrupted mappings and timetable states in the database.
- **Call-Chain Reasoning**:
`ImportCenterViewModel` -> `FetTeacherMappingService.ApplyTeacherMappingsAsync` -> `_planScope.ExecuteAtomicallyAsync` -> `RuleRevisionPublisher.InTransactionAsync` -> `_planScope.EnterTeacherPlan` (creates and disposes Context B) -> `ApplyMappingsAsync` (commits via Context C) -> `UpsertAsync` (commits via Context D).
- **Counterarguments Examined**:
*Could the caller already be inside an outer unit of work?*
In `ImportCenterViewModel.Fet.cs`, `ApplyTeacherMappingsAsync` is called directly without `_unitOfWork.ExecuteAsync`. Furthermore, even if an outer unit existed, `ExecuteAtomicallyAsync` creates an inner lease without checking `HasActiveUnit`, and `EnterTeacherPlan`'s `using DbContextLease` block would still dispose the lease.
- **Concrete Fix Direction**:
In `EfFetMappingCorrectionPlanScope.ExecuteAtomicallyAsync`, create the context, start the transaction, and enter `_ambientScope` via `await using AmbientDbScope.UnitScope unit = _ambientScope.Enter(context, transaction);` before invoking `operation()`. In `EnterTeacherPlan` and `EnterSectionPlan`, do not wrap `_ambientScope.Lease()` in a local `using` block that disposes the ambient context before the operation completes.
- **Verification**:
Write an integration test in `Pencil2.Infrastructure.Tests` that injects a failure during `_timetableStore.UpsertAsync` within `ExecuteAtomicallyAsync` and asserts that aliases inserted by `ApplyMappingsAsync` are completely rolled back and not present in SQLite.
- **Confidence**: High (verified against `AmbientDbScope.cs`, `EfFetMappingCorrectionPlanScope.cs`, and `FetTeacherMappingService.cs`).

---

### Finding R4-F2 (Major): `RuleRevisionPublisher` Rollback Omission of `FetMappingCorrectionPlans` Leaves Stale Correction Plans in Context

- **File & Lines**: [`dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L19-L24`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L19-L24), [`L72-L84`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/StageRules/RuleRevisionPublisher.cs#L72-L84) and [`dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L24-L68`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs#L24-L68)
- **Quoted Evidence**:
```csharp
var profileCorrectionPlans = db.ProfileCorrectionPlans.ToArray();
var affiliationCorrectionPlans = db.AffiliationCorrectionPlans.ToArray();
var assignmentCorrectionPlans = db.AssignmentCorrectionPlans.ToArray();
var studentFileCorrectionPlans = db.StudentFileCorrectionPlans.ToArray();
var gradeTeacherCorrectionPlans = db.GradeTeacherCorrectionPlans.ToArray();
var studentMovementCorrectionPlans = db.StudentMovementCorrectionPlans.ToArray();
```
and on rollback in `finally`:
```csharp
db.ProfileCorrectionPlans.Clear();
db.ProfileCorrectionPlans.AddRange(profileCorrectionPlans);
...
db.StudentMovementCorrectionPlans.Clear();
db.StudentMovementCorrectionPlans.AddRange(studentMovementCorrectionPlans);
```
- **Reachable Trigger & Impact**:
When [`ICorrectionPlan`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/ICorrectionPlan.cs#L1) was unified into `Pencil2DbContext.CorrectionPlans`, [`FetMappingCorrectionPlan`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/FetMappingCorrectionPlan.cs#L1) was added to the unified list (`context.CorrectionPlans.Add(plan)`).
However, `RuleRevisionPublisher.InTransactionAsync` snapshots only 6 sublists, omitting `FetMappingCorrectionPlans`.
When a transaction fails and rolls back inside `InTransactionAsync`, `db.CorrectionPlans` is restored by clearing and re-adding each of the other 6 sublists. Any `FetMappingCorrectionPlan` registered during the failed operation is NOT removed from `CorrectionPlans`.
When `db.RequireValidCorrections()` is later evaluated on that DbContext:
```csharp
foreach (ICorrectionPlan plan in CorrectionPlans)
{
    plan.RequireFinalCommit();
}
```
`plan.RequireFinalCommit()` is invoked on the abandoned, rolled-back `FetMappingCorrectionPlan`. It throws `InvalidOperationException("The FET correction was not complete at final commit.")`, causing subsequent legitimate operations on the context to fail. In addition, clearing and re-adding individual sublists alters the original insertion ordering of plans in `CorrectionPlans`.
- **Call-Chain Reasoning**:
`RuleRevisionPublisher.InTransactionAsync` catches exception -> enters `finally` -> clears and re-adds 6 plan types -> `FetMappingCorrectionPlan` remains in `db.CorrectionPlans` -> subsequent `db.RequireValidCorrections()` -> throws `InvalidOperationException`.
- **Counterarguments Examined**:
*Is `FetMappingCorrectionPlan.Dispose()` supposed to remove itself on failure?*
`FetMappingCorrectionPlan.Dispose()` checks `if (!_completed) _context.CorrectionPlans.Remove(this);`. However, if `RuleRevisionPublisher` catches an error after `RequireCompletedAsync` has been called (for example during transaction commit or savepoint release failure), `_completed` is true, so `Dispose` does NOT remove it. Snapshot restoration in `RuleRevisionPublisher` must be authoritative.
- **Concrete Fix Direction**:
In `RuleRevisionPublisher.cs`, snapshot the entire `ICorrectionPlan[] correctionPlans = db.CorrectionPlans.ToArray();` at transaction start. In the rollback `finally` block, clear the master collection `db.CorrectionPlans.Clear()` and restore `db.CorrectionPlans.AddRange(correctionPlans)`.
- **Verification**:
Create an in-memory/test DbContext, add a `FetMappingCorrectionPlan`, simulate a failed `RuleRevisionPublisher.InTransactionAsync` execution, and assert that `db.CorrectionPlans` contains only the pre-transaction plans.
- **Confidence**: High (verified against `Pencil2DbContext.cs` and `RuleRevisionPublisher.cs`).

---

### Finding R4-F3 (Major): Unfiltered SQLite Primary & Alternate Keys on Soft-Deletable Lookup Catalogs Prevent Re-Creating Deleted Records

- **File & Lines**: [`dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupEntityConfigurations.cs#L25`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupEntityConfigurations.cs#L25), [`L49`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupEntityConfigurations.cs#L49), [`L73`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupEntityConfigurations.cs#L73), [`L97`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupEntityConfigurations.cs#L97), [`L134`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Data/Lookups/LookupEntityConfigurations.cs#L134)
- **Quoted Evidence**:
`CycleEntityConfiguration`:
```csharp
builder.HasKey(e => e.Code);
```
`EducationLevelEntityConfiguration`:
```csharp
builder.HasKey(e => new { e.LevelCode, e.CycleCode });
```
`EducationSubjectEntityConfiguration`:
```csharp
builder.HasKey(e => e.SubjectCode);
```
`StreamMasterEntityConfiguration`:
```csharp
builder.HasKey(e => new { e.CycleCode, e.StreamCode });
```
`SectionEntityConfiguration`:
```csharp
builder.HasKey(e => e.Id);
builder.HasAlternateKey(e => new { e.SectionCode, e.CycleCode, e.SchoolYear });
```
- **Reachable Trigger & Impact**:
`Cycle`, `EducationLevel`, `EducationSubject`, `StreamMaster`, and `Section` all implement `ISoftDeletable` (or inherit `AuditableEntity`). When deleted via `DbContext.Remove()`, `AuditSaveChangesInterceptor` intercepts the deletion and sets `DeletedAt = now`, leaving the physical row in the SQLite table.
In SQLite, `PRIMARY KEY` and EF Core `HasAlternateKey` constraints generate unconditional, unfiltered `UNIQUE` indexes. Unlike partial unique indexes (`WHERE deleted_at IS NULL`), SQLite primary and alternate key constraints cannot be filtered by `deleted_at`.
If any custom cycle, education level, education subject, stream master, or section is soft-deleted, any subsequent attempt by an administrator or seed importer to create a record with that same natural key fails with SQLite Error 19 (`UNIQUE constraint failed`). The soft-deleted row is hidden by the global query filter (`deleted_at IS NULL`), preventing the caller from seeing why insertion failed.
(Note: `EfStudentRepository.EnsureSectionsAsync` includes an explicit, localized workaround to query sections with `IgnoreQueryFilters()` and revive them by setting `DeletedAt = null`, proving the reachability and severity of this constraint collision; other repositories lack this workaround).
- **Call-Chain Reasoning**:
`context.Set<EducationSubject>().Remove(subject)` -> soft-deleted with `DeletedAt = now` -> user/admin attempts to re-create subject with same `SubjectCode` -> `context.SaveChangesAsync()` -> SQLite raises constraint violation on `PRIMARY KEY (subject_code)`.
- **Counterarguments Examined**:
*Why are these tables keyed on natural codes instead of surrogate IDs?*
The clean architecture lookup design retained natural keys on catalog tables for legacy compatibility and direct foreign key targeting. However, pairing natural primary/alternate keys with soft deletion without an automatic revive-or-ignore mechanism creates permanent collision traps for deleted catalog entries.
- **Concrete Fix Direction**:
Either: (a) implement surrogate integer primary keys with partial unique indexes (`WHERE deleted_at IS NULL`), or (b) implement a unified `EnsureCatalogItem` pattern (analogous to `EfStudentRepository.EnsureSectionsAsync`) that revives soft-deleted rows when inserting identical natural keys.
- **Verification**:
Write an integration test in `Pencil2.Infrastructure.Tests/Data/RepositoryRoundTripTests.cs` that soft-deletes an `EducationSubject` and then attempts to insert a new `EducationSubject` with the same `SubjectCode`, asserting successful revival or clean resolution rather than an unhandled SQLite constraint crash.
- **Confidence**: High (verified against SQLite constraint semantics and `EfStudentRepository.cs#L386-L395`).

---

### Finding R4-F4 (Major): `AuditReader.RestoreAsync` Rejects Restoring Soft-Deleted Entities with Composite Primary Keys

- **File & Lines**: [`dotnet/src/Pencil2.Infrastructure/Audit/AuditReader.cs#L352-L358`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Audit/AuditReader.cs#L352-L358)
- **Quoted Evidence**:
```csharp
Microsoft.EntityFrameworkCore.Metadata.IKey? primaryKey = modelType.FindPrimaryKey();
if (primaryKey is null || primaryKey.Properties.Count != 1)
{
    return false;
}
```
- **Reachable Trigger & Impact**:
An administrator uses the audit log viewer to inspect soft-deleted records and requests a restore of a soft-deleted entity that has a composite primary key (e.g. `EducationLevel` with key `(level_code, cycle_code)` or `StreamMaster` with key `(cycle_code, stream_code)`).
While `AuditSaveChangesInterceptor.EntityIdOf` explicitly serializes composite keys as pipe-delimited strings (`"level_code|cycle_code"`), `AuditReader.RestoreAsync` immediately returns `false` whenever `primaryKey.Properties.Count != 1`. The administrator receives a silent failure or "restore failed" indication, and the entity remains permanently soft-deleted and unrecoverable through the administrative interface.
- **Call-Chain Reasoning**:
Audit UI / Admin caller -> `IAuditReader.RestoreAsync("EducationLevel", "TC|C", reason)` -> checks `primaryKey.Properties.Count != 1` -> returns `false` without querying or updating the database.
- **Counterarguments Examined**:
*Are composite-keyed entities intended to be restored via `AuditReader`?*
`AuditReader.cs` header comments explicitly state: `"F15: admin audit viewer queries + generic restore-deleted (works for any soft-deletable entity type by resolving it from the EF model)"`. The single-column PK check is an incomplete implementation that contradicts the composite key formatting implemented in `AuditSaveChangesInterceptor.EntityIdOf`.
- **Concrete Fix Direction**:
In `AuditReader.RestoreAsync`, when `primaryKey.Properties.Count > 1`, split `entityId` by `'|'`, convert each segment to the corresponding key property type, and construct an EF Core composite key lookup predicate for `FindIgnoringFiltersAsync`.
- **Verification**:
Create an integration test in `Pencil2.Infrastructure.Tests` that soft-deletes an `EducationLevel` and successfully calls `AuditReader.RestoreAsync("EducationLevel", "TC|C", "admin restore")`, asserting that `DeletedAt` is cleared and an audit row with `Action = Restored` is produced.
- **Confidence**: High (verified against `AuditReader.cs` and `AuditSaveChangesInterceptor.cs#L340-L355`).

---

### Finding R4-F5 (Nit): `AuditSaveChangesInterceptor` Drops `CycleCode` on `CompensationSession` Audits

- **File & Lines**: [`dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L285`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Audit/AuditSaveChangesInterceptor.cs#L285) and [`dotnet/src/Pencil2.Domain/Teachers/StaffOperations.cs#L56-L78`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Teachers/StaffOperations.cs#L56-L78)
- **Quoted Evidence**:
In `AuditSaveChangesInterceptor.cs`:
```csharp
plans.Add(new AuditPlan(
    entry,
    action.Value,
    entry.Entity.GetType().Name,
    EntityIdOf(entry),
    correction?.Operation.CycleCode ?? (entry.Entity as ICycleScoped)?.CycleCode,
    Snapshot(entry, original: true, action.Value),
    Snapshot(entry, original: false, action.Value),
    actor,
    reason,
    now));
```
In `StaffOperations.cs`:
```csharp
public sealed class CompensationSession : AuditableEntity, IAudited
{
    ...
    public string? CycleCode { get; set; }
}
```
- **Reachable Trigger & Impact**:
`CompensationSession` was recently updated to implement `IAudited` and contains an explicit `CycleCode` column mapped to `compensation_tracking.cycle_code`.
However, `CompensationSession` was not declared to implement [`ICycleScoped`](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.Domain/Common/AuditableEntity.cs#L14).
When `AuditSaveChangesInterceptor.Capture` creates the `AuditPlan`, `(entry.Entity as ICycleScoped)?.CycleCode` evaluates to `null`.
Every audit row written for compensation session creation, modification, or soft-deletion is stamped with `CycleCode = null` in `audit_log`. Queries that filter audit history by cycle code omit compensation records, degrading audit trail precision across education cycles.
- **Call-Chain Reasoning**:
`CompensationSession` saved -> `AuditSaveChangesInterceptor.Capture` evaluates `entry.Entity as ICycleScoped` -> null -> `AuditLogEntry.CycleCode = null`.
- **Counterarguments Examined**:
*Could cycle code be inferred from the teacher or section?*
Audit queries do not execute relational joins across entities to resolve cycle scoping; they rely strictly on `audit_log.cycle_code` for cycle-filtered display and permissions.
- **Concrete Fix Direction**:
Declare `public sealed class CompensationSession : AuditableEntity, IAudited, ICycleScoped` in `Pencil2.Domain.Teachers.StaffOperations.cs`.
- **Verification**:
Inspect generated audit entries in `StaffAttendanceMutationIntegrationTests.cs` and assert that `a.CycleCode == CycleCodes.Collegial` (or matching cycle) for `CompensationSession` audit rows.
- **Confidence**: High (verified against `StaffOperations.cs` and `AuditSaveChangesInterceptor.cs`).

---

## 5. Intermediate Zoom Out

### Model Reconsideration
The initial subsystem model assumed that `AmbientDbScope` seamlessly enveloped all transactional units in the application. However, inspecting the concrete interaction between `EfFetMappingCorrectionPlanScope` and `RuleRevisionPublisher` revealed that `ExecuteAtomicallyAsync` instantiates an outer transaction without registering it in `AmbientDbScope`. This leaves all inner repository writes executing in disconnected, auto-committing DbContexts while attaching correction plans to ephemeral, disposed DbContext instances.

### Rejected Suspicions
1. *Suspicion*: `AuditRetentionService.PurgeAsync` executes a raw SQL `DELETE FROM audit_log` which might bypass soft delete or cascade rules.
   *Resolution*: Rejected. `AuditLogEntry` is an append-only, non-soft-deletable operational log entity explicitly excluded from `ISoftDeletable` and `ClosedYearBackstop`. The bulk delete is deliberately allowlisted and audited via an `AuditAction.Purged` summary event.
2. *Suspicion*: `EncryptedBackupService.RestoreBackupAsync` might swap the database file while SQLite connection pool holds live locks, causing file corruption.
   *Resolution*: Rejected. `RestoreBackupAsync` explicitly invokes `SqliteConnection.ClearAllPools()` before copying pre-restore snapshots and before executing `File.Move(..., overwrite: true)`. Furthermore, the call is gated behind `DatabaseLifecycle.RunExclusiveAsync`, ensuring no shared reader/writer operations are active during the swap.
3. *Suspicion*: `ClosedYearBackstop` might block `CompensationSession` or `StaffAttendanceRecord` soft deletes.
   *Resolution*: Rejected. Both entities have `SchoolYear` properties checked against the calendar snapshot; writes to the active year proceed normally, while writes to closed years are intentionally blocked unless accompanied by a validated `ConfirmedCorrection`.

---

## 6. Release Readiness

### Evidence-Supported State
- SQLCipher key pragma execution, connection interceptor verification, and zero-plaintext database bootstrapping are strictly enforced.
- Single-entity soft deletion and delta audit recording are solid for standard single-key entities inheriting `AuditableEntity`.
- Routine encrypted backup creation, SHA-256 manifest hashing, and pre-restore staging rollbacks are well-defended.

### Untested & Verification Gaps
1. **Multi-DbContext Atomic Rollback in FET Mapping Corrections**: No integration test exists that executes `EfFetMappingCorrectionPlanScope` with an active database and forces a mid-operation failure to verify that alias and timetable writes are rolled back.
2. **Catalog Soft-Delete Re-creation**: No automated tests verify that deleting and re-creating lookup catalog rows (`EducationSubject`, `Cycle`, `EducationLevel`, `StreamMaster`) succeeds without SQLite unique constraint crashes.
3. **Composite Key Audit Restoration**: `IAuditReader.RestoreAsync` lacks test coverage for composite-keyed entities, concealing the fact that it fails closed on all such entities.

*Note: In accordance with review brief constraints, no code was modified, packages restored, or test binaries built/executed.*
