# Ticket 18 — exact-effect continuation (free-model lane)

Date: 2026-11-05. Lane: OpenCode `opencode/deepseek-v4.1-flash-free`, variant `max`.
Status remains `ready-for-agent`; parent Sol owns final build, test execution, diff review and acceptance.

No `dotnet` command, test run, commit, push, PR, migration or schema change was performed in this continuation.

## Source state

### `dotnet/src/Pencil2.Infrastructure/Data/FetMappingCorrectionPlan.cs`

Retained exact-effect plan plus one compile/API repair:

- Added `internal static Task RequireCompletedAsync(CancellationToken ct)`, which resolves the active
  `Ambient.Value` plan and delegates to the instance completion path. This matches
  `EfFetMappingCorrectionPlanScope.RequireCompletedAsync`.
- Renamed the former public instance `RequireCompletedAsync` to private
  `RequireCompletedCoreAsync`; there is no longer an ambiguous static/instance call target.
- Removed the stale static `RequireCompleted()` method that only threw.

The plan verifies, before completion and again at outer commit:

- the exact ambient `ConfirmedCorrection` instance, its validity, operation and trimmed reason;
- every expected alias/mapping object was validated by the backstop and exactly one timetable row
  and exactly one audit row were validated;
- no pending added/modified/deleted tracker entries remain;
- saved alias/mapping/timetable/audit identity and timestamp conventions (`Utc`, millisecond-aligned;
  created rows have equal created/updated values; modified rows retain their confirmed `CreatedAt`);
- persisted teacher aliases or section mappings are exactly the captured before-state plus the
  validated expected changes, with no extra, missing or altered rows;
- the persisted timetable is exactly the validated `Id`, year, cycle, revision, generation, policy,
  data JSON and `UpdatedAt` state;
- the persisted audit set gained exactly one row whose full payload, actor, reason and timestamp
  equal the validated audit;
- final commit re-reads all of those rows from the database with `AsNoTracking`, so tracker originals
  or `IsModified` flags cannot substitute for persisted truth.

### `dotnet/src/Pencil2.Infrastructure/Data/EfFetMappingCorrectionPlanScope.cs`

The production scope delegates `RequireCompletedAsync` to the static ambient plan wrapper. Its
teacher/section enter methods continue to use the leased ambient context and the production
`Pencil2DbContext`; `ExecuteAtomicallyAsync` continues to use the shared transaction/savepoint path.

### `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetMappingCorrectionIntegrationTests.cs`

Guarded production harness remains the real factory/snapshot/clock/`EfUnitOfWork`/audit sink/plan
scope. Added test doubles that create failures after a validated write without raw SQL:

- `NoOpTeacherAliasStore` — omits the expected alias write.
- `ExtraFetCorrectionAuditSink` — writes the confirmed audit, then a second same-type audit.
- `ExtraTeacherAliasStore` — writes the confirmed alias, then a second unconfirmed alias.
- `ExtraSectionMappingStore` — writes the confirmed mapping, then a second unconfirmed mapping.
- `PersistedAliasTamperingStore` — changes the persisted alias `NormalizerVersion` with
  `ExecuteUpdateAsync` after validation, leaving the tracker holding the expected row.
- `TamperingTimetableStore` — increments the persisted timetable revision with `ExecuteUpdateAsync`
  after validation, leaving the tracker holding the expected row.

Added/strengthened regressions:

- `TimetableChangeAfterValidatedPlanWriteIsRejectedByDatabaseVerification`
- `PersistedAliasChangeAfterValidatedWriteIsRejectedByDatabaseVerification`
- `TamperedFrozenExistingAliasScalarFailsBeforeAnyWrite` (`version`, `deleted`)
- `TimetableTamperAfterCaptureFailsClosedBeforeAnyWrite` (`content`, `revision`)
- `MissingPersistedAuditRollsBackWhenCallerCatchesNestedFailure`
- `ExtraSameTypeAuditWithActivePlanRollsBackAliasTimetableAndAudit`
- `ExtraSameTypeTeacherAliasWithActivePlanRollsBackAllEffects`
- `MissingTeacherAliasEffectRollsBackTimetableAndAudit`
- `SessionInvalidationAfterPlanCompletionRejectsOuterCommit`
- `PersistedEffectTamperAfterPlanCompletionRejectsOuterCommit`
- `MissingPersistedSectionMappingRejectsAndRollsBackTimetableAndAudit`
- `ExtraSameTypeSectionMappingWithActivePlanRollsBackAllEffects`
- Existing positive teacher/section audit assertions now require the exact
  `"{year} {cycle}: {reason}"` text instead of a substring.

Retained guarded coverage includes precise teacher/section retargets, changed current alias name and
rollback, stale alias timestamp, frozen old-owner tampering, no-plan refusal, replay denial,
closed-year backstop, annual alias scope, and the canonical people/section unchanged assertions.
The file currently declares 24 test methods (26 cases including the two two-case theories).

## Exact parent commands

Run from `D:\Projects\dotnetschool`:

```powershell
dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q

dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj `
  -c Release --no-restore -m:1 `
  --filter 'FullyQualifiedName~FetMappingCorrectionIntegrationTests' -v:q

dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj `
  -c Release --no-restore -m:1 `
  --filter 'FullyQualifiedName~ImportCenterFetMappingTests' -v:q
```

Optional adjacent FET coverage:

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj `
  -c Release --no-restore -m:1 --filter 'FullyQualifiedName~Fet' -v:q
```

## Test status

**NOT RUN.** No command listed above was executed in this lane. There is no claimed compile pass,
test pass, warning count or runtime validation from this continuation.

Known coordination blocker: parent reported CA1716 in
`dotnet/src/Pencil2.Application/Absences/AbsenceCorrection.cs:44` (lane 22). A solution build can
therefore fail before reaching the FET code. That failure is not evidence against this lane, and no
other lane was modified to work around it.

## Remaining gaps / risks for parent

1. Compile and execute the commands above; this lane produced no compiler or test-host evidence.
2. The solution build may still expose unrelated lane-22 errors before FET compilation.
3. The App FET warning/reason/cancel/current-year/read-only regression was not run here.
4. The plan uses a small reflection helper to read `Id` from private row-state records; static review
   only, no runtime coverage was obtained in this lane.
5. No UI source was changed: the existing annual `TeacherAlias`/all-cycles warning and the
   annual-plus-cycle `FetSectionMapping` warning remain as previously reviewed.
6. No schema, migration, package or dependency changes were made.
