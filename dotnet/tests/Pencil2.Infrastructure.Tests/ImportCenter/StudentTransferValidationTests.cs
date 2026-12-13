using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class StudentTransferValidationTests
{
    private const string Year = "2026/2027";
    private const string CycleCode = "collegial";

    [Fact]
    public async Task DepartureFromForeignCycleEnrollmentIsRejectedArrivalIsWarnedAndDeferred()
    {
        await using Harness harness = await Harness.CreateAsync();
        await harness.AddStudentAsync("T000000003", "qualifiant");
        ImportContext context = Harness.Context();

        var departureReview = await harness.Importer(ImportKind.StudentDepartures)
            .ValidateAsync([TransferRow(1, "T000000003")], "transfers.xlsx", context);
        Assert.Equal(0, departureReview.ValidRows);
        Assert.Equal(ImportErrorCodes.ForeignCycle, Assert.Single(departureReview.Rejects).Code);

        var (arrivalReview, commit) = await harness.ValidateAndCommitAsync(
            ImportKind.StudentArrivals, [TransferRow(1, "T000000003")], context);
        Assert.Empty(arrivalReview.Rejects);
        Assert.Equal(ImportErrorCodes.ForeignCycle, Assert.Single(arrivalReview.Warnings).Code);
        Assert.Equal(1, commit.CommittedRows);

        // Saved under the destination cycle and still pending: the student
        // record lives in the other cycle, so linking stays deferred.
        var rows = await harness.Store.ListAsync(Year, CycleCode, MovementType.Arrival, CancellationToken.None);
        StudentTransfer saved = Assert.Single(rows).Transfer;
        Assert.Equal(CycleCode, saved.CycleCode);
        Assert.Null(saved.MovementId);
        Assert.Empty(await harness.Store.ListAsync(Year, "qualifiant", MovementType.Arrival, CancellationToken.None));
    }

    [Fact]
    public async Task UnknownStudentTransferIsAllowedAndDeferredForBothDirections()
    {
        await using Harness harness = await Harness.CreateAsync();
        ImportContext context = Harness.Context();

        foreach (ImportKind kind in new[] { ImportKind.StudentArrivals, ImportKind.StudentDepartures })
        {
            var (review, commit) = await harness.ValidateAndCommitAsync(
                kind, [TransferRow(1, "T000000099")], context);
            Assert.Empty(review.Rejects);
            Assert.Equal(1, commit.CommittedRows);
            MovementType direction = StudentTransferImportKinds.Direction(kind);
            var rows = await harness.Store.ListAsync(Year, CycleCode, direction, CancellationToken.None);
            Assert.Null(Assert.Single(rows).Transfer.MovementId);
        }
    }

    [Fact]
    public async Task DifferentlyFormattedCodesUpdateThePersistedTransferInsteadOfDuplicatingIt()
    {
        await using Harness harness = await Harness.CreateAsync();
        ImportContext context = Harness.Context();

        var (_, first) = await harness.ValidateAndCommitAsync(
            ImportKind.StudentArrivals, [TransferRow(1, "'t000000009")], context);
        Assert.Equal(1, first.CommittedRows);
        var rows = await harness.Store.ListAsync(Year, CycleCode, MovementType.Arrival, CancellationToken.None);
        Assert.Equal("T000000009", Assert.Single(rows).Transfer.StudentCode);

        var (_, repeat) = await harness.ValidateAndCommitAsync(
            ImportKind.StudentArrivals, [TransferRow(1, "T000000009")], context);
        Assert.True(repeat.IsNoOp);
        Assert.Single(await harness.Store.ListAsync(Year, CycleCode, MovementType.Arrival, CancellationToken.None));

        var (_, numeric) = await harness.ValidateAndCommitAsync(
            ImportKind.StudentArrivals, [TransferRow(1, "777000111.0")], context);
        Assert.Equal(1, numeric.CommittedRows);
        var (_, numericRepeat) = await harness.ValidateAndCommitAsync(
            ImportKind.StudentArrivals, [TransferRow(1, "777000111")], context);
        Assert.True(numericRepeat.IsNoOp);
        Assert.Equal(2, (await harness.Store.ListAsync(Year, CycleCode, MovementType.Arrival, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task AmbiguousLegacyTransferIdentityLeavesBothRecordsIntact()
    {
        await using Harness harness = await Harness.CreateAsync();
        await harness.SeedLegacyArrivalsAsync("T000000009", "'t000000009");

        ImportCommitException failure = await Assert.ThrowsAsync<ImportCommitException>(
            () => harness.ValidateAndCommitAsync(
                ImportKind.StudentArrivals, [TransferRow(1, "T000000009")], Harness.Context()));

        Assert.Equal(ImportErrorCodes.TransferIdentityConflict, failure.Code);
        var rows = await harness.Store.ListAsync(Year, CycleCode, MovementType.Arrival, CancellationToken.None);
        Assert.Equal<string>(["'t000000009", "T000000009"], rows.Select(row => row.Transfer.StudentCode).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task PendingLegacyTransferLinksToAnEquivalentActiveStudentCode()
    {
        await using Harness harness = await Harness.CreateAsync();
        await harness.AddStudentAsync("t000000009", CycleCode);
        await harness.SeedLegacyArrivalsAsync("'T000000009");

        Assert.Equal(1, await harness.Store.LinkPendingAsync(Year, CycleCode, MovementType.Arrival, CancellationToken.None));

        var rows = await harness.Store.ListAsync(Year, CycleCode, MovementType.Arrival, CancellationToken.None);
        Assert.NotNull(Assert.Single(rows).Transfer.MovementId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingTransferDoesNotLinkToArchivedOrAmbiguousStudentRecords(bool archived)
    {
        await using Harness harness = await Harness.CreateAsync();
        await harness.AddStudentAsync("T000000009", CycleCode, archived);
        if (!archived)
        {
            await harness.AddStudentAsync("'T000000009", CycleCode);
        }

        await harness.SeedLegacyArrivalsAsync("T000000009");

        Assert.Equal(0, await harness.Store.LinkPendingAsync(Year, CycleCode, MovementType.Arrival, CancellationToken.None));
        var rows = await harness.Store.ListAsync(Year, CycleCode, MovementType.Arrival, CancellationToken.None);
        Assert.Null(Assert.Single(rows).Transfer.MovementId);
    }

    [Fact]
    public async Task OlderDepartureTransferAfterNewerArrivalMovementKeepsStudentActiveAndLinks()
    {
        await using Harness harness = await Harness.CreateAsync();
        await harness.AddStudentAsync("T000000010", CycleCode);
        await harness.SeedMovementAsync("T000000010", MovementType.Arrival, new DateOnly(2026, 11, 10));
        await harness.SeedTransferAsync("T000000010", MovementType.Departure, new DateOnly(2026, 10, 4));

        Assert.Equal(1, await harness.Store.LinkPendingAsync(Year, CycleCode, MovementType.Departure, CancellationToken.None));

        Assert.Equal(StudentStatus.Active, (await harness.Students.GetByCodeAsync("T000000010", Year, CycleCode))!.Status);
        Assert.Equal(2, (await harness.Students.ListMovementsAsync(Year, CycleCode)).Count);
        var rows = await harness.Store.ListAsync(Year, CycleCode, MovementType.Departure, CancellationToken.None);
        Assert.NotNull(Assert.Single(rows).Transfer.MovementId);
    }

    [Fact]
    public async Task NewerDepartureTransferAfterOlderArrivalMovementDeactivatesStudent()
    {
        await using Harness harness = await Harness.CreateAsync();
        await harness.AddStudentAsync("T000000011", CycleCode);
        await harness.SeedMovementAsync("T000000011", MovementType.Arrival, new DateOnly(2026, 9, 1));
        await harness.SeedTransferAsync("T000000011", MovementType.Departure, new DateOnly(2026, 10, 4));

        Assert.Equal(1, await harness.Store.LinkPendingAsync(Year, CycleCode, MovementType.Departure, CancellationToken.None));

        Assert.Equal(StudentStatus.Inactive, (await harness.Students.GetByCodeAsync("T000000011", Year, CycleCode))!.Status);
    }

    [Fact]
    public async Task SameDayDepartureTransferAfterArrivalMovementDeactivatesStudentThroughHigherMovementId()
    {
        await using Harness harness = await Harness.CreateAsync();
        await harness.AddStudentAsync("T000000012", CycleCode);
        await harness.SeedMovementAsync("T000000012", MovementType.Arrival, new DateOnly(2026, 10, 4));
        await harness.SeedTransferAsync("T000000012", MovementType.Departure, new DateOnly(2026, 10, 4));

        Assert.Equal(1, await harness.Store.LinkPendingAsync(Year, CycleCode, MovementType.Departure, CancellationToken.None));

        Assert.Equal(StudentStatus.Inactive, (await harness.Students.GetByCodeAsync("T000000012", Year, CycleCode))!.Status);
        Assert.Equal(2, (await harness.Students.ListMovementsAsync(Year, CycleCode)).Count);
    }

    [Fact]
    public async Task SameDayArrivalTransferAfterDepartureMovementReactivatesStudentThroughHigherMovementId()
    {
        await using Harness harness = await Harness.CreateAsync();
        await harness.AddStudentAsync("T000000013", CycleCode);
        await harness.SetStudentStatusAsync("T000000013", StudentStatus.Inactive);
        await harness.SeedMovementAsync("T000000013", MovementType.Departure, new DateOnly(2026, 10, 4));
        await harness.SeedTransferAsync("T000000013", MovementType.Arrival, new DateOnly(2026, 10, 4));

        Assert.Equal(1, await harness.Store.LinkPendingAsync(Year, CycleCode, MovementType.Arrival, CancellationToken.None));

        Assert.Equal(StudentStatus.Active, (await harness.Students.GetByCodeAsync("T000000013", Year, CycleCode))!.Status);
        Assert.Equal(2, (await harness.Students.ListMovementsAsync(Year, CycleCode)).Count);
    }

    [Fact]
    public async Task ProvenForeignLevelIsRejectedSameCycleLevelIsAllowed()
    {
        await using Harness harness = await Harness.CreateAsync();
        ImportContext context = Harness.Context();
        StudentTransferImport importer = harness.Importer(ImportKind.StudentArrivals);

        var foreign = await importer.ValidateAsync(
            [TransferRow(1, "T000000001", "الأولى باكالوريا")], "transfers.xlsx", context);
        Assert.Equal(ImportErrorCodes.CycleMismatch, Assert.Single(foreign.Rejects).Code);

        var sameCycle = await importer.ValidateAsync(
            [TransferRow(1, "T000000001", "الثانية ثانوي إعدادي")], "transfers.xlsx", context);
        Assert.Empty(sameCycle.Rejects);
        Assert.Equal(1, sameCycle.ValidRows);
    }

    [Fact]
    public async Task CommitAlignsEntityAndStoreScopeToTheGuardCycle()
    {
        await using Harness harness = await Harness.CreateAsync();
        // The pipeline binds context to the session cycle; a direct caller
        // whose context disagrees still writes to the guard (session) cycle.
        ImportContext context = Harness.Context() with { CycleCode = "qualifiant" };

        var (_, commit) = await harness.ValidateAndCommitAsync(
            ImportKind.StudentDepartures, [TransferRow(1, "T000000077")], context);
        Assert.Equal(1, commit.CommittedRows);

        var rows = await harness.Store.ListAsync(Year, CycleCode, MovementType.Departure, CancellationToken.None);
        Assert.Equal(CycleCode, Assert.Single(rows).Transfer.CycleCode);
        Assert.Empty(await harness.Store.ListAsync(Year, "qualifiant", MovementType.Departure, CancellationToken.None));
    }

    private static ImportRow TransferRow(int number, string code, string level = "الأولى إعدادي") => new(
        number,
        new Dictionary<string, string?>
        {
            ["code"] = code,
            ["family"] = "تجريبي",
            ["given"] = "تلميذ",
            ["date"] = "2026-09-04",
            ["type"] = "تحويل فردي",
            ["origin"] = "المؤسسة الأخرى",
            ["receiving"] = "الثانوية التأهيلية للاختبار",
            ["directorate"] = "مديرية الاختبار",
            ["academy"] = "أكاديمية الاختبار",
            ["level"] = level,
        });

    private sealed class Harness : IAsyncDisposable
    {
        private Harness(ImportBatchTestDatabase database, AcademicWriteGuard guard)
        {
            Database = database;
            Guard = guard;
            Store = new EfStudentTransferStore(database.Scope, database.Unit);
            Students = new EfStudentRepository(database.Factory, ambient: database.Scope);
        }

        private ImportBatchTestDatabase Database { get; }
        private AcademicWriteGuard Guard { get; }
        public EfStudentTransferStore Store { get; }
        public EfStudentRepository Students { get; }

        public static async Task<Harness> CreateAsync()
        {
            ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
            await using (var setup = database.Open())
            {
                setup.Cycles.Add(new Cycle { Code = CycleCode, LabelAr = "الثانوي الإعدادي" });
                await setup.SaveChangesAsync();
            }
            var actor = new TestActor();
            var guard = new AcademicWriteGuard(
                actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, new TestClock());
            return new Harness(database, guard);
        }

        public async Task AddStudentAsync(string code, string cycle, bool archived = false)
        {
            await using var setup = Database.Open();
            setup.Students.Add(new Student
            {
                Code = code, FullName = "تلميذ تجريبي", CycleCode = cycle, SchoolYear = Year,
                Status = StudentStatus.Active,
                ArchivedAt = archived ? new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc) : null,
            });
            await setup.SaveChangesAsync();
        }

        public async Task SetStudentStatusAsync(string code, StudentStatus status)
        {
            await using var setup = Database.Open();
            var student = await setup.Students.SingleAsync(s => s.Code == code && s.SchoolYear == Year && s.CycleCode == CycleCode);
            student.Status = status;
            await setup.SaveChangesAsync();
        }

        public async Task SeedMovementAsync(string code, MovementType type, DateOnly date)
        {
            await using var setup = Database.Open();
            var student = await setup.Students.SingleAsync(s => s.Code == code && s.SchoolYear == Year && s.CycleCode == CycleCode);
            setup.StudentMovements.Add(new StudentMovement
            {
                StudentId = student.Id,
                MovementType = type,
                MovementDate = date,
                SchoolYear = Year,
                CycleCode = CycleCode,
            });
            await setup.SaveChangesAsync();
        }

        public async Task SeedTransferAsync(string code, MovementType direction, DateOnly date)
        {
            await using var setup = Database.Open();
            setup.StudentTransfers.Add(new StudentTransfer
            {
                StudentCode = code,
                Direction = direction,
                TransferDate = date,
                SchoolYear = Year,
                CycleCode = CycleCode,
            });
            await setup.SaveChangesAsync();
        }

        public async Task SeedLegacyArrivalsAsync(params string[] codes)
        {
            await using var setup = Database.Open();
            setup.StudentTransfers.AddRange(codes.Select(code => new StudentTransfer
            {
                StudentCode = code,
                Direction = MovementType.Arrival,
                TransferDate = new DateOnly(2026, 9, 4),
                SchoolYear = Year,
                CycleCode = CycleCode,
            }));
            await setup.SaveChangesAsync();
        }

        public static ImportContext Context() => new(Year, "", CycleCode, 7, InstitutionName: "الثانوية التأهيلية للاختبار");

        public StudentTransferImport Importer(ImportKind kind) => new(kind, Store, Students, Guard);

        public async Task<(ImportReviewReport Review, ImportCommitResult Result)> ValidateAndCommitAsync(
            ImportKind kind, IReadOnlyList<ImportRow> rows, ImportContext context)
        {
            StudentTransferImport importer = Importer(kind);
            ImportReviewReport review = await importer.ValidateAsync(rows, "transfers.xlsx", context);
            var invalid = review.Rejects
                .Where(reject => reject.RowNumber > 0 && reject.Field is null)
                .Select(reject => reject.RowNumber)
                .ToHashSet();
            IReadOnlyList<ImportRow> valid = rows.Where(row => !invalid.Contains(row.RowNumber)).ToList();
            ImportCommitResult result = await importer.CommitAsync(valid, review, context);
            return (review, result);
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private sealed class TestActor : IActorProvider
    {
        public ActorContext Current { get; } = new(7, CycleCode, new HashSet<string> { Roles.Directeur });
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    }
}
