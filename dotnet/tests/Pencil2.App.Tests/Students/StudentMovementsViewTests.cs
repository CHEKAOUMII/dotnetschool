using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Pencil2.App.Services.Pilot;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.App.Students.Views;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.UI.Controls;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests.Students;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentMovementsViewTests
{
    private const string CurrentYear = "2026/2027";
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 11, 9, 30, 0, TimeSpan.Zero);

    private sealed class MovementHandler : HttpMessageHandler
    {
        public List<string> Writes { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/drafts/access")
            {
                var access = await request.Content!.ReadFromJsonAsync<DraftAccessRequest>(ct);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new DraftAccessResponse(
                    1, "deployment", "institution", new byte[32],
                    access?.Receipt?.OperationId == Writes.FirstOrDefault() && Writes.Count == 1
                        ? DraftOutcome.Applied : DraftOutcome.Unknown)) };
            }
            if (request.RequestUri?.AbsolutePath == "/api/v1/students/movements/record")
            {
                Writes.Add(Assert.Single(request.Headers.GetValues(Pencil2HttpHeaders.OperationId)));
                throw new TimeoutException();
            }
            return new(HttpStatusCode.OK) { Content = request.RequestUri!.AbsolutePath.EndsWith("/sections", StringComparison.Ordinal)
                ? JsonContent.Create(new List<string> { "A", "B" }) : JsonContent.Create(new StudentMovementsResponse([], new(0, 0, 0, 0))) };
        }
    }

    [Fact]
    public async Task MovementDraftRestoresOnceAndAppliedCreateDoesNotBecomeASecondInsert()
    {
        var directory = Directory.CreateTempSubdirectory();
        using var handler = new MovementHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://school.example.test/") };
        var clock = new FakeTimeProvider(FixedNow);
        var actor = new StubActorProvider(new ActorContext(1, "collegial", new HashSet<string> { Roles.Directeur }));
        var repo = new StubStudentRepository();
        using var session = new PilotSessionState(new ServerPilotOptions(true, http.BaseAddress.AbsoluteUri),
            new SessionContext(), _ => new Pencil2HttpPilotClient(http), clock) { DraftDirectory = directory.FullName };
        using var gateway = new PilotStudentManagementGateway(session, new PilotIdempotentOperationRunner(), new StudentManagementClient(http));
        var dialogs = new InputProtection.DraftTests.Dialogs();
        async Task<StudentMovementsViewModel> OpenAsync()
        {
            session.CompleteLoginAsync(http.BaseAddress, new(Guid.NewGuid().ToString("N"), FixedNow.AddHours(1),
                new(1, "synthetic", null, Roles.Directeur, false, ["collegial"], CurrentYear, 1)));
            session.SyncDestination("collegial", CurrentYear);
            var page = new StudentMovementsViewModel(new StudentQueryService(repo, actor),
                new StudentCommandService(repo, actor, new StubUnitOfWork(), clock: clock), new StubPrompts(),
                new FakeErrorSink(), null, null, null, null, dialogs, clock, pilotGateway: gateway, pilotSession: session)
                { SchoolYear = CurrentYear };
            await page.ActivateAsync();
            return page;
        }
        try
        {
            using (var first = await OpenAsync())
            {
                first.StudentCode = "G1";
                first.ToSection = "A";
                first.Notes = "pending ";
                dialogs.Choice = 1;
                Assert.True(await first.TryLeaveAsync(default));
            }
            dialogs.Choice = 0;
            using (var second = await OpenAsync())
            {
                Assert.Equal("pending ", second.Notes);
                Assert.Empty(handler.Writes);
                await second.AddCommand.ExecuteAsync(null);
                Assert.Single(handler.Writes);
                Assert.True(second.IsDirty);
                Assert.False(await second.ReconcileRealtimeAsync(() => true, default));
                Assert.Equal("pending ", second.Notes);
                Assert.Single(handler.Writes);
            }
            using var third = await OpenAsync();
            Assert.Empty(third.StudentCode);
            Assert.False(third.IsDirty);
            Assert.Single(handler.Writes);
            Assert.Empty(directory.GetFiles("*.draft"));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void DefaultsToArrivalAndTogglesSectionFieldsByMovementType()
    {
        var vm = CreateViewModel(new StubStudentRepository());

        Assert.Equal(MovementTypeCodes.Arrival, vm.MovementType);
        Assert.False(vm.ShowsSourceSection);
        Assert.True(vm.ShowsDestinationSection);

        vm.MovementType = MovementTypeCodes.Departure;
        Assert.True(vm.ShowsSourceSection);
        Assert.False(vm.ShowsDestinationSection);

        vm.MovementType = MovementTypeCodes.Dropout;
        Assert.True(vm.ShowsSourceSection);
        Assert.False(vm.ShowsDestinationSection);

        vm.MovementType = MovementTypeCodes.Internal;
        Assert.True(vm.ShowsSourceSection);
        Assert.True(vm.ShowsDestinationSection);
    }

    [Fact]
    public async Task StatFilterPillsToggleResetAndTrackCounts()
    {
        var repo = new StubStudentRepository
        {
            Movements =
            [
                new(1, 10, "G185047187", "رضى شوق", MovementTypeCodes.Departure, "1APIC-7", null, "2026-11-23", null, CurrentYear) { CurrentSection = "1APIC-7" },
                new(2, 11, "G208106133", "يونس العماري", MovementTypeCodes.Arrival, null, "1APIC-5", "2026-09-16", null, CurrentYear) { CurrentSection = "1APIC-5" },
                new(3, 12, "G202090980", "سكينة الطويل", MovementTypeCodes.Arrival, null, "1APIC-10", "2026-09-15", null, CurrentYear) { CurrentSection = "1APIC-10" },
                new(4, 13, "G209065294", "عبد العزيز مرزوك", MovementTypeCodes.Internal, "1APIC-1", "1APIC-2", "2026-10-26", null, CurrentYear) { CurrentSection = "1APIC-2" },
            ],
            Stats = new MovementStats(Arrival: 2, Departure: 1, Internal: 1, Dropout: 0),
        };
        var vm = CreateViewModel(repo);
        await vm.LoadAsync();

        Assert.Equal(4, vm.TotalCount);
        Assert.Equal(4, vm.ShownCount);
        Assert.Equal(2, vm.ArrivalCount);
        Assert.Equal(1, vm.DepartureCount);
        Assert.Equal(0, vm.DropoutCount);
        Assert.Equal(1, vm.InternalCount);
        Assert.True(vm.IsAllTypesSelected);
        Assert.False(vm.IsFiltered);

        // Select arrival pill
        vm.SelectTypeFilterCommand.Execute(MovementTypeCodes.Arrival);
        Assert.True(vm.IsArrivalSelected);
        Assert.False(vm.IsAllTypesSelected);
        Assert.True(vm.IsFiltered);
        Assert.Equal(2, vm.ShownCount);
        Assert.All(vm.FilteredRows, r => Assert.Equal(MovementTypeCodes.Arrival, r.MovementType));

        // Clicking the same pill again toggles back to all
        vm.SelectTypeFilterCommand.Execute(MovementTypeCodes.Arrival);
        Assert.True(vm.IsAllTypesSelected);
        Assert.Equal(4, vm.ShownCount);

        // Apply search + scope + type, then click "الكل" to reset all filters
        vm.SelectTypeFilterCommand.Execute(MovementTypeCodes.Departure);
        vm.Search = "رضى";
        vm.ScopeFilter = "1APIC-7";
        Assert.Equal(1, vm.ShownCount);
        Assert.True(vm.IsFiltered);

        vm.SelectTypeFilterCommand.Execute(string.Empty);
        Assert.True(vm.IsAllTypesSelected);
        Assert.Equal(string.Empty, vm.Search);
        Assert.Equal(string.Empty, vm.ScopeFilter);
        Assert.False(vm.IsFiltered);
        Assert.Equal(4, vm.ShownCount);
    }

    [Fact]
    public void SelectedMovementDateAndMovementDateStaySynchronized()
    {
        var vm = CreateViewModel(new StubStudentRepository());

        Assert.Equal("11/12/2026", vm.MovementDate);
        Assert.Equal(new DateTime(2026, 12, 11), vm.SelectedMovementDate);

        vm.SelectedMovementDate = new DateTime(2026, 10, 5);
        Assert.Equal("05/10/2026", vm.MovementDate);

        vm.MovementDate = "2026-09-16";
        Assert.Equal(new DateTime(2026, 9, 16), vm.SelectedMovementDate);

        vm.MovementDate = string.Empty;
        Assert.Null(vm.SelectedMovementDate);
        Assert.False(vm.AddCommand.CanExecute(null));
    }

    [Fact]
    public async Task StudentCodeResolvesNameFromLoadedRowsAndQueryFallback()
    {
        var repo = new StubStudentRepository
        {
            Movements =
            [
                new(1, 10, "G208106133", "يونس العماري", MovementTypeCodes.Arrival, null, "1APIC-5", "2026-09-16", null, CurrentYear)
                {
                    CurrentSection = "1APIC-5",
                },
            ],
            StudentsByCode =
            {
                ["G999000111"] = new Student
                {
                    Id = 99,
                    Code = "G999000111",
                    FullName = "فاطمة الزهراء",
                    Section = "1APIC-3",
                    SchoolYear = CurrentYear,
                    CycleCode = "collegial",
                    Status = StudentStatus.Active,
                },
            },
        };
        var clock = new FakeTimeProvider(FixedNow);
        using var vm = CreateViewModel(repo, clock);
        await vm.LoadAsync();

        // Instant resolution from loaded Rows
        vm.MovementType = MovementTypeCodes.Departure;
        vm.StudentCode = "g208106133";
        Assert.Equal("يونس العماري", vm.ResolvedStudentName);
        Assert.False(vm.IsUnknownStudentCode);
        Assert.Equal("1APIC-5", vm.FromSection);

        // Async fallback resolution via StudentQueryService.GetByCodeAsync
        vm.FromSection = string.Empty;
        vm.StudentCode = "G999000111";
        clock.Advance(TimeSpan.FromMilliseconds(250));
        await vm.StudentLookupPending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("فاطمة الزهراء", vm.ResolvedStudentName);
        Assert.False(vm.IsUnknownStudentCode);
        Assert.Equal("1APIC-3", vm.FromSection);

        // Unknown code updates hint without throwing
        vm.StudentCode = "UNKNOWN999";
        clock.Advance(TimeSpan.FromMilliseconds(250));
        await vm.StudentLookupPending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsUnknownStudentCode);
        Assert.Equal(string.Empty, vm.ResolvedStudentName);
        Assert.Equal("رمز غير معروف في هذه السنة", vm.StudentNameHint);
    }

    [Fact]
    public void ConvertersFormatSectionDirectionAndDates()
    {
        var sectionConverter = new MovementSectionDisplayConverter();
        var dateConverter = new MovementDateDisplayConverter();

        var departure = new StudentMovementRow(1, 1, "G1", "تلميذ", MovementTypeCodes.Departure, "1APIC-7", null, "2026-11-23", null, CurrentYear);
        var arrival = new StudentMovementRow(2, 2, "G2", "تلميذ", MovementTypeCodes.Arrival, null, "1APIC-5", "2026-09-16", null, CurrentYear);
        var swap = new StudentMovementRow(3, 3, "G3", "تلميذ", MovementTypeCodes.Internal, "1APIC-1", "1APIC-2", "2026-10-01", null, CurrentYear);
        var empty = new StudentMovementRow(4, 4, "G4", "تلميذ", MovementTypeCodes.Dropout, null, null, "2026-10-02", null, CurrentYear);

        Assert.Equal("من 1APIC-7", sectionConverter.Convert(departure, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("إلى 1APIC-5", sectionConverter.Convert(arrival, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("1APIC-1 \u2190 1APIC-2", sectionConverter.Convert(swap, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal(string.Empty, sectionConverter.Convert(empty, typeof(string), null, CultureInfo.InvariantCulture));

        Assert.Equal("23/11/2026", dateConverter.Convert("2026-11-23", typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("16/09/2026", dateConverter.Convert("16/09/2026", typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task MovementsViewRendersSixColumnsStatPillsAndDatePickerInBothThemes()
    {
        var repo = new StubStudentRepository
        {
            Movements =
            [
                new(1, 10, "G185047187", "رضى شوق", MovementTypeCodes.Departure, "1APIC-7", null, "2026-11-23", null, CurrentYear) { CurrentSection = "1APIC-7" },
                new(2, 11, "G208106133", "يونس العماري", MovementTypeCodes.Arrival, null, "1APIC-5", "2026-09-16", null, CurrentYear) { CurrentSection = "1APIC-5" },
            ],
            Stats = new MovementStats(Arrival: 1, Departure: 1, Internal: 0, Dropout: 0),
        };
        var vm = CreateViewModel(repo);
        await vm.LoadAsync();

        InBothThemes(() =>
        {
            var view = new StudentMovementsView { DataContext = vm };
            var window = new Window
            {
                Content = view,
                Width = 1280,
                Height = 800,
                ShowInTaskbar = false,
                Style = (Style)global::System.Windows.Application.Current.FindResource("Ui.Window"),
            };

            try
            {
                window.Show();
                window.UpdateLayout();

                PageScaffold scaffold = Assert.Single(FindVisualChildren<PageScaffold>(view));
                Assert.Equal("حركة التلاميذ", scaffold.Title);
                Assert.Equal($"سنة البيانات: {CurrentYear}", scaffold.Badge);

                DataGrid grid = Assert.Single(FindVisualChildren<DataGrid>(view));
                Assert.Equal(6, grid.Columns.Count);

                DatePicker datePicker = Assert.Single(FindVisualChildren<DatePicker>(view));
                Assert.True(datePicker.IsVisible);
                Assert.Equal(new DateTime(2026, 12, 11), datePicker.SelectedDate);

                Button allBtn = Assert.Single(
                    FindVisualChildren<Button>(view),
                    b => AutomationProperties.GetName(b) == "عرض كل الحركات");
                Assert.True(Selection.GetIsSelected(allBtn));

                Button arrivalsBtn = Assert.Single(
                    FindVisualChildren<Button>(view),
                    b => AutomationProperties.GetName(b) == "تصفية حسب الوافدين");
                Assert.False(Selection.GetIsSelected(arrivalsBtn));

                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "من 1APIC-7");
                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "إلى 1APIC-5");
                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "23/11/2026");
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static StudentMovementsViewModel CreateViewModel(StubStudentRepository repo, FakeTimeProvider? clock = null)
    {
        clock ??= new FakeTimeProvider(FixedNow);
        var actor = new StubActorProvider(new ActorContext(1, "collegial", new HashSet<string> { Roles.Directeur }));
        var queries = new StudentQueryService(repo, actor);
        var commands = new StudentCommandService(repo, actor, new StubUnitOfWork(), clock: clock);
        return new StudentMovementsViewModel(queries, commands, new StubPrompts(), new FakeErrorSink(), schoolYears: null, clock: clock)
        {
            SchoolYear = CurrentYear,
        };
    }

    private static void InBothThemes(Action body)
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-movements-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager(path);
                try
                {
                    foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
                    {
                        themes.SetTheme(theme);
                        body();
                    }
                }
                finally
                {
                    themes.SetTheme(AppTheme.Light);
                }
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(Visual root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            if (child is Visual childVisual)
            {
                foreach (T nested in FindVisualChildren<T>(childVisual))
                {
                    yield return nested;
                }
            }
        }
    }

    private sealed class StubActorProvider(ActorContext current) : IActorProvider
    {
        public ActorContext Current { get; } = current;
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class FakeErrorSink : ICommandErrorSink
    {
        public void Report(Exception exception) { }
        public UserError Describe(Exception exception) => new(
            ErrorKind.Unexpected, exception.Message, MessageSeverity.Error, null, string.Empty);
    }

    private sealed class StubStudentRepository : IStudentRepository
    {
        public List<StudentMovementRow> Movements { get; init; } = [];
        public MovementStats Stats { get; init; } = new(0, 0, 0, 0);
        public Dictionary<string, Student> StudentsByCode { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StudentMovementRow>>(Movements);

        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(Stats);

        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(StudentsByCode.GetValueOrDefault(code));

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, DateTime? expectedUpdatedAt, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);
    }
}
