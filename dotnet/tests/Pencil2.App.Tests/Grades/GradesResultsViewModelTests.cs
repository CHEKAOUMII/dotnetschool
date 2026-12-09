using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Grades;
using Pencil2.App.Grades.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Application.Students;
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

    private sealed class ActiveRuleStore(IReadOnlyList<CoefficientRuleRow>? coefficients = null) : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(new RuleSetPayload
            {
                RuleSet = new StageRuleSet(),
                CalculationPolicy = CalculationPolicy.Legacy(1, 1, cycleCode),
                Coefficients = coefficients ?? [],
            });

        public Task<RuleSetPayload?> GetActiveAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(new RuleSetPayload { RuleSet = new StageRuleSet() });
    }

    private static GradesResultsViewModel ViewModel(
        IGradeStore grades,
        RecordingErrorSink sink,
        IStageRuleSetStore? rules = null,
        IMassarAverageComparisonService? massar = null) =>
        new(grades, rules ?? new NullRuleStore(), sink, clock: new FixedClock(), massarComparisonService: massar)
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
    public async Task ComputeCommandShowsAnnualAveragesForAllRecordedSubjects()
    {
        GradeRecord[] grades =
        [
            SubjectMark("S0001", "ARABIC", "1", "EXAM_1", 8),
            SubjectMark("S0001", "ARABIC", "1", "EXAM_2", 12),
            SubjectMark("S0001", "ARABIC", "2", "EXAM_1", 20),
            SubjectMark("S0001", "FRENCH", "1", "EXAM_1", 0),
            SubjectMark("S0001", "FRENCH", "2", "EXAM_1", null),
            SubjectMark("S0001", "MATH", "2", "EXAM_1", 18),
            SubjectMark("S0002", "MATH", "2", "EXAM_1", 12),
        ];
        string[] subjectCodes = ["ARABIC", "FRENCH", "MATH"];
        var rules = new ActiveRuleStore(
            subjectCodes.Select(subject => new CoefficientRuleRow
            {
                CycleCode = CycleCodes.Collegial, LevelCode = "1APIC", StreamCode = "*",
                SubjectCode = subject, Coefficient = 1,
            }).ToArray());
        var store = new ResultsGradeStore { Page = new GradePage { Rows = grades, Total = grades.Length } };
        await WpfTestApp.Run<Task>(async () =>
        {
            using GradesResultsViewModel viewModel = ViewModel(store, new RecordingErrorSink(), rules);
            await ((IAsyncRelayCommand)viewModel.ComputeCommand).ExecuteAsync(null);

            Assert.Equal(["اللغة العربية", "اللغة الفرنسية", "الرياضيات"], viewModel.SubjectColumns);
            StudentResultRow first = viewModel.Results.Single(row => row.StudentCode == "S0001");
            Assert.Equal("5.00", first.Term1Text);
            Assert.Equal("19.00", first.Term2Text);
            Assert.Equal("12.00", first.GeneralText);
            Assert.Equal(new double?[] { 15, 0, 18 }, first.SubjectAverages);
            StudentResultRow second = viewModel.Results.Single(row => row.StudentCode == "S0002");
            Assert.Equal(new double?[] { null, null, 12 }, second.SubjectAverages);

            var view = new GradesResultsView { DataContext = viewModel };
            var grid = Assert.IsType<DataGrid>(view.FindName("ResultsGrid"));
            DataGridTextColumn math = Assert.Single(grid.Columns.OfType<DataGridTextColumn>(),
                column => column.Header is TextBlock { Text: "الرياضيات" });
            var cell = new TextBlock { DataContext = first };
            BindingOperations.SetBinding(cell, TextBlock.TextProperty, math.Binding);
            Assert.Equal("18.00", cell.Text);

            view.Measure(new Size(760, 800));
            view.Arrange(new Rect(0, 0, 760, 800));
            view.UpdateLayout();
            var scrollViewer = Assert.IsType<ScrollViewer>(grid.Template.FindName("DG_ScrollViewer", grid));
            Assert.Equal(Visibility.Visible, scrollViewer.ComputedHorizontalScrollBarVisibility);
            view.SortSubjectColumn(grid, new DataGridSortingEventArgs(math));
            Assert.Same(second, grid.Items[0]);
            view.DataContext = null;
        });
    }

    private static GradeRecord SubjectMark(string student, string subject, string semester, string assessment, double? mark) => new()
    {
        StudentCode = student,
        SubjectCode = subject,
        Subject = SubjectCatalog.GetLabel(subject) ?? subject,
        Semester = semester,
        Assessment = assessment,
        Grade = mark,
        Absence = mark.HasValue ? null : GradeValues.JustifiedAbsence,
        Section = "1APIC-1",
        SchoolYear = "2025/2026",
        CycleCode = CycleCodes.Collegial,
    };

    [Fact]
    public async Task MassarDifferencesFilterRetainsSubjectDifferencesWithAnEqualTermAverage()
    {
        var comparison = new DeferredMassarComparison();
        using GradesResultsViewModel viewModel = ViewModel(
            new ResultsGradeStore(), new RecordingErrorSink(), massar: comparison);
        comparison.Complete(MassarReport());

        await viewModel.CompareMassarFileAsync("synthetic.xlsx");
        viewModel.MassarComparisonDifferencesOnly = true;

        Assert.True(viewModel.IsMassarComparisonReportVisible);
        MassarComparisonRowViewModel row = Assert.Single(viewModel.VisibleMassarComparisonRows);
        Assert.Equal(0, row.Delta);
        Assert.Equal("فرق في معدلات المواد", row.StatusText);
        Assert.Equal(2, Assert.Single(row.Subjects).Delta);
    }

    [Fact]
    public async Task MassarGridShowsBothSourcesAndHighlightsSubjectDifferences()
    {
        await WpfTestApp.Run<Task>(async () =>
        {
            var comparison = new DeferredMassarComparison();
            MassarAverageComparisonReport report = MassarReport();
            comparison.Complete(report with
            {
                Rows =
                [
                    report.Rows[0] with
                    {
                        Subjects = [new("ARABIC", "اللغة العربية", 10, 10, MassarAverageComparisonStatus.Match, null)],
                    },
                    report.Rows[1] with
                    {
                        Subjects =
                        [
                            new("FRENCH", "اللغة الفرنسية", 0, null, MassarAverageComparisonStatus.MissingReference, null),
                            report.Rows[1].Subjects[0],
                        ],
                    },
                ],
            });
            using GradesResultsViewModel viewModel = ViewModel(
                new ResultsGradeStore(), new RecordingErrorSink(), massar: comparison);
            var view = new GradesResultsView { DataContext = viewModel };
            var grid = Assert.IsType<DataGrid>(view.FindName("MassarComparisonGrid"));

            await viewModel.CompareMassarFileAsync("synthetic.xlsx");
            view.Measure(new Size(1440, 800));
            view.Arrange(new Rect(0, 0, 1440, 800));
            view.UpdateLayout();

            DataGridColumn arabic = Assert.Single(grid.Columns, column => Equals(column.Header, "اللغة العربية"));
            DataGridColumn french = Assert.Single(grid.Columns, column => Equals(column.Header, "اللغة الفرنسية"));
            Assert.True(arabic.DisplayIndex < french.DisplayIndex);
            var matchingArabic = ReadPair(arabic, grid.Items[0]);
            var differentArabic = ReadPair(arabic, grid.Items[1]);
            var noFrench = ReadPair(french, grid.Items[0]);
            var missingMassar = ReadPair(french, grid.Items[1]);
            Assert.Equal(("10.00", "10.00", false), matchingArabic);
            Assert.Equal(("13.00", "11.00", true), differentArabic);
            Assert.Equal(("—", "—", false), noFrench);
            Assert.Equal(("0.00", "—", false), missingMassar);

            Assert.Equal(DataGridRowDetailsVisibilityMode.Collapsed, grid.RowDetailsVisibilityMode);
            viewModel.ShowMassarComparisonDetails = true;
            Assert.Equal(DataGridRowDetailsVisibilityMode.VisibleWhenSelected, grid.RowDetailsVisibilityMode);

            viewModel.SchoolYear = "2026/2027";
            Assert.DoesNotContain(arabic, grid.Columns);
            Assert.Equal(DataGridRowDetailsVisibilityMode.Collapsed, grid.RowDetailsVisibilityMode);
            view.DataContext = null;
        });

        static (string App, string Massar, bool Highlighted) ReadPair(DataGridColumn column, object row)
        {
            var presenter = Assert.IsType<ContentPresenter>(column.GetCellContent(row));
            DataTemplate template = presenter.ContentTemplate;
            var app = Assert.IsType<TextBlock>(template.FindName("AppAverage", presenter));
            var massar = Assert.IsType<TextBlock>(template.FindName("MassarAverage", presenter));
            return (app.Text, massar.Text, app.FontWeight == FontWeights.Bold);
        }
    }

    [Theory]
    [InlineData("1APIC-1", 9d)]
    [InlineData("", null)]
    public async Task MassarComparisonPrefersTheSelectedSectionThenASectionWithComparableAverages(
        string selectedSection, double? firstSectionAverage)
    {
        var comparison = new DeferredMassarComparison();
        using GradesResultsViewModel viewModel = ViewModel(
            new ResultsGradeStore(), new RecordingErrorSink(), massar: comparison);
        viewModel.SectionFilter = selectedSection;
        MassarAverageComparisonReport report = MassarReport();
        comparison.Complete(report with
        {
            Rows =
            [
                new("OTHER", "تلميذ آخر", "1APIC-2", "1APIC-2", "1APIC-2", 9, firstSectionAverage, 10, null,
                    firstSectionAverage.HasValue ? MassarAverageComparisonStatus.Difference
                        : MassarAverageComparisonStatus.MissingMarks, []),
                .. report.Rows,
            ],
        });

        await viewModel.CompareMassarFileAsync("synthetic.xlsx");

        Assert.Equal("1APIC-1", viewModel.MassarComparisonSectionFilter);
        Assert.Equal("2 من 2", viewModel.MassarComparisonVisibleCountText);
        Assert.All(viewModel.VisibleMassarComparisonRows, row => Assert.Equal(12, row.AppAverage));
        Assert.Equal(2, Assert.Single(viewModel.VisibleMassarComparisonRows[1].Subjects).Delta);

        viewModel.MassarComparisonSectionFilter = "1APIC-2";
        Assert.Equal("OTHER", Assert.Single(viewModel.VisibleMassarComparisonRows).StudentCode);
        Assert.Equal("1", viewModel.MassarComparisonMetrics[0].Value);
        viewModel.MassarComparisonSectionFilter = string.Empty;
        Assert.Equal(3, viewModel.VisibleMassarComparisonRows.Count);
    }

    [Fact]
    public async Task MassarReportFromPreviousSchoolYearIsDiscardedEvenIfReaderCompletesLate()
    {
        var comparison = new DeferredMassarComparison();
        using GradesResultsViewModel viewModel = ViewModel(
            new ResultsGradeStore(), new RecordingErrorSink(), massar: comparison);

        Task pending = viewModel.CompareMassarFileAsync("synthetic.xlsx");
        viewModel.SchoolYear = "2026/2027";
        comparison.Complete(MassarReport());
        await pending;

        Assert.False(viewModel.IsMassarComparisonBusy);
        Assert.False(viewModel.HasMassarComparisonReport);
        Assert.Empty(viewModel.VisibleMassarComparisonRows);
    }

    private static MassarAverageComparisonReport MassarReport() => new(
        "synthetic.xlsx", "2025/2026", CycleCodes.Collegial, 1, null,
        [
            new("S0001", "تلميذ 1", "1APIC-1", "1APIC-1", "1APIC-1", 9, 12, 12, 12,
                MassarAverageComparisonStatus.Match, []),
            new("S0002", "تلميذ 2", "1APIC-1", "1APIC-1", "1APIC-1", 10, 12, 12, 12,
                MassarAverageComparisonStatus.Difference,
                [new("ARABIC", "اللغة العربية", 13, 11, MassarAverageComparisonStatus.Difference, null)]),
        ]);

    private sealed class DeferredMassarComparison : IMassarAverageComparisonService
    {
        private readonly TaskCompletionSource<MassarAverageComparisonReport> completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Complete(MassarAverageComparisonReport report) => completion.SetResult(report);

        public Task<MassarAverageComparisonReport> CompareAsync(
            MassarAverageComparisonRequest request, CancellationToken ct = default) => completion.Task;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoricalYearListsScopedLevelsAndSectionsEvenWhenNoResultsAreAvailable(bool gradeReadFails)
    {
        var grades = new ResultsGradeStore
        {
            ReadError = gradeReadFails ? new IOException("Grade database unavailable") : null,
        };
        var rules = new NullRuleStore();
        var calculation = new ClassResultsCalculationService(grades, rules,
            sectionLevels: new HistoricalSectionLevels(), clock: new FixedClock());
        using var vm = new GradesResultsViewModel(grades, rules, new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider("2024/2025"), cycles: new FakeCycleProvider(),
            calculationService: calculation);

        await vm.ActivateAsync();

        Assert.Empty(vm.VisibleResults);
        Assert.StartsWith(gradeReadFails ? "تعذر تحميل جميع النقط" : "لا توجد نقط للمراقبة المستمرة", vm.EmptyResultsText);
        Assert.Equal([string.Empty, "1AC", "2AC"], vm.LevelOptions.Select(option => option.Value));
        Assert.Equal([string.Empty, "1APIC-1", "2APIC-1"], vm.SectionOptions.Select(option => option.Value));

        vm.LevelFilter = "2AC";

        Assert.Equal([string.Empty, "2APIC-1"], vm.SectionOptions.Select(option => option.Value));

        grades.ReadError = null;
        grades.Page = new GradePage
        {
            Total = 1,
            Rows = [new GradeRecord
            {
                SchoolYear = "2024/2025", CycleCode = CycleCodes.Collegial, StudentCode = "S0001",
                Section = "1APIC-1", Subject = "الرياضيات", Semester = "1", Assessment = "EXAM_1", Grade = 15,
            }],
        };

        await ((IAsyncRelayCommand)vm.ComputeCommand).ExecuteAsync(null);

        Assert.Empty(vm.VisibleResults);
        vm.LevelFilter = "1AC";
        vm.SectionFilter = "1APIC-1";
        Assert.Equal("S0001", Assert.Single(vm.VisibleResults).StudentCode);
    }

    private sealed class HistoricalSectionLevels : ISectionLevelProvider
    {
        public Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Assert.Equal("2024/2025", schoolYear);
            Assert.Equal(CycleCodes.Collegial, cycleCode);
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>
            {
                ["1APIC-1"] = "1AC",
                ["2APIC-1"] = "2AC",
            });
        }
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
    public async Task ZeroExamFilterUsesTheDeduplicatedContinuousAssessmentRecords()
    {
        using var vm = ViewModel(new ResultsGradeStore
        {
            Page = new GradePage
            {
                Rows =
                [
                    new GradeRecord { StudentCode = "ZERO", Section = "1APIC-1", Subject = "الرياضيات", Assessment = "EXAM_1", Semester = "1", Grade = 0 },
                    new GradeRecord { Id = 1, StudentCode = "UPDATED", Section = "1APIC-1", Subject = "الرياضيات", Assessment = "EXAM_1", Semester = "1", Grade = 0 },
                    new GradeRecord { Id = 2, StudentCode = "UPDATED", Section = "1APIC-1", Subject = "الرياضيات", Assessment = "EXAM_1", Semester = "1", Grade = 16 },
                    new GradeRecord { StudentCode = "OTHER", Section = "2APIC-1", Subject = "الرياضيات", Assessment = "ACTIVITIES", Semester = "1", Grade = 0 },
                ],
            },
        }, new RecordingErrorSink(), new CalculationStore());

        await vm.ComputeAsync();

        Assert.Equal(1, vm.ZeroStudentCount);
        Assert.Equal("3 من 3", vm.VisibleCountText);
        vm.SectionFilter = "1APIC-1";
        Assert.Equal("2 من 2", vm.VisibleCountText);
        vm.ZeroOnly = true;
        var zero = Assert.Single(vm.VisibleResults);
        Assert.Equal("ZERO", zero.StudentCode);
        Assert.Equal("1", Assert.Single(zero.ZeroAssessments).Semester);
        Assert.Equal("1 من 2", vm.VisibleCountText);

        vm.SearchText = "updated";
        Assert.Empty(vm.VisibleResults);
        vm.ZeroOnly = false;
        Assert.Equal("UPDATED", Assert.Single(vm.VisibleResults).StudentCode);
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
