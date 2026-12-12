using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Grades;
using Pencil2.App.Grades.Documents;
using Pencil2.App.Grades.Views;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Staff;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.UI.Controls;
using Xunit;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Tests.Grades;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class PeriodicGradeSheetsViewModelTests
{
    [Fact]
    public async Task TeacherSelectionAndManualExamCountEnableVisibleWorksheetPreview()
    {
        await WpfTestApp.Run(async () =>
        {
            const string year = "2025/2026";
            const string section = "3APIC-2";
            var service = new PeriodicGradeSheetService(
                new FakeStudentRepository([new Student { Code = "A1", FullName = "أحمد", Section = section, SchoolYear = year, CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active }]),
                new FakeSectionStore([
                    new Section { SectionCode = section, RawName = section, LevelCode = "3APIC", CycleCode = CycleCodes.Collegial, SchoolYear = year },
                    new Section { SectionCode = "3APIC-5", RawName = "3APIC-5", LevelCode = "3APIC", CycleCode = CycleCodes.Collegial, SchoolYear = year },
                ]),
                new FakeRuleStore(null),
                new FakeActorProvider(CycleCodes.Collegial),
                teachers: new FakeTeacherRepository([new Teacher { Id = 7, SchoolYear = year, FullName = "أستاذ" }]),
                timetable: new FakeTimetableReader("الفلسفة"));
            using var vm = new PeriodicGradeSheetsViewModel(service, new RecordingErrorSink(),
                schoolYears: new FakeSchoolYearProvider(year), cycles: new FakeCycleProvider(CycleCodes.Collegial));
            var view = new PeriodicGradeSheetsView { DataContext = vm };
            using var source = new HwndSource(new HwndSourceParameters("Periodic grade sheet")
            {
                Width = 1280,
                Height = 800,
                WindowStyle = unchecked((int)0x80000000),
            }) { RootVisual = view };
            await vm.ActivateAsync();
            await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

            var levelPicker = Assert.IsType<LookupPicker>(view.FindName("LevelPicker"));
            var sectionPicker = Assert.IsType<LookupPicker>(view.FindName("SectionPicker"));
            var semesterPicker = Assert.IsType<ComboBox>(view.FindName("SemesterPicker"));
            var teacherPicker = Assert.IsType<LookupPicker>(view.FindName("TeacherPicker"));
            var examCountInput = Assert.IsType<TextBox>(view.FindName("ExamCountInput"));
            var previewButton = Assert.IsType<Button>(view.FindName("PreviewButton"));
            Assert.False(sectionPicker.IsEnabled);
            Assert.False(previewButton.IsEnabled);

            levelPicker.SetCurrentValue(LookupPicker.SelectedValueProperty, "3APIC");
            sectionPicker.SetCurrentValue(LookupPicker.SelectedValueProperty, "3APIC-5");
            teacherPicker.SetCurrentValue(LookupPicker.SelectedValueProperty, "7");
            Assert.Equal(section, sectionPicker.SelectedValue);
            semesterPicker.SetCurrentValue(ComboBox.SelectedValueProperty, "2");
            Assert.True(examCountInput.IsEnabled);
            Assert.False(previewButton.IsEnabled);

            examCountInput.SetCurrentValue(TextBox.TextProperty, "٢");
            Assert.True(previewButton.IsEnabled);
            await Assert.IsAssignableFrom<IAsyncRelayCommand>(previewButton.Command).ExecuteAsync(null);
            await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

            var worksheet = Assert.IsType<DataGrid>(view.FindName("WorksheetGrid"));
            Assert.True(worksheet.IsVisible);
            Assert.Equal("A1", Assert.IsType<PeriodicGradeSheetStudentRow>(Assert.Single(worksheet.Items)).StudentCode);
            Assert.Contains(worksheet.Columns, column => Equals(column.Header, "الفرض 2"));
            Assert.Equal("2", vm.CurrentSheet?.SemesterCode);
        });
    }

    [Theory]
    [InlineData("اللغة الفرنسية", "FRENCH", "4")]
    [InlineData("الفلسفة", "PHILOSOPHY", "")]
    public async Task SelectingTeacherUsesScheduledSectionAndSuggestsOnlyAnAvailableExamCount(
        string timetableSubject, string subjectCode, string examCount)
    {
        const string year = "2025/2026";
        var sections = new FakeSectionStore(
        [
            new Section { SectionCode = "3APIC-1", RawName = "القسم الأول", LevelCode = "3APIC", CycleCode = CycleCodes.Collegial, SchoolYear = year },
            new Section { SectionCode = "3APIC-2", RawName = "القسم الثاني", LevelCode = "3APIC", CycleCode = CycleCodes.Collegial, SchoolYear = year },
            new Section { SectionCode = "2APIC-1", RawName = "2APIC-1", LevelCode = "2APIC", CycleCode = CycleCodes.Collegial, SchoolYear = year },
        ]);
        var service = new PeriodicGradeSheetService(
            new FakeStudentRepository([]), sections, new FakeRuleStore(FrenchRules()),
            new FakeActorProvider(CycleCodes.Collegial),
            teachers: new FakeTeacherRepository([new Teacher { Id = 7, SchoolYear = year, FullName = "أستاذ" }]),
            timetable: new FakeTimetableReader(timetableSubject));
        using var vm = new PeriodicGradeSheetsViewModel(service, new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(year), cycles: new FakeCycleProvider(CycleCodes.Collegial));
        await vm.ActivateAsync();
        vm.SelectedLevelCode = "3APIC";
        Assert.Equal(2, vm.SectionOptions.Count);
        vm.SelectedSectionCode = "3APIC-1";
        vm.SelectedSemester = PeriodicGradeSheetConstants.Semester2;
        vm.ExamCountText = "2";

        vm.SelectedTeacherKey = "7";

        Assert.Equal("3APIC-2", vm.SelectedSectionCode);
        Assert.Equal("3APIC-2", Assert.Single(vm.SectionOptions).Value);
        Assert.Equal(subjectCode, vm.SelectedSubjectCode);
        Assert.Equal(examCount, vm.ExamCountText);
        Assert.Equal(examCount.Length > 0, vm.GeneratePreviewCommand.CanExecute(null));

        vm.SelectedLevelCode = "2APIC";
        vm.SelectedSectionCode = "2APIC-1";
        Assert.Equal("2APIC-1", vm.SelectedSectionCode);
        Assert.Equal(PeriodicGradeSheetsViewModel.GeneralOptionValue, vm.SelectedSubjectCode);
        Assert.Empty(vm.ExamCountText);
        vm.ExamCountText = "3";
        Assert.True(vm.GeneratePreviewCommand.CanExecute(null));
    }

    [Fact]
    public async Task ChangingYearOrSectionAfterPreviewRegeneratesBeforeOutput()
    {
        var students = new FakeStudentRepository(
        [
            new Student { Id = 1, Code = "A1", FullName = "تلميذ 2025", Section = "3APIC-1", SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
            new Student { Id = 2, Code = "B1", FullName = "تلميذ 2026", Section = "3APIC-1", SchoolYear = "2026/2027", CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
            new Student { Id = 3, Code = "C1", FullName = "تلميذ القسم 2", Section = "3APIC-2", SchoolYear = "2026/2027", CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
        ]);
        var sections = new FakeSectionStore(
        [
            new Section { SectionCode = "3APIC-1", RawName = "3APIC-1", CycleCode = CycleCodes.Collegial, LevelCode = "3APIC", SchoolYear = "2025/2026" },
            new Section { SectionCode = "3APIC-1", RawName = "3APIC-1", CycleCode = CycleCodes.Collegial, LevelCode = "3APIC", SchoolYear = "2026/2027" },
            new Section { SectionCode = "3APIC-2", RawName = "3APIC-2", CycleCode = CycleCodes.Collegial, LevelCode = "3APIC", SchoolYear = "2026/2027" },
        ]);
        var service = new PeriodicGradeSheetService(
            students,
            sections,
            new FakeRuleStore(null),
            new FakeActorProvider(CycleCodes.Collegial),
            clock: new FakeTimeProvider(new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero)));

        var yearProvider = new FakeSchoolYearProvider("2025/2026");
        var cycleProvider = new FakeCycleProvider(CycleCodes.Collegial);
        var printer = new RecordingPrintService();
        var exporter = new RecordingExcelExporter();

        using var vm = new PeriodicGradeSheetsViewModel(
            service,
            new RecordingErrorSink(),
            printer: printer,
            excelExporter: exporter,
            schoolYears: yearProvider,
            cycles: cycleProvider,
            pickExcelSavePath: _ => "C:\\temp\\out.xlsx");

        await vm.ActivateAsync();
        vm.SelectedLevelCode = "3APIC";
        vm.SelectedSectionCode = "3APIC-1";
        vm.SelectedSemester = PeriodicGradeSheetConstants.Semester1;
        vm.ExamCountText = "٢";
        bool? canOutputAfterNotification = null;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.CanOutput))
            {
                canOutputAfterNotification = vm.CanOutput;
            }
        };
        await vm.GeneratePreviewAsync();

        Assert.NotNull(vm.CurrentSheet);
        Assert.Equal("2025/2026", vm.CurrentSheet.SchoolYear);
        Assert.Equal(2, vm.CurrentSheet.ExamCount);
        Assert.True(canOutputAfterNotification);
        Assert.Single(vm.PreviewStudents);
        Assert.Equal("A1", vm.PreviewStudents[0].StudentCode);

        // Switch session school year -> stale preview cleared; Print regenerates fresh 2026/2027 sheet.
        yearProvider.SetCurrent("2026/2027");
        await vm.ReloadContextAsync();
        Assert.Null(vm.CurrentSheet);

        vm.SelectedLevelCode = "3APIC";
        vm.SelectedSectionCode = "3APIC-2";
        vm.SelectedSemester = PeriodicGradeSheetConstants.Semester1;
        vm.ExamCountText = "2";
        await vm.PrintCommand.ExecuteAsync(null);

        Assert.NotNull(printer.LastSheet);
        Assert.Equal("2026/2027", printer.LastSheet.SchoolYear);
        Assert.Equal("3APIC-2", printer.LastSheet.Section);
        Assert.Equal("C1", Assert.Single(printer.LastSheet.Students).StudentCode);

        // Switching section again and exporting Excel also regenerates fresh context.
        vm.SelectedSectionCode = "3APIC-1";
        vm.ExamCountText = "2";
        await vm.ExportExcelCommand.ExecuteAsync(null);

        Assert.NotNull(exporter.LastSheet);
        Assert.Equal("2026/2027", exporter.LastSheet.SchoolYear);
        Assert.Equal("3APIC-1", exporter.LastSheet.Section);
        Assert.Equal("B1", Assert.Single(exporter.LastSheet.Students).StudentCode);
    }

    [Fact]
    public async Task EmptyClassShowsEmptyStateAndBlocksPrintingOrExport()
    {
        var sections = new FakeSectionStore(
        [
            new Section { SectionCode = "EMPTY-1", RawName = "EMPTY-1", CycleCode = CycleCodes.Collegial, LevelCode = "1APIC", SchoolYear = "2025/2026" },
        ]);
        var service = new PeriodicGradeSheetService(
            new FakeStudentRepository([]),
            sections,
            new FakeRuleStore(null),
            new FakeActorProvider(CycleCodes.Collegial));

        var printer = new RecordingPrintService();
        var exporter = new RecordingExcelExporter();
        using var vm = new PeriodicGradeSheetsViewModel(
            service,
            new RecordingErrorSink(),
            printer: printer,
            excelExporter: exporter,
            schoolYears: new FakeSchoolYearProvider("2025/2026"),
            cycles: new FakeCycleProvider(CycleCodes.Collegial),
            pickExcelSavePath: _ => "C:\\temp\\out.xlsx");

        await vm.ActivateAsync();
        vm.SelectedLevelCode = "1APIC";
        vm.SelectedSectionCode = "EMPTY-1";
        vm.SelectedSemester = PeriodicGradeSheetConstants.Semester1;
        vm.ExamCountText = "2";
        await vm.GeneratePreviewAsync();

        Assert.True(vm.IsEmptyClass);
        Assert.True(vm.IsPreviewEmpty);
        Assert.False(vm.CanOutput);
        Assert.False(vm.CanExportExcel);

        await vm.PrintAsync();
        await vm.ExportExcelAsync();
        Assert.Null(printer.LastSheet);
        Assert.Null(exporter.LastSheet);
    }

    [Fact]
    public async Task SwitchingToGeneralOrMissingRuleSubjectClearsStaleExamCount()
    {
        var sections = new FakeSectionStore(
        [
            new Section { SectionCode = "3APIC-1", RawName = "3APIC-1", CycleCode = CycleCodes.Collegial, LevelCode = "3APIC", SchoolYear = "2025/2026" },
        ]);
        var service = new PeriodicGradeSheetService(
            new FakeStudentRepository([]),
            sections,
            new FakeRuleStore(FrenchRules()),
            new FakeActorProvider(CycleCodes.Collegial));

        using var vm = new PeriodicGradeSheetsViewModel(
            service,
            new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider("2025/2026"),
            cycles: new FakeCycleProvider(CycleCodes.Collegial));

        await vm.ActivateAsync();
        vm.SelectedLevelCode = "3APIC";
        vm.SelectedSectionCode = "3APIC-1";
        vm.SelectedSemester = PeriodicGradeSheetConstants.Semester1;
        Assert.Equal(string.Empty, vm.ExamCountText);
        Assert.False(vm.CanGenerate);

        // Select rule-backed subject -> suggests 4 exams.
        vm.SelectedSubjectCode = "FRENCH";
        await vm.RefreshExamCountSuggestionAsync();
        Assert.Equal("4", vm.ExamCountText);
        Assert.True(vm.CanGenerate);

        // Switch to subject without a rule -> clears stale 4 and requires explicit entry.
        vm.SelectedSubjectCode = "PHILOSOPHY";
        await vm.RefreshExamCountSuggestionAsync();
        Assert.Equal(string.Empty, vm.ExamCountText);
        Assert.False(vm.CanGenerate);

        // Restore rule-backed subject, then reset to general blank sheet -> clears stale count.
        vm.SelectedSubjectCode = "FRENCH";
        await vm.RefreshExamCountSuggestionAsync();
        Assert.Equal("4", vm.ExamCountText);

        vm.ResetToGeneralSheetCommand.Execute(null);
        Assert.Equal(PeriodicGradeSheetsViewModel.GeneralOptionValue, vm.SelectedSubjectCode);
        Assert.Equal(string.Empty, vm.ExamCountText);
        Assert.False(vm.CanGenerate);

        vm.ExamCountText = "3";
        Assert.True(vm.CanGenerate);
    }

    private static RuleSetPayload FrenchRules() => new()
    {
        RuleSet = new StageRuleSet { Id = 1, SchoolYear = "2025/2026", Revision = 1, Status = RuleSetStatuses.Active },
        ExamCounts =
        [
            new ExamCountRuleRow
            {
                Id = 1,
                RuleSetId = 1,
                CycleCode = CycleCodes.Collegial,
                LevelCode = "3APIC",
                SubjectCode = "FRENCH",
                ExamCount = 4,
                Source = RuleSource.Official,
            },
        ],
    };

    private sealed class FakeTimetableReader(string subject) : IStaffTimetableReader
    {
        public Task<bool> HasTimetableDataAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(schoolYear == "2025/2026" && cycleCode == CycleCodes.Collegial);

        public async Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
            int? teacherId, string teacherName, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            teacherId == 7 && await HasTimetableDataAsync(schoolYear, cycleCode, ct)
                ?
                [
                    new(DayOfWeek.Monday, DayPeriod.Morning, "H1", 1, "القسم الثاني:G1", subject, "7"),
                    new(DayOfWeek.Tuesday, DayPeriod.Morning, "H2", 2, "3APIC-2:G2", subject, "7"),
                ]
                : [];
    }

    private sealed class FakeTeacherRepository(IReadOnlyList<Teacher> teachers) : ITeacherRepository
    {
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            teachers.Where(teacher => teacher.SchoolYear == schoolYear).ToArray();
        public Teacher? Find(int id, CancellationToken ct = default) => teachers.FirstOrDefault(teacher => teacher.Id == id);
        public int Add(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void Update(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void SoftDelete(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class FakeActorProvider(string cycle) : IActorProvider
    {
        public ActorContext Current { get; } = new(1, cycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur }, "admin");
    }

    private sealed class FakeSchoolYearProvider(string activeYear) : ISchoolYearProvider
    {
        private string _active = activeYear;
        public event Action<string>? ActiveYearChanged;
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([_active]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(_active);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            _active = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
        public void SetCurrent(string year) => _active = year;
    }

    private sealed class FakeCycleProvider(string activeCycle) : ICycleProvider
    {
        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string, string, bool, string)>>([]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(activeCycle);
        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class RecordingPrintService : IPeriodicGradeSheetPrintService
    {
        public PeriodicGradeSheetDocumentData? LastSheet { get; private set; }
        public Task PrintAsync(PeriodicGradeSheetDocumentData sheet, bool showSeal = false, CancellationToken ct = default)
        {
            LastSheet = sheet;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingExcelExporter : IPeriodicGradeSheetExcelExporter
    {
        public PeriodicGradeSheetDocumentData? LastSheet { get; private set; }
        public Task ExportAsync(PeriodicGradeSheetDocumentData sheet, string filePath, string? schoolName = null, CancellationToken ct = default)
        {
            LastSheet = sheet;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSectionStore(IReadOnlyList<Section> sections) : ISectionStore
    {
        public Task<IReadOnlyList<Section>> ListActiveByYearAndCycleAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Section>>(sections
                .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.IsActive)
                .ToList());
        public Task<IReadOnlyList<SectionAlias>> ListAliasesByCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SectionAlias>>([]);
    }

    private sealed class FakeRuleStore(RuleSetPayload? payload) : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(payload);
        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) => Task.FromResult(payload);
    }

    private sealed class FakeStudentRepository(IReadOnlyList<Student> students) : IStudentRepository
    {
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(students
                .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.Status == StudentStatus.Active)
                .ToList());
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(students
                .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
                .ToList());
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
}
