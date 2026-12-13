using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Absences;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Absences;

public sealed class DailyAbsencesViewModelClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = "C";

    private static readonly ActorContext Principal =
        new(10, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeErrorSink : ICommandErrorSink
    {
        public void Report(Exception exception)
        {
        }

        public UserError Describe(Exception exception) =>
            new(ErrorKind.Unexpected, exception.Message, MessageSeverity.Error, null, string.Empty);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class StubResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new AbsenceStudentOwner(1, studentCode, cycleCode, ForeignCycle: false));
        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(IReadOnlyList<(string StudentCode, string SchoolYear)> keys, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>([]);
        public Task<AbsenceStudentOwner?> FindByIdAsync(long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(null);
    }

    private sealed class StubAbsenceRepository : IAbsenceRepository
    {
        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDay>>([]);
        public Task<IReadOnlyList<ClassSessionStatus>> GetSessionStatusesAsync(string schoolYear, string cycleCode, string section, DateOnly sessionDate, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ClassSessionStatus>>([]);
    }

    private sealed class StubStudentRepository : IStudentRepository
    {
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(className == "1A"
                ? [new Student { Code = "ST-1", FullName = "Karim", Section = "1A" }]
                : []);
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class StubActor : IActorProvider
    {
        public ActorContext Current => Principal;
    }

    private sealed class RecordingNavigation : INavigationService
    {
        public string? CurrentPageId => "absence-daily";
        public object? CurrentViewModel => null;
        public IReadOnlyCollection<string> RegisteredPageIds => ["absence-daily", "settings-imports"];
        public string? LastPageId { get; private set; }
        public object? LastParameter { get; private set; }
        public event EventHandler<string>? Navigated;

        public void RegisterFactory(string pageId, Func<object> viewModelFactory) { }
        public Task<bool> CanLeaveAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
        {
            LastPageId = pageId;
            LastParameter = null;
            Navigated?.Invoke(this, pageId);
            return Task.FromResult(true);
        }
        public Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default)
        {
            LastPageId = pageId;
            LastParameter = parameter;
            Navigated?.Invoke(this, pageId);
            return Task.FromResult(true);
        }
    }

    [Fact]
    public void ClosedYearMarksDailyAbsencesReadOnlyAndDisablesSave()
    {
        var repo = new StubAbsenceRepository();
        var resolver = new StubResolver();
        var uow = new StubUnitOfWork();
        var actor = new StubActor();
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new AbsenceService(repo, resolver, uow, actor, null, null, guard);
        var students = new StubStudentRepository();

        var vm = new DailyAbsencesViewModel(
            service,
            new FakeErrorSink(),
            students,
            null,
            null,
            ActorCycle,
            null,
            guard);

        vm.SchoolYear = ClosedYear;
        vm.SelectedSection = "1A";

        Assert.True(vm.IsReadOnly);
        Assert.Equal(AcademicWriteGuard.DefaultYearClosedReason, vm.ReadOnlyReason);
        Assert.False(vm.CanSave);
    }

    [Fact]
    public async Task DailyAbsencesImportNavigatesToTypedCardLocallyAndIsDeniedInPilotWithoutBootstrap()
    {
        var service = new AbsenceService(
            new StubAbsenceRepository(), new StubResolver(), new StubUnitOfWork(), new StubActor(), null, null, null);
        var navigation = new RecordingNavigation();

        var local = new DailyAbsencesViewModel(
            service, new FakeErrorSink(), new StubStudentRepository(), navigation: navigation);
        Assert.True(local.OpenImportCommand.CanExecute(null));
        await ((IAsyncRelayCommand)local.OpenImportCommand).ExecuteAsync(null);
        Assert.Equal("settings-imports", navigation.LastPageId);
        Assert.Equal(ImportKind.Absences, navigation.LastParameter);

        // Pilot mode without a bootstrap (no Supported/Allowed/ImportWrite grant) fails closed.
        using var pilotSession = new PilotSessionState(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test/"),
            new SessionContext());
        var pilot = new DailyAbsencesViewModel(
            service, new FakeErrorSink(), new StubStudentRepository(),
            navigation: navigation, pilotSession: pilotSession);
        Assert.False(pilot.OpenImportCommand.CanExecute(null));
    }

    [Fact]
    public async Task ActiveYearAllowsSavingAfterTheSectionLoads()
    {
        var repo = new StubAbsenceRepository();
        var resolver = new StubResolver();
        var uow = new StubUnitOfWork();
        var actor = new StubActor();
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new AbsenceService(repo, resolver, uow, actor, null, null, guard);
        var students = new StubStudentRepository();

        var vm = new DailyAbsencesViewModel(
            service,
            new FakeErrorSink(),
            students,
            null,
            null,
            ActorCycle,
            null,
            guard);

        vm.SchoolYear = ActiveYear;
        vm.Date = new DateOnly(2026, 10, 26);
        Assert.False(vm.CanSave);
        vm.SelectedSection = "1A";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.False(vm.IsReadOnly);
        Assert.Null(vm.ReadOnlyReason);
        Assert.True(vm.CanSave);
    }
}
