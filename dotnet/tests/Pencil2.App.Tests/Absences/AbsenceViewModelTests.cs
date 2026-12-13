using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Absences;
using Pencil2.App.Absences.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Correspondence;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Timetable;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Absences;

/// <summary>
/// H2: the absence/correspondence pages load their data on activation.
/// Task 16: load/save/failure/busy coverage for the four view-models.
/// </summary>
public sealed class AbsenceViewModelTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";

    private sealed class FakeYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = Year;
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([Year]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingNavigation : INavigationService
    {
        public string? CurrentPageId => "absence-students";
        public object? CurrentViewModel => null;
        public IReadOnlyCollection<string> RegisteredPageIds => ["absence-students", "settings-imports"];
        public string? LastPageId { get; private set; }
        public object? LastParameter { get; private set; }
        public event EventHandler<string>? Navigated;

        public void RegisterFactory(string pageId, Func<object> viewModelFactory) { }
        public Task<bool> CanLeaveAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
        {
            LastPageId = pageId;
            LastParameter = null;
            Navigated?.Invoke(this, pageId);
            return Task.FromResult(true);
        }
        public Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default)
        {
            LastPageId = pageId;
            LastParameter = parameter;
            Navigated?.Invoke(this, pageId);
            return Task.FromResult(true);
        }
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeStudentResolver : IAbsenceStudentResolver
    {
        public AbsenceStudentOwner? Owner { get; set; }

        public Task<AbsenceStudentOwner?> ResolveAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(Owner);

        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
            IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
            string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(keys.Select(_ => Owner).ToList());

        public Task<AbsenceStudentOwner?> FindByIdAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(Owner);
    }

    private sealed class FakeAbsenceRepository : IAbsenceRepository
    {
        public List<AbsenceDto> Rows { get; } = [];
        public List<AbsenceDay> DayRows { get; } = [];
        public List<StudentAbsenceSummaryDto> Summary { get; } = [];
        public List<Absence> Upserted { get; } = [];
        public List<long> DeletedIds { get; } = [];
        public List<string> DeletedYears { get; } = [];
        public bool ThrowOnRead { get; set; }
        public bool ThrowOnWrite { get; set; }
        public TaskCompletionSource? ReadGate { get; set; }

        public Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
            string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDay>>(DayRows);

        public async Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            if (ThrowOnRead)
            {
                throw new InvalidOperationException("absence store down");
            }

            if (ReadGate is not null)
            {
                await ReadGate.Task;
            }

            return Rows;
        }

        public Task<AbsenceStatsDto> GetStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            ThrowOnRead
                ? throw new InvalidOperationException("absence store down")
                : Task.FromResult(new AbsenceStatsDto(Rows.Sum(r => r.Hours), [], [], []));

        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            ThrowOnRead
                ? throw new InvalidOperationException("absence store down")
                : Task.FromResult<IReadOnlyList<StudentAbsenceSummaryDto>>(Summary);

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
            string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("absence write down");
            }

            Upserted.Add(row);
            return Task.FromResult(1);
        }

        public Task<AbsenceDto?> FindByIdAsync(long id, CancellationToken ct = default) =>
            Task.FromResult(Rows.FirstOrDefault(r => r.Id == id));

        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("absence write down");
            }

            DeletedIds.Add(id);
            return Task.FromResult(1);
        }

        public Task<int> DeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("absence write down");
            }

            DeletedYears.Add(schoolYear);
            return Task.FromResult(Rows.Count);
        }

        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>
            DistinctKeysByYearAsync(
                string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeCorrespondenceRepository : ICorrespondenceRepository
    {
        public List<CorrespondenceLetterDto> Rows { get; } = [];
        public List<CorrespondenceLetter> Inserted { get; } = [];
        public List<long> MarkedPrinted { get; } = [];
        public bool ThrowOnRead { get; set; }
        public bool ThrowOnWrite { get; set; }
        public TaskCompletionSource? ReadGate { get; set; }

        public async Task<IReadOnlyList<CorrespondenceLetterDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            if (ThrowOnRead)
            {
                throw new InvalidOperationException("correspondence store down");
            }

            if (ReadGate is not null)
            {
                await ReadGate.Task;
            }

            return Rows;
        }

        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByStudentAsync(
            long studentId, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<long> InsertAsync(CorrespondenceLetter letter, CancellationToken ct = default)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("correspondence write down");
            }

            Inserted.Add(letter);
            return Task.FromResult(7L);
        }

        public Task<IReadOnlyList<CorrespondenceRecordYear>> ListRecordYearsByIdsAsync(
            IReadOnlyCollection<long> letterIds, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CorrespondenceRecordYear>>([]);

        public Task MarkPrintedAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("correspondence write down");
            }

            MarkedPrinted.Add(id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public List<Student> Rows { get; } = [];
        public List<string> RequestedSections { get; } = [];

        public TaskCompletionSource? ReadGate { get; set; }

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("The weekly sheet must request a section roster.");

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
            string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default)
        {
            RequestedSections.Add(className);
            return Task.FromResult<IReadOnlyList<Student>>(Rows.Where(student => student.Section == className).ToArray());
        }
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public async Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            if (ReadGate is not null)
            {
                await ReadGate.Task;
            }
            return Rows.Select(student => (student.Section!, (string?)student.Level)).Distinct().ToArray();
        }
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeTimetableQuery(
        IReadOnlyList<LessonCell> lessons) : ITimetableQuery
    {
        public Task<IReadOnlyList<LessonCell>> GetLessonsAsync(
            TimetableViewKind view,
            string key,
            CancellationToken ct = default) =>
            Task.FromResult(lessons);
    }

    private sealed class FakeAbsenceDocumentOutput : IAbsenceDocumentOutput
    {
        public int WeeklyPreviewCount { get; private set; }
        public int WeeklyBatchPreviewCount { get; private set; }
        public int LastWeeklyBatchSize { get; private set; }
        public int WeeklyPrintCount { get; private set; }
        public int WeeklyBatchPrintCount { get; private set; }
        public int CorrespondencePreviewCount { get; private set; }
        public int CorrespondencePrintCount { get; private set; }
        public bool PrintResult { get; set; } = true;

        public Task<PreviewAdmission> PreviewWeeklyAsync(
            WeeklyAbsenceSheetData data,
            CancellationToken ct = default)
        {
            WeeklyPreviewCount++;
            return Task.FromResult(PreviewAdmission.Accepted);
        }

        public Task<PreviewAdmission> PreviewWeeklyBatchAsync(
            IReadOnlyList<WeeklyAbsenceSheetData> sheets,
            CancellationToken ct = default)
        {
            WeeklyBatchPreviewCount++;
            LastWeeklyBatchSize = sheets.Count;
            return Task.FromResult(PreviewAdmission.Accepted);
        }

        public Task<bool> PrintWeeklyAsync(
            WeeklyAbsenceSheetData data,
            CancellationToken ct = default)
        {
            WeeklyPrintCount++;
            return Task.FromResult(PrintResult);
        }

        public Task<bool> PrintWeeklyBatchAsync(
            IReadOnlyList<WeeklyAbsenceSheetData> sheets,
            CancellationToken ct = default)
        {
            WeeklyBatchPrintCount++;
            LastWeeklyBatchSize = sheets.Count;
            return Task.FromResult(PrintResult);
        }

        public Task<PreviewAdmission> PreviewCorrespondenceAsync(
            AbsenceCorrespondenceDocumentData data,
            CancellationToken ct = default)
        {
            CorrespondencePreviewCount++;
            return Task.FromResult(PreviewAdmission.Accepted);
        }

        public Task<bool> PrintCorrespondenceAsync(
            AbsenceCorrespondenceDocumentData data,
            CancellationToken ct = default)
        {
            CorrespondencePrintCount++;
            return Task.FromResult(PrintResult);
        }
    }

    private static AbsenceService AbsenceService(IAbsenceRepository repo, AbsenceStudentOwner? owner = null) =>
        new(repo, new FakeStudentResolver { Owner = owner }, new StubUnitOfWork(),
            new StubActorProvider(new ActorContext(1, Cycle, new HashSet<string> { Roles.Directeur })),
            timeProvider: new AcademicYear2025Clock());

    private static CorrespondenceService CorrespondenceService(
        ICorrespondenceRepository repo, AbsenceStudentOwner? owner = null)
    {
        var actor = new StubActorProvider(new ActorContext(1, Cycle, new HashSet<string> { Roles.Directeur }));
        var clock = new AcademicYear2025Clock();
        var guard = new AcademicWriteGuard(actor, Pencil2.Application.Calendar.PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        return new(repo, new FakeStudentResolver { Owner = owner }, new StubUnitOfWork(), actor, guard);
    }

    private static AbsenceDto Absence(string code, DateOnly date, AbsenceType type, double hours = 2) =>
        new(1, null, code, "تلميذ", "1AC-1", date, date.Month.ToString(CultureInfo.InvariantCulture), type, hours, 0, null, Year, Cycle);

    private static Student Student(string code, string name, string section, string level) =>
        new()
        {
            Code = code,
            FullName = name,
            Section = section,
            Level = level,
            SchoolYear = Year,
            CycleCode = Cycle,
        };

    [Fact]
    public async Task AbsencesActivationSeedsYearAndLoadsRows()
    {
        FakeAbsenceRepository repo = new();
        repo.Rows.Add(Absence("M1", new DateOnly(2025, 10, 6), AbsenceType.Unjustified));
        AbsencesViewModel vm = new(AbsenceService(repo), new RecordingErrorSink(), new FakeYearProvider());

        await vm.ActivateAsync();

        Assert.Equal(Year, vm.SchoolYear);
        Assert.Single(vm.Rows);
    }

    [Fact]
    public async Task AbsencesImportNavigatesToTypedCardLocallyAndIsDeniedInPilotWithoutBootstrap()
    {
        var navigation = new RecordingNavigation();
        var local = new AbsencesViewModel(
            AbsenceService(new FakeAbsenceRepository()), new RecordingErrorSink(), new FakeYearProvider(),
            navigation: navigation);
        Assert.True(local.OpenImportCommand.CanExecute(null));
        await ((IAsyncRelayCommand)local.OpenImportCommand).ExecuteAsync(null);
        Assert.Equal("settings-imports", navigation.LastPageId);
        Assert.Equal(ImportKind.Absences, navigation.LastParameter);

        // Pilot mode without a bootstrap (no Supported/Allowed/ImportWrite grant) fails closed.
        using var pilotSession = new PilotSessionState(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test/"),
            new SessionContext());
        var pilot = new AbsencesViewModel(
            AbsenceService(new FakeAbsenceRepository()), new RecordingErrorSink(), new FakeYearProvider(),
            navigation: navigation, pilotSession: pilotSession);
        Assert.False(pilot.OpenImportCommand.CanExecute(null));
    }

    [Fact]
    public async Task AnalyticsActivationSeedsYearAndLoadsStats()
    {
        FakeAbsenceRepository repo = new();
        repo.Rows.Add(Absence("M1", new DateOnly(2025, 10, 6), AbsenceType.Unjustified));
        repo.Summary.Add(new StudentAbsenceSummaryDto(1, "M1", "تلميذ", null, "1AC-1", 2, 0, 2));
        AbsenceAnalyticsViewModel vm = new(AbsenceService(repo), new RecordingErrorSink(), new FakeYearProvider());

        await vm.ActivateAsync();

        Assert.Equal(Year, vm.SchoolYear);
        Assert.NotNull(vm.Stats);
        Assert.Equal(2, vm.Stats.TotalHours);
        Assert.NotEmpty(vm.RatioBuckets);
    }

    [Fact]
    public async Task CorrespondenceActivationSeedsYearAndLoadsLetters()
    {
        FakeCorrespondenceRepository repo = new();
        repo.Rows.Add(new CorrespondenceLetterDto(
            1, null, "M1", "تلميذ", "1AC-1", "outgoing", new DateOnly(2025, 10, 6),
            2, Year, Cycle, false));
        CorrespondenceViewModel vm = new(CorrespondenceService(repo), new RecordingErrorSink(), new FakeYearProvider());

        await vm.ActivateAsync();

        Assert.Equal(Year, vm.SchoolYear);
        Assert.Single(vm.Letters);
    }

    [Fact]
    public async Task WeeklyActivationOffersSectionsBeforeLoadingTheChosenRoster()
    {
        DateOnly monday = new(2025, 10, 6);
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        students.Rows.Add(Student("M2", "سارة", "1AC-1", "الأولى إعدادي"));
        students.Rows.Add(Student("M3", "آدم", "2AC-1", "الثانية إعدادي"));

        FakeAbsenceRepository absences = new();
        absences.Rows.Add(Absence("M1", monday, AbsenceType.Justified));
        absences.Rows.Add(Absence("M2", monday.AddDays(1), AbsenceType.Unjustified));
        AbsenceService service = AbsenceService(absences);

        AbsenceWeeklyViewModel vm = new(
            new RecordingErrorSink(), Cycle, students, service, new FakeYearProvider())
        {
            WeekStart = monday,
        };

        await vm.ActivateAsync();

        Assert.Equal([AbsenceWeeklyViewModel.AllSectionsToken, "1AC-1", "2AC-1"], vm.Sections);
        Assert.Empty(vm.ClassName);
        Assert.Empty(vm.Sheet);
        Assert.Empty(students.RequestedSections);
        Assert.False(vm.RefreshCommand.CanExecute(null));

        vm.ClassName = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        Assert.Equal(2, vm.Sheet.Count);
        WeeklySheetRow first = vm.Sheet.First(r => r.StudentCode == "M1");
        Assert.Equal(AbsenceWeeklyViewModel.JustifiedMark, first.DayMarks[0]);
        WeeklySheetRow second = vm.Sheet.First(r => r.StudentCode == "M2");
        Assert.Equal(AbsenceWeeklyViewModel.UnjustifiedMark, second.DayMarks[1]);
        Assert.Equal(string.Empty, second.DayMarks[0]);
    }

    [Fact]
    public async Task WeeklySheetMergesDayRowsWithLegacyDatedRows()
    {
        DateOnly monday = new(2025, 10, 6);
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        students.Rows.Add(Student("M2", "سارة", "1AC-1", "الأولى إعدادي"));

        FakeAbsenceRepository absences = new();
        absences.DayRows.Add(new AbsenceDay
        {
            StudentCode = "M1",
            AbsenceDate = monday,
            AbsenceType = AbsenceType.Justified,
            SchoolYear = Year,
            CycleCode = Cycle,
        });
        absences.Rows.Add(Absence("M2", monday.AddDays(1), AbsenceType.Unjustified));
        AbsenceService service = AbsenceService(absences);

        AbsenceWeeklyViewModel vm = new(
            new RecordingErrorSink(), Cycle, students, service, new FakeYearProvider(), absenceRepo: absences)
        {
            WeekStart = monday,
        };

        await vm.ActivateAsync();
        vm.ClassName = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Equal(2, vm.Sheet.Count);
        WeeklySheetRow first = vm.Sheet.First(r => r.StudentCode == "M1");
        Assert.Equal(AbsenceWeeklyViewModel.JustifiedMark, first.DayMarks[0]);
        WeeklySheetRow second = vm.Sheet.First(r => r.StudentCode == "M2");
        Assert.Equal(AbsenceWeeklyViewModel.UnjustifiedMark, second.DayMarks[1]);
    }

    [Fact]
    public async Task WeeklySheetFiltersDaysOutOfRangeViaRangeQuery()
    {
        DateOnly monday = new(2025, 10, 6);
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));

        FakeAbsenceRepository absences = new();
        absences.DayRows.Add(new AbsenceDay
        {
            StudentCode = "M1",
            AbsenceDate = monday,
            AbsenceType = AbsenceType.Justified,
            SchoolYear = Year,
            CycleCode = Cycle,
        });
        absences.DayRows.Add(new AbsenceDay
        {
            StudentCode = "M1",
            AbsenceDate = monday.AddDays(30),
            AbsenceType = AbsenceType.Unjustified,
            SchoolYear = Year,
            CycleCode = Cycle,
        });
        AbsenceService service = AbsenceService(absences);

        AbsenceWeeklyViewModel vm = new(
            new RecordingErrorSink(), Cycle, students, service, new FakeYearProvider(), absenceRepo: absences)
        {
            WeekStart = monday,
        };

        await vm.ActivateAsync();
        vm.ClassName = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Single(vm.Sheet);
        WeeklySheetRow row = vm.Sheet[0];
        Assert.Equal(AbsenceWeeklyViewModel.JustifiedMark, row.DayMarks[0]);
    }

    [Fact]
    public void WeeklySheetDefaultsToTheMondayContainingToday()
    {
        AbsenceWeeklyViewModel vm = new(
            new RecordingErrorSink(),
            clock: new AcademicYear2025Clock());

        Assert.Equal(new DateOnly(2025, 11, 3), vm.WeekStart);
        Assert.Equal(new DateOnly(2025, 11, 8), vm.WeekEnd);
    }

    [Fact]
    public async Task WeeklySheetMergesTimetableSubjectAndSlotAbsence()
    {
        DateOnly monday = new(2025, 10, 6);
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        FakeAbsenceRepository absences = new();
        absences.DayRows.Add(new AbsenceDay
        {
            StudentCode = "M1",
            AbsenceDate = monday,
            AbsenceType = AbsenceType.Justified,
            Slots = "8-9",
            Hours = 1,
            SchoolYear = Year,
            CycleCode = Cycle,
        });
        var timetable = new FakeTimetableQuery(
        [
            new LessonCell(
                0,
                DayPeriod.Morning,
                "H1",
                1,
                "1AC-1",
                "الرياضيات",
                "T1",
                "A1"),
        ]);
        var output = new FakeAbsenceDocumentOutput();
        AbsenceWeeklyViewModel vm = new(
            new RecordingErrorSink(),
            Cycle,
            students,
            AbsenceService(absences),
            new FakeYearProvider(),
            absenceRepo: absences,
            timetable: timetable,
            documents: output,
            clock: new AcademicYear2025Clock())
        {
            WeekStart = monday,
        };

        await vm.ActivateAsync();
        Assert.False(vm.IncludeSubjects);
        vm.ClassName = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        Assert.Equal(string.Empty, vm.Slots[0].Subject);

        vm.IncludeSubjects = true;
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Equal(48, vm.Slots.Count);
        WeeklySlot mondayFirst = vm.Slots[0];
        Assert.Equal("الرياضيات", mondayFirst.Subject);
        WeeklySheetRow row = Assert.Single(vm.Sheet);
        WeeklySheetCell firstCell = row.SlotCells[0];
        Assert.True(firstCell.IsAbsent);
        Assert.True(firstCell.IsJustified);
        Assert.Equal(AbsenceWeeklyViewModel.JustifiedMark, firstCell.DisplayMark);

        vm.RecordedAbsenceMode = WeeklyRecordedAbsenceMode.Shade;
        Assert.True(vm.Sheet[0].SlotCells[0].IsShaded);
        Assert.Equal(string.Empty, vm.Sheet[0].SlotCells[0].DisplayMark);
        Assert.True(vm.PreviewPdfCommand.CanExecute(null));
        await vm.PreviewPdfCommand.ExecuteAsync(null);
        Assert.Equal(1, output.WeeklyPreviewCount);
    }

    [Fact]
    public async Task CorrespondenceFiltersCandidatesAndRecordsPrintedBatch()
    {
        FakeAbsenceRepository absenceRepo = new();
        absenceRepo.Summary.Add(
            new StudentAbsenceSummaryDto(1, "M1", "أحمد", "بن أحمد", "1AC-1", 7, 1, 6));
        absenceRepo.Summary.Add(
            new StudentAbsenceSummaryDto(2, "M2", "سارة", "الطاهري", "1AC-1", 2, 1, 1));
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        students.Rows.Add(Student("M2", "سارة", "1AC-1", "الأولى إعدادي"));
        FakeCorrespondenceRepository correspondenceRepo = new();
        var output = new FakeAbsenceDocumentOutput();
        CorrespondenceViewModel vm = new(
            CorrespondenceService(
                correspondenceRepo,
                new AbsenceStudentOwner(1, "M1", Cycle, false)),
            new RecordingErrorSink(),
            new FakeYearProvider(),
            AbsenceService(absenceRepo),
            students,
            output,
            cycleCode: Cycle,
            clock: new AcademicYear2025Clock())
        {
            MinimumHoursText = "4",
            Metric = AbsenteeMetric.Unjustified,
        };

        await vm.ActivateAsync();

        AbsenteeCandidateRow candidate = Assert.Single(vm.Candidates);
        Assert.Equal("M1", candidate.StudentCode);
        candidate.IsSelected = true;
        Assert.True(vm.PrintCommand.CanExecute(null));

        await vm.PrintCommand.ExecuteAsync(null);

        Assert.Single(correspondenceRepo.Inserted);
        Assert.Equal([7L], correspondenceRepo.MarkedPrinted);
        Assert.Equal(1, output.CorrespondencePrintCount);
        Assert.Contains("طباعة", vm.StatusMessage);
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private static Absence AbsenceRow(string code, DateOnly date) => new()
    {
        StudentCode = code,
        AbsenceDate = date,
        Month = date.Month.ToString(CultureInfo.InvariantCulture),
        AbsenceType = AbsenceType.Unjustified,
        Hours = 2,
        SchoolYear = Year,
    };

    private static CorrespondenceLetter Letter(string code) => new()
    {
        StudentCode = code,
        SchoolYear = Year,
        LetterType = "outgoing",
        LetterDate = new DateOnly(2025, 10, 6),
    };

    [Fact]
    public async Task RefreshCommandLoadsRowsAndLeavesTheSinkQuiet()
    {
        FakeAbsenceRepository repo = new();
        repo.Rows.Add(Absence("M1", new DateOnly(2025, 10, 6), AbsenceType.Unjustified));
        RecordingErrorSink sink = new();
        AbsencesViewModel vm = new(AbsenceService(repo), sink, new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

        Assert.Single(vm.Rows);
        Assert.False(vm.IsBusy);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task SaveSingleAsyncPersistsOwnedRowsAndRefreshes()
    {
        FakeAbsenceRepository repo = new();
        var owner = new AbsenceStudentOwner(9, "M1", Cycle, false);
        AbsencesViewModel vm = new(AbsenceService(repo, owner), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await vm.SaveSingleAsync(AbsenceRow("M1", new DateOnly(2025, 10, 7)));

        Assert.Single(repo.Upserted);
        Assert.Equal("تم الحفظ", vm.StatusMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ReplaceByYearAsyncWithConfirmReplacesAndRefreshes()
    {
        FakeAbsenceRepository repo = new();
        var owner = new AbsenceStudentOwner(9, "M1", Cycle, false);
        AbsencesViewModel vm = new(AbsenceService(repo, owner), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        var result = await vm.ReplaceByYearAsync(
            [AbsenceRow("M1", new DateOnly(2025, 10, 7))], confirm: true);

        Assert.True(result.Success);
        Assert.Equal([Year], repo.DeletedYears);
        Assert.Single(repo.Upserted);
        Assert.Contains("تم الاستبدال", vm.StatusMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task DeleteCommandDeletesAndRefreshes()
    {
        FakeAbsenceRepository repo = new();
        repo.Rows.Add(new AbsenceDto(
            42, null, "M1", "تلميذ", "1AC-1", new DateOnly(2025, 10, 6), "10",
            AbsenceType.Unjustified, 2, 0, null, Year, Cycle));
        AbsencesViewModel vm = new(AbsenceService(repo), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await ((IAsyncRelayCommand<long>)vm.DeleteCommand).ExecuteAsync(42);

        Assert.Equal([42L], repo.DeletedIds);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task RefreshAsyncWhenStoreThrowsPropagatesAndResetsBusy()
    {
        FakeAbsenceRepository repo = new() { ThrowOnRead = true };
        AbsencesViewModel vm = new(AbsenceService(repo), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => vm.RefreshAsync());

        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task RefreshCommandReportsFailuresToTheErrorSink()
    {
        FakeAbsenceRepository repo = new() { ThrowOnRead = true };
        RecordingErrorSink sink = new();
        AbsencesViewModel vm = new(AbsenceService(repo), sink, new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

        Assert.Single(sink.Reported);
        Assert.IsType<InvalidOperationException>(sink.Reported[0]);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task RefreshAsyncSetsBusyWhileLoading()
    {
        FakeAbsenceRepository repo = new()
        {
            ReadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        AbsencesViewModel vm = new(AbsenceService(repo), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        Task refresh = vm.RefreshAsync();
        Assert.True(vm.IsBusy);
        repo.ReadGate.SetResult();
        await refresh;

        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task AnalyticsRefreshCommandLoadsStatsAndBuckets()
    {
        FakeAbsenceRepository repo = new();
        repo.Rows.Add(Absence("M1", new DateOnly(2025, 10, 6), AbsenceType.Unjustified));
        repo.Summary.Add(new StudentAbsenceSummaryDto(1, "M1", "تلميذ", null, "1AC-1", 2, 0, 2));
        RecordingErrorSink sink = new();
        AbsenceAnalyticsViewModel vm = new(AbsenceService(repo), sink, new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

        Assert.NotNull(vm.Stats);
        Assert.NotEmpty(vm.RatioBuckets);
        Assert.False(vm.IsBusy);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task AnalyticsRefreshAsyncWhenStoreThrowsPropagatesAndResetsBusy()
    {
        FakeAbsenceRepository repo = new() { ThrowOnRead = true };
        AbsenceAnalyticsViewModel vm = new(AbsenceService(repo), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => vm.RefreshAsync());

        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task WeeklyRefreshCommandBuildsTheSheet()
    {
        DateOnly monday = new(2025, 10, 6);
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        FakeAbsenceRepository absences = new();
        absences.Rows.Add(Absence("M1", monday, AbsenceType.Justified));
        RecordingErrorSink sink = new();
        AbsenceWeeklyViewModel vm = new(
            sink, Cycle, students, AbsenceService(absences), new FakeYearProvider())
        {
            WeekStart = monday,
        };

        await vm.ActivateAsync();
        vm.ClassName = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Single(vm.Sheet);
        Assert.Equal(AbsenceWeeklyViewModel.JustifiedMark, vm.Sheet[0].DayMarks[0]);
        Assert.False(vm.IsBusy);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task WeeklySheetReadFailureIsReportedOnlyAfterSelectingASection()
    {
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        FakeAbsenceRepository absences = new() { ThrowOnRead = true };
        RecordingErrorSink sink = new();
        AbsenceWeeklyViewModel vm = new(
            sink, Cycle, students, AbsenceService(absences), new FakeYearProvider());

        await vm.ActivateAsync();
        Assert.Empty(sink.Reported);
        vm.ClassName = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.IsType<InvalidOperationException>(Assert.Single(sink.Reported));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task WeeklyActivateAsyncSetsBusyWhileLoading()
    {
        FakeStudentRepository students = new()
        {
            ReadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        AbsenceWeeklyViewModel vm = new(
            new RecordingErrorSink(), Cycle, students, AbsenceService(new FakeAbsenceRepository()),
            new FakeYearProvider());

        Task activate = vm.ActivateAsync();
        Assert.True(vm.IsBusy);
        students.ReadGate.SetResult();
        await activate;

        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task CorrespondenceRefreshCommandLoadsLetters()
    {
        FakeCorrespondenceRepository repo = new();
        repo.Rows.Add(new CorrespondenceLetterDto(
            1, null, "M1", "تلميذ", "1AC-1", "outgoing", new DateOnly(2025, 10, 6),
            2, Year, Cycle, false));
        RecordingErrorSink sink = new();
        CorrespondenceViewModel vm = new(CorrespondenceService(repo), sink, new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

        Assert.Single(vm.Letters);
        Assert.False(vm.IsBusy);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task CorrespondenceSaveAsyncPersistsOwnedLettersAndRefreshes()
    {
        FakeCorrespondenceRepository repo = new();
        var owner = new AbsenceStudentOwner(9, "M1", Cycle, false);
        CorrespondenceViewModel vm = new(
            CorrespondenceService(repo, owner), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        long id = await vm.SaveAsync(Letter("M1"));

        Assert.Equal(7, id);
        Assert.Single(repo.Inserted);
        Assert.Equal("تم حفظ المراسلة", vm.StatusMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task CorrespondenceMarkPrintedCommandRecordsAndRefreshes()
    {
        FakeCorrespondenceRepository repo = new();
        CorrespondenceViewModel vm = new(
            CorrespondenceService(repo), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await ((IAsyncRelayCommand<long>)vm.MarkPrintedCommand).ExecuteAsync(5);

        Assert.Equal([5L], repo.MarkedPrinted);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task CorrespondenceRefreshAsyncWhenStoreThrowsPropagatesAndResetsBusy()
    {
        FakeCorrespondenceRepository repo = new() { ThrowOnRead = true };
        CorrespondenceViewModel vm = new(
            CorrespondenceService(repo), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => vm.RefreshAsync());

        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task CorrespondenceRefreshAsyncSetsBusyWhileLoading()
    {
        FakeCorrespondenceRepository repo = new()
        {
            ReadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        CorrespondenceViewModel vm = new(
            CorrespondenceService(repo), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        Task refresh = vm.RefreshAsync();
        Assert.True(vm.IsBusy);
        repo.ReadGate.SetResult();
        await refresh;

        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task AbsencesIsEmptyTracksTheLoadedRows()
    {
        FakeAbsenceRepository repo = new();
        AbsencesViewModel vm = new(AbsenceService(repo), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await vm.RefreshAsync();
        Assert.True(vm.IsEmpty);

        repo.Rows.Add(Absence("M1", new DateOnly(2025, 10, 6), AbsenceType.Unjustified));
        await vm.RefreshAsync();
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task AnalyticsIsEmptyWhenStatsHaveNoHoursOrAbsentees()
    {
        FakeAbsenceRepository repo = new();
        AbsenceAnalyticsViewModel vm = new(AbsenceService(repo), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await vm.RefreshAsync();
        Assert.True(vm.IsEmpty);

        repo.Rows.Add(Absence("M1", new DateOnly(2025, 10, 6), AbsenceType.Unjustified));
        repo.Summary.Add(new StudentAbsenceSummaryDto(1, "M1", "تلميذ", null, "1AC-1", 2, 0, 2));
        await vm.RefreshAsync();
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task WeeklyIsEmptyOnlyWhenNoStudentsAndNoWarning()
    {
        FakeStudentRepository students = new();
        AbsenceWeeklyViewModel vm = new(
            new RecordingErrorSink(), Cycle, students, AbsenceService(new FakeAbsenceRepository()),
            new FakeYearProvider())
        {
            WeekStart = new DateOnly(2025, 10, 6),
        };

        await vm.ActivateAsync();
        Assert.True(vm.IsEmpty);

        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        await vm.ActivateAsync();
        vm.ClassName = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task WeeklyIsEmptyStaysOffWhenTheYearIsMissing()
    {
        AbsenceWeeklyViewModel vm = new(
            new RecordingErrorSink(), Cycle, new FakeStudentRepository(),
            AbsenceService(new FakeAbsenceRepository()), new FakeYearProvider { ActiveYear = null });

        await vm.ActivateAsync();

        Assert.False(string.IsNullOrEmpty(vm.Notice));
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task CorrespondenceIsEmptyTracksTheLoadedLetters()
    {
        FakeCorrespondenceRepository repo = new();
        CorrespondenceViewModel vm = new(
            CorrespondenceService(repo), new RecordingErrorSink(), new FakeYearProvider())
        {
            SchoolYear = Year,
        };

        await vm.RefreshAsync();
        Assert.True(vm.IsEmpty);

        repo.Rows.Add(new CorrespondenceLetterDto(
            1, null, "M1", "تلميذ", "1AC-1", "outgoing", new DateOnly(2025, 10, 6),
            2, Year, Cycle, false));
        await vm.RefreshAsync();
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task AbsencesViewModelReactivationUpdatesYearFromProvider()
    {
        var yearProvider = new FakeYearProvider { ActiveYear = "2025/2026" };
        var repo = new FakeAbsenceRepository();
        AbsencesViewModel vm = new(AbsenceService(repo), new RecordingErrorSink(), yearProvider);

        await vm.ActivateAsync();
        Assert.Equal("2025/2026", vm.SchoolYear);

        yearProvider.ActiveYear = "2026/2027";
        await vm.ActivateAsync();
        Assert.Equal("2026/2027", vm.SchoolYear);
    }

    [Fact]
    public async Task AbsenceAnalyticsViewModelReactivationUpdatesYearFromProvider()
    {
        var yearProvider = new FakeYearProvider { ActiveYear = "2025/2026" };
        var repo = new FakeAbsenceRepository();
        AbsenceAnalyticsViewModel vm = new(AbsenceService(repo), new RecordingErrorSink(), yearProvider);

        await vm.ActivateAsync();
        Assert.Equal("2025/2026", vm.SchoolYear);

        yearProvider.ActiveYear = "2026/2027";
        await vm.ActivateAsync();
        Assert.Equal("2026/2027", vm.SchoolYear);
    }

    [Fact]
    public async Task CorrespondenceViewModelReactivationUpdatesYearFromProvider()
    {
        var yearProvider = new FakeYearProvider { ActiveYear = "2025/2026" };
        var repo = new FakeCorrespondenceRepository();
        CorrespondenceViewModel vm = new(CorrespondenceService(repo), new RecordingErrorSink(), yearProvider);

        await vm.ActivateAsync();
        Assert.Equal("2025/2026", vm.SchoolYear);

        yearProvider.ActiveYear = "2026/2027";
        await vm.ActivateAsync();
        Assert.Equal("2026/2027", vm.SchoolYear);
    }

    [Fact]
    public async Task WeeklySheetMapsSingleHourAndMiddaySlotsWithoutOverlap()
    {
        DateOnly monday = new(2025, 10, 6);
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        FakeAbsenceRepository absences = new();
        absences.DayRows.Add(new AbsenceDay
        {
            StudentCode = "M1",
            AbsenceDate = monday,
            AbsenceType = AbsenceType.Unjustified,
            Slots = "9-10,13-14",
            Hours = 2,
            SchoolYear = Year,
            CycleCode = Cycle,
        });
        AbsenceWeeklyViewModel vm = new(
            new RecordingErrorSink(),
            Cycle,
            students,
            AbsenceService(absences),
            new FakeYearProvider(),
            absenceRepo: absences,
            clock: new AcademicYear2025Clock())
        {
            WeekStart = monday,
        };

        await vm.ActivateAsync();
        vm.ClassName = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        WeeklySheetRow row = Assert.Single(vm.Sheet);
        Assert.False(row.SlotCells[0].IsAbsent); // Morning H1 (8-9)
        Assert.True(row.SlotCells[1].IsAbsent);  // Morning H2 (9-10)
        Assert.False(row.SlotCells[2].IsAbsent); // Morning H3 (10-11)
        Assert.True(row.SlotCells[4].IsAbsent);  // Afternoon H1 (13-14, 14-15)
        Assert.False(row.SlotCells[5].IsAbsent); // Afternoon H2 (15-16)
    }

    [Fact]
    public async Task CorrespondenceSectionFilterExcludesBlankSectionAndClearFiltersResetsScope()
    {
        FakeAbsenceRepository absenceRepo = new();
        absenceRepo.Summary.Add(
            new StudentAbsenceSummaryDto(1, "M1", "أحمد", "بن أحمد", "1AC-1", 6, 0, 6));
        absenceRepo.Summary.Add(
            new StudentAbsenceSummaryDto(2, "M2", "سارة", "الطاهري", null, 6, 0, 6));
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        CorrespondenceViewModel vm = new(
            CorrespondenceService(new FakeCorrespondenceRepository()),
            new RecordingErrorSink(),
            new FakeYearProvider(),
            AbsenceService(absenceRepo),
            students,
            cycleCode: Cycle,
            clock: new AcademicYear2025Clock());

        await vm.ActivateAsync();
        Assert.Equal(2, vm.Candidates.Count);
        Assert.Equal(AbsenceSectionOptions.AllSections, vm.Section);

        vm.Section = "1AC-1";
        Assert.Single(vm.Candidates);
        Assert.Equal("M1", vm.Candidates[0].StudentCode);

        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal(AbsenceSectionOptions.AllLevels, vm.Level);
        Assert.Equal(AbsenceSectionOptions.AllSections, vm.Section);
        Assert.Equal(2, vm.Candidates.Count);
    }

    [Fact]
    public async Task CorrespondenceReadOnlyGuardDisablesWritesWhileKeepingPreviewAvailable()
    {
        FakeAbsenceRepository absenceRepo = new();
        absenceRepo.Summary.Add(
            new StudentAbsenceSummaryDto(1, "M1", "أحمد", "بن أحمد", "1AC-1", 6, 0, 6));
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        CorrespondenceViewModel vm = new(
            CorrespondenceService(new FakeCorrespondenceRepository()),
            new RecordingErrorSink(),
            new FakeYearProvider(),
            AbsenceService(absenceRepo),
            students,
            new FakeAbsenceDocumentOutput(),
            cycleCode: Cycle,
            clock: new AcademicYear2025Clock(),
            writeGuard: new RefusingWriteGuard());

        await vm.ActivateAsync();
        vm.Candidates[0].IsSelected = true;

        Assert.True(vm.IsReadOnly);
        Assert.False(vm.PrintCommand.CanExecute(null));
        Assert.False(vm.MarkPrintedCommand.CanExecute(1L));
        Assert.True(vm.PreviewCommand.CanExecute(null));
    }

    [Fact]
    public async Task WeeklySheetStarSelectionBuildsBatchForLevelAndAllLevels()
    {
        DateOnly monday = new(2025, 10, 6);
        FakeStudentRepository students = new();
        students.Rows.Add(Student("M1", "أحمد", "1AC-1", "الأولى إعدادي"));
        students.Rows.Add(Student("M2", "سارة", "1AC-2", "الأولى إعدادي"));
        students.Rows.Add(Student("M3", "آدم", "2AC-1", "الثانية إعدادي"));
        FakeAbsenceRepository absences = new();
        var output = new FakeAbsenceDocumentOutput();

        AbsenceWeeklyViewModel vm = new(
            new RecordingErrorSink(),
            Cycle,
            students,
            AbsenceService(absences),
            new FakeYearProvider(),
            absenceRepo: absences,
            documents: output,
            clock: new AcademicYear2025Clock())
        {
            WeekStart = monday,
        };

        await vm.ActivateAsync();
        vm.Level = "الأولى إعدادي";
        Assert.Equal([AbsenceWeeklyViewModel.AllSectionsToken, "1AC-1", "1AC-2"], vm.Sections);

        vm.ClassName = AbsenceWeeklyViewModel.AllSectionsToken;
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Equal(2, vm.Sheets.Count);
        Assert.Equal(2, vm.TotalStudentCount);
        await vm.PreviewPdfCommand.ExecuteAsync(null);
        Assert.Equal(1, output.WeeklyBatchPreviewCount);
        Assert.Equal(2, output.LastWeeklyBatchSize);

        vm.Level = AbsenceSectionOptions.AllLevels;
        vm.ClassName = AbsenceWeeklyViewModel.AllSectionsToken;
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Equal(3, vm.Sheets.Count);
        Assert.True(vm.HasMultipleSheets);
        Assert.Equal(0, vm.CurrentSheetIndex);
        Assert.Equal("1AC-1", vm.CurrentSheet?.Section);
        Assert.Equal("ورقة 1 من 3 — 1AC-1", vm.CurrentSheetPageText);
        Assert.False(vm.PreviousSheetCommand.CanExecute(null));
        Assert.True(vm.NextSheetCommand.CanExecute(null));

        vm.NextSheetCommand.Execute(null);
        Assert.Equal(1, vm.CurrentSheetIndex);
        Assert.Equal("1AC-2", vm.CurrentSheet?.Section);
        Assert.Equal("ورقة 2 من 3 — 1AC-2", vm.CurrentSheetPageText);
        Assert.True(vm.PreviousSheetCommand.CanExecute(null));

        vm.NextSheetCommand.Execute(null);
        Assert.Equal(2, vm.CurrentSheetIndex);
        Assert.Equal("2AC-1", vm.CurrentSheet?.Section);
        Assert.False(vm.NextSheetCommand.CanExecute(null));

        vm.PreviousSheetCommand.Execute(null);
        Assert.Equal(1, vm.CurrentSheetIndex);

        vm.ClassName = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        Assert.False(vm.HasMultipleSheets);
        Assert.Equal(0, vm.CurrentSheetIndex);
        Assert.Equal("ورقة 1 من 1 — 1AC-1", vm.CurrentSheetPageText);

        vm.ClassName = AbsenceWeeklyViewModel.AllSectionsToken;
        await vm.RefreshCommand.ExecutionTask!;
        await vm.PrintCommand.ExecuteAsync(null);
        Assert.Equal(1, output.WeeklyBatchPrintCount);
        Assert.Equal(3, output.LastWeeklyBatchSize);
    }

    private sealed class RefusingWriteGuard : IAcademicWriteGuard
    {
        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) =>
            AcademicWriteDecision.Refused("YEAR_CLOSED", "السنة مغلقة للقراءة فقط.");

        public string Require(AcademicWriteIntent intent) =>
            throw new AuthorizationException("YEAR_CLOSED", "السنة مغلقة للقراءة فقط.");
    }
}
