using System;
using System.Collections.Generic;
using System.Linq;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Absences;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

/// <summary>
/// Pass-3 executable specs for preserved Electron quirks: the analytics band
/// ladder (<c>max = previous min - 0.01</c>, <c>js/pages/analytics.js:45</c> with
/// display labels subtracting another 0.01 at <c>analytics.js:370</c>) and the
/// half-open absence-ratio buckets (<c>js/pages/absence-analytics.js:1075-1084</c>,
/// attendance guard at <c>:487</c>, zero-absence guard at <c>:627-628</c>),
/// plus the data contracts bound by the absence-analytics UI
/// (<c>src/Pencil2.App/Absences/AbsenceAnalyticsViewModel.cs</c> +
/// <c>src/Pencil2.App/Absences/Views/AbsenceAnalyticsView.xaml</c>).
/// </summary>
public sealed class QuirkVerificationTests
{
    private static readonly double[] SingleRatio = { 12.5 };
    private static readonly double[] SampleRatios = { 1.0, 2.0, 30.0 };

    [Fact]
    public void LadderMaxEqualsPreviousMinMinusPointZeroOne()
    {
        IReadOnlyList<AnalyticsBand> bands = AbsenceAnalytics.BuildLadder(GradeRungs(), Array.Empty<double>());

        Assert.Equal(5, bands.Count);
        Assert.Equal(20.0, bands[0].Max);
        Assert.Equal(15.99, bands[1].Max, 2);
        Assert.Equal(13.99, bands[2].Max, 2);
        Assert.Equal(11.99, bands[3].Max, 2);
        Assert.Equal(9.99, bands[4].Max, 2);
    }

    [Fact]
    public void LadderSortsUnorderedRungsDescending()
    {
        List<(string Key, double Min, string Label)> rungs = GradeRungs();
        rungs.Reverse();

        IReadOnlyList<AnalyticsBand> bands = AbsenceAnalytics.BuildLadder(rungs, Array.Empty<double>());

        Assert.Equal("excellent", bands[0].Key);
        Assert.Equal("veryGood", bands[1].Key);
        Assert.Equal("good", bands[2].Key);
        Assert.Equal("acceptable", bands[3].Key);
        Assert.Equal("weak", bands[4].Key);
    }

    [Fact]
    public void TopBandKeepsScaleMax()
    {
        IReadOnlyList<AnalyticsBand> bands = AbsenceAnalytics.BuildLadder(GradeRungs(), Array.Empty<double>());

        Assert.Equal(20.0, bands[0].Max);
    }

    [Fact]
    public void DisplayLabelSubtractsAnotherPointZeroOne()
    {
        IReadOnlyList<AnalyticsBand> bands = AbsenceAnalytics.BuildLadder(GradeRungs(), Array.Empty<double>());

        Assert.Equal("20", AbsenceAnalytics.DisplayMaxLabel(bands[0]));
        Assert.Equal("15.98", AbsenceAnalytics.DisplayMaxLabel(bands[1]));
        Assert.Equal("9.98", AbsenceAnalytics.DisplayMaxLabel(bands[4]));
    }

    [Fact]
    public void QuirkGapValuesFallInNoBand()
    {
        double[] values = new double[] { 16.0, 15.9, 15.995, 14.0, 9.995, 0.0 };

        IReadOnlyList<AnalyticsBand> bands = AbsenceAnalytics.BuildLadder(GradeRungs(), values);

        Assert.Equal(1, bands[0].Count);
        Assert.Equal(2, bands[1].Count);
        Assert.Equal(0, bands[2].Count);
        Assert.Equal(0, bands[3].Count);
        Assert.Equal(1, bands[4].Count);
        int counted = bands.Sum(b => b.Count);
        Assert.Equal(4, counted);
        Assert.Equal(16.67, bands[0].Ratio, 2);
    }

    [Fact]
    public void EmptyRungsReturnEmptyLadder()
    {
        List<(string Key, double Min, string Label)> rungs = new();

        IReadOnlyList<AnalyticsBand> bands = AbsenceAnalytics.BuildLadder(rungs, SingleRatio);

        Assert.Empty(bands);
    }

    [Fact]
    public void DefaultBucketsMatchOriginalBins()
    {
        IReadOnlyList<AnalyticsBand> buckets = AbsenceAnalytics.BucketRatios(Array.Empty<double>());

        Assert.Equal(6, buckets.Count);
        string[] labels = new string[] { "0-5%", "5-10%", "10-15%", "15-25%", "25-50%", "50%+" };
        double[] mins = new double[] { 0.0, 5.0, 10.0, 15.0, 25.0, 50.0 };
        double[] maxes = new double[] { 5.0, 10.0, 15.0, 25.0, 50.0, double.PositiveInfinity };
        for (int i = 0; i < labels.Length; i++)
        {
            Assert.Equal(labels[i], buckets[i].Label);
            Assert.Equal(mins[i], buckets[i].Min);
            Assert.Equal(maxes[i], buckets[i].Max);
        }
    }

    [Fact]
    public void RatiosAreHalfOpenAtBoundaries()
    {
        double[] ratios = new double[] { 0.0, 4.999, 5.0, 9.999, 10.0, 14.999, 15.0, 24.999, 25.0, 49.999, 50.0, 100.0, 250.0 };

        IReadOnlyList<AnalyticsBand> buckets = AbsenceAnalytics.BucketRatios(ratios);

        Assert.Equal(2, buckets[0].Count);
        Assert.Equal(2, buckets[1].Count);
        Assert.Equal(2, buckets[2].Count);
        Assert.Equal(2, buckets[3].Count);
        Assert.Equal(2, buckets[4].Count);
        Assert.Equal(3, buckets[5].Count);
    }

    [Fact]
    public void BucketRatiosSumToOneHundredAndHandleEmpty()
    {
        IReadOnlyList<AnalyticsBand> buckets = AbsenceAnalytics.BucketRatios(SampleRatios);

        double total = buckets.Sum(b => b.Ratio);
        Assert.Equal(100.0, total, 6);

        IReadOnlyList<AnalyticsBand> empty = AbsenceAnalytics.BucketRatios(Array.Empty<double>());
        Assert.Equal(6, empty.Count);
        foreach (AnalyticsBand band in empty)
        {
            Assert.Equal(0, band.Count);
            Assert.Equal(0.0, band.Ratio);
        }
    }

    [Fact]
    public void AttendanceRateGuardsDivideByZero()
    {
        Assert.Equal(100.0, AbsenceAnalytics.AttendanceRate(0.0, 40.0));
        Assert.Equal(75.0, AbsenceAnalytics.AttendanceRate(10.0, 40.0));
        Assert.Equal(0.0, AbsenceAnalytics.AttendanceRate(5.0, 0.0));
    }

    [Fact]
    public void ZeroAbsenceCountClampsAtZero()
    {
        Assert.Equal(70, AbsenceAnalytics.ZeroAbsenceCount(100, 30));
        Assert.Equal(0, AbsenceAnalytics.ZeroAbsenceCount(100, 120));
        Assert.Equal(0, AbsenceAnalytics.ZeroAbsenceCount(0, 0));
    }

    [Fact]
    public async Task AnalyticsViewPipelineBucketsStudentShares()
    {
        AbsenceStatsDto stats = new(100.0, new List<SectionAbsenceDto>(), new List<MonthAbsenceDto>(), new List<TopAbsenteeDto>());
        List<StudentAbsenceSummaryDto> summaries = new()
        {
            new StudentAbsenceSummaryDto(1, "S001", "Test Student One", "One", "1APIC-A", 60.0, 10.0, 50.0),
            new StudentAbsenceSummaryDto(2, "S002", "Test Student Two", "Two", "1APIC-A", 30.0, 5.0, 25.0),
            new StudentAbsenceSummaryDto(3, "S003", "Test Student Three", "Three", "1APIC-B", 10.0, 10.0, 0.0),
        };
        AbsenceService service = CreateService(new FakeAbsenceRepository(stats, summaries));

        AbsenceStatsDto actual = await service.GetStatsAsync("2024-2025");
        IReadOnlyList<StudentAbsenceSummaryDto> rows = await service.GetSummaryByStudentAsync("2024-2025");
        Assert.Equal(100.0, actual.TotalHours);
        Assert.Equal(3, rows.Count);

        double total = actual.TotalHours;
        List<double> shares = rows.Select(s => total > 0 ? s.TotalHours / total * 100.0 : 0).ToList();
        IReadOnlyList<AnalyticsBand> buckets = AbsenceAnalytics.BucketRatios(shares);

        Assert.Equal(0, buckets[0].Count);
        Assert.Equal(0, buckets[1].Count);
        Assert.Equal(1, buckets[2].Count);
        Assert.Equal(0, buckets[3].Count);
        Assert.Equal(1, buckets[4].Count);
        Assert.Equal(1, buckets[5].Count);
    }

    [Fact]
    public async Task AnalyticsViewEmptyStateYieldsZeroBuckets()
    {
        AbsenceStatsDto stats = new(0.0, new List<SectionAbsenceDto>(), new List<MonthAbsenceDto>(), new List<TopAbsenteeDto>());
        AbsenceService service = CreateService(
            new FakeAbsenceRepository(stats, new List<StudentAbsenceSummaryDto>()));

        AbsenceStatsDto actual = await service.GetStatsAsync("2024-2025");
        IReadOnlyList<StudentAbsenceSummaryDto> rows = await service.GetSummaryByStudentAsync("2024-2025");

        double total = actual.TotalHours;
        List<double> shares = rows.Select(s => total > 0 ? s.TotalHours / total * 100.0 : 0).ToList();
        IReadOnlyList<AnalyticsBand> buckets = AbsenceAnalytics.BucketRatios(shares);

        Assert.Equal(6, buckets.Count);
        foreach (AnalyticsBand band in buckets)
        {
            Assert.Equal(0, band.Count);
            Assert.Equal(0.0, band.Ratio);
        }
    }

    [Fact]
    public async Task AnalyticsStatsShapeFlowsToView()
    {
        List<SectionAbsenceDto> bySection = new() { new SectionAbsenceDto("1APIC-A", 42.0, 3) };
        List<MonthAbsenceDto> byMonth = new() { new MonthAbsenceDto("2024-10", 42.0) };
        List<TopAbsenteeDto> top = new() { new TopAbsenteeDto(7, "S007", "Test Student Seven", "2AP-A", 12.5) };
        AbsenceService service = CreateService(
            new FakeAbsenceRepository(new AbsenceStatsDto(42.0, bySection, byMonth, top), new List<StudentAbsenceSummaryDto>()));

        AbsenceStatsDto actual = await service.GetStatsAsync("2024-2025");

        Assert.Equal(42.0, actual.TotalHours);
        Assert.Equal("1APIC-A", actual.BySection[0].Section);
        Assert.Equal(42.0, actual.ByMonth[0].TotalHours);
        Assert.Equal("S007", actual.TopAbsentees[0].StudentCode);
        Assert.Equal("Test Student Seven", actual.TopAbsentees[0].FullName);
        Assert.Equal("2AP-A", actual.TopAbsentees[0].Section);
        Assert.Equal(12.5, actual.TopAbsentees[0].TotalHours);
    }

    private static List<(string Key, double Min, string Label)> GradeRungs()
    {
        return new List<(string Key, double Min, string Label)>
        {
            ("excellent", 16, "Excellent"),
            ("veryGood", 14, "Very good"),
            ("good", 12, "Good"),
            ("acceptable", 10, "Acceptable"),
            ("weak", 0, "Weak"),
        };
    }

    private sealed class FakeAbsenceRepository : IAbsenceRepository
    {
        private readonly AbsenceStatsDto _stats;
        private readonly List<StudentAbsenceSummaryDto> _summaries;

        public FakeAbsenceRepository(AbsenceStatsDto stats, List<StudentAbsenceSummaryDto> summaries)
        {
            _stats = stats;
            _summaries = summaries;
        }

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>(Array.Empty<AbsenceDto>());

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>(Array.Empty<AbsenceDto>());

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>(Array.Empty<AbsenceDto>());

        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
            string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>(Array.Empty<AbsenceDto>());

        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<int> DeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<AbsenceStatsDto> GetStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(_stats);

        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StudentAbsenceSummaryDto>>(_summaries);

        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>
            DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>(
                new List<(string StudentCode, string Month, string AbsenceType)>());
    }

    private sealed class FakeStudentResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(null);

        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
            IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
            string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(
                new AbsenceStudentOwner?[keys.Count]);

        public Task<AbsenceStudentOwner?> FindByIdAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(null);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private static AbsenceService CreateService(IAbsenceRepository repo) =>
        new(repo, new FakeStudentResolver(), new StubUnitOfWork(),
            new StubActorProvider(new ActorContext(
                1, "C", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur })));
}
