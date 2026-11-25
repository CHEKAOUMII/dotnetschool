# Data

## Overview

Entity Framework Core database context (`Pencil2DbContext`), unit of work implementation, ambient database scope leases, closed-year backstops, correction plans, and entity type configurations (`Pencil2.Infrastructure.Data`).

`DatabaseHolidayProvider.IsHoliday` and `GetHolidays` propagate database query failures. An empty healthy holiday table means no configured holidays; a schema failure prevents daily absence validation from completing and the absence write from starting.

## Interface

- `[Pencil2DbContext.cs:Pencil2DbContext]` & `[Pencil2DbContext.Modules.cs:Pencil2DbContext]` — `public partial class Pencil2DbContext : DbContext` exposing module `DbSet<T>` properties, `AuditLog`, `CurrentUser`, `UtcNow`, `SaveChanges`, and `SaveChangesAsync`.
- `[Pencil2DbContextFactory.cs:Pencil2DbContextFactory]` / `[Pencil2DbContextFactory.cs:SqlitePragmaInterceptor]` — `IDbContextFactory<Pencil2DbContext>` and `DbConnectionInterceptor` applying SQLCipher keys and standard SQLite pragmas.
- `[ServiceCollectionExtensions.cs:Pencil2ServiceCollectionExtensions]` — `AddPencil2Data(this IServiceCollection, string dbPath, Func<byte[]?> keyProvider, bool encryptionEnabled)`.
- `[AmbientDbScope.cs:AmbientDbScope]` / `[DbContextLease.cs:DbContextLease]` / `[EfUnitOfWork.cs:EfUnitOfWork]` — `AsyncLocal` transaction/context leasing (`Lease`, `HasActiveUnit`, `ExecuteAsync`) and `IUnitOfWork`.
- `[ClosedYearBackstop.cs:ClosedYearBackstop]` — Save-time closed-year enforcement (`AllowlistedEntityTypes`, `ThrowIfBlocked`).
- `[DatabaseHolidayProvider.cs:DatabaseHolidayProvider]` — `public sealed class DatabaseHolidayProvider : IHolidayProvider` (`IsHoliday`, `GetHolidays`).
- `[DbFailureClassifier.cs:DbFailure]` / `[DbFailureClassifier.cs:DbFailureClassifier]` — SQLite/EF exception classifier (`Classify`).
- `[EfSchoolYearCalendarRepository.cs:EfSchoolYearCalendarRepository]` / `[SchoolCalendar.cs:SchoolCalendar]` — School year calendar persistence (`ListAsync`, `GetByYearAsync`, `SaveAsync`, `CloseAsync`, `ReopenAsync`, `RefreshAsync`, `Snapshot`).
- `[MigrationCatalog.cs:MigrationCatalog]` / `[ModelBuilderExtensions.cs:ModelBuilderExtensions]` / `[UtcTextValueConverter.cs:UtcTextValueConverter]` / `[UtcTextValueConverter.cs:NullableUtcTextValueConverter]` — Compiled migration IDs, model-builder conventions (`ApplySoftDeleteFilters`, `ApplyRestrictDeleteBehavior`, `ApplyUtcTextConventions`), and UTC ISO-8601 converters (`"yyyy-MM-ddTHH:mm:ss.fffZ"`).
- `[ICorrectionPlan.cs:ICorrectionPlan]` / `[EfFetMappingCorrectionPlanScope.cs:EfFetMappingCorrectionPlanScope]` / `[AbsenceCorrectionPlan.cs:AbsenceCorrectionPlan]` / `[AffiliationCorrectionPlan.cs:AffiliationCorrectionPlan]` / `[AssignmentCorrectionPlan.cs:AssignmentCorrectionPlan]` / `[FetMappingCorrectionPlan.cs:FetMappingCorrectionPlan]` / `[GradeCorrectionPlan.cs:GradeCorrectionPlan]` / `[GradeTeacherCorrectionPlan.cs:GradeTeacherCorrectionPlan]` / `[ProfileCorrectionPlan.cs:ProfileCorrectionPlan]` / `[StudentFileCorrectionPlan.cs:StudentFileCorrectionPlan]` / `[StudentMovementCorrectionPlan.cs:StudentMovementCorrectionPlan]` / `[TeacherCorrectionEffects.cs:TeacherCorrectionEffects]` — Historical correction plan scopes and exact-effect guards.
- Entity configurations: `[AbsenceDayEntityConfiguration.cs:AbsenceDayEntityConfiguration]`, `[AbsenceEntityConfiguration.cs:AbsenceEntityConfiguration]`, `[ClassSessionStatusEntityConfiguration.cs:ClassSessionStatusEntityConfiguration]`, `[CompensationSessionEntityConfiguration.cs:CompensationSessionEntityConfiguration]`, `[CorrespondenceLetterEntityConfiguration.cs:CorrespondenceLetterEntityConfiguration]`, `[GradeTeacherIdentityConfiguration.cs:GradeTeacherIdentityConfiguration]`, `[IdentityEntityConfigurations.cs:UserAccountConfiguration]` (and related identity/settings configurations), `[ImportBatchEntityConfiguration.cs:ImportBatchEntityConfiguration]`, `[InspectorEntityConfiguration.cs:InspectorEntityConfiguration]`, `[LookupChildEntityConfigurations.cs:StudentLookupForeignKeyConfiguration]` (and child FK/index configurations), `[LookupIndexConfigurations.cs:StudentLookupIndexConfiguration]` (and absence/correspondence indexes), `[SchoolHolidayConfiguration.cs:SchoolHolidayConfiguration]`, `[SchoolYearEntityConfiguration.cs:SchoolYearEntityConfiguration]`, `[StaffAttendanceRecordEntityConfiguration.cs:StaffAttendanceRecordEntityConfiguration]`, `[StudentEntityConfiguration.cs:StudentEntityConfiguration]`, `[StudentFileEntityConfiguration.cs:StudentFileEntityConfiguration]`, `[StudentMovementEntityConfiguration.cs:StudentMovementEntityConfiguration]`, `[StudentProfileDataConfiguration.cs:StudentProfileDataConfiguration]` / `[StudentProfileDataConfiguration.cs:StudentRiskSnapshotConfiguration]`, `[SupportSessionEntityConfiguration.cs:SupportSessionEntityConfiguration]`, `[SystemTagEntityConfiguration.cs:SystemTagEntityConfiguration]`, `[TeacherEntityConfiguration.cs:TeacherEntityConfiguration]`, `[TimetableDataRowEntityConfiguration.cs:TimetableDataRowEntityConfiguration]`, `[UnresolvedReferenceEntityConfiguration.cs:UnresolvedReferenceEntityConfiguration]`.
- Subdirectories:
  - `./Absences/README.md` — Idempotent SQL backfill migration utility populating normalized daily absence records.
  - `./Grades/README.md` — Idempotent backfill migration utility populating canonical subject codes and assessment types.
  - `./Issuance/README.md` — Entity Framework Core configuration and immutability lifecycle guard for academic calculation issuance audit records.
  - `./Lookups/README.md` — Mapping configurations, seed data catalogs, startup seeder, and CSV reference data loaders for academic lookups.
  - `./StageRules/README.md` — Stage rule set stores, reference data services, rule package services, revision publishers, and published rule immutability guards.

## Invariants

- `[Pencil2DbContext.cs:Pencil2DbContext.SaveChanges]` / `[Pencil2DbContext.cs:Pencil2DbContext.SaveChangesAsync]` — Enforces `ClosedYearBackstop`, `RulePolicyWriteGuard`, `PublishedRuleRowGuard`, and `CalculationIssuanceGuard` before persisting changes; `[Pencil2DbContext.cs:Pencil2DbContext.RequireValidCorrections]` verifies every registered `ICorrectionPlan` and `ConfirmedWrites`.
- `[Pencil2DbContextFactory.cs:Pencil2DbContextFactory.CreateDbContext]` — Fails closed via `SqliteConnectionFactory.AssertCipherProvider` before opening the first encrypted connection when `encryptionEnabled == true`; `[Pencil2DbContextFactory.cs:SqlitePragmaInterceptor.Apply]` zeroes key bytes in `finally`.
- `[ClosedYearBackstop.cs:ClosedYearBackstop.ThrowIfBlocked]` — Rejects mutations on closed or non-current school years (except `AllowlistedEntityTypes`: `SchoolYearRow`, `ImportBatch`) unless authorized by a confirmed historical correction plan.
- `[DatabaseHolidayProvider.cs:DatabaseHolidayProvider.IsHoliday]` / `[DatabaseHolidayProvider.cs:DatabaseHolidayProvider.GetHolidays]` — Propagates database query exceptions rather than swallowing schema or query failures.
- `[ModelBuilderExtensions.cs:ModelBuilderExtensions.ApplySoftDeleteFilters]` / `[ModelBuilderExtensions.cs:ModelBuilderExtensions.ApplyRestrictDeleteBehavior]` / `[UtcTextValueConverter.cs:UtcTextValueConverter.Format]` — Applies global `DeletedAt == null` query filters to `ISoftDeletable` entities, `DeleteBehavior.Restrict` on non-ownership foreign keys, and UTC millisecond ISO-8601 text persistence (`"yyyy-MM-ddTHH:mm:ss.fffZ"`).
- `[EfUnitOfWork.cs:EfUnitOfWork.ExecuteAsync]` — Requires `context.RequireValidCorrections()` to pass before committing the ambient transaction.
- `[SchoolCalendar.cs:SchoolCalendar.RefreshAsync]` — Settles expired reopened school years back to `SchoolYearState.Closed` and clears reopen metadata.

## Side Effects

- `[Pencil2DbContextFactory.cs:SqlitePragmaInterceptor.Apply]` — Mutates opened `SqliteConnection` state with SQLCipher key and pragmas (WAL, foreign keys, `busy_timeout=5000`, `synchronous=NORMAL`, `wal_autocheckpoint=1000`) and zeroes key buffers.
- `[AmbientDbScope.cs:AmbientDbScope.Enter]` / `[EfUnitOfWork.cs:EfUnitOfWork.ExecuteAsync]` — Mutates `AsyncLocal` ambient DB scope and opens/commits/rolls back SQLite transactions.
- `[SchoolCalendar.cs:SchoolCalendar.RefreshAsync]` / `[EfSchoolYearCalendarRepository.cs:EfSchoolYearCalendarRepository]` — Persists settled/closed/reopened `SchoolYearRow` updates in SQLite and updates the volatile calendar snapshot.
- `[ServiceCollectionExtensions.cs:Pencil2ServiceCollectionExtensions.AddPencil2Data]` — Registers `Pencil2DbContextFactory`, repositories, stores, audit sinks, and `ElectronDbImporter` in `IServiceCollection`.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj`
