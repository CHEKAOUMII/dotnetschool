# Sol finding: post-validation state can redefine the expected FET effect

Date: 2026-11-05. Ticket18 is not accepted. Source reviewed against its frozen-request/exact-effect contract; production defect reproduced through the guarded service and real encrypted migrated temporary database.

## P1 — completion trusts mutable tracked rows after their validation

In `dotnet/src/Pencil2.Infrastructure/Data/FetMappingCorrectionPlan.cs`, `CaptureExpectedSavedRows` derives `_savedTimetable`, `_savedAliases`, `_savedMappings`, and `_savedAudit` from the same mutable objects previously accepted by `Allows*`. Completion and final-commit verification compare independently queried database rows with these newly captured objects. They do not re-establish that those objects still match the immutable confirmed plan.

Concrete reproduction retained in `FetMappingCorrectionIntegrationTests.TimetableChangeAfterValidatedPlanWriteIsRejectedByDatabaseVerification`:

- Existing case changes only the persisted revision after the validated timetable save; rejection works.
- New `synchronizeTracker: true` case performs the same unconfirmed revision increment and then `ReloadAsync` on the already validated tracked timetable. The object is unchanged from EF's perspective but carries the unconfirmed revision.
- `CaptureExpectedSavedRows` adopts that revision, and both database verification passes compare against it. The real correction returns successfully and commits instead of refusing.

Normal-built execution of the new case failed: **Assert.Throws failure, no exception was thrown**. This is a production failure, not a fixture mismatch. Keep this regression and its rollback assertions. Do not replace the expected exception with success or disable independent persisted-state checks.

Fix expectations from frozen confirmed inputs and the independently read before-state; only generated identity/timestamp values may be learned under precise persistence conventions. Revalidate every allowed scalar for aliases, section mappings, timetable and compact audit after saving and at final commit. Add focused tracked-plus-persisted attacks on the same mutable-state pattern for alias/mapping/audit as warranted; preserve the existing DB-only and session invalidation attacks. Preserve savepoint rollback and caller work, exact ambient confirmation identity, annual alias scope, current-year paths and useful historical reads.

## Executed validation and small fixture corrections

Normal Release solution build passed, 0 warnings/errors. Initial combined FET/issuance Infrastructure run: **30 passed, 3 failed, 0 skipped, 33 total** (2 minutes). Detailed normal rebuild of those three failures established:

- Issuance fixture prepared two records for the same student/cycle then expected one authorized history entry. Parent now asserts the exact two IDs. Full migrated issuance class subsequently passed **7/7**, no skips.
- Two FET retarget fixtures expected `PreviousTeacherId` from an alias-only old mapping. That field describes the saved document teacher identity, which is null in these fixtures; `ExistingAliasTeacherId` carries the old annual alias owner. Parent now asserts both facts and retains exact alias-ID/owner persistence and rollback assertions. Both previously failing FET cases pass in the targeted rerun.

Parent then strengthened the existing timetable attack to exercise both DB-only and DB-plus-tracker tampering. Exact command:

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 -warnaserror --filter 'FullyQualifiedName~PrepareAsyncValidatesHashAndHeaderConsistencyAndRejectsCorruptSnapshot|FullyQualifiedName~PersistedAliasChangeAfterValidatedWriteIsRejectedByDatabaseVerification|FullyQualifiedName~TeacherRetargetCorrectionAppliesPreciseExistingAliasAndRejectsTamperedReplay|FullyQualifiedName~TimetableChangeAfterValidatedPlanWriteIsRejectedByDatabaseVerification' --logger 'console;verbosity=normal' -v:q
```

Result: **4 passed, 1 failed, 0 skipped**, 5 cases. The only failure is the new synchronized-tracker case above. The complete FET class now contains 27 cases and still needs its normal rerun after repair. No production FET implementation was changed by Sol in this review.

## Ownership and limits

The next authorized free-model continuation owns the cohesive FET exact-post-state repair and tests. Parent owns builds/review. Active22 owns absence source and its operation hooks; active23 owns package source/publisher changes and supplies shared hooks as a patch. Do not edit those files, the shared DbContext, main guard/backstop or RuleRevisionPublisher concurrently; report any needed narrow registry/savepoint hook for parent integration. No new dependency/schema, paid implementation model, live DB, commit/push or broader historical write permission.
