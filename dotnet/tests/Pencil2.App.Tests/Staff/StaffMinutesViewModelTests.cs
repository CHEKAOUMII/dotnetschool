using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Staff;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Reporting;
using Xunit;
using AppSchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Tests.Staff;

public sealed class StaffMinutesViewModelTests
{
    private const string Year1 = "2025/2026";
    private const string Year2 = "2026/2027";
    private static readonly ActorContext Principal =
        new(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Principal });

    [Fact]
    public async Task LoadAndSaveLayoutsStorePerKindWithoutCrossContamination()
    {
        var harness = new Harness();
        using StaffMinutesViewModel vm = harness.CreateViewModel();
        await vm.ActivateAsync();

        // Save distinct layout for TeachingEntry
        vm.SelectedType = vm.MinutesTypes.Single(t => t.Kind == StaffMinutesKind.TeachingEntry);
        vm.ConfigureLayoutCommand.Execute(null);
        vm.BlankAddresses = true;
        await vm.SaveLayoutCommand.ExecuteAsync(null);

        // Switching to AdministrationEntry must NOT inherit TeachingEntry's layout
        vm.SelectedType = vm.MinutesTypes.Single(t => t.Kind == StaffMinutesKind.AdministrationEntry);
        vm.ConfigureLayoutCommand.Execute(null);
        Assert.False(vm.BlankAddresses);
        StaffMinutesColumnOption lastAdminColumn = vm.Columns[^1];
        lastAdminColumn.Included = !lastAdminColumn.Included;
        await vm.SaveLayoutCommand.ExecuteAsync(null);

        // Save distinct layout for TeachingExit without touching AdministrationExit
        vm.SelectedType = vm.MinutesTypes.Single(t => t.Kind == StaffMinutesKind.TeachingExit);
        vm.ConfigureLayoutCommand.Execute(null);
        vm.BlankAddresses = true;
        await vm.SaveLayoutCommand.ExecuteAsync(null);

        // Reload via fresh activation and confirm each of the 4 kinds retains its own layout
        using StaffMinutesViewModel reloaded = harness.CreateViewModel();
        await reloaded.ActivateAsync();

        reloaded.SelectedType = reloaded.MinutesTypes.Single(t => t.Kind == StaffMinutesKind.TeachingEntry);
        reloaded.ConfigureLayoutCommand.Execute(null);
        Assert.True(reloaded.BlankAddresses);
        reloaded.CancelLayoutCommand.Execute(null);

        reloaded.SelectedType = reloaded.MinutesTypes.Single(t => t.Kind == StaffMinutesKind.AdministrationEntry);
        reloaded.ConfigureLayoutCommand.Execute(null);
        Assert.False(reloaded.BlankAddresses);
        Assert.Equal(!lastAdminColumn.Included, !reloaded.Columns[^1].Included);
        reloaded.CancelLayoutCommand.Execute(null);

        reloaded.SelectedType = reloaded.MinutesTypes.Single(t => t.Kind == StaffMinutesKind.TeachingExit);
        reloaded.ConfigureLayoutCommand.Execute(null);
        Assert.True(reloaded.BlankAddresses);
        reloaded.CancelLayoutCommand.Execute(null);

        reloaded.SelectedType = reloaded.MinutesTypes.Single(t => t.Kind == StaffMinutesKind.AdministrationExit);
        reloaded.ConfigureLayoutCommand.Execute(null);
        Assert.False(reloaded.BlankAddresses);
    }

    [Fact]
    public async Task YearChangeInLoadAsyncClosesOpenLayoutEditor()
    {
        var harness = new Harness();
        using StaffMinutesViewModel vm = harness.CreateViewModel();
        await vm.ActivateAsync();

        vm.ConfigureLayoutCommand.Execute(null);
        Assert.True(vm.IsLayoutOpen);
        vm.BlankAddresses = true;
        Assert.True(vm.IsDirty);

        harness.Years.ActiveYear = Year2;
        await vm.ActivateAsync();

        Assert.Equal(Year2, vm.SchoolYear);
        Assert.False(vm.IsLayoutOpen);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task ActivateAsyncHandlesOperationCanceledException()
    {
        var harness = new Harness();
        using StaffMinutesViewModel vm = harness.CreateViewModel();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await vm.ActivateAsync(cts.Token);

        Assert.Empty(harness.Errors.Reported);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task DisposeUnsubscribesColumnChangedAndEditorPropertyChanged()
    {
        var harness = new Harness();
        StaffMinutesViewModel vm = harness.CreateViewModel();
        await vm.ActivateAsync();

        vm.ConfigureLayoutCommand.Execute(null);
        vm.CancelLayoutCommand.Execute(null);
        vm.SelectedType = vm.MinutesTypes.Single(t => t.Kind == StaffMinutesKind.Joining);
        await vm.AddEmployeeCommand.ExecuteAsync(null);
        Assert.True(vm.IsEditorOpen);
        Assert.False(vm.IsDirty);

        vm.Dispose();

        // After disposal, mutating column options or editor fields must not mark the disposed VM dirty.
        vm.Columns[1].Included = !vm.Columns[1].Included;
        vm.Editor.FullName = "Changed after dispose";

        Assert.False(vm.IsDirty);
    }

    private sealed class Harness
    {
        public FakeSchoolYearProvider Years { get; } = new() { ActiveYear = Year1 };
        public MemorySettingsStore Settings { get; } = new();
        public RecordingErrorSink Errors { get; } = new();

        public StaffMinutesViewModel CreateViewModel()
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2025, 10, 15, 8, 0, 0, TimeSpan.Zero));
            var actors = new FixedActorProvider(Principal);
            var guard = new AcademicWriteGuard(actors, new PermissiveCalendarSnapshot(), clock);
            var teachers = new FakeTeacherRepository();
            var unit = new InlineUnitOfWork();
            var staffService = new StaffMinutesService(teachers, Settings, guard, unit);
            var teacherService = new TeacherService(teachers, actors, clock, unit, guard);
            var messages = new FakeMessages();
            var editor = new TeacherEditorViewModel(teacherService, Errors, messages, Years, actors, clock);
            var output = new StaffDocumentOutput(
                new FakeDocumentOutput(), new FakeIdentityStore(), messages, clock, new OpenXmlStaffOfficeExporter());
            return new StaffMinutesViewModel(staffService, Years, output, guard, editor, messages, Errors, clock);
        }
    }

    private sealed class FakeSchoolYearProvider : AppSchoolYearProvider
    {
        public string? ActiveYear { get; set; }
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([Year1, Year2]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ActiveYear);
        }
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
        public event Action<string>? ActiveYearChanged;
    }

    private sealed class FixedActorProvider(ActorContext current) : IActorProvider
    {
        public ActorContext Current { get; } = current;
    }

    private sealed class PermissiveCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => false;
    }

    private sealed class InlineUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) => [];
        public Teacher? Find(int id, CancellationToken ct = default) => null;
        public int Add(Teacher teacher, CancellationToken ct = default) => 1;
        public void Update(Teacher teacher, CancellationToken ct = default) { }
        public void SoftDelete(int id, CancellationToken ct = default) { }
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class FakeCertificateRepository : IWorkCertificateRepository
    {
        public Task<IReadOnlyList<WorkCertificate>> ListAsync(string schoolYear, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WorkCertificate>>([]);
        public Task<int> NextNumberAsync(string schoolYear, CancellationToken ct) => Task.FromResult(1);
        public Task<WorkCertificate> IssueAsync(WorkCertificate certificate, CancellationToken ct) =>
            Task.FromResult(certificate);
        public Task RemoveAsync(string schoolYear, IReadOnlyList<int> ids, CancellationToken ct) =>
            Task.CompletedTask;
    }

    private sealed class MemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public Task<string?> GetAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(_values.TryGetValue(key, out string? value) ? value : null);
        public Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDocumentOutput : IDocumentOutputService
    {
        public Task<PreviewAdmission> TryOpenPreviewAsync(PdfPreviewRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(PreviewAdmission.Accepted);
        public Task CloseAsync() => Task.CompletedTask;
    }

    private sealed class FakeIdentityStore : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(SchoolIdentity.Defaults);
        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeMessages : IMessageService
    {
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotImplementedException();
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ConfirmResult(true, null, false));
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => Task.FromResult(-1);
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }
}
