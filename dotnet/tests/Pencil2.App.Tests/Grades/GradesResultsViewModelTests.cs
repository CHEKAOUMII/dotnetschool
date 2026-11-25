using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Grades;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Grades;

/// <summary>Grades results: empty-state tracking and the official-export label.</summary>
public sealed class GradesResultsViewModelTests
{
    private sealed class ResultsGradeStore : IGradeStore
    {
        public GradePage Page { get; set; } = new();
        public Exception? ReadError { get; set; }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(Page);

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            ReadError is { } error
                ? Task.FromException<IReadOnlyList<GradeRecord>>(error)
                : Task.FromResult<IReadOnlyList<GradeRecord>>(Page.Rows);

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class NullRuleStore : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(null);

        public Task<RuleSetPayload?> GetActiveAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(null);
    }

    private sealed class ActiveRuleStore : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(new RuleSetPayload
            {
                RuleSet = new StageRuleSet(),
                CalculationPolicy = CalculationPolicy.Legacy(1, 1, cycleCode),
            });

        public Task<RuleSetPayload?> GetActiveAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(new RuleSetPayload { RuleSet = new StageRuleSet() });
    }

    private static GradesResultsViewModel ViewModel(
        IGradeStore grades,
        RecordingErrorSink sink,
        IStageRuleSetStore? rules = null) =>
        new(grades, rules ?? new NullRuleStore(), sink, clock: new FixedClock())
        {
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
        };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 1, 0, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static GradeRecord SampleGrade() => new()
    {
        Id = 1,
        SchoolYear = "2025/2026",
        CycleCode = CycleCodes.Collegial,
        StudentCode = "S0001",
        Subject = "Math",
        Grade = 15,
    };

    [Fact]
    public void IsEmptyStartsTrue()
    {
        GradesResultsViewModel viewModel = ViewModel(new ResultsGradeStore(), new RecordingErrorSink());

        Assert.True(viewModel.IsEmpty);
        Assert.Equal("التصدير الرسمي: محظور", viewModel.ExportStatusLabel);
    }

    [Fact]
    public async Task ComputingAnEmptyPageWithNoRulesKeepsIsEmptyTrueAndDoesNotThrow()
    {
        ResultsGradeStore store = new();
        RecordingErrorSink sink = new();
        GradesResultsViewModel viewModel = ViewModel(store, sink);

        await ((IAsyncRelayCommand)viewModel.ComputeCommand).ExecuteAsync(null);

        Assert.True(viewModel.IsEmpty);
        Assert.Empty(viewModel.Results);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task FailedGradeReadClearsPreviousRowsAndExplainsTheExportBlock()
    {
        ResultsGradeStore store = new()
        {
            Page = new GradePage { Total = 1, Rows = [SampleGrade()] },
        };
        GradesResultsViewModel viewModel = ViewModel(store, new RecordingErrorSink());
        await viewModel.ComputeAsync();
        Assert.Single(viewModel.Results);

        store.ReadError = new IOException("Grade database unavailable");
        await viewModel.ComputeAsync();

        Assert.Empty(viewModel.Results);
        Assert.True(viewModel.OfficialExportBlocked);
        Assert.StartsWith("تعذر تحميل جميع النقط اللازمة للحساب.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ComputingOneRecordMakesIsEmptyFalseAndProducesOneRow()
    {
        ResultsGradeStore store = new()
        {
            Page = new GradePage { Total = 1, Rows = [SampleGrade()] },
        };
        RecordingErrorSink sink = new();
        GradesResultsViewModel viewModel = ViewModel(store, sink);

        await ((IAsyncRelayCommand)viewModel.ComputeCommand).ExecuteAsync(null);

        Assert.False(viewModel.IsEmpty);
        StudentResultRow row = Assert.Single(viewModel.Results);
        Assert.Equal("S0001", row.StudentCode);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task ComputingWithRulesRaisesEmptyAndExportStatusNotifications()
    {
        ResultsGradeStore store = new()
        {
            Page = new GradePage { Total = 1, Rows = [SampleGrade()] },
        };
        RecordingErrorSink sink = new();
        GradesResultsViewModel viewModel = ViewModel(store, sink, new ActiveRuleStore());
        var raised = new List<string?>();
        bool? isEmptyWhenRaised = null;
        viewModel.PropertyChanged += (_, e) =>
        {
            raised.Add(e.PropertyName);
            if (e.PropertyName == nameof(GradesResultsViewModel.IsEmpty))
            {
                isEmptyWhenRaised = viewModel.IsEmpty;
            }
        };

        await ((IAsyncRelayCommand)viewModel.ComputeCommand).ExecuteAsync(null);

        Assert.False(viewModel.IsEmpty);
        Assert.False(isEmptyWhenRaised ?? true);
        Assert.Equal("التصدير الرسمي: متاح", viewModel.ExportStatusLabel);
        Assert.Contains(nameof(GradesResultsViewModel.IsEmpty), raised);
        Assert.Contains(nameof(GradesResultsViewModel.ExportStatusLabel), raised);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task ResultsShowSelectedPolicyPassMentionCommentAndRevision()
    {
        var grades = new ResultsGradeStore
        {
            Page = new GradePage { Rows =
            [
                new GradeRecord { StudentCode = "M1", Subject = "الرياضيات", Semester = "1", Grade = 12 },
            ] },
        };
        var vm = ViewModel(grades, new RecordingErrorSink(), new CalculationStore());
        vm.CycleCode = CycleCodes.Qualifiant;

        await vm.ComputeAsync();

        StudentResultRow row = Assert.Single(vm.Results);
        Assert.Equal("12.00", row.GeneralText);
        Assert.Equal("غير ناجح", row.PassingText);
        Assert.Equal("ميزة مستوردة", row.Mention);
        Assert.Equal("ملاحظة مستوردة", row.Comment);
        Assert.Equal(42, row.Metadata!.Policy!.RuleSetId);
        Assert.False(vm.OfficialExportBlocked);
    }

    [Fact]
    public async Task HistoricalYearWithoutReferenceDateDoesNotClaimOfficialResults()
    {
        var grades = new ResultsGradeStore
        {
            Page = new GradePage { Rows =
            [
                new GradeRecord { StudentCode = "M1", Subject = "الرياضيات", Semester = "1", Grade = 12 },
            ] },
        };
        var vm = ViewModel(grades, new RecordingErrorSink(), new CalculationStore());
        vm.SchoolYear = "2024/2025";
        vm.CycleCode = CycleCodes.Qualifiant;

        await vm.ComputeAsync();

        Assert.True(vm.OfficialExportBlocked);
        Assert.NotNull(vm.ReferenceDateSelection);
        Assert.True(vm.ReferenceDateSelection.IsHistoricalDefault);
        Assert.Equal(new DateOnly(2025, 7, 31), vm.ReferenceDateSelection.Date);
        Assert.Contains("افتراضي", vm.ReferenceDateLabel);
        Assert.Contains("التصدير الرسمي محظور: يتطلب تاريخ حساب صريح", vm.StatusMessage);

        StudentResultRow row = Assert.Single(vm.Results);
        Assert.False(row.IsIncomplete);
        Assert.NotNull(row.Metadata!.Policy);
        Assert.Equal("12.00", row.GeneralText);
        Assert.Equal("غير ناجح", row.PassingText);
        Assert.Equal("ميزة مستوردة", row.Mention);
    }

    [Fact]
    public async Task HistoricalYearWithExplicitReferenceDateEnablesOfficialExport()
    {
        var grades = new ResultsGradeStore
        {
            Page = new GradePage { Rows =
            [
                new GradeRecord { StudentCode = "M1", Subject = "الرياضيات", Semester = "1", Grade = 15 },
            ] },
        };
        var vm = ViewModel(grades, new RecordingErrorSink(), new CalculationStore());
        vm.SchoolYear = "2024/2025";
        vm.CycleCode = CycleCodes.Qualifiant;
        vm.ReferenceDateText = "2025-06-30";

        await vm.ComputeAsync();

        Assert.False(vm.OfficialExportBlocked);
        Assert.NotNull(vm.ReferenceDateSelection);
        Assert.True(vm.ReferenceDateSelection.IsExplicit);
        Assert.Equal(new DateOnly(2025, 6, 30), vm.ReferenceDateSelection.Date);
        Assert.Contains("تاريخ محدد", vm.ReferenceDateLabel);
        Assert.Equal("1 نتيجة جاهزة", vm.StatusMessage);

        StudentResultRow row = Assert.Single(vm.Results);
        Assert.False(row.IsIncomplete);
        Assert.Equal("15.00", row.GeneralText);
        Assert.Equal("ناجح", row.PassingText);
    }

    [Fact]
    public async Task InvalidReferenceDateDoesNotSilentlyUseDefaultDate()
    {
        var vm = ViewModel(new ResultsGradeStore(), new RecordingErrorSink(), new ActiveRuleStore());
        vm.ReferenceDateText = "not-a-date";

        await vm.ComputeAsync();

        Assert.True(vm.OfficialExportBlocked);
        Assert.Null(vm.ReferenceDateSelection);
        Assert.Equal("تاريخ غير صالح", vm.ReferenceDateLabel);
        Assert.Empty(vm.Results);
    }

    private sealed class CalculationStore : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("The editor read is not a calculation read.");

        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default)
        {
            var grading = new RulePackageGrading(13, 20,
                [new RulePackageBand("all", "ميزة مستوردة", 0, 20)],
                [new RulePackageBand("all", "ملاحظة مستوردة", 0, 20)]);
            (int startYear, int endYear) = SchoolYearCalendar.ParseYears(schoolYear);
            var policy = new CalculationPolicy(42, 3, cycleCode, RulePackageFormat.SupportedAlgorithm,
                new DateOnly(startYear, 8, 1), new DateOnly(endYear, 7, 31), "custom", "memo", false, grading, referenceDate);
            return Task.FromResult<RuleSetPayload?>(new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 42, Revision = 3 },
                CalculationPolicy = policy,
                Coefficients =
                [
                    new CoefficientRuleRow { RuleSetId = 42, CycleCode = cycleCode, LevelCode = "*", StreamCode = "*", SubjectCode = "MATH", Coefficient = 1 },
                ],
            });
        }
    }

    private sealed class FakeSchoolYearProvider(string? activeYear = "2026/2027") : Pencil2.App.Common.Session.ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = activeYear;
        public event Action<string>? ActiveYearChanged;
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([ActiveYear ?? "2026/2027"]);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCycleProvider(string? activeCycle = CycleCodes.Collegial) : Pencil2.App.Common.Session.ICycleProvider
    {
        public string? ActiveCycle { get; set; } = activeCycle;
        public event Action<string>? ActiveCycleChanged;
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveCycle);
        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>>([]);
        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default)
        {
            ActiveCycle = cycleCode;
            ActiveCycleChanged?.Invoke(cycleCode);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void CycleCodeDefaultsToEmptyNotQualifiant()
    {
        var vm = new GradesResultsViewModel(new ResultsGradeStore(), new NullRuleStore(), new RecordingErrorSink());
        Assert.Equal(string.Empty, vm.CycleCode);
        Assert.NotEqual(CycleCodes.Qualifiant, vm.CycleCode);
    }

    [Fact]
    public async Task ActivateAsyncSeedsSchoolYearAndCycleCodeFromProviders()
    {
        var yearProvider = new FakeSchoolYearProvider("2026/2027");
        var cycleProvider = new FakeCycleProvider(CycleCodes.Collegial);
        var vm = new GradesResultsViewModel(
            new ResultsGradeStore(), new NullRuleStore(), new RecordingErrorSink(),
            schoolYears: yearProvider, cycles: cycleProvider);
        List<string?> changed = [];
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        await vm.ActivateAsync();

        Assert.Equal("2026/2027", vm.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, vm.CycleCode);
        Assert.Contains(nameof(vm.SchoolYear), changed);
        Assert.Contains(nameof(vm.CycleCode), changed);
    }
}
