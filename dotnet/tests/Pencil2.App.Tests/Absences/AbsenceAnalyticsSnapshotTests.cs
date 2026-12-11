using Pencil2.App.Absences;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;
using Xunit;

namespace Pencil2.App.Tests.Absences;

public sealed class AbsenceAnalyticsSnapshotTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";

    [Fact]
    public async Task RefreshUsesOneCombinedReadAndBucketsStudentSharesOfCycleHours()
    {
        AbsenceStatsDto stats = new(
            100,
            [],
            [],
            [new TopAbsenteeDto(6, "S6", "Six", "A", 50)]);
        var repo = new CombinedAnalyticsRepository(
            new AbsenceAnalyticsDto(stats, [0, 5, 10, 15, 25, 50]));
        AbsenceAnalyticsViewModel vm = new(CreateService(repo), new RecordingErrorSink())
        {
            SchoolYear = Year,
        };
        using var source = new CancellationTokenSource();

        await vm.RefreshAsync(source.Token);

        Assert.Equal(1, repo.CombinedCalls);
        Assert.Equal(Year, repo.SchoolYear);
        Assert.Equal(Cycle, repo.CycleCode);
        Assert.Equal(source.Token, repo.CancellationToken);
        Assert.Same(stats, vm.Stats);
        Assert.Collection(
            vm.RatioBuckets,
            bucket =>
            {
                Assert.Equal("0-5%", bucket.Label);
                Assert.Equal(1, bucket.Count);
                Assert.Equal(100.0 / 6.0, bucket.Ratio, 6);
            },
            bucket =>
            {
                Assert.Equal("5-10%", bucket.Label);
                Assert.Equal(1, bucket.Count);
            },
            bucket =>
            {
                Assert.Equal("10-15%", bucket.Label);
                Assert.Equal(1, bucket.Count);
            },
            bucket =>
            {
                Assert.Equal("15-25%", bucket.Label);
                Assert.Equal(1, bucket.Count);
            },
            bucket =>
            {
                Assert.Equal("25-50%", bucket.Label);
                Assert.Equal(1, bucket.Count);
            },
            bucket =>
            {
                Assert.Equal("50%+", bucket.Label);
                Assert.Equal(1, bucket.Count);
            });
    }

    [Fact]
    public async Task RefreshKeepsZeroHourStudentsInTheFirstBucketWhenCycleHoursAreZero()
    {
        var repo = new CombinedAnalyticsRepository(
            new AbsenceAnalyticsDto(
                new AbsenceStatsDto(
                    0, [], [], [new TopAbsenteeDto(1, "S1", "One", "A", 0)]),
                [0, 0]));
        AbsenceAnalyticsViewModel vm = new(CreateService(repo), new RecordingErrorSink())
        {
            SchoolYear = Year,
        };

        await vm.RefreshAsync();

        Assert.Equal(2, vm.RatioBuckets[0].Count);
        Assert.Equal(100.0, vm.RatioBuckets[0].Ratio);
        Assert.All(vm.RatioBuckets.Skip(1), bucket => Assert.Equal(0, bucket.Count));
    }

    private static AbsenceService CreateService(IAbsenceRepository repo) =>
        new(
            repo,
            new StubAbsenceStudentResolver(),
            new StubUnitOfWork(),
            new StubActorProvider(),
            timeProvider: TimeProvider.System);

    private sealed class StubActorProvider : IActorProvider
    {
        public ActorContext Current { get; } = new(
            1, Cycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Principal });
    }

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

    private sealed class CombinedAnalyticsRepository(AbsenceAnalyticsDto analytics)
        : IAbsenceRepository
    {
        public int CombinedCalls { get; private set; }
        public string? SchoolYear { get; private set; }
        public string? CycleCode { get; private set; }
        public CancellationToken CancellationToken { get; private set; }

        public Task<AbsenceAnalyticsDto> GetAnalyticsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            CombinedCalls++;
            SchoolYear = schoolYear;
            CycleCode = cycleCode;
            CancellationToken = ct;
            return Task.FromResult(analytics);
        }

        public Task<AbsenceStatsDto> GetStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("The analytics view must use the combined read.");

        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("The analytics view must use the combined read.");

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
