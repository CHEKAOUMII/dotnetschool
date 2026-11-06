# 18 Crouton post-validation repair — frozen expected effects

Date: 2026-11-05. Owner: OpenCode opencode/crouton-alpha-free (max), Sol review.
Ticket: `issues/18-fet-correction-effect-hardening.md`. Status remains `ready-for-agent`; parent Sol owns build, execution and acceptance.
Review addressed: `validation/18-sol-postvalidation-review.md` (P1 — completion trusted mutable tracked rows after validation).

## Defect repaired

In `dotnet/src/Pencil2.Infrastructure/Data/FetMappingCorrectionPlan.cs`, `CaptureExpectedSavedRows`
derived `_savedTimetable`, `_savedAliases`, `_savedMappings` and `_savedAudit` from the same mutable
validated objects previously accepted by `Allows*`. Independent database checks then compared the
database against those newly captured objects, so an `ExecuteUpdateAsync` persisted tamper plus
`ReloadAsync` on the validated tracker row (which leaves the entity `Unchanged`) redefined the
expectation. The retained red regression
`TimetableChangeAfterValidatedPlanWriteIsRejectedByDatabaseVerification(synchronizeTracker: true)`
reproduced this: revision was bumped out of band, the tracker reloaded, the plan adopted revision 3
as expected, and the real guarded correction committed instead of refusing. The DB-only
(`synchronizeTracker: false`) case already failed closed because the tracker still held the validated
value.

Reproduction context from Sol (not re-run in this lane): normal Release solution build 0 warnings/errors;
initial combined FET/issuance run 30 passed / 3 failed (fixture issues, since repaired by parent);
targeted 5-case rerun 4 passed / 1 failed (the synchronized-tracker case above). This lane did not
re-run that validation; see "Executed validation" below.

## Exact files changed (surgical FET scope only)

Only two FET-owned files were edited. Nothing else was written outside `.scratch`.

1. `dotnet/src/Pencil2.Infrastructure/Data/FetMappingCorrectionPlan.cs`
   - Rewrote `CaptureExpectedSavedRows` (kept name/signature) to derive expected saved rows from the
     frozen confirmed plan. Added four builders: `BuildExpectedAliases`,
     `BuildExpectedMappings`, `BuildExpectedTimetable`, `BuildExpectedAudit`.
   - Added a `why` comment on `RequireFinalCommit` documenting that `_saved*` are frozen at completion.
   - Renamed builder locals from `result` to `expectedStates` (clean-code-guard naming).
2. `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetMappingCorrectionIntegrationTests.cs`
   - Added three tamper harnesses: `SynchronizedPersistedAliasTamperingStore`,
     `SynchronizedPersistedSectionMappingTamperingStore`, `PersistedAuditTamperingSink`.
   - Added five synchronized-tracker adversarial facts (see below). No existing test was deleted,
     renamed, or weakened; the red timetable synchronized case is retained verbatim (only line
     numbers shifted).

Explicitly untouched (ownership respected, no merge needed):

- `dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs`,
  `dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs`,
  `dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs`,
  `dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs`,
  `dotnet/src/Pencil2.Infrastructure/Audit/*` (including `EfImportAuditSink.cs`),
  `dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherImportStore.cs`,
  `EfFetSectionMappingStore.cs`, `EfTimetableDataStore.cs`,
  `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTeacherMappingService.cs`,
  `FetSectionMappingService.cs`, `FetMappingCorrection.cs`, `IFetMappingCorrectionPlanScope.cs`,
  any `RuleRevisionPublisher`, absence/grade/issuance/profile/package files, and any other test
  project. No narrow registry/savepoint hook was necessary, so no
  `validation/18-postvalidation-hooks.patch` was produced (the fix is contained in the owned plan).

Comparison baseline: snapshot `.scratch/academic-policy/checkpoints/sol-preview-fet-review-20261105`
(manifest 46 files). Only the two FET files above differ from it among FET-owned inputs; profile/issuance
entries in that manifest were not touched.

Guards applied in-lane: `clean-code-guard` (guard-pass) and `test-guard` to the source/tests. The plan
builders stay at the same abstraction level as the surrounding `Allows*`/`Verify*` methods, reuse the
file's existing exception texts and `IsUtcMillisecond` conventions, and re-derive expectations from
the frozen request rather than copying `AliasState.From`/`MappingState.From` adoption. New tests use
the real guarded encrypted migrated database, real stores/sink/`EfUnitOfWork`/plan scope/fixed clock,
and assert observable persisted state plus rollback, not internal call counts.

## Fix invariants

### Expected values come from frozen inputs, not validated objects

- Alias expectations iterate `_expectedAliases` (frozen `TeacherId`, `Name`, `Normalized`).
  - Modify (retarget): expected identity is the frozen `ExistingId`, matched by `row.Id == existingId`.
    Business scalars (`TeacherId`, `AliasName`, `AliasNormalized`, `Source == "manual:fet"`,
    `SchoolYear == _schoolYear`, `NormalizerVersion == 1`, `DeletedAt == null`) are revalidated
    against the frozen entry and `CreatedAt` is revalidated against `expected.Existing.CreatedAt`
    (the independently read before-state). Expected `CreatedAt` is the frozen value; only `UpdatedAt`
    is learned after `IsUtcMillisecond`.
  - Create: expected entries are those without `ExistingId`. The remaining validated rows must be a
    bijection matched by frozen `Normalized` (`row.AliasNormalized == expected.Normalized`) with full
    business-scalar revalidation. Learned `Id` must be `> 0`, not in `_beforeAliases`, and unique
    (`usedIds`); `CreatedAt == UpdatedAt` must be UTC-millisecond. Expected state uses frozen business
    values plus learned `Id`/`CreatedAt`/`UpdatedAt` only.
- Mapping expectations are analogous from `_expectedMappings` (frozen `Source`, `Code`):
  modify matched by frozen `ExistingId` with `SchoolYear`/`CycleCode`/`SourceName`/`SectionCode`/
  `DeletedAt`/`CreatedAt`-frozen revalidation; create matched by frozen `Source` with learned
  fresh `Id` (not in `_beforeMappings`, unique) and `CreatedAt == UpdatedAt` UTC-millisecond.
  Matching modifies by frozen `Id` (not by mutable `SourceName`) prevents name-swap blessing; creates
  match by frozen key with business-scalar revalidation, so a tampered key simply finds no match.
- Timetable expectation is constructed as
  `(_timetableId, _schoolYear, _cycleCode, _afterDataJson, learned UpdatedAt, _nextRevision,
  _generationId, _policyJson)`. All business scalars (`Id`, `SchoolYear`, `CycleCode`, `Revision`,
  `GenerationId`, `PolicyJson`, `DataJson`) are revalidated against those frozen fields; only
  `UpdatedAt` is learned after `IsUtcMillisecond`.
- Audit expectation is constructed as
  `(learned Id, learned UtcAt, _actorUserId, Updated, _entityType, _schoolYear, _cycleCode,
  _beforeAuditJson, _afterAuditJson, expectedReason)` where
  `expectedReason == $"{_schoolYear} {_cycleCode}: {_reason}"`. Business scalars
  (`ActorUserId`, `CycleCode`, `EntityType`, `EntityId`, `Action`, `Reason`, `BeforeJson`,
  `AfterJson`) are revalidated; `Id` must be `> 0` and not in `_beforeAuditIds`; `UtcAt` must be
  UTC-millisecond.

### Independent persisted verification (completion and final commit)

- `RequireCompletedCoreAsync` is unchanged in shape: confirmation validity, exact validated-count
  (`_expectedAliases`/`_expectedMappings` count, one timetable, one audit) with the existing
  "did not validate every expected effect" message, and the pending-change (`Added`/`Modified`/`Deleted`)
  refusal. `CaptureExpectedSavedRows` now fills `_saved*` from the frozen builders, then
  `VerifyPersistedAsync` re-reads with `AsNoTracking` and compares:
  `VerifyRowSet(_beforeAliases/_beforeMappings, _savedAliases/_savedMappings, actual, ...)` which
  starts from the frozen before-dictionary (retained original rows) and overwrites only frozen
  `ExistingId`/learned create `Id` entries, plus single-timetable equality and
  `VerifyAudits` (exactly one added audit equal to `_savedAudit`). A DB-only tamper and a
  DB-plus-tracker tamper now both diverge from the frozen `_saved*` and fail.
- `RequireFinalCommit`/`VerifyPersistedSync` are unchanged except for the explanatory comment: `_saved*`
  remain frozen at completion, so a post-completion DB tamper (including a timestamp-only change, which
  is frozen into `_saved*` at completion) is rejected by the same `VerifyRowSet`/timetable/`VerifyAudits`
  comparison. The "persisted timetable changed before final commit" path is preserved.
- Message compatibility (existing assertions retained):
  timetable revalidation throws `The persisted timetable does not match the confirmed mapping effect.`
  (contains `persisted timetable`); alias `Persisted teacher aliases do not match the confirmed correction.`;
  mapping `Persisted section mappings do not match the confirmed correction.`;
  audit `The persisted correction audit does not match exactly one confirmed event.`;
  timestamp failures keep `The saved teacher alias timestamps do not follow persistence conventions.`,
  `The saved section mapping timestamps do not follow persistence conventions.`,
  `The saved timetable or audit identity/timestamp is invalid.`
- Preserved end-to-end: exact ambient confirmed instance (`IsConfirmed`/`RequireConfirmation` unchanged),
  old originals/identities (`_before*` snapshots, `ValidateFrozenAlias`/`ValidateFrozenMapping`,
  `OriginalMatches`/`OnlyModified` at `SaveChanges`), one compact audit, no unrelated same-type
  changes (backstop `Allows*` still gates each `SaveChanges`), annual teacher alias scope
  (`SchoolYear` filter), normal current-year paths (guard/backstop/`EfUnitOfWork`/savepoint untouched),
  and rollback/savepoint caller work (completion failure rolls back via the existing transaction/savepoint;
  new tests assert `Revision == 1`, empty/old mapping rows, empty audits after failure).

### Adversarial cases added (all guarded, all NOT RUN)

Retained: all 27 pre-existing cases including `TimetableChangeAfterValidatedPlanWriteIsRejectedByDatabaseVerification(false/true)`
(the parent's new synchronized-tracker case, not weakened, still expects `InvalidOperationException`
containing `persisted timetable` plus no-write/rollback asserts), `PersistedAliasChangeAfterValidatedWriteIsRejectedByDatabaseVerification`
(contains `Persisted teacher aliases`), and the two parent fixture-corrected retarget cases with
`PreviousTeacherId == null` / `ExistingAliasTeacherId == old owner` semantics. Total after this repair:
32 cases (26 Facts + 3 Theories × 2 rows).

New (5 Facts, each `ExecuteUpdateAsync` persisted tamper + `ReloadAsync` tracker sync inside the real
guarded unit/transaction, expecting `InvalidOperationException` and full rollback):

1. `AliasRetargetWithSynchronizedTrackerTamperIsRejectedByDatabaseVerification` — retarget modify
   branch; `NormalizerVersion` 1→99 in DB + tracker. Proves alias modify business values cannot be
   redefined. Asserts frozen `PreviousTeacherId null` / `ExistingAliasTeacherId` / `ExistingAliasId`,
   failure contains `Persisted teacher aliases`, rollback to old owner/`NormalizerVersion 1`/`Revision 1`/no audit.
2. `AliasCreateWithSynchronizedTrackerTamperIsRejectedByDatabaseVerification` — create branch;
   same `NormalizerVersion` tamper after `UpsertAliasAsync`. Proves create-branch frozen derivation
   (learned-id guard + business revalidation) is not bypassed. Rollback to empty aliases.
3. `SectionRetargetWithSynchronizedTrackerTamperIsRejectedByDatabaseVerification` — section modify
   branch; `SectionCode` → `TAMPERED` in DB + tracker. Proves mapping modify values cannot be redefined.
   Asserts frozen `PreviousSectionCode null` / `ExistingSectionCode CANONICAL` / `ExistingMappingId`,
   failure contains `Persisted section mappings`, rollback to `CANONICAL`.
4. `SectionCreateWithSynchronizedTrackerTamperIsRejectedByDatabaseVerification` — section create branch;
   same `SectionCode` tamper after `UpsertAsync`. Proves create-branch mapping derivation.
5. `AuditWithSynchronizedTrackerTamperIsRejectedByDatabaseVerification` — compact-audit branch;
   `Reason` → `tampered audit reason` in DB + tracker after `RecordFetTeacherMappingCorrectionAsync`.
   Proves audit business scalars cannot be redefined. Failure contains `persisted correction audit`.

Each new store/sink tampers only after the legitimate inner write has been validated by `Allows*`
(`SaveChanges` + backstop), matching the Sol reproduction pattern. DB-only and session-invalidation
attacks from the prior suite are untouched.

## Executed validation (none by design)

This lane launched **no** `dotnet build`, `dotnet test`, `dotnet format`, or test-output/`compile`
substitution, per the build-coordination rule (parent Sol exclusively runs shared outputs). Syntax/read
validation only: re-read both edited files end-to-end, checked balanced braces
(`FetMappingCorrectionPlan.cs` 118/118; `FetMappingCorrectionIntegrationTests.cs` 180/180), unique
new test names, 32-case count (26 Facts + 3 Theories × 2), and that no existing test signature was
altered.

All of the following are therefore **NOT RUN** in this lane. No acceptance, pass count, or warning
claim is made for them. Suggested parent gates (run exclusively by parent Sol):

```powershell
dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~FetMappingCorrectionIntegrationTests' --logger 'console;verbosity=normal' -v:q
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~ImportCenterFetMappingTests' --logger 'console;verbosity=normal' -v:q
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~Fet' --logger 'console;verbosity=normal' -v:q
```

The targeted Sol 5-case command in `18-sol-postvalidation-review.md` should be re-run to confirm the
synchronized-tracker timetable case now rejects (previously `Assert.Throws failure, no exception was
thrown`). The five new synchronized cases above should fail with the persisted messages listed and
show the rollback asserts. The prior suite's exact-reason audit asserts, extra/missing-effect,
frozen-scalar, session-invalidation, and post-completion tamper cases must still pass without
message change.

No commit, push, PR, destructive git, live database, dependency, or schema migration was performed.
The massive dirty/untracked retained baseline was preserved; only the two FET files above were written
in `dotnet/`.

## Remaining honest gaps (not hidden)

- Generated-timestamp substitution within conventions: `UpdatedAt`/`UtcAt` are learned only after
  `IsUtcMillisecond` (and `CreatedAt == UpdatedAt` for creates / `CreatedAt == frozen` for modifies).
  A completion-time shift of a generated timestamp to another valid UTC-millisecond value would be
  learned and blessed at completion, per the spec's explicit allowance ("only generated IDs and precise
  persistence timestamps may be learned under checked conventions"). A post-completion shift is still
  rejected because `_saved*` freezes the learned value. Business-value tamper, created-at tamper
  (`!= frozen`), non-millisecond/non-UTC timestamps, and any business scalar tamper are rejected.
  Tightening beyond the checked conventions would require freezing the save-time clock and would risk
  breaking normal system-clock paths; it was deliberately not attempted.
- Generated-ID permutation among multiple creates: if two new rows swapped all business values
  consistently, their learned IDs swap as a set-equivalent permutation and verification would accept
  (IDs are not business values). A single-row ID reassignment to a fresh unused ID is likewise
  indistinguishable from legitimate generation. Collision with a retained before-ID, non-positive ID,
  or duplicate ID is rejected. Retained-row overwrite via ID collision is therefore blocked, but
  fresh-ID relabelling of a set-identical effect is disclosed as not a business violation.
- Per-field matrix: `NormalizerVersion`, `SectionCode`, and audit `Reason` are exercised with tracker
  sync. Other business scalars (`TeacherId`, `AliasName`, `Source`, `SchoolYear`/`CycleCode`,
  `DeletedAt`, `BeforeJson`/`AfterJson`, timetable `GenerationId`/`PolicyJson`/`DataJson`) share the
  identical builder revalidation + `Verify*` paths and failure messages but are not each individually
  tested with sync. A parent-requested exhaustive per-field matrix would be additive test code only.
- Runtime unknowns remain **NOT RUN**: SQLite `ExecuteUpdateAsync`+`ReloadAsync` identity behavior,
  `Local.Single` cardinality under the real guard, transaction/savepoint rollback breadth, and any
  CA/compiler warning as `-warnaserror` are unverified until parent execution. Forms were checked for
  type/using consistency against the surrounding file (e.g. `TeacherNameKey`, `DbContextLease`,
  `AuditLogEntry`, `FetSectionMapping`) but not compiled.
- Out-of-scope trust boundary unchanged: in-process reflection mutation of `_expected*`/`_before*`,
  direct ADO.NET bypasses, or caller mutation before the first validated `SaveChanges` are not
  addressed here (they are outside the Sol P1 `ExecuteUpdate`+`Reload` pattern and outside FET
  ownership); the `Allows*` backstop still gates every tracked `SaveChanges`.
