# FET mapping lane handoff

Date: 2026-11-05

## Status

Partial delivery. Current-year teacher and annual section review/save paths are
hardened and the tests below exercise real UI and migrated storage boundaries.
Tickets 02 and 05 are not complete: no exceptional historical mapping correction
is implemented. Ordinary historical writes remain refused. Do not treat this
report as approval of the remaining historical import or timetable surfaces.

## Lane changes

The checkout was already dirty. The files below list this lane's edits, not an
assertion that every difference from HEAD belongs to this lane. Relevant
production files were compared against `.scratch/academic-policy/baseline/files`;
the section mapping service was not present in that saved baseline.

- `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetSectionMappingService.cs`:
  reviewed destination and timetable revision/generation are captured and
  revalidated, including active annual targets and source presence in the unit
  of work. Invalid saved timetable JSON fails explicitly.
- `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTeacherMappingService.cs`:
  equivalent destination and revision/generation review binding for teacher
  mappings, with target reloading in the transaction.
- `dotnet/src/Pencil2.Application/ImportCenter/Fet/FetSectionResolver.cs`:
  conflicting case-variant annual mappings are ambiguous rather than choosing
  the first target.
- `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Fet.cs`:
  review tokens are passed to saves; suggested teacher and section choices
  require explicit selection.
- `dotnet/src/Pencil2.App/Timetable/TimetableTeacherEditViewModel.cs`: preserve
  canonical typed groups and their original labels during edits that do not
  change the students label.
- `dotnet/src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs`:
  use typed activities and canonical group labels for staff reads, retaining
  simultaneous lessons; invalid typed activity data is not replaced with the
  lossy legacy projection.
- `dotnet/src/Pencil2.Application/Timetable/TimetableXmlExporter.cs` and
  `dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/Fet/FetDocumentParser.cs`:
  multiple activities in a slot export activity-specific nested values and the
  parser prefers those values. Single-activity legacy output remains flat.

Tests edited or added:

- `dotnet/tests/Pencil2.Application.Tests/ImportCenter/Fet/FetSectionMappingServiceTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/ImportCenter/Fet/FetTeacherMappingServiceTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/ImportCenter/Fet/FetSubjectMappingServiceTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/ImportCenter/Fet/FetSectionResolverTests.cs`
- `dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterFetMappingTests.cs`
- `dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterViewModelTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableTeacherInteractionTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetSectionMappingIntegrationTests.cs` (new)
- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetSectionMappingMigrationTests.cs` (new)

The subject test fixture uses a fixed November 2025 clock for its existing
2025/2026 current-year scenarios; the real guard and assertions remain active.
No application clock or current-year calculation was hardcoded.

## API changes

- `FetSectionMappingService.SaveAsync(mappings, FetSectionReview, ct)` requires
  the review returned on `FetSectionMappingReport.Review`.
- `FetTeacherMappingService.GetReviewAsync(snapshot, ct)` returns
  `FetTeacherMappingReport` and `FetTeacherReview`;
  `SaveAsync(mappings, FetTeacherReview, ct)` requires that review. Existing
  `GetUnresolvedAsync` callers remain supported.
- Both review records carry school year, cycle, actor, timetable revision and
  generation, and an optional session correction stamp. A review is not an
  authorization for historical writes.

## Validation run

All commands ran in the shared Windows checkout without restoring packages or
modifying a live user database. Mapped-storage tests use migrated temporary
SQLite databases; the upgrade test migrates a file from 0020 to 0021.

```powershell
dotnet test dotnet\tests\Pencil2.Application.Tests\Pencil2.Application.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~Fet|FullyQualifiedName~TimetableXmlExporterTests' -v:q
```

132 passed, 0 failed, 0 skipped.

```powershell
dotnet test dotnet\tests\Pencil2.App.Tests\Pencil2.App.Tests.csproj -c Release --no-restore -m:1 --filter 'FullyQualifiedName~Fet|FullyQualifiedName~TimetableTeacherInteractionTests' -v:q
```

18 passed, 0 failed, 0 skipped. The final rerun used
`'-p:OutDir=D:\Projects\dotnetschool\dotnet\tests\Pencil2.App.Tests\bin\fet-isolated\net10.0-windows\'`
and also passed 18, after a subsequent normal-output attempt was blocked by
another `testhost` holding the App test output.

```powershell
dotnet test dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj -c Release --no-restore -m:1 '-p:OutDir=D:\Projects\dotnetschool\dotnet\tests\Pencil2.Infrastructure.Tests\bin\fet-isolated\net10.0-windows\' --filter 'FullyQualifiedName~FetSectionMappingIntegrationTests|FullyQualifiedName~FetSectionMappingMigrationTests|FullyQualifiedName~FetTimetableCommitIntegrationTests|FullyQualifiedName~TimetableXmlExporterIntegrationTests|FullyQualifiedName~FetDocumentParser' -v:q
```

25 passed, 0 failed, 0 skipped. The isolated path has the same relative depth
as the normal test output so existing parser fixtures resolve correctly.

```powershell
dotnet build dotnet\Pencil2.sln -c Release --no-restore -m:1 -warnaserror '-p:BaseOutputPath=bin\fet-build\' -v:q
```

Final build succeeded, 0 warnings and 0 errors. A normal-output solution build was blocked by files held by
another `testhost` process; no process was terminated. An earlier isolated
Infrastructure run outside the project tree had eight parser failures because
its relative fixture path was wrong; the fixture-compatible run above passed.
An earlier broad Application FET run had two failures because the subject test
fixture used the system clock with an old fixed year; those scenarios passed
after fixing the fixture clock as described above.

## Evidence and remaining work

- Real persistence covers scoped mapping, unchanged canonical name, subgroup
  identity, distinct same-slot activities, XML export/reparse, audit-failure
  rollback, year/cycle target isolation, inactive targets, FK refusal, stale
  timetable review, and read-only historical review with refused ordinary save.
- The ViewModel tests cover explicit section and teacher selection, clearing a
  section selection, stale timetable rejection and reopening a fresh review.
  The edit regression covers canonical groups and source metadata on a room
  edit. Existing resolver tests cover exact matches, suggestions, aliases and
  ambiguous candidates.
- A production-grade historical mapping correction still needs a reviewed
  immutable exact-effect plan and digest, `ImportWrite` plus `YearReopen`,
  affected-year/cycle warning, mandatory reason and explicit confirmation,
  session-stamped one-shot `CorrectionExecution`, narrow EF backstop checks
  for mapping and rewritten timetable effects, exact old/new audit in the same
  transaction, and tests for cancellation, context changes, replay, rollback
  and restored read-only behavior. Neither the current mapping count audit nor
  ordinary mapping save is a substitute.
- Historical FET import and general timetable corrections need their own exact
  plans and are not unlocked by this lane. No broader historical allowance was
  added.
- Full grade-sync and every query/print/export consumer have not been proven
  end-to-end for mapped joint/multiple activities. The JSON query still emits
  the source `StudentsLabel` in its `LessonCell`; staff reader uses canonical
  groups. Typed activities without a legacy teacher projection have not been
  established as supported by the staff reader. External consumers'
  interoperability with nested simultaneous XML activities has not been
  verified; the repository parser round trip has.
- The real database coverage is section-focused; teacher mapping is covered by
  Application and actual ViewModel tests but has not received a dedicated
  migrated SQLite teacher-alias integration test in this lane. Role/session
  switching and deletion races need additional end-to-end coverage. Full
  project test suites were not run.
- No migration or shared model snapshot was modified in this lane. Existing
  0021 schema was used; no need for an additional schema change was established.
  Clean-code and test-guard passes were applied to lane edits, with project
  conventions and existing service boundaries retained.
