using System.IO;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Staff;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Domain.Grading;
using Pencil2.UI.Controls;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;
using Xunit;

namespace Pencil2.App.Tests.Staff;

/// <summary>Rebuild plan §6.6: cascade, KPI/chart projections, selection reload, CSV and print.</summary>
public sealed class PerformanceViewModelTests
{
    private static readonly DateTimeOffset Now = new(2025, 10, 15, 10, 0, 0, TimeSpan.Zero);

    private sealed class FakePerformanceService : ITeacherPerformanceService
    {
        public List<PerformanceInputs> Analyses { get; } = [];
        public List<(string Year, string Cycle, string? Subject)> SemesterCalls { get; } = [];
        public List<PerformanceInputs> TeacherOptionCalls { get; } = [];
        public int SubjectOptionCalls { get; private set; }

        public List<string> Subjects { get; set; } = ["رياضيات", "فيزياء"];
        public List<string> Semesters { get; set; } = ["1", "2"];
        public List<PerformanceTeacherOption> Teachers { get; set; } =
        [
            new("id:1", "أحمد العلمي"),
            new("id:2", "سعاد بناني"),
        ];
        public Func<PerformanceInputs, PerformanceAnalysis>? Analyzer { get; set; }
        public Func<PerformanceInputs, (string FileName, string Content)>? Exporter { get; set; }

        public Task<IReadOnlyList<string>> GetSubjectOptionsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            SubjectOptionCalls++;
            return Task.FromResult<IReadOnlyList<string>>(Subjects);
        }

        public Task<IReadOnlyList<string>> GetSemesterOptionsAsync(
            string schoolYear, string cycleCode, string? subject, CancellationToken ct = default)
        {
            SemesterCalls.Add((schoolYear, cycleCode, subject));
            return Task.FromResult<IReadOnlyList<string>>(Semesters);
        }

        public Task<IReadOnlyList<PerformanceTeacherOption>> GetTeacherOptionsAsync(
            PerformanceInputs inputs, CancellationToken ct = default)
        {
            TeacherOptionCalls.Add(inputs);
            return Task.FromResult<IReadOnlyList<PerformanceTeacherOption>>(Teachers);
        }

        public Task<PerformanceAnalysis> AnalyzeAsync(
            PerformanceInputs inputs, CancellationToken ct = default)
        {
            Analyses.Add(inputs);
            return Task.FromResult(Analyzer?.Invoke(inputs) ?? Analysis(teacherKey: inputs.TeacherKey));
        }

        public Task<(string FileName, string Content)> ExportCsvAsync(
            PerformanceInputs inputs, CancellationToken ct = default) =>
            Task.FromResult(Exporter?.Invoke(inputs)
                            ?? ("tracking-teachers-performance-2025-10-15.csv", "\uFEFFالأستاذ\n"));
    }

    private sealed class FakeCsvSink : ICsvExportSink
    {
        public bool Result { get; set; } = true;
        public List<(string FileName, string Content)> Saved { get; } = [];
        public Exception? Throw { get; set; }

        public Task<bool> SaveAsync(string suggestedFileName, string content, CancellationToken ct = default)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            Saved.Add((suggestedFileName, content));
            return Task.FromResult(Result);
        }
    }

    private sealed class FakePrintService : IPerformancePrintService
    {
        public List<PerformancePrintRequest> Requests { get; } = [];

        public Task PrintAsync(PerformancePrintRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUserPrompts : IUserPrompts
    {
        public List<(string Message, bool IsError)> Toasts { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false) => Toasts.Add((message, isError));
    }

    private sealed class FakeSchoolYear : ISchoolYearProvider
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

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private static ActorStub Admin() => new(new ActorContext(
        1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));

    private static TeacherPerformanceRow Row(
        string key,
        string name,
        double average = 12,
        double passRate = 75,
        int rank = 1,
        string trend = "مستقر") =>
        new(
            TeacherKey: key,
            TeacherName: name,
            Subject: "رياضيات",
            Sections: ["1AS"],
            StudentsCount: 20,
            Average: average,
            PassRate: passRate,
            Sem1Average: 10,
            Sem2Average: 12,
            SemesterDiff: 2,
            Rating: "جيد",
            Rank: rank,
            PeerCount: 2,
            BenchmarkPercent: 60,
            Trend: trend,
            TrendDelta: 0.2);

    private static PerformanceAnalysis Analysis(string? teacherKey = null)
    {
        TeacherPerformanceRow ahmed = Row("id:1", "أحمد العلمي", average: 14, passRate: 80);
        TeacherPerformanceRow souad = Row("id:2", "سعاد بناني", average: 10, passRate: 60, rank: 2);
        return new PerformanceAnalysis(
            Rows: [ahmed, souad],
            SectionBars: [new PerformanceSectionBar("1AS", 14.25), new PerformanceSectionBar("2AS", 11.5)],
            Distribution: new PerformanceDistribution(2, 3, 1, 0, 1),
            SemesterCompare:
            [
                new PerformanceSemesterCompare("أحمد العلمي", 12, 14, 2),
                new PerformanceSemesterCompare("سعاد بناني", 9, 11, 2),
            ],
            Radar: new PerformanceRadar(70, 80, 90, 20, 70),
            CompSupport: new PerformanceCompSupport(
                Done: 3,
                Pending: 1,
                CompletionPercent: 75,
                PendingBadge: "يستوجب المتابعة",
                SupportSessions: 4,
                SupportHours: 6.5,
                SupportSections: ["1AS", "2AS"],
                TopSections: [new PerformanceSectionBar("2AS", 3.5), new PerformanceSectionBar("1AS", 3)]),
            Activities:
            [
                new PerformanceActivityItem(new DateOnly(2025, 10, 12), "inspection", "زيارة", "ملاحظة"),
                new PerformanceActivityItem(new DateOnly(2025, 10, 10), "activity", "معرض", null),
            ],
            Warnings: teacherKey == "missing" ? ["لا توجد معطيات تطابق الفلاتر الحالية."] : []);
    }

    private static PerformanceViewModel CreateViewModel(
        FakePerformanceService service,
        FakeCsvSink sink,
        FakePrintService printer,
        FakeUserPrompts prompts,
        RecordingErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null) =>
        new(service, sink, printer, errors, new ResxLocalizer(), prompts, Admin(),
            schoolYears ?? new FakeSchoolYear(), timeProvider ?? new FakeTimeProvider(Now));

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

    [Fact]
    public async Task ActivateLoadsOptionsAnalysisKpisChartsAndSelectsTheFirstTeacher()
    {
        FakePerformanceService service = new();
        RecordingErrorSink errors = new();
        PerformanceViewModel vm = CreateViewModel(
            service, new FakeCsvSink(), new FakePrintService(), new FakeUserPrompts(), errors);

        await vm.ActivateAsync();

        Assert.Equal("2025/2026", vm.SchoolYear);
        Assert.Single(service.Analyses);
        Assert.Null(service.Analyses[0].TeacherKey); // the first row is selected after analysis
        Assert.Equal(1, service.SubjectOptionCalls);
        Assert.Equal(2, vm.TeacherCount);
        Assert.Equal(12, vm.Average, 3);
        Assert.Equal(70, vm.PassRate, 3);
        Assert.Equal(40, vm.StudentsCount);
        Assert.NotNull(vm.SelectedRow);
        Assert.Equal("أحمد العلمي", vm.SelectedRow!.TeacherName);
        Assert.Equal(2, vm.SectionPoints.Count);
        Assert.Equal(14.25, vm.SectionPoints[0].Value, 3);
        Assert.Equal(5, vm.DistributionPoints.Count);
        Assert.Equal(2, vm.DistributionPoints[0].Value, 3);
        Assert.Equal(2, vm.SemesterLabels.Count);
        Assert.Equal(2, vm.SemesterSeries.Count);
        Assert.Equal(5, vm.RadarValues.Count);
        Assert.Equal(70d, vm.RadarValues[0], 3);
        Assert.Equal(80d, vm.RadarValues[1], 3);
        Assert.Equal(90d, vm.RadarValues[2], 3);
        Assert.Equal(20d, vm.RadarValues[3], 3);
        Assert.Equal(70d, vm.RadarValues[4], 3);
        Assert.Equal(5, vm.RadarLabels.Count);
        Assert.Equal(2, vm.SupportPoints.Count);
        Assert.Equal(2, vm.ActivityRows.Count);
        Assert.Equal("زيارة تفتيشية", vm.ActivityRows[0].KindLabel);
        Assert.Equal("نشاط", vm.ActivityRows[1].KindLabel);
        Assert.True(vm.ExportCsvCommand.CanExecute(null));
        Assert.True(vm.PrintCommand.CanExecute(null));
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task SubjectChangeReloadsTheCascadeAndResetsTheTeacher()
    {
        FakePerformanceService service = new();
        FakeTimeProvider time = new(Now);
        PerformanceViewModel vm = CreateViewModel(
            service, new FakeCsvSink(), new FakePrintService(), new FakeUserPrompts(),
            new RecordingErrorSink(), timeProvider: time);
        await vm.ActivateAsync();
        int semesterCalls = service.SemesterCalls.Count;

        vm.SelectedSubject = "فيزياء";
        time.Advance(TimeSpan.FromMilliseconds(PerformanceViewModel.DebounceMs + 50));
        await vm.DebouncePending;

        Assert.Equal(2, service.SubjectOptionCalls); // activation + cascade reload
        Assert.True(service.SemesterCalls.Count > semesterCalls);
        Assert.Equal("فيزياء", service.SemesterCalls[^1].Subject);
        Assert.Equal("فيزياء", service.Analyses[^1].Subject);
        Assert.Null(service.Analyses[^1].TeacherKey);
    }

    [Fact]
    public async Task SelectingAnotherRowReloadsWithItsTeacherKey()
    {
        FakePerformanceService service = new();
        FakeTimeProvider time = new(Now);
        PerformanceViewModel vm = CreateViewModel(
            service, new FakeCsvSink(), new FakePrintService(), new FakeUserPrompts(),
            new RecordingErrorSink(), timeProvider: time);
        await vm.ActivateAsync();

        vm.SelectedRow = vm.Rows[1];
        time.Advance(TimeSpan.FromMilliseconds(PerformanceViewModel.DebounceMs + 50));
        await vm.DebouncePending;

        Assert.Equal("id:2", service.Analyses[^1].TeacherKey);
        Assert.Equal("سعاد بناني", vm.SelectedTeacher!.Name);
    }

    [Fact]
    public async Task ExportSavesTheServiceFileAndToasts()
    {
        FakeCsvSink sink = new();
        FakeUserPrompts prompts = new();
        PerformanceViewModel vm = CreateViewModel(
            new FakePerformanceService(), sink, new FakePrintService(), prompts,
            new RecordingErrorSink());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.ExportCsvCommand);

        (string fileName, string content) = Assert.Single(sink.Saved);
        Assert.Equal("tracking-teachers-performance-2025-10-15.csv", fileName);
        Assert.StartsWith("\uFEFF", content, StringComparison.Ordinal);
        Assert.Contains("تم تصدير الملف", prompts.Toasts.Single().Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelledExportDoesNotToast()
    {
        FakeCsvSink sink = new() { Result = false };
        FakeUserPrompts prompts = new();
        PerformanceViewModel vm = CreateViewModel(
            new FakePerformanceService(), sink, new FakePrintService(), prompts,
            new RecordingErrorSink());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.ExportCsvCommand);

        Assert.Empty(prompts.Toasts);
    }

    [Fact]
    public async Task ExportFailureShowsTheExportError()
    {
        FakeCsvSink sink = new() { Throw = new IOException("disk") };
        RecordingErrorSink errors = new();
        PerformanceViewModel vm = CreateViewModel(
            new FakePerformanceService(), sink, new FakePrintService(), new FakeUserPrompts(), errors);
        await vm.ActivateAsync();

        await ExecuteAsync(vm.ExportCsvCommand);

        Assert.Contains("تعذر تصدير", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(errors.Described);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task PrintSendsTheAnalysisAndContext()
    {
        FakePrintService printer = new();
        PerformanceViewModel vm = CreateViewModel(
            new FakePerformanceService(), new FakeCsvSink(), printer, new FakeUserPrompts(),
            new RecordingErrorSink());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.PrintCommand);

        PerformancePrintRequest request = Assert.Single(printer.Requests);
        Assert.Equal(2, request.Analysis.Rows.Count);
        Assert.Equal("2025/2026", request.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, request.ContextLabel);
    }

    [Fact]
    public async Task EmptyAnalysisDisablesExportAndPrint()
    {
        FakePerformanceService service = new()
        {
            Analyzer = _ => new PerformanceAnalysis(
                [], [], new PerformanceDistribution(0, 0, 0, 0, 0), [], null,
                new PerformanceCompSupport(0, 0, 0, "—", 0, 0, [], []), [], []),
        };
        PerformanceViewModel vm = CreateViewModel(
            service, new FakeCsvSink(), new FakePrintService(), new FakeUserPrompts(),
            new RecordingErrorSink());
        await vm.ActivateAsync();

        Assert.False(vm.HasRows);
        Assert.False(vm.ExportCsvCommand.CanExecute(null));
        Assert.False(vm.PrintCommand.CanExecute(null));
        Assert.Null(vm.SelectedRow);
        Assert.Empty(vm.RadarValues);
    }

    [Fact]
    public async Task MissingSchoolYearShowsTheErrorAndSkipsTheAnalysis()
    {
        FakePerformanceService service = new();
        PerformanceViewModel vm = CreateViewModel(
            service, new FakeCsvSink(), new FakePrintService(), new FakeUserPrompts(),
            new RecordingErrorSink(), schoolYears: new FakeSchoolYear { ActiveYear = null });

        await vm.ActivateAsync();

        Assert.Contains("لم يتم تحديد السنة الدراسية", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(service.Analyses);
    }

    [Fact]
    public async Task WarningsAreExposedAndRendered()
    {
        FakePerformanceService service = new() { Analyzer = _ => Analysis(teacherKey: "missing") };
        PerformanceViewModel vm = CreateViewModel(
            service, new FakeCsvSink(), new FakePrintService(), new FakeUserPrompts(),
            new RecordingErrorSink());
        await vm.ActivateAsync();

        Assert.True(vm.HasWarnings);
        Assert.Contains("لا توجد معطيات", vm.WarningsText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnalysisFailureIsReported()
    {
        RecordingErrorSink errors = new();
        FakePerformanceService service = new()
        {
            Analyzer = _ => throw new InvalidOperationException("boom"),
        };
        PerformanceViewModel vm = CreateViewModel(
            service, new FakeCsvSink(), new FakePrintService(), new FakeUserPrompts(), errors);

        await vm.ActivateAsync();

        Assert.Contains("تعذر تحميل", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(errors.Described);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public void ChartPointsAreSimpleValueRecords()
    {
        ChartPoint point = new("1AS", 14.25);
        Assert.Equal("1AS", point.Label);
        Assert.Equal(14.25, point.Value, 3);
        ChartSeries series = new("الدورة الأولى", [10, 12]);
        Assert.Equal("الدورة الأولى", series.Name);
        Assert.Equal(2, series.Values.Count);
    }
}
