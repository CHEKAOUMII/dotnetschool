using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Session;
using Pencil2.App.Dashboard;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Contracts;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Dashboard;

public sealed class StudentDashboardRemoteSliceTests
{
    private const string Year = "2025/2026";
    private const string Cycle = CycleCodes.Collegial;

    [Fact]
    public async Task RemoteSummaryDoesNotCallTheLocalQuery()
    {
        var local = new CountingDashboardQuery();
        var remote = new FakeDashboardRemote(Summary());
        DashboardViewModel vm = Create(local, remote);

        await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

        Assert.Equal(0, local.Calls);
        Assert.Equal(1, remote.Calls);
        Assert.Equal("4", vm.TotalText);
        Assert.Equal("2", vm.ActiveText);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task RemoteFailureDoesNotFallBackToTheLocalQuery()
    {
        var local = new CountingDashboardQuery();
        var remote = new FakeDashboardRemote(Summary()) { Error = new InvalidOperationException("server unavailable") };
        DashboardViewModel vm = Create(local, remote);

        await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

        Assert.Equal(0, local.Calls);
        Assert.Equal(1, remote.Calls);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Equal("—", vm.TotalText);
    }

    [Fact]
    public async Task LocalModeKeepsTheExistingQueryWhenRemoteIsInactive()
    {
        var local = new CountingDashboardQuery();
        var remote = new FakeDashboardRemote(Summary()) { Remote = false };
        DashboardViewModel vm = Create(local, remote);

        await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

        Assert.Equal(1, local.Calls);
        Assert.Equal(0, remote.Calls);
        Assert.Equal("1", vm.TotalText);
    }

    private static DashboardViewModel Create(CountingDashboardQuery local, FakeDashboardRemote remote) =>
        new(local, new FixedSchoolYearProvider(Year), new FixedCycleProvider(Cycle), new RecordingErrorSink(), remoteDashboard: remote);

    private static StudentDashboardSummaryResponse Summary() =>
        new(Cycle, Year, 4, 2, 2, 1, 2, 1, 1, 1, 1, 1, 0, [], [], [], []);

    private sealed class CountingDashboardQuery : IDashboardQuery
    {
        public int Calls { get; private set; }

        public Task<DashboardSnapshot> GetSnapshotAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new DashboardSnapshot(new JourneySummary(1, 1, 1, 1, 1), [], [], [], []));
        }
    }

    private sealed class FakeDashboardRemote(StudentDashboardSummaryResponse response) : IStudentDashboardRemoteSource
    {
        public bool Remote { get; init; } = true;
        public Exception? Error { get; init; }
        public int Calls { get; private set; }
        public bool IsRemote => Remote;

        public Task<StudentDashboardSummaryResponse> GetSummaryAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Calls++;
            if (Error is not null)
            {
                throw Error;
            }

            Assert.Equal(Year, schoolYear);
            Assert.Equal(Cycle, cycleCode);
            return Task.FromResult(response);
        }
    }

    private sealed class FixedSchoolYearProvider(string year) : ISchoolYearProvider
    {
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([year]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(year);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default) => Task.CompletedTask;
        public event Action<string>? ActiveYearChanged { add { } remove { } }
    }

    private sealed class FixedCycleProvider(string cycle) : ICycleProvider
    {
        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string, string, bool, string)>>([(cycle, cycle, true, "students.read")]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(cycle);
        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
    }
}
