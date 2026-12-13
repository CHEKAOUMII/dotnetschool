using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Absences;

/// <summary>
/// Verifies that <see cref="CorrespondenceService"/> enforces the closed-year rule (D-SA11, Task 8)
/// via <see cref="IAcademicWriteGuard"/> on writes while preserving reads on closed years.
/// </summary>
public sealed class CorrespondenceServiceClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = CycleCodes.Collegial;

    private static readonly ActorContext Principal =
        new(10, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private static readonly ActorContext Specialiste =
        new(11, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Specialiste });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class StubResolver : IAbsenceStudentResolver
    {
        public AbsenceStudentOwner Owner { get; set; } =
            new(10, "ST-10", ActorCycle, ForeignCycle: false);

        public Task<AbsenceStudentOwner?> ResolveAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(Owner);

        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
            IReadOnlyList<(string StudentCode, string SchoolYear)> keys, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(keys.Select(_ => (AbsenceStudentOwner?)Owner).ToList());

        public Task<AbsenceStudentOwner?> FindByIdAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(Owner);
    }

    private sealed class FakeCorrespondenceRepository : ICorrespondenceRepository
    {
        public List<CorrespondenceLetter> Inserted { get; } = [];
        public List<(long Id, string Year, string Cycle)> MarkedPrinted { get; } = [];
        public List<(string Year, string Cycle)> ListByYearCalls { get; } = [];
        public List<(long StudentId, string Cycle)> ListByStudentCalls { get; } = [];

        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListByYearCalls.Add((schoolYear, cycleCode));
            return Task.FromResult<IReadOnlyList<CorrespondenceLetterDto>>([
                new CorrespondenceLetterDto(1, 10, "ST-10", "Student Name", "1APIC-1", "convocation", new DateOnly(2025, 10, 1), 5, schoolYear, cycleCode, false),
            ]);
        }

        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByStudentAsync(
            long studentId, string cycleCode, CancellationToken ct = default)
        {
            ListByStudentCalls.Add((studentId, cycleCode));
            return Task.FromResult<IReadOnlyList<CorrespondenceLetterDto>>([
                new CorrespondenceLetterDto(1, studentId, "ST-10", "Student Name", "1APIC-1", "convocation", new DateOnly(2025, 10, 1), 5, ClosedYear, cycleCode, false),
            ]);
        }

        public Task<IReadOnlyList<CorrespondenceRecordYear>> ListRecordYearsByIdsAsync(
            IReadOnlyCollection<long> letterIds, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CorrespondenceRecordYear>>([]);

        public Task<long> InsertAsync(
            CorrespondenceLetter letter, CancellationToken ct = default)
        {
            Inserted.Add(letter);
            return Task.FromResult(101L);
        }

        public Task MarkPrintedAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            MarkedPrinted.Add((id, schoolYear, cycleCode));
            return Task.CompletedTask;
        }
    }

    private static (CorrespondenceService Service, FakeCorrespondenceRepository Repo) CreateService(
        ActorContext? actorContext = null)
    {
        var repo = new FakeCorrespondenceRepository();
        var resolver = new StubResolver();
        var actor = new StubActorProvider(actorContext ?? Principal);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new CorrespondenceService(repo, resolver, new StubUnitOfWork(), actor, guard);
        return (service, repo);
    }

    [Fact]
    public async Task SaveAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        var closedLetter = new CorrespondenceLetter
        {
            StudentCode = "ST-10",
            LetterType = "convocation",
            LetterDate = new DateOnly(2025, 10, 1),
            TotalHours = 5,
            SchoolYear = ClosedYear,
        };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveAsync(closedLetter));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Inserted);

        var activeLetter = new CorrespondenceLetter
        {
            StudentCode = "ST-10",
            LetterType = "convocation",
            LetterDate = new DateOnly(2026, 10, 1),
            TotalHours = 5,
            SchoolYear = ActiveYear,
        };

        long id = await service.SaveAsync(activeLetter);
        Assert.True(id > 0);
        Assert.Single(repo.Inserted);
    }

    [Fact]
    public async Task MarkPrintedAsyncRefusesClosedYear()
    {
        var (service, repo) = CreateService();

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.MarkPrintedAsync(1, ClosedYear));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.MarkedPrinted);
    }

    [Fact]
    public async Task ListByYearAsyncAllowsReadingClosedYear()
    {
        var (service, repo) = CreateService();

        IReadOnlyList<CorrespondenceLetterDto> results = await service.ListByYearAsync(ClosedYear);

        Assert.Single(results);
        Assert.Equal(ClosedYear, results[0].SchoolYear);
        Assert.Equal((ClosedYear, ActorCycle), Assert.Single(repo.ListByYearCalls));
    }

    [Fact]
    public async Task ListByStudentAsyncAllowsReadingClosedYearData()
    {
        var (service, repo) = CreateService();

        IReadOnlyList<CorrespondenceLetterDto> results = await service.ListByStudentAsync(10);

        Assert.Single(results);
        Assert.Equal(10, results[0].StudentId);
        Assert.Equal((10L, ActorCycle), Assert.Single(repo.ListByStudentCalls));
    }

    [Fact]
    public async Task SaveBatchAsyncReusesAnExistingLetterAndInsertsOnlyNewDates()
    {
        var (service, repo) = CreateService();
        var existingDate = new DateOnly(2025, 10, 1);
        var newDate = new DateOnly(2025, 10, 8);
        CorrespondenceLetter existing = new()
        {
            StudentCode = "ST-10",
            LetterType = "convocation",
            LetterDate = existingDate,
            TotalHours = 5,
            SchoolYear = ActiveYear,
        };
        CorrespondenceLetter @new = new()
        {
            StudentCode = "ST-10",
            LetterType = "convocation",
            LetterDate = newDate,
            TotalHours = 5,
            SchoolYear = ActiveYear,
        };

        IReadOnlyList<long> ids = await service.SaveBatchAsync([existing, @new]);

        Assert.Equal([1L, 101L], ids);
        CorrespondenceLetter inserted = Assert.Single(repo.Inserted);
        Assert.Equal(newDate, inserted.LetterDate);
        Assert.Equal(ActorCycle, inserted.CycleCode);
        Assert.False(inserted.Printed);
    }

    [Fact]
    public async Task SpecialisteCanCreateBatchAndMarkParentLetters()
    {
        // ADR 0004: Spécialiste holds AbsenceLettersWrite, not CorrespondenceWrite.
        var (service, repo) = CreateService(Specialiste);

        var letter = new CorrespondenceLetter
        {
            StudentCode = "ST-10",
            LetterType = "convocation",
            LetterDate = new DateOnly(2026, 10, 2),
            TotalHours = 3,
            SchoolYear = ActiveYear,
        };

        long id = await service.SaveAsync(letter);
        Assert.True(id > 0);
        Assert.Single(repo.Inserted);

        await service.MarkPrintedAsync(101, ActiveYear);
        Assert.Contains(repo.MarkedPrinted, call => call.Id == 101 && call.Year == ActiveYear);
    }

    [Fact]
    public async Task RetiredRoleCannotWriteParentLetters()
    {
        var retired = new ActorContext(
            12, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { "teacher" });
        var (service, repo) = CreateService(retired);

        var letter = new CorrespondenceLetter
        {
            StudentCode = "ST-10",
            LetterType = "convocation",
            LetterDate = new DateOnly(2026, 10, 2),
            TotalHours = 3,
            SchoolYear = ActiveYear,
        };

        await Assert.ThrowsAsync<AuthorizationException>(() => service.SaveAsync(letter));
        Assert.Empty(repo.Inserted);
    }
}
