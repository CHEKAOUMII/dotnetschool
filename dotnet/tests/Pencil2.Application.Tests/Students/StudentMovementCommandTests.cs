using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

/// <summary>
/// Task 13: movements are orchestrated in Application from repository primitives,
/// so owner resolution, side-effects and the transaction boundary are testable here.
/// </summary>
public sealed class StudentMovementCommandTests
{
    private static readonly ActorContext Admin = new(
        1, "C", new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    // Fixtures use the 2025/2026 school year, so the injected clock must sit
    // inside that year (1 Aug 2025 - 31 Jul 2026); otherwise the current-year
    // guard refuses the write before the movement behavior is reached.
    private static FixedTestClock CurrentYearClock() =>
        new(new DateTimeOffset(2025, 10, 24, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task InternalMovementInsertsTheMovementAndMovesTheSection()
    {
        RecordingStudentRepository repo = new();
        RecordingUnitOfWork unit = new();
        StudentCommandService commands = new(repo, new StubActorProvider(Admin), unit, clock: CurrentYearClock());

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", "internal", "S1", "S2", "2025-10-01", null, "2025/2026"));

        Assert.Equal(1, unit.Executions);
        StudentMovement movement = Assert.Single(repo.Movements);
        Assert.Equal(5, movement.StudentId);
        Assert.Equal("C", movement.CycleCode);
        Assert.Equal(MovementType.Internal, movement.MovementType);
        Assert.Equal([(5L, "C", "S2")], repo.SectionUpdates);
        Assert.Empty(repo.StatusUpdates);
    }

    [Theory]
    [InlineData("departure", MovementType.Departure, StudentStatus.Inactive)]
    [InlineData("dropout", MovementType.Dropout, StudentStatus.Dropout)]
    public async Task LeavingRecordsTheSourceSectionAndUpdatesTheRosterStatus(
        string code, MovementType type, StudentStatus status)
    {
        RecordingStudentRepository repo = new();
        StudentCommandService commands = new(repo, new StubActorProvider(Admin), new RecordingUnitOfWork(), clock: CurrentYearClock());

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", code, null, null, "2025-10-05", null, "2025/2026"));

        StudentMovement movement = Assert.Single(repo.Movements);
        Assert.Equal(type, movement.MovementType);
        Assert.Equal("S1", movement.FromSection);
        Assert.Equal([(5L, "C", status)], repo.StatusUpdates);
        Assert.Empty(repo.SectionUpdates);
    }

    [Fact]
    public async Task ArrivalReactivatesTheStudent()
    {
        RecordingStudentRepository repo = new();
        StudentCommandService commands = new(repo, new StubActorProvider(Admin), new RecordingUnitOfWork(), clock: CurrentYearClock());

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", "arrival", null, null, "2025-10-06", null, "2025/2026"));

        Assert.Equal([(5L, "C", StudentStatus.Active)], repo.StatusUpdates);
    }

    [Fact]
    public async Task ForeignCycleStudentIsRejectedBeforeAnyWrite()
    {
        RecordingStudentRepository repo = new() { FoundInCycle = false, ForeignCycle = true };
        RecordingUnitOfWork unit = new();
        StudentCommandService commands = new(repo, new StubActorProvider(Admin), unit, clock: CurrentYearClock());

        await Assert.ThrowsAsync<AuthorizationException>(() => commands.AddMovementAsync(
            new AddMovementRequest("F1", "internal", "S1", "S2", "2025-10-01", null, "2025/2026")));

        Assert.Empty(repo.Movements);
        Assert.Empty(repo.SectionUpdates);
        Assert.Empty(repo.StatusUpdates);
    }

    [Fact]
    public async Task UnknownCodeIsAValidationError()
    {
        RecordingStudentRepository repo = new() { FoundInCycle = false, ForeignCycle = false };
        StudentCommandService commands = new(repo, new StubActorProvider(Admin), new RecordingUnitOfWork(), clock: CurrentYearClock());

        StudentValidationException error = await Assert.ThrowsAsync<StudentValidationException>(
            () => commands.AddMovementAsync(
                new AddMovementRequest("U1", "internal", "S1", "S2", "2025-10-01", null, "2025/2026")));
        Assert.Contains("لا يوجد تلميذ بالرمز U1", error.Message, StringComparison.Ordinal);
        Assert.Empty(repo.Movements);
    }

    /// <summary>Existing history for student 5, as if recorded earlier in prior sessions.</summary>
    private static StudentMovement Existing(
        int id, MovementType type, string date, string? toSection = null,
        string schoolYear = "2025/2026", string cycleCode = "C") => new()
    {
        Id = id,
        StudentId = 5,
        MovementType = type,
        ToSection = toSection,
        MovementDate = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture),
        SchoolYear = schoolYear,
        CycleCode = cycleCode,
    };

    private static StudentCommandService CreateCommands(RecordingStudentRepository repo) =>
        new(repo, new StubActorProvider(Admin), new RecordingUnitOfWork(), clock: CurrentYearClock());

    [Fact]
    public async Task OlderDepartureAfterNewerArrivalStaysInHistoryWithoutDeactivatingTheStudent()
    {
        RecordingStudentRepository repo = new();
        repo.ExistingMovements.Add(Existing(1, MovementType.Arrival, "2025-11-10"));
        StudentCommandService commands = CreateCommands(repo);

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", "departure", null, null, "2025-10-05", null, "2025/2026"));

        Assert.Single(repo.Movements);
        Assert.Empty(repo.StatusUpdates);
    }

    [Fact]
    public async Task NewerDepartureAfterOlderArrivalDeactivatesTheStudent()
    {
        RecordingStudentRepository repo = new();
        repo.ExistingMovements.Add(Existing(1, MovementType.Arrival, "2025-10-05"));
        StudentCommandService commands = CreateCommands(repo);

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", "departure", null, null, "2025-11-10", null, "2025/2026"));

        Assert.Equal([(5L, "C", StudentStatus.Inactive)], repo.StatusUpdates);
    }

    [Fact]
    public async Task SameDayDepartureRecordedAfterArrivalWinsThroughItsHigherId()
    {
        RecordingStudentRepository repo = new();
        repo.ExistingMovements.Add(Existing(7, MovementType.Arrival, "2025-11-10"));
        StudentCommandService commands = CreateCommands(repo);

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", "departure", null, null, "2025-11-10", null, "2025/2026"));

        Assert.Equal([(5L, "C", StudentStatus.Inactive)], repo.StatusUpdates);
    }

    [Fact]
    public async Task SameDayArrivalRecordedAfterDepartureWinsThroughItsHigherId()
    {
        RecordingStudentRepository repo = new();
        repo.ExistingMovements.Add(Existing(7, MovementType.Departure, "2025-11-10"));
        StudentCommandService commands = CreateCommands(repo);

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", "arrival", null, null, "2025-11-10", null, "2025/2026"));

        Assert.Equal([(5L, "C", StudentStatus.Active)], repo.StatusUpdates);
    }

    [Fact]
    public async Task OlderInternalMoveAfterNewerInternalMoveKeepsTheLaterSection()
    {
        RecordingStudentRepository repo = new();
        repo.ExistingMovements.Add(Existing(1, MovementType.Internal, "2025-11-10", toSection: "S3"));
        StudentCommandService commands = CreateCommands(repo);

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", "internal", "S3", "S2", "2025-10-05", null, "2025/2026"));

        Assert.Single(repo.Movements);
        Assert.Empty(repo.SectionUpdates);
    }

    [Fact]
    public async Task OlderInternalMoveStillAppliesWhenOnlyALaterStatusEventExists()
    {
        RecordingStudentRepository repo = new();
        repo.ExistingMovements.Add(Existing(1, MovementType.Arrival, "2025-11-10"));
        StudentCommandService commands = CreateCommands(repo);

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", "internal", "S1", "S2", "2025-10-05", null, "2025/2026"));

        Assert.Equal([(5L, "C", "S2")], repo.SectionUpdates);
        Assert.Empty(repo.StatusUpdates);
    }

    [Fact]
    public async Task OlderDepartureStillAppliesWhenOnlyALaterInternalMoveExists()
    {
        RecordingStudentRepository repo = new();
        repo.ExistingMovements.Add(Existing(1, MovementType.Internal, "2025-11-10", toSection: "S3"));
        StudentCommandService commands = CreateCommands(repo);

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", "departure", null, null, "2025-10-05", null, "2025/2026"));

        Assert.Equal([(5L, "C", StudentStatus.Inactive)], repo.StatusUpdates);
        Assert.Empty(repo.SectionUpdates);
    }

    [Fact]
    public async Task LaterMovementsInAnotherSchoolYearOrCycleDoNotSuppressThisRecordsStatusChange()
    {
        RecordingStudentRepository repo = new();
        repo.ExistingMovements.Add(Existing(1, MovementType.Arrival, "2026-11-10", schoolYear: "2026/2027"));
        repo.ExistingMovements.Add(Existing(2, MovementType.Arrival, "2026-10-10", cycleCode: "other"));
        StudentCommandService commands = CreateCommands(repo);

        await commands.AddMovementAsync(
            new AddMovementRequest("M1", "departure", null, null, "2025-10-05", null, "2025/2026"));

        Assert.Equal([(5L, "C", StudentStatus.Inactive)], repo.StatusUpdates);
    }

    [Fact]
    public async Task YearClearRunsInsideTheUnit()
    {
        RecordingStudentRepository repo = new();
        RecordingUnitOfWork unit = new();
        StudentCommandService commands = new(repo, new StubActorProvider(Admin), unit, clock: CurrentYearClock());

        int deleted = await commands.DeleteByYearAsync("2025/2026");

        Assert.Equal(1, deleted);
        Assert.Equal(1, unit.Executions);
        Assert.Equal([("2025/2026", "C")], repo.YearDeletes);
    }

    [Fact]
    public async Task MovementForNonCurrentYearIsRefusedBeforeAnyWrite()
    {
        RecordingStudentRepository repo = new();
        StudentCommandService commands = new(repo, new StubActorProvider(Admin), new RecordingUnitOfWork(), clock: CurrentYearClock());

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(
            () => commands.AddMovementAsync(
                new AddMovementRequest("M1", "internal", "S1", "S2", "2024-10-01", null, "2024/2025")));

        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        Assert.Empty(repo.Movements);
        Assert.Empty(repo.SectionUpdates);
        Assert.Empty(repo.StatusUpdates);
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class RecordingUnitOfWork : IUnitOfWork
    {
        public int Executions { get; private set; }

        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            Executions++;
            return work(ct);
        }

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            Executions++;
            return work(ct);
        }
    }

    private sealed class RecordingStudentRepository : IStudentRepository
    {
        public bool FoundInCycle { get; set; } = true;

        public bool ForeignCycle { get; set; }

        public List<StudentMovement> Movements { get; } = [];

        public List<StudentMovement> ExistingMovements { get; } = [];

        public List<(long Id, string Cycle, string Section)> SectionUpdates { get; } = [];

        public List<(long Id, string Cycle, StudentStatus Status)> StatusUpdates { get; } = [];

        public List<(string Year, string Cycle)> YearDeletes { get; } = [];

        public Task<Student?> GetByCodeAsync(
            string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(FoundInCycle && code == "M1"
                ? new Student
                {
                    Id = 5,
                    Code = "M1",
                    FullName = "Student One",
                    SchoolYear = schoolYear,
                    CycleCode = cycleCode,
                    Section = "S1",
                    Status = StudentStatus.Active,
                }
                : null);

        public Task<bool> ExistsInAnyCycleAsync(
            string studentCode, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(ForeignCycle);

        public Task<IReadOnlyList<StudentMovement>> ListMovementsByStudentAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            // Deliberately unfiltered by year/cycle: the domain chronology owns the
            // scope filter, exactly as it would for an in-memory history list.
            Task.FromResult<IReadOnlyList<StudentMovement>>(
                ExistingMovements.Concat(Movements).Where(m => m.StudentId == studentId).ToList());

        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default)
        {
            // Simulate the store assigning the next movement Id (always above every
            // existing Id), which the same-day chronology tie-breaker relies on.
            movement.Id = ExistingMovements.Concat(Movements).Select(m => m.Id).DefaultIfEmpty(0).Max() + 1;
            Movements.Add(movement);
            return Task.CompletedTask;
        }

        public Task<int> UpdateSectionAsync(
            long id, string cycleCode, string section, CancellationToken ct = default)
        {
            SectionUpdates.Add((id, cycleCode, section));
            return Task.FromResult(1);
        }

        public Task<int> UpdateStatusAsync(
            long id, string cycleCode, StudentStatus status, CancellationToken ct = default)
        {
            StatusUpdates.Add((id, cycleCode, status));
            return Task.FromResult(1);
        }

        public Task<int> SoftDeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            YearDeletes.Add((schoolYear, cycleCode));
            return Task.FromResult(1);
        }

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
            string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(FoundInCycle && id == 5
                ? new Student
                {
                    Id = 5,
                    Code = "M1",
                    FullName = "Student One",
                    SchoolYear = "2025/2026",
                    CycleCode = cycleCode,
                    Section = "S1",
                    Status = StudentStatus.Active,
                }
                : null);
        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(
            IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(
            string schoolYear, string cycleCode, string status, string section, string searchTerm,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(
            IReadOnlyList<(long StudentId, string Status)> items, string cycleCode,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SetDocumentStatusAsync(
            string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(
            IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> CountTotalAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
