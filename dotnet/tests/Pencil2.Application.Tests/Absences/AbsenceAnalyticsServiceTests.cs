using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Absences;
using Xunit;

namespace Pencil2.Application.Tests.Absences;

public sealed class AbsenceAnalyticsServiceTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";

    [Fact]
    public async Task GetAnalyticsAsyncUsesDataSchoolYearSessionCycleAndCancellation()
    {
        var expected = new AbsenceAnalyticsDto(
            new AbsenceStatsDto(12, [], [], []),
            [12]);
        var repo = new RecordingAbsenceRepository { Analytics = expected };
        AbsenceService service = CreateService(repo, Cycle);
        using var source = new CancellationTokenSource();

        AbsenceAnalyticsDto actual = await service.GetAnalyticsAsync(Year, source.Token);

        Assert.Same(expected, actual);
        Assert.Equal(Year, repo.AnalyticsYear);
        Assert.Equal(Cycle, repo.AnalyticsCycle);
        Assert.Equal(source.Token, repo.AnalyticsCancellationToken);
        Assert.Equal(1, repo.AnalyticsCalls);
        Assert.Equal(0, repo.IndividualCalls);
    }

    [Fact]
    public async Task IndividualAnalyticsMethodsRemainAvailable()
    {
        AbsenceStatsDto stats = new(8, [], [], []);
        IReadOnlyList<StudentAbsenceSummaryDto> summaries =
            [new StudentAbsenceSummaryDto(1, "S1", null, null, "A", 8, 3, 5)];
        var repo = new RecordingAbsenceRepository
        {
            Stats = stats,
            Summaries = summaries,
        };
        AbsenceService service = CreateService(repo, Cycle);

        Assert.Same(stats, await service.GetStatsAsync(Year));
        Assert.Same(summaries, await service.GetSummaryByStudentAsync(Year));
        Assert.Equal(2, repo.IndividualCalls);
        Assert.Equal(0, repo.AnalyticsCalls);
    }

    [Fact]
    public async Task GetAnalyticsAsyncRequiresTheSessionEducationCycle()
    {
        var repo = new RecordingAbsenceRepository();
        AbsenceService service = CreateService(repo, string.Empty);

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.GetAnalyticsAsync(Year));

        Assert.Equal(AuthorizationErrorCodes.CycleRequired, error.Code);
        Assert.Equal(0, repo.AnalyticsCalls);
    }

    private static AbsenceService CreateService(IAbsenceRepository repo, string cycle) =>
        new(
            repo,
            new StubAbsenceStudentResolver(),
            new StubUnitOfWork(),
            new StubActorProvider(new ActorContext(
                1, cycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur })),
            timeProvider: TimeProvider.System);

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            work(ct);
    }

    private sealed class StubAbsenceStudentResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(null);

        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
            IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
            string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(new AbsenceStudentOwner?[keys.Count]);

        public Task<AbsenceStudentOwner?> FindByIdAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(null);
    }

    private sealed class RecordingAbsenceRepository : IAbsenceRepository
    {
        public AbsenceAnalyticsDto Analytics { get; set; } =
            new(new AbsenceStatsDto(0, [], [], []), []);
        public AbsenceStatsDto Stats { get; set; } = new(0, [], [], []);
        public IReadOnlyList<StudentAbsenceSummaryDto> Summaries { get; set; } = [];
        public int AnalyticsCalls { get; private set; }
        public int IndividualCalls { get; private set; }
        public string? AnalyticsYear { get; private set; }
        public string? AnalyticsCycle { get; private set; }
        public CancellationToken AnalyticsCancellationToken { get; private set; }

        public Task<AbsenceAnalyticsDto> GetAnalyticsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            AnalyticsCalls++;
            AnalyticsYear = schoolYear;
            AnalyticsCycle = cycleCode;
            AnalyticsCancellationToken = ct;
            return Task.FromResult(Analytics);
        }

        public Task<AbsenceStatsDto> GetStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            IndividualCalls++;
            return Task.FromResult(Stats);
        }

        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            IndividualCalls++;
            return Task.FromResult(Summaries);
        }

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
            string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> DeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>
            DistinctKeysByYearAsync(
                string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
