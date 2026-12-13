using System.Collections.Concurrent;
using Pencil2.App.Absences;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.App.Timetable;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Absences;

public sealed class DailyAbsencesViewModelDateValidationTests
{
    private const string Year = "2025/2026";
    private const string NewYear = "2026/2027";
    private const string Cycle = "C";

    private sealed class FixtureClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 12, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class StubActorProvider : IActorProvider
    {
        public ActorContext Current { get; } =
            new(1, Cycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });
    }

    private sealed class CallbackHolidayProvider(Func<DateOnly, bool> callback) : IHolidayProvider
    {
        public bool IsHoliday(DateOnly targetDate) => callback(targetDate);
        public ISet<DateOnly> GetHolidays() => new HashSet<DateOnly>();
    }

    private sealed class DelayedYearProvider(Task<string?> activeYear) : ISchoolYearProvider
    {
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => activeYear.WaitAsync(ct);
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([Year]);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ActivationWaitsForLazyBackgroundValidationWithoutCallingTheProviderEarly()
    {
        var year = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var validationStarted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseValidation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int callerThread = Environment.CurrentManagedThreadId;
        int calls = 0;
        CallbackHolidayProvider holidays = new(_ =>
        {
            Interlocked.Increment(ref calls);
            validationStarted.TrySetResult(Environment.CurrentManagedThreadId);
            releaseValidation.Task.GetAwaiter().GetResult();
            return false;
        });
        using DailyAbsencesViewModel vm = CreateViewModel(holidays, years: new DelayedYearProvider(year.Task));

        Task activation = vm.ActivateAsync();

        Assert.Equal(0, Volatile.Read(ref calls));
        year.SetResult(Year);
        int validationThread = await validationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEqual(callerThread, validationThread);
        Assert.True(vm.IsDateValidationPending);
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsDateValid);
        Assert.False(vm.CanLoadRoster);
        Assert.False(vm.CanSave);
        Assert.False(activation.IsCompleted);

        releaseValidation.SetResult(true);
        await activation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.IsDateValid);
        Assert.Null(vm.DateValidationError);
        Assert.False(vm.IsDateValidationPending);
    }

    [Fact]
    public async Task ChangingDateCancelsAndIgnoresAStaleHolidayResult()
    {
        DateOnly staleDate = new(2025, 10, 6);
        DateOnly latestDate = new(2025, 10, 7);
        var staleStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStale = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CallbackHolidayProvider holidays = new(date =>
        {
            if (date != staleDate)
            {
                return false;
            }

            staleStarted.TrySetResult(true);
            releaseStale.Task.GetAwaiter().GetResult();
            return true;
        });
        using DailyAbsencesViewModel vm = CreateViewModel(holidays);
        vm.SchoolYear = Year;
        await vm.ValidateDateAsync().WaitAsync(TimeSpan.FromSeconds(5));

        vm.Date = staleDate;
        Task staleValidation = vm.ValidateDateAsync();
        await staleStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.Date = latestDate;
        await vm.ValidateDateAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsDateValid);
        Assert.Null(vm.DateValidationError);

        releaseStale.SetResult(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => staleValidation.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(latestDate, vm.Date);
        Assert.True(vm.IsDateValid);
        Assert.Null(vm.DateValidationError);
        Assert.False(vm.IsDateValidationPending);
    }

    [Fact]
    public async Task ChangingSchoolYearIgnoresTheEarlierValidationResult()
    {
        var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;
        CallbackHolidayProvider holidays = new(_ =>
        {
            if (Interlocked.Increment(ref call) != 1)
            {
                return false;
            }

            firstStarted.TrySetResult(true);
            releaseFirst.Task.GetAwaiter().GetResult();
            return true;
        });
        using DailyAbsencesViewModel vm = CreateViewModel(holidays);

        vm.SchoolYear = Year;
        Task staleValidation = vm.ValidateDateAsync();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.SchoolYear = NewYear;
        await vm.ValidateDateAsync().WaitAsync(TimeSpan.FromSeconds(5));
        releaseFirst.SetResult(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => staleValidation.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(NewYear, vm.SchoolYear);
        Assert.True(vm.IsDateValid);
        Assert.Null(vm.DateValidationError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackgroundValidationPublishesAllowedDatesAndHolidaysFailClosed(bool isHoliday)
    {
        CallbackHolidayProvider holidays = new(_ => isHoliday);
        using DailyAbsencesViewModel vm = CreateViewModel(holidays);

        vm.SchoolYear = Year;
        await vm.ValidateDateAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(!isHoliday, vm.IsDateValid);
        Assert.False(vm.IsDateValidationPending);
        Assert.False(vm.IsBusy);
        if (isHoliday)
        {
            Assert.Contains("عطلة", vm.DateValidationError);
            Assert.False(vm.CanLoadRoster);
            Assert.False(vm.CanSave);
        }
        else
        {
            Assert.Null(vm.DateValidationError);
        }
    }

    [Fact]
    public async Task ActivationAndRosterReadsRunSequentiallyOffCallerThreadWithoutBlockingPrefix()
    {
        ConcurrentQueue<string> order = new();
        using ManualResetEventSlim releaseHoliday = new(false);
        using ManualResetEventSlim holidayEntered = new(false);
        using ManualResetEventSlim releaseSections = new(false);
        using ManualResetEventSlim sectionsEntered = new(false);
        using ManualResetEventSlim releaseRoster = new(false);
        using ManualResetEventSlim rosterEntered = new(false);

        CallbackHolidayProvider holidays = new(_ =>
        {
            order.Enqueue("holiday-start");
            holidayEntered.Set();
            Assert.True(releaseHoliday.Wait(TimeSpan.FromSeconds(5)));
            order.Enqueue("holiday-end");
            return false;
        });

        BlockingStudentRepository students = new(
            onListSections: () =>
            {
                order.Enqueue("sections-start");
                sectionsEntered.Set();
                Assert.True(releaseSections.Wait(TimeSpan.FromSeconds(5)));
                order.Enqueue("sections-end");
                return [("1AC-1", "1AC")];
            },
            onSearch: () =>
            {
                order.Enqueue("students-start");
                rosterEntered.Set();
                Assert.True(releaseRoster.Wait(TimeSpan.FromSeconds(5)));
                order.Enqueue("students-end");
                return
                [
                    new Student
                    {
                        Id = 1,
                        Code = "S1",
                        FullName = "أحمد",
                        Level = "1AC",
                        Section = "1AC-1",
                        SchoolYear = Year,
                        CycleCode = Cycle,
                    },
                ];
            });

        RecordingTimetableQuery timetable = new(order);
        RecordingAbsenceRepository absences = new(order);

        FixtureClock clock = new();
        AbsenceService service = new(
            absences,
            UnavailablePort.Create<IAbsenceStudentResolver>(),
            UnavailablePort.Create<IUnitOfWork>(),
            new StubActorProvider(),
            clock,
            holidays);

        using DailyAbsencesViewModel vm = new(
            service,
            new RecordingErrorSink(),
            students: students,
            schoolYears: new DelayedYearProvider(Task.FromResult<string?>(Year)),
            timetableQuery: timetable,
            cycleCode: Cycle,
            timeProvider: clock);

        // Activation returns without synchronously blocking on holiday or section SQLite reads,
        // and runs holiday validation before starting the section lookup.
        Task activation = vm.ActivateAsync();
        Assert.False(activation.IsCompleted);
        Assert.True(holidayEntered.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(sectionsEntered.IsSet);

        releaseHoliday.Set();
        Assert.True(sectionsEntered.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(activation.IsCompleted);

        releaseSections.Set();
        await activation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["1AC-1"], vm.Sections);

        // Selecting a section returns without blocking on the synchronous SQLite roster read,
        // then executes all four roster reads sequentially.
        vm.SelectedSection = "1AC-1";
        Task load = vm.RefreshCommand.ExecutionTask!;
        Assert.False(load.IsCompleted);
        Assert.True(rosterEntered.Wait(TimeSpan.FromSeconds(5)));

        releaseRoster.Set();
        await load.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("S1", Assert.Single(vm.Students).StudentCode);
        Assert.False(vm.IsDirty);
        Assert.Equal(
            [
                "holiday-start", "holiday-end",
                "sections-start", "sections-end",
                "students-start", "students-end",
                "timetable-start", "timetable-end",
                "statuses-start", "statuses-end",
                "days-start", "days-end",
            ],
            order.ToArray());
    }

    private sealed class RecordingTimetableQuery(ConcurrentQueue<string> order) : ITimetableQuery
    {
        public Task<IReadOnlyList<LessonCell>> GetLessonsAsync(
            TimetableViewKind view, string key, CancellationToken ct = default)
        {
            order.Enqueue("timetable-start");
            order.Enqueue("timetable-end");
            return Task.FromResult<IReadOnlyList<LessonCell>>([]);
        }
    }

    private sealed class RecordingAbsenceRepository(ConcurrentQueue<string> order) : IAbsenceRepository
    {
        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<ClassSessionStatus>> GetSessionStatusesAsync(
            string schoolYear, string cycleCode, string section, DateOnly sessionDate, CancellationToken ct = default)
        {
            order.Enqueue("statuses-start");
            order.Enqueue("statuses-end");
            return Task.FromResult<IReadOnlyList<ClassSessionStatus>>([]);
        }

        public Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
            string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default)
        {
            order.Enqueue("days-start");
            order.Enqueue("days-end");
            return Task.FromResult<IReadOnlyList<AbsenceDay>>([]);
        }
    }

    private sealed class BlockingStudentRepository(
        Func<IReadOnlyList<(string Section, string? Level)>> onListSections,
        Func<IReadOnlyList<Student>> onSearch) : IStudentRepository
    {
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(onListSections());

        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) =>
            Task.FromResult(onSearch());

        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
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
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private static DailyAbsencesViewModel CreateViewModel(
        IHolidayProvider holidays,
        ISchoolYearProvider? years = null)
    {
        FixtureClock clock = new();
        ActorContext actor = new(1, Cycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });
        AbsenceService service = new(
            UnavailablePort.Create<IAbsenceRepository>(),
            UnavailablePort.Create<IAbsenceStudentResolver>(),
            UnavailablePort.Create<IUnitOfWork>(),
            new StubActorProvider(),
            clock,
            holidays);

        return new DailyAbsencesViewModel(
            service,
            new RecordingErrorSink(),
            schoolYears: years,
            cycleCode: actor.CycleCode,
            timeProvider: clock);
    }
}
