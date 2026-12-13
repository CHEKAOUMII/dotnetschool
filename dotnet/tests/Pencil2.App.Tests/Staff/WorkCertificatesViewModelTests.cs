using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common.Documents;
using Pencil2.App.Services;
using Pencil2.App.Staff;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Reporting;
using Xunit;
using AppSchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Tests.Staff;

public sealed class WorkCertificatesViewModelTests
{
    private const string Year = "2026/2027";
    private static readonly ActorContext Principal =
        new(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    [Fact]
    public async Task RemoveAsyncWithEmptySelectionDoesNotPromptConfirmationOrCallRemove()
    {
        var harness = new Harness();
        using WorkCertificatesViewModel vm = harness.CreateViewModel();
        await vm.ActivateAsync();

        await vm.DeleteCommand.ExecuteAsync(null);
        await vm.DeleteAllCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.Messages.ConfirmCalls);
        Assert.Equal(0, harness.Certificates.RemoveCalls);
    }

    [Fact]
    public async Task NumberWithSurroundingSpacesParsesArabicIndicDigitsAndEnforcesMaxNumber()
    {
        var harness = new Harness();
        harness.Teachers.Items.Add(new Teacher
        {
            Id = 7,
            SchoolYear = Year,
            FullName = "أحمد العلوي",
            FunctionCode = "E001",
            Active = true,
        });
        using WorkCertificatesViewModel vm = harness.CreateViewModel();
        await vm.ActivateAsync();
        vm.SelectedEmployee = Assert.Single(vm.Employees);

        vm.Number = " ١٢ ";
        Assert.Null(vm.NumberError);
        Assert.True(vm.IssueCommand.CanExecute(null));

        vm.Number = " 1000000000 ";
        Assert.NotNull(vm.NumberError);
        Assert.False(vm.IssueCommand.CanExecute(null));
    }

    [Fact]
    public async Task ActivateAsyncHandlesOperationCanceledExceptionWithoutRecordingError()
    {
        var harness = new Harness();
        using WorkCertificatesViewModel vm = harness.CreateViewModel();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await vm.ActivateAsync(cts.Token);

        Assert.Empty(harness.Errors.Reported);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task RefreshPreservesEditedFrenchDetailsWhenSameEmployeeRemainsSelected()
    {
        var harness = new Harness();
        harness.Teachers.Items.Add(new Teacher
        {
            Id = 7,
            SchoolYear = Year,
            FullName = "سلمى أمين",
            FullNameFr = "Salma Amine",
            Cadre = "أستاذة",
            FunctionTitle = "التدريس",
            FunctionCode = "E001",
            Active = true,
        });
        using WorkCertificatesViewModel vm = harness.CreateViewModel();
        await vm.ActivateAsync();
        vm.SelectedEmployee = Assert.Single(vm.Employees);
        Assert.Equal(7, vm.SelectedEmployee?.Teacher.Id);

        vm.Language = WorkCertificateLanguage.French;
        vm.FrenchName = "SALMA CUSTOM";
        vm.FrenchCadre = "Professeur Custom";
        vm.FrenchFunction = "Enseignement Custom";

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(7, vm.SelectedEmployee?.Teacher.Id);
        Assert.Equal("SALMA CUSTOM", vm.FrenchName);
        Assert.Equal("Professeur Custom", vm.FrenchCadre);
        Assert.Equal("Enseignement Custom", vm.FrenchFunction);
    }

    private sealed class Harness
    {
        public FakeSchoolYearProvider Years { get; } = new() { ActiveYear = Year };
        public FakeTeacherRepository Teachers { get; } = new();
        public FakeCertificateRepository Certificates { get; } = new();
        public FakeMessages Messages { get; } = new();
        public RecordingErrorSink Errors { get; } = new();

        public WorkCertificatesViewModel CreateViewModel()
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero));
            var actors = new FixedActorProvider(Principal);
            var guard = new AcademicWriteGuard(actors, new PermissiveCalendarSnapshot(), clock);
            var staffService = new WorkCertificateService(
                Teachers, Certificates, guard, new InlineUnitOfWork());
            var output = new StaffDocumentOutput(
                new FakeDocumentOutput(), new FakeIdentityStore(), Messages, clock, new OpenXmlStaffOfficeExporter());
            return new WorkCertificatesViewModel(staffService, Years, output, Messages, Errors, clock);
        }
    }

    private sealed class FakeSchoolYearProvider : AppSchoolYearProvider
    {
        public string? ActiveYear { get; set; }
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([Year]);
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
        public List<Teacher> Items { get; } = [];
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            Items.Where(t => t.SchoolYear == schoolYear).ToArray();
        public Teacher? Find(int id, CancellationToken ct = default) => Items.FirstOrDefault(t => t.Id == id);
        public int Add(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void Update(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void SoftDelete(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class FakeCertificateRepository : IWorkCertificateRepository
    {
        public int RemoveCalls { get; private set; }
        public Task<IReadOnlyList<WorkCertificate>> ListAsync(string schoolYear, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WorkCertificate>>([]);
        public Task<int> NextNumberAsync(string schoolYear, CancellationToken ct) => Task.FromResult(1);
        public Task<WorkCertificate> IssueAsync(WorkCertificate certificate, CancellationToken ct) =>
            Task.FromResult(certificate);
        public Task RemoveAsync(string schoolYear, IReadOnlyList<int> ids, CancellationToken ct)
        {
            RemoveCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class MemorySettingsStore : ISettingsStore
    {
        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeDocumentOutput : IDocumentOutputService
    {
        public Task<PreviewAdmission> TryOpenPreviewAsync(PdfPreviewRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(PreviewAdmission.Accepted);
        public Task CloseAsync() => Task.CompletedTask;
    }

    private sealed class FakeIdentityStore : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(SchoolIdentity.Defaults);
        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeMessages : IMessageService
    {
        public int ConfirmCalls { get; private set; }
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotImplementedException();
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            ConfirmCalls++;
            return Task.FromResult(new ConfirmResult(true, null, false));
        }
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => Task.FromResult(-1);
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }
}
