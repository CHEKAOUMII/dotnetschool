using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Absences;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Timetable;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Pencil2.App.Tests.Absences;

public sealed class DailyAbsencesViewModelTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";

    private sealed class FixtureClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 12, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = Year;
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([Year]);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class FakeStudentResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new AbsenceStudentOwner(1, studentCode, cycleCode, false));

        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
            IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
            string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(
                keys.Select(k => new AbsenceStudentOwner(1, k.StudentCode, cycleCode, false)).ToList());

        public Task<AbsenceStudentOwner?> FindByIdAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new AbsenceStudentOwner(id, "C1", cycleCode, false));
    }

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public List<Student> Students { get; } = [];
        public List<string> RequestedSections { get; } = [];
        public Func<string, Task>? BeforeSectionRead { get; init; }

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Attendance must request a section roster.");

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public async Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default)
        {
            RequestedSections.Add(className);
            if (BeforeSectionRead is not null)
            {
                await BeforeSectionRead(className);
            }
            return Students.Where(student => student.Section == className).ToArray();
        }
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string, string?)>>(Students
                .Select(student => (student.Section!, (string?)student.Level)).Distinct().ToArray());
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeAbsenceRepository : IAbsenceRepository
    {
        public List<AbsenceDto> Rows { get; } = [];
        public List<AbsenceDay> DayRows { get; } = [];
        public List<ClassSessionStatus> SessionStatuses { get; } = [];

        public List<AbsenceDay> SavedDayRows { get; } = [];
        public List<string> SavedDeleteCodes { get; } = [];
        public List<ClassSessionStatus> SavedStatuses { get; } = [];
        public Func<CancellationToken, Task>? BeforeDailySave { get; set; }

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>(Rows);

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => Task.FromResult(1);
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => Task.FromResult(1);
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(1);
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(new AbsenceStatsDto(0, [], [], []));
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StudentAbsenceSummaryDto>>([]);
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<(string, string, string)>>([]);
        public Task<MonthlyAbsenceImportResult> ApplyMonthlyBatchAsync(string schoolYear, string cycleCode, IReadOnlyList<MonthlyAbsenceWrite> writes, CancellationToken ct = default) => Task.FromResult(new MonthlyAbsenceImportResult(writes.Count, 0, 0));

        public Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
            string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default)
        {
            var query = DayRows.AsEnumerable();
            if (targetDate.HasValue)
            {
                query = query.Where(d => d.AbsenceDate == targetDate.Value);
            }
            return Task.FromResult<IReadOnlyList<AbsenceDay>>(query.ToList());
        }

        public Task<IReadOnlyList<AbsenceDay>> GetDaysByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDay>>(DayRows.Where(d => d.StudentCode == studentCode).ToList());

        public async Task<int> SaveDailyAbsencesAsync(
            string schoolYear, string cycleCode, string section, DateOnly absenceDate,
            IReadOnlyList<AbsenceDay> dayRows, IReadOnlyList<string> deleteStudentCodes, CancellationToken ct = default)
        {
            if (BeforeDailySave is not null)
            {
                await BeforeDailySave(ct).ConfigureAwait(false);
            }

            SavedDayRows.Clear();
            SavedDayRows.AddRange(dayRows);
            SavedDeleteCodes.Clear();
            SavedDeleteCodes.AddRange(deleteStudentCodes);
            return dayRows.Count + deleteStudentCodes.Count;
        }

        public Task<IReadOnlyList<ClassSessionStatus>> GetSessionStatusesAsync(
            string schoolYear, string cycleCode, string section, DateOnly sessionDate, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ClassSessionStatus>>(SessionStatuses.Where(s => s.SessionDate == sessionDate).ToList());

        public Task SaveSessionStatusesAsync(
            string schoolYear, string cycleCode, string section, DateOnly sessionDate,
            IReadOnlyList<ClassSessionStatus> statuses, CancellationToken ct = default)
        {
            SavedStatuses.Clear();
            SavedStatuses.AddRange(statuses);
            return Task.CompletedTask;
        }
    }

    private static AbsenceService CreateService(
        IAbsenceRepository repo,
        TimeProvider? timeProvider = null,
        IHolidayProvider? holidays = null)
    {
        ActorContext actor = new(1, Cycle, new HashSet<string> { Roles.Directeur });
        return new AbsenceService(
            repo, new FakeStudentResolver(), new StubUnitOfWork(), new StubActorProvider(actor),
            timeProvider ?? new FixtureClock(), holidays);
    }

    private static Student MakeStudent(string code, string name, string level, string section) => new()
    {
        Code = code,
        FullName = name,
        Level = level,
        Section = section,
        SchoolYear = Year,
        CycleCode = Cycle,
    };

    [Fact]
    public async Task OpeningAndChangingLevelOnlyLoadOptionsUntilTheUserSelectsASection()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));
        students.Students.Add(MakeStudent("S2", "فاطمة", "1AC", "1AC-2"));
        students.Students.Add(MakeStudent("S3", "يوسف", "2AC", "2AC-1"));

        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle);
        // Ensure date is a valid weekday in the past
        vm.Date = new DateOnly(2025, 10, 6); // Monday

        await vm.ActivateAsync();

        Assert.Equal(["1AC-1", "1AC-2", "2AC-1"], vm.Sections);
        Assert.Null(vm.SelectedSection);
        Assert.Empty(vm.Students);
        Assert.Empty(students.RequestedSections);
        Assert.False(vm.RefreshCommand.CanExecute(null));

        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        Assert.Equal("S1", Assert.Single(vm.Students).StudentCode);

        vm.SelectedLevel = "2AC";
        Assert.Equal("2AC-1", Assert.Single(vm.Sections));
        Assert.Null(vm.SelectedSection);
        Assert.Empty(vm.Students);
        Assert.Equal(["1AC-1"], students.RequestedSections);

        vm.SelectedSection = "2AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        Assert.Equal("S3", Assert.Single(vm.Students).StudentCode);
    }

    [Fact]
    public async Task FutureDateIsRejected()
    {
        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, cycleCode: Cycle)
        {
            SchoolYear = Year,
            SelectedSection = "1AC-1",
        };

        // Future date
        vm.Date = DateOnly.FromDateTime(DateTime.Today).AddDays(1);
        await vm.ValidateDateAsync();

        Assert.False(vm.IsDateValid);
        Assert.False(vm.CanSave);
        Assert.NotNull(vm.DateValidationError);
        Assert.Contains("مستقبلي", vm.DateValidationError);
    }

    [Fact]
    public async Task ConfiguredHolidayIsRejected()
    {
        DateOnly holiday = new(2025, 11, 18); // National holiday
        FakeAbsenceRepository repo = new();
        IHolidayProvider holidays = new ConfiguredHolidayProvider([holiday]);
        AbsenceService service = CreateService(repo, holidays: holidays);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, cycleCode: Cycle)
        {
            SchoolYear = Year,
            SelectedSection = "1AC-1",
            Date = holiday,
        };
        await vm.ValidateDateAsync();

        Assert.False(vm.IsDateValid);
        Assert.False(vm.CanSave);
        Assert.NotNull(vm.DateValidationError);
        Assert.Contains("عطلة", vm.DateValidationError);
    }

    [Fact]
    public async Task UnavailableHolidayValidationDisablesSavingUntilValidationRecovers()
    {
        FixtureClock clock = new();
        RecoverableHolidayProvider holidays = new();
        FakeAbsenceRepository repo = new();
        RecordingErrorSink sink = new();
        using DailyAbsencesViewModel vm = new(
            CreateService(repo, clock, holidays), sink, schoolYears: new FakeYearProvider(), cycleCode: Cycle, timeProvider: clock);
        // Activation awaits the check started by SchoolYear. An explicit validation
        // could start a second attempt when the first finishes synchronously.
        await vm.ActivateAsync();

        Assert.False(vm.IsDateValid);
        Assert.False(vm.CanSave);
        Assert.Contains("تعذر التحقق", vm.DateValidationError);
        Assert.DoesNotContain("database unavailable", vm.DateValidationError);
        Assert.Single(sink.Described);
        Assert.Empty(repo.SavedDayRows);

        holidays.IsAvailable = true;
        await vm.ValidateDateAsync();

        Assert.True(vm.IsDateValid);
        Assert.Null(vm.DateValidationError);
    }

    private sealed class RecoverableHolidayProvider : IHolidayProvider
    {
        public bool IsAvailable { get; set; }
        public bool IsHoliday(DateOnly targetDate) => IsAvailable
            ? false : throw new InvalidOperationException("database unavailable");
        public ISet<DateOnly> GetHolidays() => IsAvailable
            ? new HashSet<DateOnly>() : throw new InvalidOperationException("database unavailable");
    }

    [Fact]
    public void UntickingFullDayUnlocksAndClearsAllSlotsD6()
    {
        DailyAbsenceStudentRow row = new()
        {
            StudentCode = "S1",
            FullName = "أحمد",
        };
        foreach (string slotKey in DailyAbsencesViewModel.SlotKeys)
        {
            row.Slots.Add(new DailySlotCell
            {
                SlotKey = slotKey,
                AccessibleName = slotKey,
                IsChecked = false,
                IsEnabled = true,
                IsTimetableActive = true,
            });
        }
        row.MarkClean();

        // Tick full day
        row.IsFullDay = true;
        Assert.All(row.Slots, s => Assert.True(s.IsChecked));
        Assert.All(row.Slots, s => Assert.False(s.IsEnabled));

        // Untick full day (D6)
        row.IsFullDay = false;
        Assert.All(row.Slots, s => Assert.False(s.IsChecked));
        Assert.All(row.Slots, s => Assert.True(s.IsEnabled));
        Assert.True(row.IsDirty);
    }

    [Fact]
    public async Task OpenDayWithBackfilledRowSaveWithoutChangesRowIsNotDeleted()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));

        FakeAbsenceRepository repo = new();
        DateOnly date = new(2025, 10, 6);
        // Backfilled row: hours = 2, slots = '', is_full_day = false
        repo.DayRows.Add(new AbsenceDay
        {
            StudentId = 1,
            StudentCode = "S1",
            AbsenceDate = date,
            Hours = 2,
            Slots = string.Empty,
            IsFullDay = false,
            AbsenceType = AbsenceType.Unjustified,
            SchoolYear = Year,
        });

        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle)
        {
            Date = date,
        };

        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Single(vm.Students);
        DailyAbsenceStudentRow studentRow = vm.Students[0];
        Assert.Equal(2, studentRow.LegacyHours);
        Assert.True(studentRow.HasLegacyHours);
        Assert.Equal("2 س", studentRow.LegacyHoursText);
        Assert.False(studentRow.IsDirty);

        // Untouched save
        Assert.True(vm.SaveCommand.CanExecute(null));
        await vm.SaveCommand.ExecuteAsync(null);

        // Not marked for deletion, not saved as modified
        Assert.Empty(repo.SavedDeleteCodes);
        Assert.Empty(repo.SavedDayRows);
    }

    [Fact]
    public async Task UntickSessionStatusSaveReplacesStatuses()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));

        FakeAbsenceRepository repo = new();
        DateOnly date = new(2025, 10, 6);
        repo.SessionStatuses.Add(new ClassSessionStatus
        {
            Section = "1AC-1",
            SessionDate = date,
            Slot = "8-9",
            Status = "not_held",
            SchoolYear = Year,
        });

        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle)
        {
            SchoolYear = Year,
            SelectedSection = "1AC-1",
            Date = date,
        };

        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        // 8-9 should be NotHeld initially
        ClassSessionSlotItem slot89 = Assert.Single(vm.SessionSlots, s => s.Slot == "8-9");
        Assert.True(slot89.NotHeld);

        // Untick it
        slot89.NotHeld = false;

        await vm.SaveCommand.ExecuteAsync(null);

        // SavedStatuses must be empty (unticked cleared)
        Assert.Empty(repo.SavedStatuses);
    }

    [Fact]
    public async Task SaveCommandCallsAbsenceServiceAndRepository()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));

        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle);
        vm.Date = new DateOnly(2025, 10, 6); // Monday

        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Single(vm.Students);
        vm.Students[0].Slots[0].IsChecked = true;

        Assert.True(vm.CanSave);
        Assert.True(vm.SaveCommand.CanExecute(null));

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Single(repo.SavedDayRows);
        Assert.Equal("S1", repo.SavedDayRows[0].StudentCode);
        Assert.False(repo.SavedDayRows[0].IsFullDay);
        Assert.Equal("8-9", repo.SavedDayRows[0].Slots);
    }

    [Fact]
    public async Task LoadRosterWithUnavailableTimetableEnablesAllSlotsWithoutThrowing()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));

        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();
        ITimetableQuery unavailableTimetable = UnavailablePort.Create<ITimetableQuery>();

        DailyAbsencesViewModel vm = new(
            service, sink, students, new FakeYearProvider(), timetableQuery: unavailableTimetable, cycleCode: Cycle);
        vm.Date = new DateOnly(2025, 10, 6); // Monday

        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Single(vm.Students);
        Assert.All(vm.Students[0].Slots, slot => Assert.True(slot.IsEnabled));
    }

    [Fact]
    public async Task FullDayToggleChecksAndLocksAll11Slots()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));

        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle)
        {
            Date = new DateOnly(2025, 10, 6), // Monday
        };

        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        DailyAbsenceStudentRow row = Assert.Single(vm.Students);
        Assert.Equal(11, row.Slots.Count);
        Assert.All(row.Slots, s => Assert.False(s.IsChecked));
        Assert.All(row.Slots, s => Assert.True(s.IsEnabled));

        // Turn full day on -> checks all slots and locks them
        row.IsFullDay = true;
        Assert.All(row.Slots, s => Assert.True(s.IsChecked));
        Assert.All(row.Slots, s => Assert.False(s.IsEnabled));

        // Turn full day off -> unlocks slots
        row.IsFullDay = false;
        Assert.All(row.Slots, s => Assert.True(s.IsEnabled));
    }

    [Fact]
    public async Task SaveDailyAbsencesTriggersServiceCall()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));
        students.Students.Add(MakeStudent("S2", "مريم", "1AC", "1AC-1"));

        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DateOnly testDate = new(2025, 10, 6); // Monday
        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle)
        {
            SchoolYear = Year,
            SelectedSection = "1AC-1",
            Date = testDate,
        };
        await vm.ValidateDateAsync();
        await vm.RefreshCommand.ExecutionTask!;

        DailyAbsenceStudentRow row1 = new()
        {
            Rank = 1,
            StudentCode = "S1",
            FullName = "أحمد",
            AbsenceType = AbsenceType.Unjustified,
        };
        foreach (string slot in DailyAbsencesViewModel.SlotKeys)
        {
            row1.Slots.Add(new DailySlotCell { SlotKey = slot, AccessibleName = $"أحمد – {slot}" });
        }
        // Check 1 slot for S1
        row1.Slots[0].IsChecked = true;

        DailyAbsenceStudentRow row2 = new()
        {
            Rank = 2,
            StudentCode = "S2",
            FullName = "مريم",
            AbsenceType = AbsenceType.Justified,
            Reason = "مرض",
        };
        foreach (string slot in DailyAbsencesViewModel.SlotKeys)
        {
            row2.Slots.Add(new DailySlotCell { SlotKey = slot, AccessibleName = $"مريم – {slot}" });
        }
        // Full day for S2
        row2.IsFullDay = true;

        vm.Students.Add(row1);
        vm.Students.Add(row2);

        // Check a session status slot
        vm.SessionSlots[0].NotHeld = true;
        vm.SessionSlots[1].NoAbsence = true;

        await vm.SaveAsync();

        // Verify service saved the daily absences
        Assert.Equal(2, repo.SavedDayRows.Count);
        AbsenceDay savedS1 = repo.SavedDayRows.First(r => r.StudentCode == "S1");
        Assert.False(savedS1.IsFullDay);
        Assert.Equal(1, savedS1.Hours);
        Assert.Equal("8-9", savedS1.Slots);
        Assert.Equal(AbsenceType.Unjustified, savedS1.AbsenceType);

        AbsenceDay savedS2 = repo.SavedDayRows.First(r => r.StudentCode == "S2");
        Assert.True(savedS2.IsFullDay);
        Assert.Equal(0, savedS2.Hours);
        Assert.Equal(AbsenceType.Justified, savedS2.AbsenceType);
        Assert.Equal("مرض", savedS2.Reason);

        // Verify session statuses
        Assert.Equal(2, repo.SavedStatuses.Count);
        Assert.Contains(repo.SavedStatuses, s => s.Slot == "8-9" && s.Status == "not_held");
        Assert.Contains(repo.SavedStatuses, s => s.Slot == "9-10" && s.Status == "no_absence");

        Assert.Equal("تم حفظ الغياب بنجاح", vm.StatusMessage);
    }

    [Fact]
    public async Task UncheckingPreviouslyAbsentStudentTriggersDeletion()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));

        FakeAbsenceRepository repo = new();
        DateOnly testDate = new(2025, 10, 6);
        repo.DayRows.Add(new AbsenceDay
        {
            StudentCode = "S1",
            AbsenceDate = testDate,
            IsFullDay = true,
            SchoolYear = Year,
            CycleCode = Cycle,
        });

        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle)
        {
            Date = testDate,
        };

        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Single(vm.Students);
        Assert.True(vm.Students[0].IsFullDay);

        // User unchecks the student (they are present now)
        vm.Students[0].IsFullDay = false;
        foreach (var slot in vm.Students[0].Slots)
        {
            slot.IsChecked = false;
        }

        await vm.SaveAsync();

        // Verify S1 is included in delete codes
        Assert.Empty(repo.SavedDayRows);
        Assert.Contains("S1", repo.SavedDeleteCodes);
    }

    [Fact]
    public async Task AbsenceWeeklyViewModelConsumesAbsenceDay()
    {
        DateOnly monday = new(2025, 10, 6);
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));
        students.Students.Add(MakeStudent("S2", "سارة", "1AC", "1AC-1"));

        FakeAbsenceRepository repo = new();
        // Add AbsenceDay rows instead of dated absences rows
        repo.DayRows.Add(new AbsenceDay
        {
            StudentCode = "S1",
            AbsenceDate = monday,
            AbsenceType = AbsenceType.Justified,
            SchoolYear = Year,
            CycleCode = Cycle,
        });
        repo.DayRows.Add(new AbsenceDay
        {
            StudentCode = "S2",
            AbsenceDate = monday.AddDays(1),
            AbsenceType = AbsenceType.Unjustified,
            SchoolYear = Year,
            CycleCode = Cycle,
        });

        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        AbsenceWeeklyViewModel vm = new(
            sink, Cycle, students, service, new FakeYearProvider(), repo)
        {
            WeekStart = monday,
        };

        await vm.ActivateAsync();
        vm.ClassName = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Equal(2, vm.Sheet.Count);
        WeeklySheetRow s1Row = vm.Sheet.First(r => r.StudentCode == "S1");
        Assert.Equal(AbsenceWeeklyViewModel.JustifiedMark, s1Row.DayMarks[0]);

        WeeklySheetRow s2Row = vm.Sheet.First(r => r.StudentCode == "S2");
        Assert.Equal(AbsenceWeeklyViewModel.UnjustifiedMark, s2Row.DayMarks[1]);
        Assert.Equal(string.Empty, s2Row.DayMarks[0]);
    }

    [Fact]
    public void ExpandCertificateCreatesMultipleAbsenceDaysWithoutCollapsing()
    {
        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        AbsencesViewModel vm = new(service, sink)
        {
            SchoolYear = Year,
        };

        // 3-day medical certificate: Monday to Wednesday
        DateOnly start = new(2025, 10, 6);
        DateOnly end = new(2025, 10, 8);

        IReadOnlyList<AbsenceDay> days = vm.ExpandCertificate("S1", start, end);

        // Verify 3 distinct AbsenceDay rows (not collapsed into 1 row!)
        Assert.Equal(3, days.Count);
        Assert.All(days, d =>
        {
            Assert.Equal("S1", d.StudentCode);
            Assert.Equal(Year, d.SchoolYear);
            Assert.Equal(AbsenceType.Justified, d.AbsenceType);
            Assert.Equal("certificate", d.Source);
            Assert.True(d.IsFullDay);
            Assert.Equal(0, d.Hours);
            Assert.Equal("شهادة طبية", d.Reason);
        });

        Assert.Equal(start, days[0].AbsenceDate);
        Assert.Equal(start.AddDays(1), days[1].AbsenceDate);
        Assert.Equal(end, days[2].AbsenceDate);
    }
    private sealed class FakeMessages : IMessageService
    {
        public bool ConfirmAnswer { get; set; } = true;
        public int ConfirmCalls { get; private set; }
        public ConfirmRequest? LastRequest { get; private set; }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            ConfirmCalls++;
            LastRequest = request;
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, false));
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotImplementedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) =>
            Task.FromResult(request.Buttons.Contains("احتفاظ بالمسودة") ? 1 : 0);
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }

    [Fact]
    public async Task EditingRowOrSlotMarksPageDirty()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));

        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle);
        vm.Date = new DateOnly(2025, 10, 6);
        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.False(vm.IsDirty);
        var student = Assert.Single(vm.Students);

        // Check a slot
        student.Slots[0].IsChecked = true;
        Assert.True(student.IsDirty);
        Assert.True(vm.IsDirty);

        vm.ClearDirty();
        Assert.False(vm.IsDirty);

        // Full day toggle
        student.IsFullDay = true;
        Assert.True(vm.IsDirty);

        vm.ClearDirty();
        student.AbsenceType = AbsenceType.Justified;
        Assert.True(vm.IsDirty);

        vm.ClearDirty();
        student.Reason = "مبرر طبي";
        Assert.True(vm.IsDirty);

        vm.ClearDirty();
        vm.SessionSlots[0].NotHeld = true;
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task ChangingDateWithDirtyEditsPromptsAndCancellingRevertsDateWithoutReload()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));

        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();
        FakeMessages messages = new() { ConfirmAnswer = false };

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle, messages: messages);
        DateOnly originalDate = new(2025, 10, 6);
        DateOnly newDate = new(2025, 10, 7);
        vm.Date = originalDate;
        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        vm.Students[0].Slots[0].IsChecked = true;
        Assert.True(vm.IsDirty);

        // Attempt date change, refused by user
        vm.Date = newDate;

        Assert.Equal(1, messages.ConfirmCalls);
        Assert.Equal(originalDate, vm.Date);
        Assert.True(vm.IsDirty);
        Assert.True(vm.Students[0].Slots[0].IsChecked);

        // Allow confirmation
        messages.ConfirmAnswer = true;
        vm.Date = newDate;

        Assert.Equal(2, messages.ConfirmCalls);
        Assert.Equal(newDate, vm.Date);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task ChangingSectionWithDirtyEditsPromptsAndCancellingRevertsSectionWithoutReload()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));
        students.Students.Add(MakeStudent("S2", "فاطمة", "1AC", "1AC-2"));

        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();
        FakeMessages messages = new() { ConfirmAnswer = false };

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle, messages: messages);
        vm.Date = new DateOnly(2025, 10, 6);
        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Equal("1AC-1", vm.SelectedSection);
        vm.Students[0].Slots[0].IsChecked = true;
        Assert.True(vm.IsDirty);

        // Attempt section change, cancelled by user
        vm.SelectedSection = "1AC-2";

        Assert.Equal(1, messages.ConfirmCalls);
        Assert.Equal("1AC-1", vm.SelectedSection);
        Assert.True(vm.IsDirty);
        Assert.Equal("S1", vm.Students[0].StudentCode);

        // Confirm
        messages.ConfirmAnswer = true;
        vm.SelectedSection = "1AC-2";

        Assert.Equal(2, messages.ConfirmCalls);
        Assert.Equal("1AC-2", vm.SelectedSection);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task ClearingLegacyHoursZeroesHoursAndRoutesIntoDeleteCodesOnSave()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));

        DateOnly date = new(2025, 10, 6);
        FakeAbsenceRepository repo = new();
        repo.DayRows.Add(new AbsenceDay
        {
            StudentCode = "S1",
            SchoolYear = Year,
            AbsenceDate = date,
            Hours = 2.0,
            Slots = "",
            IsFullDay = false,
            AbsenceType = AbsenceType.Unjustified,
        });

        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle);
        vm.Date = date;
        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        Assert.Single(vm.Students);
        var row = vm.Students[0];
        Assert.Equal(2.0, row.LegacyHours);
        Assert.True(row.HasLegacyHours);
        Assert.False(row.IsDirty);
        Assert.False(vm.IsDirty);

        // Clear legacy hours
        row.ClearLegacyHours();
        Assert.Equal(0, row.LegacyHours);
        Assert.False(row.HasLegacyHours);
        Assert.True(row.IsDirty);
        Assert.True(vm.IsDirty);

        await vm.SaveAsync();

        Assert.Empty(repo.SavedDayRows);
        Assert.Single(repo.SavedDeleteCodes);
        Assert.Equal("S1", repo.SavedDeleteCodes[0]);
        Assert.False(row.IsDirty);
        Assert.False(vm.IsDirty);

        // Saving a second time without edits is no-op
        repo.SavedDeleteCodes.Clear();
        await vm.SaveAsync();
        Assert.Empty(repo.SavedDeleteCodes);
    }

    [Fact]
    public async Task FailedRosterReadCanBeRetriedAndOnlySuccessfulEmptyReadShowsEmptySection()
    {
        bool unavailable = true;
        FakeStudentRepository students = new()
        {
            BeforeSectionRead = _ => unavailable
                ? Task.FromException(new InvalidOperationException("Repository offline"))
                : Task.CompletedTask,
        };
        FakeYearProvider years = new();
        using DailyAbsencesViewModel vm = new(CreateService(new FakeAbsenceRepository()),
            new RecordingErrorSink(), students, years, cycleCode: Cycle,
            localizer: new ResxLocalizer { CurrentCulture = CultureInfo.GetCultureInfo("fr") });
        vm.Date = new DateOnly(2025, 10, 6);
        await vm.ActivateAsync();
        Assert.False(vm.IsEmpty);

        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        Assert.StartsWith("La lecture des absences", vm.ReadError);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.CanSave);
        Assert.True(vm.RefreshCommand.CanExecute(null));

        unavailable = false;
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Null(vm.ReadError);
        Assert.True(vm.IsEmpty);
        Assert.Equal("La section est vide", vm.EmptySectionText);

        vm.SelectedDate = null;
        Assert.StartsWith("Saisissez une date valide", vm.DateValidationError);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        vm.SelectedDate = new DateTime(2025, 10, 6);
        await vm.RefreshCommand.ExecutionTask!;
        Assert.True(vm.IsEmpty);

        await years.SetActiveAsync("2026/2027");
        await vm.ActivateAsync();
        Assert.Null(vm.SelectedSection);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task OverlappingLoadsOnlyPopulateNewestSectionData()
    {
        var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeStudentRepository students = new()
        {
            BeforeSectionRead = section => section == "1AC-1" ? firstRead.Task : Task.CompletedTask,
        };
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));
        students.Students.Add(MakeStudent("S2", "فاطمة", "1AC", "1AC-2"));

        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        RecordingErrorSink sink = new();

        DailyAbsencesViewModel vm = new(service, sink, students, new FakeYearProvider(), cycleCode: Cycle);
        vm.Date = new DateOnly(2025, 10, 6);
        await vm.ActivateAsync();

        vm.SelectedSection = "1AC-1";
        Task olderLoad = vm.RefreshCommand.ExecutionTask!;
        Assert.False(olderLoad.IsCompleted);

        vm.SelectedSection = "1AC-2";
        await vm.RefreshCommand.ExecutionTask!;
        Assert.Equal("S2", Assert.Single(vm.Students).StudentCode);

        firstRead.SetResult();
        await olderLoad;
        Assert.Equal("S2", Assert.Single(vm.Students).StudentCode);
    }

    [Fact]
    public async Task RefreshCommandPromptsWhenDirtyAndKeepsEditsWhenDeclined()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));
        FakeAbsenceRepository repo = new();
        AbsenceService service = CreateService(repo);
        FakeMessages messages = new() { ConfirmAnswer = false };

        DailyAbsencesViewModel vm = new(
            service, new RecordingErrorSink(), students, new FakeYearProvider(),
            messages: messages, cycleCode: Cycle);
        vm.Date = new DateOnly(2025, 10, 6);
        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        DailyAbsenceStudentRow row = Assert.Single(vm.Students);
        row.Slots[0].IsChecked = true;
        Assert.True(vm.IsDirty);

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(1, messages.ConfirmCalls);
        Assert.True(vm.IsDirty);
        Assert.True(row.Slots[0].IsChecked);
    }

    [Fact]
    public async Task ClearLegacyHoursCommandClearsHoursAndDisablesWhenReadOnly()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));
        DateOnly date = new(2025, 10, 6);
        FakeAbsenceRepository repo = new();
        repo.DayRows.Add(new AbsenceDay
        {
            StudentCode = "S1",
            SchoolYear = Year,
            AbsenceDate = date,
            Hours = 3.0,
            Slots = "",
            IsFullDay = false,
            AbsenceType = AbsenceType.Unjustified,
        });

        DailyAbsencesViewModel vm = new(
            CreateService(repo), new RecordingErrorSink(), students, new FakeYearProvider(), cycleCode: Cycle);
        vm.Date = date;
        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        DailyAbsenceStudentRow row = Assert.Single(vm.Students);
        Assert.True(vm.ClearLegacyHoursCommand.CanExecute(row));

        row.IsEditable = false;
        Assert.False(vm.ClearLegacyHoursCommand.CanExecute(row));

        row.IsEditable = true;
        vm.ClearLegacyHoursCommand.Execute(row);
        Assert.False(row.HasLegacyHours);
        Assert.True(row.IsDirty);
        Assert.False(vm.ClearLegacyHoursCommand.CanExecute(row));
    }

    [Theory]
    [InlineData("connection")]
    [InlineData("timeout")]
    [InlineData("in-flight")]
    [InlineData("invalid-json")]
    [InlineData("null-json")]
    public async Task UnconfirmedPilotSaveKeepsDailyEditsAndManuallyReplaysTheSameOperation(string failure)
    {
        using var server = new DailySaveHttpHandler
        {
            FirstSave = () => failure switch
            {
                "connection" => throw new HttpRequestException("Connection lost"),
                "timeout" => throw new TaskCanceledException("HTTP timeout"),
                "in-flight" => new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = JsonContent.Create(new ApiErrorResponse("OPERATION_IN_FLIGHT", "Busy")),
                },
                "invalid-json" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{") },
                "null-json" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null") },
                _ => throw new ArgumentOutOfRangeException(nameof(failure)),
            },
        };
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://daily.example.test/") };
        RecordingErrorSink sink = new();
        using DailyAbsencesViewModel vm = await OpenPilotDailyAbsencesAsync(http, sink);
        DailyAbsenceStudentRow row = Assert.Single(vm.Students);
        row.Slots[0].IsChecked = true;
        vm.SessionSlots[1].NotHeld = true;

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("لم يتم تأكيد", vm.StatusMessage);
        Assert.True(vm.IsDirty);
        Assert.True(row.IsDirty);
        Assert.True(row.Slots[0].IsChecked);
        Assert.True(vm.SessionSlots[1].NotHeld);
        Assert.False(vm.IsBusy);
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.Empty(sink.Reported);
        Assert.Single(server.Saves);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(2, server.Saves.Count);
        Assert.Equal(server.Saves[0], server.Saves[1]);
        Assert.False(vm.IsDirty);
        Assert.False(row.IsDirty);
        Assert.Equal("تم حفظ الغياب بنجاح", vm.StatusMessage);
    }

    [Fact]
    public async Task PilotRetryConfirmsTheOriginalSaveBeforeSubmittingNewerDailyEdits()
    {
        using var server = new DailySaveHttpHandler { FirstSave = () => throw new TimeoutException() };
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://daily.example.test/") };
        using DailyAbsencesViewModel vm = await OpenPilotDailyAbsencesAsync(http, new RecordingErrorSink());
        DailyAbsenceStudentRow row = Assert.Single(vm.Students);
        row.Slots[0].IsChecked = true;
        await vm.SaveCommand.ExecuteAsync(null);

        row.Slots[0].IsChecked = false;
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(server.Saves[0], server.Saves[1]);
        Assert.True(vm.IsDirty);
        Assert.True(row.IsDirty);
        Assert.False(row.Slots[0].IsChecked);
        Assert.Contains("التعديلات الأحدث", vm.StatusMessage);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(3, server.Saves.Count);
        Assert.NotEqual(server.Saves[0].OperationId, server.Saves[2].OperationId);
        Assert.Contains("\"deleteStudentCodes\":[\"S1\"]", server.Saves[2].Body);
        using var original = System.Text.Json.JsonDocument.Parse(server.Saves[0].Body);
        using var deletion = System.Text.Json.JsonDocument.Parse(server.Saves[2].Body);
        Assert.Equal(0, original.RootElement.GetProperty("expectedDayRows").GetArrayLength());
        Assert.False(original.RootElement.TryGetProperty("sessionStatuses", out var statuses)
            && statuses.ValueKind != System.Text.Json.JsonValueKind.Null);
        Assert.False(original.RootElement.TryGetProperty("sessionStatusChanges", out _));
        Assert.Equal(original.RootElement.GetProperty("dayRows").GetRawText(),
            deletion.RootElement.GetProperty("expectedDayRows").GetRawText());
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task ConcurrentDailyEditPreservesTheUnsavedRowForReview()
    {
        using var server = new DailySaveHttpHandler
        {
            FirstSave = () => new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(new ApiErrorResponse("ABSENCE_DAY_CONFLICT", "Changed")),
            },
        };
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://daily.example.test/") };
        RecordingErrorSink sink = new();
        using DailyAbsencesViewModel vm = await OpenPilotDailyAbsencesAsync(http, sink);
        DailyAbsenceStudentRow row = Assert.Single(vm.Students);
        row.Slots[0].IsChecked = true;
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Single(server.Saves);
        Assert.True(row.Slots[0].IsChecked);
        Assert.True(row.IsDirty);
        Assert.True(vm.IsDirty);
        Assert.Contains("جلسة أخرى", vm.StatusMessage);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task ConcurrentSessionChangeKeepsSlotAndStudentInputsForReview()
    {
        using var server = new DailySaveHttpHandler
        {
            OpenedStatuses = [new("8-9", ClassSessionStatus.NotHeld), new("9-10", ClassSessionStatus.NoAbsence)],
            FirstSave = () => new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = JsonContent.Create(new ApiErrorResponse("ABSENCE_SESSION_CONFLICT", "Changed")),
            },
        };
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://daily.example.test/") };
        RecordingErrorSink sink = new();
        using DailyAbsencesViewModel vm = await OpenPilotDailyAbsencesAsync(http, sink);
        var row = Assert.Single(vm.Students);
        row.Slots.Single(s => s.SlotKey == "10-11").IsChecked = true;
        var slot = Assert.Single(vm.SessionSlots, s => s.Slot == "8-9");
        slot.NotHeld = false;

        await vm.SaveCommand.ExecuteAsync(null);

        var sent = Assert.Single(server.Saves);
        var request = System.Text.Json.JsonSerializer.Deserialize<SaveDailyAbsencesRequest>(
            sent.Body, System.Text.Json.JsonSerializerOptions.Web)!;
        Assert.Equal(new DailySessionStatusChangeDto("8-9", ClassSessionStatus.NotHeld, null),
            Assert.Single(request.SessionStatusChanges!));
        Assert.Null(request.SessionStatuses);
        Assert.Single(request.DayRows);
        Assert.False(slot.NotHeld);
        Assert.True(row.Slots.Single(s => s.SlotKey == "10-11").IsChecked);
        Assert.True(vm.IsDirty);
        Assert.Contains("حالة إحدى الحصص", vm.StatusMessage);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task SessionRetryReplaysTheSameRequestAndUsesTheConfirmedStatusForLaterEdits()
    {
        using var server = new DailySaveHttpHandler { FirstSave = () => throw new TimeoutException() };
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://daily.example.test/") };
        using DailyAbsencesViewModel vm = await OpenPilotDailyAbsencesAsync(http, new RecordingErrorSink());
        var slot = Assert.Single(vm.SessionSlots, s => s.Slot == "8-9");
        slot.NotHeld = true;
        await vm.SaveCommand.ExecuteAsync(null);
        slot.NoAbsence = true;
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(server.Saves[0], server.Saves[1]);
        Assert.True(vm.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(3, server.Saves.Count);
        Assert.NotEqual(server.Saves[0].OperationId, server.Saves[2].OperationId);
        var request = System.Text.Json.JsonSerializer.Deserialize<SaveDailyAbsencesRequest>(
            server.Saves[2].Body, System.Text.Json.JsonSerializerOptions.Web)!;
        Assert.Equal(new DailySessionStatusChangeDto("8-9", ClassSessionStatus.NotHeld, ClassSessionStatus.NoAbsence),
            Assert.Single(request.SessionStatusChanges!));
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task DefinitivePilotSaveRejectionUsesTheNormalErrorPathAndKeepsEdits()
    {
        using var server = new DailySaveHttpHandler
        {
            FirstSave = () => new HttpResponseMessage(HttpStatusCode.BadRequest),
        };
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://daily.example.test/") };
        RecordingErrorSink sink = new();
        using DailyAbsencesViewModel vm = await OpenPilotDailyAbsencesAsync(http, sink);
        DailyAbsenceStudentRow row = Assert.Single(vm.Students);
        row.Slots[0].IsChecked = true;

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.IsType<Pencil2ApiException>(Assert.Single(sink.Reported));
        Assert.Null(vm.StatusMessage);
        Assert.True(vm.IsDirty);
        Assert.True(row.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.NotEqual(server.Saves[0].OperationId, server.Saves[1].OperationId);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task DraftSurvivesAbruptTerminationWhileTypingDailyReason()
    {
        using var server = new DailySaveHttpHandler { FirstSave = () => throw new InvalidOperationException() };
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://daily.example.test/") };
        await InputProtection.AbruptEditorExit.VerifyAsync<DailyAbsencesViewModelTests>(
            nameof(DraftSurvivesAbruptTerminationWhileTypingDailyReason), async (directory, ready) =>
            {
                using var editor = await OpenPilotDailyAbsencesAsync(http, new(), directory);
                var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                editor.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(editor.DraftStatus) && editor.DraftStatus?.StartsWith(
                        "مسودة على هذا الجهاز", StringComparison.Ordinal) == true) { written.TrySetResult(); }
                };
                var row = Assert.Single(editor.Students);
                row.Slots[0].IsChecked = true;
                var cell = new System.Windows.Controls.TextBox { DataContext = row };
                cell.SetBinding(System.Windows.Controls.TextBox.TextProperty, new System.Windows.Data.Binding("Reason")
                    { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged });
                cell.SetCurrentValue(System.Windows.Controls.TextBox.TextProperty, "unfinished reason ");
                await written.Task.WaitAsync(TimeSpan.FromSeconds(12));
                Assert.Equal("unfinished reason ", cell.Text);
                Assert.Empty(server.Saves);
                await ready();
                GC.KeepAlive(cell);
            }, async directory =>
            {
                using var next = await OpenPilotDailyAbsencesAsync(http, new(), directory);
                var row = Assert.Single(next.Students);
                Assert.Equal("unfinished reason ", row.Reason);
                Assert.True(row.Slots[0].IsChecked);
                Assert.True(next.IsDirty);
                Assert.Empty(server.Saves);
            });
    }

    [Fact]
    public async Task DraftAfterLostDailyResponseRestoresOnlyNewInputInNewAuthenticatedSession()
    {
        using var server = new DailySaveHttpHandler { FirstSave = () => throw new TimeoutException() };
        using var http = new HttpClient(server) { BaseAddress = new Uri("https://daily.example.test/") };
        var root = System.IO.Directory.CreateTempSubdirectory();
        try
        {
            using (var before = await OpenPilotDailyAbsencesAsync(http, new(), root.FullName))
            {
                before.Students[0].Slots[0].IsChecked = true;
                before.Students[0].Reason = "initial synthetic reason";
                await before.SaveAsync();
                Assert.Single(server.Saves);
                before.Students[0].Reason = "unfinished value ";
                Assert.True(await before.TryLeaveAsync(default));
            }
            using var after = await OpenPilotDailyAbsencesAsync(http, new(), root.FullName);
            Assert.Equal("unfinished value ", after.Students[0].Reason);
            Assert.True(after.IsDirty);
            Assert.Single(server.Saves);
            Assert.Equal(server.Saves[0].OperationId, server.CheckedId);
            await after.SaveAsync();
            Assert.Equal(2, server.Saves.Count);
            Assert.NotEqual(server.Saves[0].OperationId, server.Saves[1].OperationId);
            Assert.Empty(root.GetFiles("*.draft"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task RealtimeAbsenceReadKeepsReasonEnteredDuringNetworkRead()
    {
        using var handler = new DailySaveHttpHandler { FirstSave = () => throw new InvalidOperationException() };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://school.example.test/") };
        using var vm = await OpenPilotDailyAbsencesAsync(http, new RecordingErrorSink());
        var row = Assert.Single(vm.Students);
        var incoming = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.DelayScreenRead = incoming.Task;
        Task<bool> read = vm.ReconcileRealtimeAsync(() => true, default);
        Assert.False(read.IsCompleted);
        row.Reason = "synthetic draft";
        incoming.SetResult();
        Assert.False(await read);
        Assert.Same(row, Assert.Single(vm.Students));
        Assert.Equal("synthetic draft", row.Reason);
        Assert.True(vm.IsDirty);
        Assert.Empty(handler.Saves);
    }

    private static async Task<DailyAbsencesViewModel> OpenPilotDailyAbsencesAsync(HttpClient http, RecordingErrorSink sink,
        string? directory = null)
    {
        FixtureClock clock = new();
        Pencil2HttpPilotClient client = new(http);
        Uri uri = http.BaseAddress!;
        PilotSessionState session = new(new ServerPilotOptions(Enabled: true, BaseUrl: uri.AbsoluteUri),
            new SessionContext(), _ => client, clock) { DraftDirectory = directory };
        session.CompleteLoginAsync(uri, new LoginResponse("daily-test-token", clock.GetUtcNow().AddHours(1),
            new SessionInfoDto(1, "test", null, Roles.Directeur, false, [Cycle], Year, 1)));
        session.SyncDestination(Cycle, Year);
        var gateway = new PilotDailyAbsencesGateway(session,
            new PilotIdempotentOperationRunner(maxTransientRetries: 0), new PilotHolidayProvider());
        var students = new FakeStudentRepository { Students = { new Student { Section = "1AC-1", Level = "1AC" } } };
        DailyAbsencesViewModel vm = new(CreateService(new FakeAbsenceRepository(), clock), sink, students,
            new FakeYearProvider(), cycleCode: Cycle, timeProvider: clock, pilotGateway: gateway,
            pilotSession: directory is null ? null : session, messages: directory is null ? null : new FakeMessages());
        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        Assert.True(vm.CanSave, vm.ReadError ?? vm.DateValidationError);
        return vm;
    }

    private sealed class DailySaveHttpHandler : HttpMessageHandler
    {
        public required Func<HttpResponseMessage> FirstSave { get; init; }
        public Task? DelayScreenRead { get; set; }
        public IReadOnlyList<DailySessionStatusDto> OpenedStatuses { get; init; } = [];
        public string? CheckedId { get; private set; }
        public List<(string OperationId, string Body)> Saves { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/drafts/access")
            {
                var body = await request.Content!.ReadFromJsonAsync<DraftAccessRequest>(ct);
                CheckedId = body!.Receipt?.OperationId;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new DraftAccessResponse(1,
                    "synthetic", "school", new byte[32], CheckedId is null ? DraftOutcome.Unknown : DraftOutcome.Applied)) };
            }
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/api/v1/absences/daily-screen", request.RequestUri?.AbsolutePath);
                if (DelayScreenRead is { } delay) { await delay.WaitAsync(ct); }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new DailyAbsencesScreenResponse(Year, Cycle, "1AC-1",
                        new DateOnly(2025, 12, 1), false, null, [new(1, "S1", "Student", "1AC-1", "active")],
                        Saves.Count == 0 ? [] : [new("S1", AbsenceTypeText.Unjustified, 1, false, "8-9", "initial synthetic reason")],
                        OpenedStatuses)),
                };
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            string operationId = Assert.Single(request.Headers.GetValues(Pencil2HttpHeaders.OperationId));
            string bodyText = await request.Content!.ReadAsStringAsync(ct);
            using var payload = System.Text.Json.JsonDocument.Parse(bodyText);
            Assert.Equal(payload.RootElement.TryGetProperty("sessionStatusChanges", out _)
                ? "/api/v1/absences/daily-save-checked"
                : "/api/v1/absences/daily-save", request.RequestUri?.AbsolutePath);
            Saves.Add((operationId, bodyText));
            return Saves.Count == 1 ? FirstSave() : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new SaveDailyAbsencesResponse(1, operationId, 1)),
            };
        }
    }

    [Fact]
    public async Task StaleSaveUnexpectedFailureLogsRedactedDiagnosticsWithoutMutatingCurrentScope()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));
        students.Students.Add(MakeStudent("S2", "فاطمة", "1AC", "1AC-2"));

        var saveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeAbsenceRepository repo = new()
        {
            BeforeDailySave = async _ =>
            {
                saveStarted.TrySetResult();
                await saveGate.Task.ConfigureAwait(false);
            },
        };

        RecordingErrorSink errorSink = new();
        var logSink = new CollectingLogSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(logSink).CreateLogger();

        using DailyAbsencesViewModel vm = new(
            CreateService(repo), errorSink, students, new FakeYearProvider(), cycleCode: Cycle, logger: logger)
        {
            Date = new DateOnly(2025, 10, 6),
        };
        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        vm.Students[0].Slots[0].IsChecked = true;
        vm.Students[0].Reason = "سبب طبي خاص";

        Task staleSave = vm.SaveCommand.ExecuteAsync(null);
        await saveStarted.Task;

        vm.SelectedSection = "1AC-2";
        await vm.RefreshCommand.ExecutionTask!;
        Assert.Equal("S2", Assert.Single(vm.Students).StudentCode);
        vm.Students[0].Slots[1].IsChecked = true;
        Assert.True(vm.IsDirty);

        const string privateError = "sqlite disk error: S1 أحمد سبب طبي خاص 1AC-1";
        saveGate.SetException(new InvalidOperationException(privateError));
        await staleSave;

        Assert.Empty(errorSink.Reported);
        Assert.Empty(errorSink.Described);
        Assert.Equal("1AC-2", vm.SelectedSection);
        Assert.Equal("S2", Assert.Single(vm.Students).StudentCode);
        Assert.True(vm.Students[0].Slots[1].IsChecked);
        Assert.True(vm.IsDirty);
        Assert.Null(vm.ReadError);
        Assert.NotEqual("تم حفظ الغياب بنجاح", vm.StatusMessage);

        LogEvent logged = Assert.Single(logSink.Events);
        Assert.Equal(LogEventLevel.Warning, logged.Level);
        Assert.Null(logged.Exception);
        string rendered = logged.RenderMessage(CultureInfo.InvariantCulture);
        Assert.Contains(nameof(InvalidOperationException), rendered);
        Assert.DoesNotContain("sqlite disk error", rendered);
        Assert.DoesNotContain("S1", rendered);
        Assert.DoesNotContain("أحمد", rendered);
        Assert.DoesNotContain("سبب طبي خاص", rendered);
        Assert.DoesNotContain("1AC-1", rendered);
    }

    [Fact]
    public async Task StaleSaveCancelAndValidationStaySilentWhileCurrentSavePreservesNormalBehavior()
    {
        FakeStudentRepository students = new();
        students.Students.Add(MakeStudent("S1", "أحمد", "1AC", "1AC-1"));
        students.Students.Add(MakeStudent("S2", "فاطمة", "1AC", "1AC-2"));

        FakeAbsenceRepository repo = new();
        RecordingErrorSink sink = new();
        using DailyAbsencesViewModel vm = new(
            CreateService(repo), sink, students, new FakeYearProvider(), cycleCode: Cycle)
        {
            Date = new DateOnly(2025, 10, 6),
        };
        await vm.ActivateAsync();
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;

        // 1. Stale cancellation stays silent
        var cancelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        repo.BeforeDailySave = async _ =>
        {
            cancelStarted.TrySetResult();
            await cancelGate.Task.ConfigureAwait(false);
        };
        vm.Students[0].Slots[0].IsChecked = true;
        Task staleCancelSave = vm.SaveCommand.ExecuteAsync(null);
        await cancelStarted.Task;
        vm.SelectedSection = "1AC-2";
        await vm.RefreshCommand.ExecutionTask!;
        cancelGate.SetCanceled();
        await staleCancelSave;
        Assert.Empty(sink.Described);
        Assert.Empty(sink.Reported);

        // 2. Stale expected validation stays silent
        var validationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var validationGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        repo.BeforeDailySave = async _ =>
        {
            validationStarted.TrySetResult();
            await validationGate.Task.ConfigureAwait(false);
        };
        vm.Students[0].Slots[0].IsChecked = true;
        Task staleValidationSave = vm.SaveCommand.ExecuteAsync(null);
        await validationStarted.Task;
        vm.SelectedSection = "1AC-1";
        await vm.RefreshCommand.ExecutionTask!;
        validationGate.SetException(new AbsenceValidationException("تاريخ غير صالح"));
        await staleValidationSave;
        Assert.Empty(sink.Described);
        Assert.Empty(sink.Reported);

        // 3. Current-generation validation still reports via command error sink
        vm.Students[0].Slots[0].IsChecked = true;
        repo.BeforeDailySave = _ => Task.FromException(new AbsenceValidationException("بيانات غياب غير صالحة"));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Single(sink.Reported);
        Assert.IsType<AbsenceValidationException>(sink.Reported[0]);
        Assert.True(vm.IsDirty);

        // 4. Current-generation cancellation is ignored
        repo.BeforeDailySave = _ => Task.FromCanceled(new CancellationToken(canceled: true));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Single(sink.Reported);
        Assert.Empty(sink.Described);

        // 5. Current-generation success saves normally
        repo.BeforeDailySave = null;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.IsDirty);
        Assert.Equal("تم حفظ الغياب بنجاح", vm.StatusMessage);
        Assert.Single(repo.SavedDayRows);
    }

    private sealed class CollectingLogSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
