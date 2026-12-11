using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.StudentProfile;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

public sealed class StudentProfileRemoteOverviewTests
{
    private const string Year = "2025/2026";
    private const string Code = "STU-READ-1";

    [Fact]
    public async Task RemoteOverviewSkipsLocalProfileQueryAndSensitiveTabs()
    {
        var tabs = new CountingProfileRepository();
        var local = new ExplodingProfileQuery();
        var remote = new FakeProfileRemote(Overview());
        var actor = TestActorProvider.Admin();
        using var session = new PilotSessionState(new ServerPilotOptions(Enabled: true), new SessionContext());
        using var gateway = new PilotStudentProfileFullGateway(session);
        var vm = new StudentProfileViewModel(
            new ProfileTabService(tabs, actor),
            actor,
            new RecordingErrorSink(),
            local,
            remoteProfile: remote,
            pilotProfile: new PilotProfileRepository(gateway));

        Assert.False(vm.CanWriteProfile);
        await vm.LoadFromRosterAsync(Code, "تلميذ القراءة", Year, false, _ => Task.CompletedTask, default);

        Assert.Equal(0, local.Calls);
        Assert.Equal(0, tabs.ListCalls);
        Assert.Equal("تلميذ القراءة", vm.Profile?.Student?.FullName);
        Assert.Equal("1AC-1", vm.Profile?.Student?.Section);
        Assert.Null(vm.Profile?.Student?.FamilyName);
        Assert.False(vm.Profile?.GradesAvailable);
        Assert.False(vm.Profile?.AbsencesAvailable);
        Assert.Equal(2, vm.Profile?.History.Count);
        Assert.Null(vm.Risk);
        Assert.False(vm.CanWriteProfile);
        Assert.False(vm.CanCorrectHistoricalTab);
    }

    [Fact]
    public async Task RemoteFailureDoesNotReadLocalProfileStores()
    {
        var tabs = new CountingProfileRepository();
        var local = new ExplodingProfileQuery();
        var remote = new FakeProfileRemote(Overview()) { Error = new InvalidOperationException("server unavailable") };
        var actor = TestActorProvider.Admin();
        var vm = new StudentProfileViewModel(
            new ProfileTabService(tabs, actor),
            actor,
            new RecordingErrorSink(),
            local,
            remoteProfile: remote)
        {
            StudentCode = Code,
            SchoolYear = Year,
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => vm.LoadAsync());

        Assert.Equal(0, local.Calls);
        Assert.Equal(0, tabs.ListCalls);
        Assert.Null(vm.Profile?.Student);
    }

    [Fact]
    public async Task InactiveRemoteSourceKeepsTheLocalProfileQuery()
    {
        var tabs = new CountingProfileRepository();
        var local = new ExplodingProfileQuery();
        var remote = new FakeProfileRemote(Overview()) { Remote = false };
        var actor = TestActorProvider.Admin();
        var vm = new StudentProfileViewModel(
            new ProfileTabService(tabs, actor),
            actor,
            new RecordingErrorSink(),
            local,
            remoteProfile: remote)
        {
            StudentCode = Code,
            SchoolYear = Year,
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => vm.LoadAsync());

        Assert.Equal(1, local.Calls);
        Assert.Equal(0, remote.Calls);
    }

    private static StudentProfileOverviewResponse Overview() =>
        new(
            CycleCodes.Collegial,
            Year,
            Code,
            Found: true,
            IdentityAvailable: true,
            new StudentProfileHeaderDto(7, Code, "تلميذ القراءة", "1AC-1", "1AC", "active", "ذكر", "2012-01-01", "فاس", "new"),
            [
                new StudentProfileEnrollmentDto(Year, "1AC-1", "1AC", "active"),
                new StudentProfileEnrollmentDto("2024/2025", "1AC-0", "1AC", "active"),
            ]);

    private sealed class ExplodingProfileQuery : IStudentProfileQuery
    {
        public int Calls { get; private set; }

        public Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("local profile");
        }
    }

    private sealed class CountingProfileRepository : IProfileRepository
    {
        public int ListCalls { get; private set; }

        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<ProfileTabRow>>([]);
        }

        public Task<SaveTabOutcome> SaveTabAsync(
            string studentCode, string schoolYear, string cycleCode, string tabKey, string sanitizedDataJson,
            string? updatedBy, DateTime? expectedUpdatedAt = null, CancellationToken ct = default) =>
            throw new InvalidOperationException("local profile write");

        public Task SaveRiskSnapshotAsync(
            string studentCode, string schoolYear, string cycleCode, long? riskScore, string? riskLevel,
            string? updatedBy, CancellationToken ct = default) =>
            throw new InvalidOperationException("local risk write");
    }

    private sealed class FakeProfileRemote(StudentProfileOverviewResponse response) : IStudentProfileRemoteSource
    {
        public bool Remote { get; init; } = true;
        public Exception? Error { get; init; }
        public int Calls { get; private set; }
        public bool IsRemote => Remote;

        public Task<StudentProfileOverviewResponse> GetOverviewAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Calls++;
            if (Error is not null)
            {
                throw Error;
            }

            return Task.FromResult(response);
        }
    }
}
