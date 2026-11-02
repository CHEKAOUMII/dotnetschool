# 02 Profile data layer: entities, migration, EfProfileRepository, DI

Status: resolved
Blocked by: 01
Spec: ../spec.md §3, §4 (Q1, Q2)

## What

1. Add EF entities and configuration for `student_profile_data`
   (unique `student_code, tab_key, school_year`; CHECK on the 5 tab keys;
   `cycle_code`) and `student_risk_snapshot` (unique `student_code, school_year`).
   Add the DbSets in `Pencil2DbContext.Modules.cs`.
2. Add migration `0014_StudentProfile` after `20261028000000_0013_SchoolYears`.
3. Convert (D-SP2) `IProfileRepository` to `ListTabsAsync`,
   `SaveTabAsync`, `SaveRiskSnapshotAsync`. Update `ProfileTabService`, the VM
   (remove the `Task.Run` wrappers) and the test fakes.
4. Implement `Infrastructure/Repositories/EfProfileRepository.cs` with the
   `(IDbContextFactory<Pencil2DbContext>, AmbientDbScope?)` constructor and
   `using DbContextLease lease = _db.Lease();` (D-RF12). Model it on
   `EfTagNoteRepository.cs`.
   - `SaveTab` returns false when an existing row has a different `cycle_code`.
   - `student_id` is resolved from `students` (code + year + cycle).
5. Register it in `AddPencil2Data`. Delete `AddUnavailable<IProfileRepository>`
   in `AppComposition.cs`.
6. Add both tables to the student soft-delete cascade and to
   `SoftDeleteByYearAsync` (D-RF13).
7. Check that the legacy importer (`Importer/ImportTables.cs` lines 55–61)
   writes into the new tables and merges v1/v2 per D-SP1 (v2 wins, missing cycle filled from enrollment).

## Acceptance

- `RepositoryRoundTripTests`: save/list per tab, upsert overwrites, a
  cross-cycle save returns false and writes nothing, snapshot upsert.
- `ModuleAvailabilityDriftTests` pass, and the page shows in the sidebar.
- Existing `ProfileTabServiceClosedYearTests` and
  `StudentProfileViewModelTests` pass (updated for async only).

## Comments

Implementation in progress: EF model, migration, async adapter, cycle-scoped writes, import merge, and student cascades have been added. Repository and import tests have been added; final full-suite verification is pending. The pre-existing StudentsListView keyed style currently fails the XAML design rule.


## Answer

- Changed `Pencil2.Domain/Profile/StudentProfileData.cs`, `Pencil2.Infrastructure/Data/StudentProfileDataConfiguration.cs`, `Data/Pencil2DbContext.Modules.cs`, `Data/ServiceCollectionExtensions.cs`, `Migrations/20261030224635_0014_StudentProfile.cs`, its `.Designer.cs` and `Pencil2DbContextModelSnapshot.cs`, `Repositories/EfProfileRepository.cs`, `Repositories/EfStudentRepository.cs`, `Importer/ElectronDbImporter.cs`, `Importer/ImportTables.cs`, `Importer/SqliteImportTarget.cs`, `Pencil2.Application/Profile/ProfileService.cs`, `Pencil2.App/StudentProfile/StudentProfileViewModel.cs`, `Services/AppComposition.cs` and `Navigation/PageRegistrations.cs`.
- Updated `RepositoryRoundTripTests.cs`, `BulkWriteAllowlistTests.cs`, `WriteServiceAuthorizationTests.cs`, `ProfileTabServiceClosedYearTests.cs`, `StudentProfileViewModelTests.cs`, `SidebarTests.cs` and `ModuleAvailabilityDriftTests.cs`. Repository tests cover tab and snapshot upserts, cycle refusal, student and year cascades, and legacy v1/v2 merge with enrollment cycle backfill.
- Release build and full suite passed (53 domain, 1375 application, 604 infrastructure, 719 app tests). The owner authorized moving the existing header style from `Pencil2.App/Students/Views/StudentsListView.xaml` into `Pencil2.UI/Themes/Controls.Data.xaml` to clear the design-rule failure.
- Manual sidebar verification was not performed. Risk snapshot save-all wiring remains ticket 05.
