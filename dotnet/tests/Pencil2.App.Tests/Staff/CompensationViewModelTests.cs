using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.App.Staff;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Tests.Staff;

/// <summary>Rebuild plan §6.4: seeding, merged groups, toggle, stats/tops, filters, print.</summary>
public sealed class CompensationViewModelTests
{
    private static readonly DateTimeOffset Now = new(2025, 10, 15, 9, 0, 0, TimeSpan.Zero);

    private sealed class FakeCompensationService : ICompensationService
    {
        public Task<CompensationSeedOutcome> SeedCalculatedSessionsAsync(
            string schoolYear, IReadOnlyList<CompensationSession> rows, CancellationToken ct = default) =>
            Task.FromResult(new CompensationSeedOutcome(rows.Count, 0));

        public List<(DateOnly From, DateOnly To)> SeedCalls { get; } = [];
        public List<CompensationFilter> QueryCalls { get; } = [];
        public List<(IReadOnlyList<int> Ids, bool Done)> SetDoneCalls { get; } = [];

        public int SeedInserted { get; set; }
        public int SeedIgnored { get; set; }
        public CompensationStats Stats { get; set; } = new(0, 0, 0);
        public List<CompensationTopItem> TopTeachers { get; set; } = [];
        public List<CompensationTopItem> TopSections { get; set; } = [];
        public CompensationFilterOptions Options { get; set; } = new([], [], []);
        public Func<CompensationFilter, CompensationPage>? QueryHandler { get; set; }

        public Task<CompensationSeedOutcome> SeedFromAttendanceAsync(
            DateOnly from, DateOnly to, CancellationToken ct = default)
        {
            SeedCalls.Add((from, to));
            return Task.FromResult(new CompensationSeedOutcome(SeedInserted, SeedIgnored));
        }

        public Task<CompensationPage> QueryAsync(CompensationFilter filter, CancellationToken ct = default)
        {
            QueryCalls.Add(filter);
            return Task.FromResult(QueryHandler?.Invoke(filter) ?? new CompensationPage(0, []));
        }

        public Task SetDoneAsync(IReadOnlyList<int> ids, bool done, CancellationToken ct = default)
        {
            SetDoneCalls.Add((ids, done));
            return Task.CompletedTask;
        }

        public Task<CompensationStats> GetStatsAsync(
            DateOnly from, DateOnly to, CancellationToken ct = default) => Task.FromResult(Stats);

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
            DateOnly from, DateOnly to, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationTopItem>>(TopTeachers);

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
            DateOnly from, DateOnly to, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationTopItem>>(TopSections);

        public Task<CompensationFilterOptions> GetFilterOptionsAsync(
            DateOnly from, DateOnly to, CancellationToken ct = default) => Task.FromResult(Options);
    }

    private sealed class FakeCompensationPrinter : ICompensationPrintService
    {
        public List<CompensationPrintRequest> Requests { get; } = [];

        public Task PrintAsync(CompensationPrintRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUserPrompts : IUserPrompts
    {
        public List<(string Message, bool IsError)> ToastCalls { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false) => ToastCalls.Add((message, isError));
    }

    private sealed class FakeSchoolYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2025/2026";
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(ActiveYear is null ? [] : [ActiveYear]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private static CompensationSession MakeSession(
        int id,
        string periodTime,
        string slot = "h1",
        string section = "1AS",
        string teacher = "أحمد العلمي",
        string subject = "رياضيات",
        bool done = false,
        DateOnly? date = null)
    {
        return new CompensationSession
        {
            Id = id,
            AbsenceDate = date ?? new DateOnly(2025, 10, 10),
            TeacherId = 1,
            TeacherName = teacher,
            Section = section,
            PeriodSlot = slot,
            PeriodTime = periodTime,
            Subject = subject,
            Compensated = done,
            CompensatedDate = done ? new DateOnly(2025, 10, 12) : null,
            SchoolYear = "2025/2026",
        };
    }

    private static CompensationViewModel CreateViewModel(
        FakeCompensationService service,
        FakeCompensationPrinter printer,
        FakeUserPrompts prompts,
        RecordingErrorSink errors,
        IActorProvider? actor = null,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null)
    {
        return new CompensationViewModel(
            service,
            printer,
            errors,
            new ResxLocalizer(),
            prompts,
            actor ?? TestActorProvider.Admin(),
            schoolYears,
            timeProvider ?? new FakeTimeProvider(Now));
    }

    private static async Task ExecuteAsync(IRelayCommand command)
    {
        if (command is IAsyncRelayCommand asyncCommand)
        {
            await asyncCommand.ExecuteAsync(null);
        }
        else
        {
            command.Execute(null);
        }
    }

    private static async Task ExecuteAsync<T>(IRelayCommand<T> command, T parameter)
    {
        if (command is IAsyncRelayCommand<T> asyncCommand)
        {
            await asyncCommand.ExecuteAsync(parameter);
        }
        else
        {
            command.Execute(parameter);
        }
    }

    [Fact]
    public async Task ActivateSeedsTheDefaultThirtyDayRangeAndLoadsEverything()
    {
        FakeCompensationService service = new()
        {
            SeedInserted = 4,
            Stats = new CompensationStats(6, 4, 2),
            TopTeachers = [new CompensationTopItem("أحمد العلمي", 3)],
            TopSections = [new CompensationTopItem("1AS", 2)],
            Options = new CompensationFilterOptions(["1AS"], ["رياضيات"], ["أحمد العلمي"]),
        };
        service.QueryHandler = _ => new CompensationPage(1,
            [new CompensationRowGroup([MakeSession(1, "08:30-09:30")])]);
        FakeCompensationPrinter printer = new();
        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        CompensationViewModel vm = CreateViewModel(
            service, printer, prompts, errors, schoolYears: new FakeSchoolYearProvider());

        await vm.ActivateAsync();

        (DateOnly from, DateOnly to) = Assert.Single(service.SeedCalls);
        Assert.Equal(new DateOnly(2025, 9, 15), from);
        Assert.Equal(new DateOnly(2025, 10, 15), to);
        Assert.Equal("2025/2026", vm.SchoolYear);
        Assert.Equal(6, vm.TotalCount);
        Assert.Equal(4, vm.PendingCount);
        Assert.Equal(2, vm.DoneCount);
        Assert.True(vm.HasTopTeachers);
        Assert.True(vm.HasTopSections);
        Assert.Single(vm.Rows);
        Assert.Equal("تم توليد 4 حصة", vm.SeedNotice);
        CompensationFilter filter = Assert.Single(service.QueryCalls);
        Assert.False(filter.Done);
        Assert.Equal(CompensationViewModel.StatusPending, vm.StatusFilterCode);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task MergedGroupFormatsTheMergedTimeStatusAndSessionCount()
    {
        FakeCompensationService service = new();
        service.QueryHandler = _ => new CompensationPage(2,
        [
            new CompensationRowGroup(
            [
                MakeSession(1, "08:30-09:30", "h1"),
                MakeSession(2, "09:30-10:30", "h2"),
            ]),
        ]);
        CompensationViewModel vm = CreateViewModel(
            service, new FakeCompensationPrinter(), new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());

        await vm.ActivateAsync();

        CompensationGridRow row = Assert.Single(vm.Rows);
        Assert.Equal("08:30-10:30", row.PeriodText);
        Assert.Equal("2 حصص", row.SessionsText);
        Assert.Equal("قيد الانتظار", row.StatusLabel);
        Assert.Equal("تعويض", row.ActionText);
        Assert.False(row.IsDone);
        Assert.Equal(1, row.Ids[0]);
        Assert.Equal(2, row.Ids[1]);
        Assert.Equal("1AS", row.Section);
        Assert.Equal("أحمد العلمي", row.TeacherName);
        Assert.Equal("رياضيات", row.SubjectText);
        Assert.Equal("2025-10-10", row.DateText);
    }

    [Fact]
    public async Task MarkDoneSendsEveryMergedIdAndReloads()
    {
        FakeCompensationService service = new();
        service.QueryHandler = _ => new CompensationPage(1,
        [
            new CompensationRowGroup(
            [
                MakeSession(1, "08:30-09:30", "h1"),
                MakeSession(2, "09:30-10:30", "h2"),
            ]),
        ]);
        FakeUserPrompts prompts = new();
        CompensationViewModel vm = CreateViewModel(
            service, new FakeCompensationPrinter(), prompts, new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();
        int queriesBefore = service.QueryCalls.Count;

        await ExecuteAsync(vm.ToggleDoneCommand, vm.Rows[0]);

        (IReadOnlyList<int> ids, bool done) = Assert.Single(service.SetDoneCalls);
        Assert.Equal(1, ids[0]);
        Assert.Equal(2, ids[1]);
        Assert.True(done);
        Assert.Contains("تم تحديث 2 سجل", prompts.ToastCalls.Single().Message, StringComparison.Ordinal);
        Assert.True(service.QueryCalls.Count > queriesBefore);
        Assert.Single(service.SeedCalls);
    }

    [Fact]
    public async Task DoneGroupUndoesAndShowsTheUndoAction()
    {
        FakeCompensationService service = new();
        service.QueryHandler = _ => new CompensationPage(1,
        [
            new CompensationRowGroup([MakeSession(3, "08:30-09:30", done: true)]),
        ]);
        FakeUserPrompts prompts = new();
        CompensationViewModel vm = CreateViewModel(
            service, new FakeCompensationPrinter(), prompts, new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        Assert.True(vm.Rows[0].IsDone);
        Assert.Equal("مكتمل", vm.Rows[0].StatusLabel);
        Assert.Equal("تراجع", vm.Rows[0].ActionText);

        await ExecuteAsync(vm.ToggleDoneCommand, vm.Rows[0]);

        (IReadOnlyList<int> ids, bool done) = Assert.Single(service.SetDoneCalls);
        Assert.Equal(3, Assert.Single(ids));
        Assert.False(done);
    }

    [Fact]
    public async Task FiltersChangeTheRepositoryFilterWithoutSeeding()
    {
        FakeCompensationService service = new();
        FakeTimeProvider time = new(Now);
        CompensationViewModel vm = CreateViewModel(
            service, new FakeCompensationPrinter(), new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();
        int seedsBefore = service.SeedCalls.Count;

        vm.SectionFilter = "1AS";
        vm.SubjectFilter = "رياضيات";
        vm.TeacherFilter = "أحمد العلمي";
        vm.StatusFilterCode = CompensationViewModel.StatusDone;
        time.Advance(TimeSpan.FromMilliseconds(CompensationViewModel.DebounceMs + 50));
        await vm.FilterDebouncePending;

        CompensationFilter filter = service.QueryCalls[^1];
        Assert.Equal("1AS", filter.Section);
        Assert.Equal("رياضيات", filter.Subject);
        Assert.Equal("أحمد العلمي", filter.TeacherName);
        Assert.True(filter.Done);
        Assert.Equal(seedsBefore, service.SeedCalls.Count);
    }

    [Fact]
    public async Task StatusAllSendsANullStatusFilter()
    {
        FakeCompensationService service = new();
        FakeTimeProvider time = new(Now);
        CompensationViewModel vm = CreateViewModel(
            service, new FakeCompensationPrinter(), new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.StatusFilterCode = CompensationViewModel.StatusAll;
        time.Advance(TimeSpan.FromMilliseconds(CompensationViewModel.DebounceMs + 50));
        await vm.FilterDebouncePending;

        Assert.Null(service.QueryCalls[^1].Done);
    }

    [Fact]
    public async Task RangeChangeReseedsWithTheNewDates()
    {
        FakeCompensationService service = new();
        FakeTimeProvider time = new(Now);
        CompensationViewModel vm = CreateViewModel(
            service, new FakeCompensationPrinter(), new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.ToDate = "2025-10-16";
        time.Advance(TimeSpan.FromMilliseconds(CompensationViewModel.DebounceMs + 50));
        await vm.RangeDebouncePending;

        Assert.Equal(2, service.SeedCalls.Count);
        Assert.Equal(new DateOnly(2025, 10, 16), service.SeedCalls[^1].To);
    }

    [Fact]
    public async Task InvalidRangeShowsTheDateErrorAndSkipsTheSeed()
    {
        FakeCompensationService service = new();
        FakeTimeProvider time = new(Now);
        CompensationViewModel vm = CreateViewModel(
            service, new FakeCompensationPrinter(), new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.FromDate = "not-a-date";
        time.Advance(TimeSpan.FromMilliseconds(CompensationViewModel.DebounceMs + 50));
        await vm.RangeDebouncePending;

        Assert.Contains("نطاق تاريخ غير صحيح", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(service.SeedCalls);
    }

    [Fact]
    public async Task PrintIsDisabledWithoutRowsAndSendsTheDisplayedRows()
    {
        FakeCompensationService service = new();
        FakeCompensationPrinter printer = new();
        CompensationViewModel vm = CreateViewModel(
            service, printer, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        Assert.False(vm.CanPrint);
        Assert.False(vm.PrintCommand.CanExecute(null));

        service.QueryHandler = _ => new CompensationPage(1,
        [
            new CompensationRowGroup(
            [
                MakeSession(1, "08:30-09:30", "h1"),
                MakeSession(2, "09:30-10:30", "h2", done: true),
            ]),
        ]);
        await vm.RefreshAsync();

        Assert.True(vm.CanPrint);
        Assert.True(vm.PrintCommand.CanExecute(null));

        await ExecuteAsync(vm.PrintCommand);

        CompensationPrintRequest request = Assert.Single(printer.Requests);
        CompensationPrintRow row = Assert.Single(request.Rows);
        Assert.Equal("08:30-10:30", row.Period);
        Assert.Equal("1AS", row.Section);
        Assert.Equal("2025/2026", request.SchoolYear);
        Assert.Contains("من", request.FilterLabel, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ViewerCannotToggleButCanPrint()
    {
        FakeCompensationService service = new();
        service.QueryHandler = _ => new CompensationPage(1,
            [new CompensationRowGroup([MakeSession(1, "08:30-09:30")])]);
        var viewer = new TestActorProvider(new ActorContext(
            99, CycleCodes.Collegial, new HashSet<string> { Roles.Specialiste }));
        CompensationViewModel vm = CreateViewModel(
            service, new FakeCompensationPrinter(), new FakeUserPrompts(), new RecordingErrorSink(),
            viewer, new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        Assert.False(vm.CanWrite);
        Assert.False(vm.ToggleDoneCommand.CanExecute(vm.Rows[0]));
        Assert.True(vm.CanPrint);
        Assert.True(vm.PrintCommand.CanExecute(null));
    }

    [Fact]
    public async Task ClearFiltersRestoresTheDefaultRangeAndPendingStatus()
    {
        FakeCompensationService service = new();
        FakeTimeProvider time = new(Now);
        CompensationViewModel vm = CreateViewModel(
            service, new FakeCompensationPrinter(), new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.FromDate = "2025-10-01";
        vm.SectionFilter = "1AS";
        vm.StatusFilterCode = CompensationViewModel.StatusDone;
        await ExecuteAsync(vm.ClearFiltersCommand);

        Assert.Equal("2025-09-15", vm.FromDate);
        Assert.Equal("2025-10-15", vm.ToDate);
        Assert.Equal(string.Empty, vm.SectionFilter);
        Assert.Equal(CompensationViewModel.StatusPending, vm.StatusFilterCode);
        Assert.Equal(2, service.SeedCalls.Count);
    }

    [Fact]
    public async Task MissingSchoolYearShowsAnErrorAndSkipsTheSeed()
    {
        FakeCompensationService service = new();
        CompensationViewModel vm = CreateViewModel(
            service, new FakeCompensationPrinter(), new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: null);

        await vm.ActivateAsync();

        Assert.Contains("لم يتم تحديد السنة الدراسية", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(service.SeedCalls);
    }

    [Fact]
    public async Task ActivateDegradesToUsableReadOnlyViewingWhenSeedingIsDisallowedInClosedYear()
    {
        FakeCompensationService service = new()
        {
            Stats = new CompensationStats(3, 2, 1),
            TopTeachers = [new CompensationTopItem("أحمد العلمي", 2)],
            TopSections = [new CompensationTopItem("1AS", 2)],
            Options = new CompensationFilterOptions(["1AS"], ["رياضيات"], ["أحمد العلمي"]),
            QueryHandler = _ => new CompensationPage(1, [new CompensationRowGroup([MakeSession(10, "08:30-09:30")])]),
        };
        var closedYearService = new ClosedYearThrowingSeedCompensationService(service);
        FakeCompensationPrinter printer = new();
        RecordingErrorSink errors = new();

        using CompensationViewModel vm = new(
            closedYearService,
            printer,
            errors,
            new ResxLocalizer(),
            new FakeUserPrompts(),
            TestActorProvider.Admin(),
            new FakeSchoolYearProvider(),
            new FakeTimeProvider(Now));

        await vm.ActivateAsync();

        Assert.Null(vm.ErrorMessage);
        Assert.Null(vm.SeedNotice);
        Assert.False(vm.CanWrite);
        Assert.False(vm.ToggleDoneCommand.CanExecute(vm.Rows[0]));
        Assert.True(vm.CanPrint);
        Assert.True(vm.PrintCommand.CanExecute(null));
        Assert.Equal(3, vm.TotalCount);
        Assert.Single(vm.Rows);
        Assert.Empty(errors.Reported);
    }

    private sealed class ClosedYearThrowingSeedCompensationService(FakeCompensationService inner) : ICompensationService
    {
        public Task<CompensationSeedOutcome> SeedFromAttendanceAsync(DateOnly from, DateOnly through, CancellationToken ct = default) =>
            throw new BusinessRuleException(AcademicWriteGuard.DefaultYearClosedReason, AcademicWriteGuardErrorCodes.YearClosed);

        public Task<CompensationSeedOutcome> SeedCalculatedSessionsAsync(string schoolYear, IReadOnlyList<CompensationSession> rows, CancellationToken ct = default) =>
            inner.SeedCalculatedSessionsAsync(schoolYear, rows, ct);

        public Task<CompensationPage> QueryAsync(CompensationFilter filter, CancellationToken ct = default) =>
            inner.QueryAsync(filter, ct);

        public Task SetDoneAsync(IReadOnlyList<int> ids, bool done, CancellationToken ct = default) =>
            inner.SetDoneAsync(ids, done, ct);

        public Task<CompensationStats> GetStatsAsync(DateOnly from, DateOnly through, CancellationToken ct = default) =>
            inner.GetStatsAsync(from, through, ct);

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(DateOnly from, DateOnly through, CancellationToken ct = default) =>
            inner.TopPendingTeachersAsync(from, through, ct);

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(DateOnly from, DateOnly through, CancellationToken ct = default) =>
            inner.TopPendingSectionsAsync(from, through, ct);

        public Task<CompensationFilterOptions> GetFilterOptionsAsync(DateOnly from, DateOnly through, CancellationToken ct = default) =>
            inner.GetFilterOptionsAsync(from, through, ct);
    }
}
