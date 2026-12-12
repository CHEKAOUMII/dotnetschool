using System.Globalization;
using Pencil2.App.Common.Session;
using Pencil2.App.Grades;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Grades;

public sealed class ContinuousAssessmentMarksViewModelTests
{
    [Fact]
    public async Task ChangingTheSubjectIgnoresAStaleSheet()
    {
        var grades = new WaitingGrades();
        using var vm = ViewModel(grades, [Pupil("M1", "سلمى")]);
        await vm.ActivateAsync();
        vm.SelectedSection = "1APIC-1";
        await vm.PendingLoad;
        vm.SelectedSemester = "1";
        await vm.PendingLoad;

        grades.DelayNext = true;
        vm.SelectedSubject = "ARABIC";
        Task stale = vm.PendingLoad;
        await grades.Arrived.WaitAsync();
        vm.SelectedSubject = "MATH";
        Task current = vm.PendingLoad;
        await grades.Arrived.WaitAsync();

        Assert.Empty(vm.VisibleRows);
        grades.Complete(0, [Grade("M1", "ARABIC", 18)]);
        grades.Complete(1, [Grade("M1", "MATH", 7)]);
        await Task.WhenAll(stale, current);

        ContinuousAssessmentMarksRowViewModel row = Assert.Single(vm.VisibleRows);
        Assert.Equal("7.00", row["EXAM_1"]);
        Assert.DoesNotContain("18.00", row["EXAM_1"]);
    }

    [Fact]
    public async Task SearchKeepsAStudentByCodeOrName()
    {
        var grades = new WaitingGrades();
        using var vm = ViewModel(grades,
        [
            Pupil("A10", "سارة العلمي"),
            Pupil("A95", "آدم البركاوي"),
        ]);
        await vm.ActivateAsync();
        vm.SelectedSection = "1APIC-1";
        await vm.PendingLoad;
        vm.SelectedSemester = "1";
        vm.SelectedSubject = "ARABIC";
        await vm.PendingLoad;

        vm.SearchText = "a95";
        Assert.Equal(["A95"], vm.VisibleRows.Select(row => row.StudentCode).ToArray());

        vm.SearchText = "سارة";
        Assert.Equal(["A10"], vm.VisibleRows.Select(row => row.StudentCode).ToArray());
    }

    [Fact]
    public async Task AssessmentSelectionNarrowsColumnsWithoutRecalculatingTheSubjectAverage()
    {
        GradeRecord second = Grade("M1", "ARABIC", 16);
        second.Assessment = "EXAM_2";
        var grades = new WaitingGrades { Rows = [Grade("M1", "ARABIC", 12), second] };
        using var vm = ViewModel(grades, [Pupil("M1", "سلمى")]);
        await vm.ActivateAsync();
        vm.SelectedSection = "1APIC-1";
        vm.SelectedSemester = "1";
        vm.SelectedSubject = "ARABIC";
        Task sheetLoad = vm.PendingLoad;
        await sheetLoad;

        vm.SelectedAssessment = "EXAM_2";
        Assert.Equal("EXAM_2", Assert.Single(vm.Columns).Key);
        Assert.Equal("16.00", Assert.Single(vm.VisibleRows)["EXAM_2"]);
        Assert.Equal(14, Assert.Single(vm.VisibleRows).Average);
        Assert.Equal("ARABIC", vm.SelectedSubject);
        Assert.Same(sheetLoad, vm.PendingLoad);

        vm.SelectedAssessment = string.Empty;
        Assert.Equal(["EXAM_1", "EXAM_2"], vm.Columns.Select(column => column.Key));
        Assert.Equal(14, Assert.Single(vm.VisibleRows).Average);
    }

    [Fact]
    public async Task SortPlacesTenAfterNineAndKeepsAbsenceAfterMarks()
    {
        var grades = new WaitingGrades
        {
            Rows =
            [
                Grade("A10", "ARABIC", 10),
                Grade("A95", "ARABIC", 9.5),
                Grade("A00", "ARABIC", 0),
                new GradeRecord
                {
                    StudentCode = "AAB",
                    SubjectCode = "ARABIC",
                    Subject = "اللغة العربية",
                    Assessment = "EXAM_1",
                    Absence = GradeValues.JustifiedAbsence,
                    Semester = "1",
                    SchoolYear = "2026/2027",
                    CycleCode = CycleCodes.Collegial,
                },
            ],
        };
        using var vm = ViewModel(grades,
        [
            Pupil("A10", "ياء"),
            Pupil("A95", "ألف"),
            Pupil("A00", "ميم"),
            Pupil("AAB", "باء"),
            Pupil("AEM", "تاء"),
        ]);
        await vm.ActivateAsync();
        vm.SelectedSection = "1APIC-1";
        await vm.PendingLoad;
        vm.SelectedSemester = "1";
        vm.SelectedSubject = "ARABIC";
        await vm.PendingLoad;

        vm.ApplySort("EXAM_1", descending: false);
        Assert.Equal(["A00", "A95", "A10", "AAB", "AEM"], vm.VisibleRows.Select(row => row.StudentCode).ToArray());
        Assert.Equal("0.00", vm.VisibleRows[0]["EXAM_1"]);
        Assert.Equal("9.50", vm.VisibleRows[1]["EXAM_1"]);
        Assert.Equal("10.00", vm.VisibleRows[2]["EXAM_1"]);
        Assert.Equal("غياب مبرر", vm.VisibleRows[3]["EXAM_1"]);
        Assert.Equal("—", vm.VisibleRows[4]["EXAM_1"]);

        vm.ApplySort("EXAM_1", descending: true);
        Assert.Equal(["A10", "A95", "A00", "AAB", "AEM"], vm.VisibleRows.Select(row => row.StudentCode).ToArray());
    }

    [Fact]
    public void TheMarksPageSitsBesideTheAveragesPage()
    {
        string[] results = SidebarMenu.Sections.Single(section => section.Id == "results").PageIds.ToArray();
        int averages = Array.IndexOf(results, "grades-results");
        Assert.Equal("grades-continuous-assessment-marks", results[averages + 1]);
        Assert.Equal(
            typeof(ContinuousAssessmentMarksViewModel),
            PageRegistrations.Find("grades-continuous-assessment-marks")?.ViewModelType);
        Assert.Equal("grades-results", PageRegistrations.Find("grades-results")?.PageId);

        var localizer = new ResxLocalizer { CurrentCulture = new CultureInfo("ar") };
        Assert.Equal("معدلات المراقبة المستمرة", localizer.GetString("Nav.grades-results"));
        Assert.Equal("نقاط المراقبة المستمرة", localizer.GetString("Nav.grades-continuous-assessment-marks"));
        localizer.CurrentCulture = new CultureInfo("fr");
        Assert.Equal("Moyennes du contrôle continu", localizer.GetString("Nav.grades-results"));
        Assert.Equal("Notes du contrôle continu", localizer.GetString("Nav.grades-continuous-assessment-marks"));
    }

    [Fact]
    public async Task LevelZeroMentionFiltersAndMetricsMirrorResultsPageBehavior()
    {
        var grades = new WaitingGrades
        {
            Rows =
            [
                Grade("A1", "ARABIC", 17),
                Grade("A2", "ARABIC", 0),
                Grade("A3", "ARABIC", 12),
            ],
        };
        var sections = new MultiLevelSectionDouble();
        var rules = new ActivePolicyRuleDouble();
        using var vm = new ContinuousAssessmentMarksViewModel(
            new ContinuousAssessmentMarksService(
                grades,
                new StudentDouble(
                [
                    Pupil("A1", "سارة"),
                    Pupil("A2", "آدم"),
                    Pupil("A3", "مروان"),
                ]),
                sections,
                rules,
                new ActorDouble(CycleCodes.Qualifiant),
                clock: new ClockDouble()),
            new YearDouble(),
            new RecordingErrorSink());

        await vm.ActivateAsync();
        Assert.Equal([string.Empty, "1AC", "2AC"], vm.LevelOptions.Select(option => option.Key).ToArray());

        vm.SelectedLevel = "1AC";
        Assert.Equal([string.Empty, "1APIC-1"], vm.SectionOptions.Select(option => option.Key).ToArray());

        vm.SelectedSection = "1APIC-1";
        await vm.PendingLoad;
        vm.SelectedSemester = "1";
        vm.SelectedSubject = "ARABIC";
        await vm.PendingLoad;

        Assert.Equal(1, vm.ZeroStudentCount);
        Assert.Equal("3 من 3", vm.VisibleCountText);
        Assert.Equal(6, vm.Metrics.Count);
        Assert.Equal("3", vm.Metrics[0].Value);
        Assert.Equal("2", vm.Metrics[1].Value);
        Assert.Equal("1", vm.Metrics[2].Value);
        Assert.Equal("1", vm.Metrics[3].Value);
        Assert.Equal("9.67", vm.Metrics[4].Value);
        Assert.Equal("17.00", vm.Metrics[5].Value);
        Assert.Equal("0.00 /", vm.Metrics[5].Detail);

        vm.ZeroOnly = true;
        Assert.Equal(["A2"], vm.VisibleRows.Select(row => row.StudentCode).ToArray());
        Assert.Equal("1 من 3", vm.VisibleCountText);

        vm.ZeroOnly = false;
        vm.MentionFilter = "ممتاز";
        Assert.Equal(["A1"], vm.VisibleRows.Select(row => row.StudentCode).ToArray());

        vm.ClearSearchCommand.Execute(null);
        Assert.False(vm.ZeroOnly);
        Assert.Equal(string.Empty, vm.MentionFilter);
        Assert.Equal(3, vm.VisibleRows.Count);

        vm.SelectedLevel = "2AC";
        await vm.PendingLoad;
        Assert.Equal(string.Empty, vm.SelectedSection);
        Assert.Equal([string.Empty, "2APIC-1"], vm.SectionOptions.Select(option => option.Key).ToArray());
        Assert.Empty(vm.VisibleRows);
    }

    private static ContinuousAssessmentMarksViewModel ViewModel(WaitingGrades grades, IReadOnlyList<Student> students) =>
        new(
            new ContinuousAssessmentMarksService(
                grades,
                new StudentDouble(students),
                new SectionDouble(),
                new RuleDouble(),
                new ActorDouble(),
                clock: new ClockDouble()),
            new YearDouble(),
            new RecordingErrorSink());

    private static Student Pupil(string code, string name) => new()
    {
        Code = code,
        FullName = name,
        Section = "1APIC-1",
        Level = "1AC",
        SchoolYear = "2026/2027",
        CycleCode = CycleCodes.Collegial,
    };

    private static GradeRecord Grade(string student, string subject, double grade) => new()
    {
        StudentCode = student,
        SubjectCode = subject,
        Subject = subject == "MATH" ? "الرياضيات" : "اللغة العربية",
        Assessment = "EXAM_1",
        Grade = grade,
        Semester = "1",
        SchoolYear = "2026/2027",
        CycleCode = CycleCodes.Collegial,
    };

    private sealed class WaitingGrades : IGradeStore
    {
        private readonly List<TaskCompletionSource<GradePage>> _waiters = [];

        public List<GradeRecord> Rows { get; set; } = [];
        public bool DelayNext { get; set; }
        public SemaphoreSlim Arrived { get; } = new(0);

        public void Complete(int index, IReadOnlyList<GradeRecord> rows)
        {
            TaskCompletionSource<GradePage> waiter;
            lock (_waiters)
            {
                waiter = _waiters[index];
            }

            waiter.SetResult(new GradePage { Total = rows.Count, Rows = rows });
        }

        public Task<GradePage> ListScopedAsync(
            string schoolYear, string cycleCode, string? section, CancellationToken ct = default)
        {
            if (!DelayNext)
            {
                return Task.FromResult(new GradePage { Total = Rows.Count, Rows = Rows });
            }

            var waiter = new TaskCompletionSource<GradePage>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_waiters)
            {
                _waiters.Add(waiter);
            }

            Arrived.Release();
            return waiter.Task;
        }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new GradePage());

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Rows);

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class StudentDouble(IReadOnlyList<Student> students) : IStudentRepository
    {
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(students);

        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            ListByYearAsync(schoolYear, cycleCode, ct);

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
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
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class SectionDouble : ISectionStore
    {
        public Task<IReadOnlyList<Section>> ListActiveByYearAndCycleAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Section>>(
            [
                new Section
                {
                    SectionCode = "1APIC-1",
                    RawName = "1APIC-1",
                    SchoolYear = schoolYear,
                    CycleCode = cycleCode,
                    LevelCode = "1AC",
                },
            ]);

        public Task<IReadOnlyList<SectionAlias>> ListAliasesByCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SectionAlias>>([]);
    }

    private sealed class RuleDouble : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetForCalculationAsync(
            string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(null);

        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(null);
    }

    private sealed class ActorDouble(string cycle = CycleCodes.Collegial) : IActorProvider
    {
        public ActorContext Current { get; } = new(1, cycle, new HashSet<string> { Roles.Censeur });
    }

    private sealed class MultiLevelSectionDouble : ISectionStore
    {
        public Task<IReadOnlyList<Section>> ListActiveByYearAndCycleAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Section>>(
            [
                new Section
                {
                    SectionCode = "1APIC-1",
                    RawName = "1APIC-1",
                    SchoolYear = schoolYear,
                    CycleCode = cycleCode,
                    LevelCode = "1AC",
                },
                new Section
                {
                    SectionCode = "2APIC-1",
                    RawName = "2APIC-1",
                    SchoolYear = schoolYear,
                    CycleCode = cycleCode,
                    LevelCode = "2AC",
                },
            ]);

        public Task<IReadOnlyList<SectionAlias>> ListAliasesByCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SectionAlias>>([]);
    }

    private sealed class ActivePolicyRuleDouble : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetForCalculationAsync(
            string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                CalculationPolicy = CalculationPolicy.Legacy(1, 1, cycleCode),
            });

        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(null);
    }

    private sealed class ClockDouble : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(new DateOnly(2026, 12, 7), TimeOnly.MinValue, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class YearDouble : ISchoolYearProvider
    {
        public event Action<string>? ActiveYearChanged;
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>("2026/2027");
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["2026/2027"]);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }
}
