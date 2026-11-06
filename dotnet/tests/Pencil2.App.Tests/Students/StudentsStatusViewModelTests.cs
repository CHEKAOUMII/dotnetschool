using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Students;

/// <summary>M15: the status grid selection must feed the bulk command.</summary>
public sealed class StudentsStatusViewModelTests
{
    private static StudentWithStatus Row(long id) => new(
        new StudentDto(
            id, "S" + id.ToString(System.Globalization.CultureInfo.InvariantCulture), "Student",
            null, null, string.Empty, null, null, string.Empty, string.Empty,
            "2025/2026", "active", string.Empty, CycleCodes.Collegial),
        null,
        null);

    private static StudentsStatusViewModel ViewModel() =>
        new(null!, null!, null!, null!, new RecordingErrorSink(), FakeModuleAvailability.AllAvailable());

    [Fact]
    public void SetSelectedRowsPopulatesIdsAndEnablesTheBulkCommand()
    {
        StudentsStatusViewModel vm = ViewModel();
        Assert.False(vm.ApplyStatusCommand.CanExecute(null));

        vm.SetSelectedRows([Row(42), Row(7)]);

        Assert.Equal([42L, 7L], vm.SelectedIds);
        Assert.True(vm.ApplyStatusCommand.CanExecute(null));
    }

    [Fact]
    public void ClearingTheSelectionDisablesTheBulkCommand()
    {
        StudentsStatusViewModel vm = ViewModel();
        vm.SetSelectedRows([Row(42)]);

        vm.SetSelectedRows([]);

        Assert.Empty(vm.SelectedIds);
        Assert.False(vm.ApplyStatusCommand.CanExecute(null));
    }

    [Fact]
    public async Task LoadAsyncWhenServiceThrowsToastsAndResetsBusy()
    {
        using TestHost host = new();
        StubPrompts prompts = new();
        RecordingErrorSink sink = new();
        StudentsStatusViewModel vm = new(
            host.Services.GetRequiredService<StudentQueryService>(),
            host.Services.GetRequiredService<StudentCommandService>(),
            new StubExporter(),
            prompts,
            sink,
            FakeModuleAvailability.AllAvailable())
        {
            SchoolYear = "bogus",
        };

        await vm.LoadAsync();

        Assert.Single(sink.Reported);
        Assert.False(vm.IsBusy);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public void ExportIsDisabledWhenTheExporterPortIsUnavailable()
    {
        StudentsStatusViewModel vm = new(
            null!, null!, null!, new StubPrompts(), new RecordingErrorSink(),
            new FakeModuleAvailability(typeof(IStudentStatusExcelExporter)));
        vm.Rows = [Row(1)];
        vm.Summary = new StatusSummary(1, 0, 0, 0, 0, 1);

        Assert.False(vm.CanExport);
        Assert.False(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public void ExportIsEnabledWhenTheExporterPortIsAvailable()
    {
        StudentsStatusViewModel vm = new(
            null!, null!, null!, new StubPrompts(), new RecordingErrorSink(),
            FakeModuleAvailability.AllAvailable());
        vm.Rows = [Row(1)];
        vm.Summary = new StatusSummary(1, 0, 0, 0, 0, 1);

        Assert.True(vm.CanExport);
        Assert.True(vm.ExportCommand.CanExecute(null));
    }

    private sealed class FakeSchoolYearProvider(string activeYear = "2026/2027") : Pencil2.App.Common.Session.ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(activeYear);
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([activeYear]);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default) => Task.CompletedTask;
        public event Action<string>? ActiveYearChanged { add { } remove { } }
    }

    [Fact]
    public async Task ActivateAsyncSeedsSchoolYearFromProvider()
    {
        var yearProvider = new FakeSchoolYearProvider("2026/2027");
        var vm = new StudentsStatusViewModel(
            null!, null!, null!, new StubPrompts(), new RecordingErrorSink(),
            FakeModuleAvailability.AllAvailable(), schoolYears: yearProvider);

        Assert.Equal(string.Empty, vm.SchoolYear);

        await vm.ActivateAsync();

        Assert.Equal("2026/2027", vm.SchoolYear);
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public List<string> Toasts { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false) => Toasts.Add(message);
    }

    private sealed class StubExporter : IStudentStatusExcelExporter
    {
        public Task ExportAsync(
            IReadOnlyList<StudentWithStatus> rows, StatusSummary summary, string filePath,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
