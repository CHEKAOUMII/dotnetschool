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
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Xunit;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Tests.Staff;

/// <summary>Rebuild plan §6.3: form, month stats, duplicate/partial outcome, edit/delete, filters.</summary>
public sealed class StaffAttendanceViewModelTests
{
    private static readonly DateTimeOffset Now = new(2025, 10, 15, 8, 0, 0, TimeSpan.Zero);

    private sealed class FakeStaffAttendanceService : IStaffAttendanceService
    {
        public List<StaffAttendanceSaveRequest> SaveCalls { get; } = [];
        public List<StaffAttendanceSaveRequest> UpdateCalls { get; } = [];
        public List<int> DeleteCalls { get; } = [];
        public List<StaffAttendanceEntryFilter> QueryCalls { get; } = [];
        public List<string?> TeacherOptionSubjects { get; } = [];

        public StaffAttendanceMonthStats Stats { get; set; } = new(0, 0, 0);
        public bool HasTimetable { get; set; } = true;
        public List<string> SubjectOptions { get; set; } = [];
        public List<StaffTeacherOption> TeacherOptions { get; set; } = [];

        public Func<StaffAttendanceSaveRequest, StaffAttendanceSaveOutcome>? SaveHandler { get; set; }
        public Func<StaffAttendanceEntryFilter, StaffAttendancePage>? QueryHandler { get; set; }

        public Task<StaffAttendanceSaveOutcome> SaveAsync(
            StaffAttendanceSaveRequest request, CancellationToken ct = default)
        {
            SaveCalls.Add(request);
            return Task.FromResult(SaveHandler?.Invoke(request) ?? new StaffAttendanceSaveOutcome(
                1, [request.From], [], [request.From], TimetableFiltered: true));
        }

        public Task UpdateAsync(StaffAttendanceSaveRequest request, CancellationToken ct = default)
        {
            UpdateCalls.Add(request);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(int id, CancellationToken ct = default)
        {
            DeleteCalls.Add(id);
            return Task.CompletedTask;
        }

        public Task<StaffAttendancePage> QueryAsync(
            StaffAttendanceEntryFilter filter, CancellationToken ct = default)
        {
            QueryCalls.Add(filter);
            return Task.FromResult(QueryHandler?.Invoke(filter) ?? new StaffAttendancePage(0, []));
        }

        public Task<StaffAttendanceMonthStats> GetStatsAsync(CancellationToken ct = default) =>
            Task.FromResult(Stats);

        public Task<IReadOnlyList<StaffTeacherOption>> GetTeacherOptionsAsync(
            string? subject, CancellationToken ct = default)
        {
            TeacherOptionSubjects.Add(subject);
            IReadOnlyList<StaffTeacherOption> rows = TeacherOptions;
            if (!string.IsNullOrWhiteSpace(subject))
            {
                rows = [.. TeacherOptions.Where(option =>
                    option.Subject?.Contains(subject, StringComparison.Ordinal) == true)];
            }

            return Task.FromResult(rows);
        }

        public Task<IReadOnlyList<string>> GetSubjectOptionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(SubjectOptions);

        public Task<bool> HasTimetableDataAsync(CancellationToken ct = default) =>
            Task.FromResult(HasTimetable);

        public Task<IReadOnlyList<string>> GetAffectedSectionsAsync(
            int? teacherId, string teacherName, DateOnly day, AbsencePeriod period,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> GetScheduleAsync(
            int? teacherId, string teacherName, DateOnly day, AbsencePeriod period,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<DateOnly>> GetSchedulableDatesAsync(
            int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DateOnly>>([]);
    }

    private sealed class FakeUserPrompts : IUserPrompts
    {
        public bool ConfirmResult { get; set; } = true;
        public List<(string Title, string Message)> ConfirmCalls { get; } = [];
        public List<(string Message, bool IsError)> ToastCalls { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
        {
            ConfirmCalls.Add((title, message));
            return Task.FromResult(ConfirmResult);
        }

        public void Toast(string message, bool isError = false) => ToastCalls.Add((message, isError));
    }

    private sealed class FakeSchoolYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2025/2026";
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult(ActiveYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(ActiveYear is null ? [] : [ActiveYear]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private static StaffAttendanceViewModel CreateViewModel(
        FakeStaffAttendanceService service,
        FakeUserPrompts prompts,
        RecordingErrorSink errors,
        IActorProvider? actor = null,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null)
    {
        return new StaffAttendanceViewModel(
            service,
            errors,
            new ResxLocalizer(),
            prompts,
            actor ?? TestActorProvider.Admin(),
            schoolYears,
            timeProvider ?? new FakeTimeProvider(Now));
    }

    private static StaffAttendanceRecord MakeRecord(
        int id,
        DateOnly date,
        AttendanceType type = AttendanceType.Absence,
        AbsencePeriod period = AbsencePeriod.FullDay,
        int? teacherId = 1,
        string teacherName = "أحمد العلمي",
        string? subject = "رياضيات",
        string? reason = "رخصة",
        string? arrival = null,
        int? lateMinutes = null,
        string? notes = null)
    {
        return new StaffAttendanceRecord
        {
            Id = id,
            TeacherId = teacherId,
            TeacherName = teacherName,
            Subject = subject,
            AttendanceDate = date,
            Type = type,
            AbsencePeriod = period,
            Reason = reason,
            ArrivalTime = arrival,
            LateDuration = lateMinutes,
            Notes = notes,
            SchoolYear = "2025/2026",
        };
    }

    private static StaffTeacherOption Teacher(int id, string name, string? subject = "رياضيات") =>
        new(id, name, subject);

    private static async Task ExecuteAsync(IRelayCommand command, object? parameter = null)
    {
        if (command is IAsyncRelayCommand asyncCommand)
        {
            await asyncCommand.ExecuteAsync(parameter);
        }
        else
        {
            command.Execute(parameter);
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
    public async Task ActivateLoadsStatsOptionsTeachersAndFirstPage()
    {
        FakeStaffAttendanceService service = new()
        {
            Stats = new StaffAttendanceMonthStats(2, 1, 9),
            TeacherOptions = [Teacher(1, "أحمد العلمي")],
            SubjectOptions = ["رياضيات"],
        };
        StaffAttendanceRecord record = MakeRecord(4, new DateOnly(2025, 10, 14));
        service.QueryHandler = filter => new StaffAttendancePage(
            1, [new StaffAttendanceRow(record, ["1AS", "2AS"], ["08:30-10:30", "14:30-15:30"])]);
        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        StaffAttendanceViewModel vm = CreateViewModel(
            service, prompts, errors, schoolYears: new FakeSchoolYearProvider());

        await vm.ActivateAsync();

        Assert.Equal("2025/2026", vm.SchoolYear);
        Assert.Equal(2, vm.AbsencesThisMonth);
        Assert.Equal(1, vm.LatesThisMonth);
        Assert.Equal(9, vm.YearTotal);
        Assert.True(vm.HasTimetableData);
        Assert.False(vm.ShowNoTimetable);
        Assert.Single(vm.Rows);
        Assert.Equal(1, vm.Rows[0].Index);
        Assert.Equal("2025-10-14", vm.Rows[0].DateText);
        Assert.Equal("غياب", vm.Rows[0].TypeLabel);
        Assert.Equal("يوم كامل", vm.Rows[0].PeriodLabel);
        Assert.Equal("1AS، 2AS", vm.Rows[0].SectionsText);
        Assert.Equal("08:30-10:30، 14:30-15:30", vm.Rows[0].TimeText);
        Assert.Equal("2025-10-15", vm.FromDate);
        Assert.Contains("عدد السجلات: 1", vm.CounterText, StringComparison.Ordinal);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task LateRowShowsArrivalAndMinutesAndHidesTheSectionsColumn()
    {
        FakeStaffAttendanceService service = new() { Stats = new(0, 1, 1) };
        StaffAttendanceRecord record = MakeRecord(
            5,
            new DateOnly(2025, 10, 14),
            type: AttendanceType.Late,
            arrival: "08:20",
            lateMinutes: 25,
            reason: "بدون");
        service.QueryHandler = _ => new StaffAttendancePage(
            1, [new StaffAttendanceRow(record, ["1AS"], ["08:30-10:30"])]);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());

        await vm.ActivateAsync();

        StaffAttendanceGridRow row = Assert.Single(vm.Rows);
        Assert.Equal("08:20 · 25 دقيقة", row.TimeText);
        Assert.Equal("—", row.SectionsText);
        Assert.Equal("—", row.PeriodLabel);
        Assert.Equal("تأخر", row.TypeLabel);
    }

    [Fact]
    public async Task ActivateShowsTheSharedNoTimetableBannerWhenServiceReportsNoData()
    {
        FakeStaffAttendanceService service = new() { HasTimetable = false, Stats = new(0, 0, 0) };
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());

        await vm.ActivateAsync();

        Assert.True(vm.ShowNoTimetable);
        Assert.False(string.IsNullOrWhiteSpace(vm.NoTimetableText));
    }

    [Fact]
    public async Task MissingSchoolYearShowsTheLegacyErrorAndSkipsQueries()
    {
        FakeStaffAttendanceService service = new();
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(), schoolYears: null);

        await vm.ActivateAsync();

        Assert.Contains("لم يتم تحديد السنة الدراسية", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(service.QueryCalls);
    }

    [Fact]
    public async Task AbsenceRangeSaveSendsTheWholeRangeAndReloads()
    {
        FakeStaffAttendanceService service = new()
        {
            Stats = new(0, 0, 0),
            TeacherOptions = [Teacher(1, "أحمد العلمي")],
        };
        service.SaveHandler = request => new StaffAttendanceSaveOutcome(
            3,
            [request.From, request.From.AddDays(1), request.From.AddDays(2)],
            [],
            [request.From, request.From.AddDays(1), request.From.AddDays(2)],
            TimetableFiltered: true);
        FakeUserPrompts prompts = new();
        StaffAttendanceViewModel vm = CreateViewModel(
            service, prompts, new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        vm.FromDate = "2025-10-15";
        vm.ToDate = "2025-10-17";
        vm.SelectedReason = "رخصة";

        await ExecuteAsync(vm.SaveCommand);

        StaffAttendanceSaveRequest request = Assert.Single(service.SaveCalls);
        Assert.Equal<int?>(1, request.TeacherId);
        Assert.Equal("أحمد العلمي", request.TeacherName);
        Assert.Equal(AttendanceType.Absence, request.Type);
        Assert.Equal(AbsencePeriod.FullDay, request.Period);
        Assert.Equal(new DateOnly(2025, 10, 15), request.From);
        Assert.Equal(new DateOnly(2025, 10, 17), request.To);
        Assert.Equal("رخصة", request.Reason);
        Assert.Null(request.ArrivalTime);
        Assert.Null(request.LateDurationMinutes);
        Assert.Contains("تم حفظ 3 سجل", prompts.ToastCalls.Single().Message, StringComparison.Ordinal);
        Assert.Null(vm.FormError);
        Assert.Null(vm.SelectedTeacher);
        Assert.Equal("2025-10-15", vm.ToDate);
        Assert.True(service.QueryCalls.Count >= 2);
    }

    [Fact]
    public async Task LateSaveSendsArrivalAndMinutesForASingleDay()
    {
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أحمد العلمي")] };
        FakeUserPrompts prompts = new();
        StaffAttendanceViewModel vm = CreateViewModel(
            service, prompts, new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        vm.TypeCode = AttendanceTypeCodes.Late;
        vm.SelectedTeacher = service.TeacherOptions[0];
        vm.FromDate = "2025-10-15";
        vm.ArrivalTime = "08:20";
        vm.LateMinutesText = "25";

        await ExecuteAsync(vm.SaveCommand);

        StaffAttendanceSaveRequest request = Assert.Single(service.SaveCalls);
        Assert.Equal(AttendanceType.Late, request.Type);
        Assert.Null(request.To);
        Assert.Equal("08:20", request.ArrivalTime);
        Assert.Equal<int?>(25, request.LateDurationMinutes);
        Assert.Equal("تم حفظ 1 سجل", prompts.ToastCalls.Single().Message);
    }

    [Fact]
    public async Task DuplicateOutcomeToastsCombinedCountsAndKeepsNoFormError()
    {
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أحمد العلمي")] };
        service.SaveHandler = request => new StaffAttendanceSaveOutcome(
            1,
            [request.From],
            [new StaffAttendanceDuplicate(new DateOnly(2025, 10, 16), AttendanceType.Absence,
                AbsencePeriod.FullDay, 12)],
            [request.From, new DateOnly(2025, 10, 16)],
            TimetableFiltered: true);
        FakeUserPrompts prompts = new();
        StaffAttendanceViewModel vm = CreateViewModel(
            service, prompts, new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        vm.ToDate = "2025-10-16";

        await ExecuteAsync(vm.SaveCommand);

        Assert.Null(vm.FormError);
        string toast = prompts.ToastCalls.Single().Message;
        Assert.Contains("تم حفظ 1 سجل", toast, StringComparison.Ordinal);
        Assert.Contains("تجاهل 1 سجل مكرر", toast, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoSchedulableDatesSetsTheFormErrorInsteadOfSaving()
    {
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أحمد العلمي")] };
        service.SaveHandler = _ => new StaffAttendanceSaveOutcome(0, [], [], [], TimetableFiltered: true);
        FakeUserPrompts prompts = new();
        StaffAttendanceViewModel vm = CreateViewModel(
            service, prompts, new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];

        await ExecuteAsync(vm.SaveCommand);

        Assert.Equal("لا توجد حصص مجدولة للأستاذ(ة) خلال هذه الفترة", vm.FormError);
        Assert.Empty(prompts.ToastCalls);
    }

    [Fact]
    public async Task InvalidDateBlocksTheServiceCall()
    {
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أحمد العلمي")] };
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        vm.FromDate = "not-a-date";

        await ExecuteAsync(vm.SaveCommand);

        Assert.Contains("تاريخ غير صحيح", vm.FormError, StringComparison.Ordinal);
        Assert.Empty(service.SaveCalls);
    }

    [Fact]
    public async Task EditRowPopulatesTheFormIncludingTheDynamicMedicalReasonAndUpdatesOneRecord()
    {
        FakeStaffAttendanceService service = new()
        {
            TeacherOptions = [Teacher(1, "أحمد العلمي")],
        };
        StaffAttendanceRecord record = MakeRecord(
            7,
            new DateOnly(2025, 10, 1),
            period: AbsencePeriod.Morning,
            reason: "شهادة طبية",
            notes: "ملاحظة",
            arrival: null,
            lateMinutes: null);
        service.QueryHandler = _ => new StaffAttendancePage(
            1, [new StaffAttendanceRow(record, ["1AS"])]);
        FakeUserPrompts prompts = new();
        StaffAttendanceViewModel vm = CreateViewModel(
            service, prompts, new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.EditRowCommand, vm.Rows[0]);

        Assert.True(vm.IsEditing);
        Assert.Equal<int?>(7, vm.EditingId);
        Assert.Equal("2025-10-01", vm.FromDate);
        Assert.Equal("2025-10-01", vm.ToDate);
        Assert.Equal(AbsencePeriod.Morning, vm.SelectedPeriod);
        Assert.Equal("medical", vm.SelectedReason);
        Assert.Contains(vm.ReasonOptions, option =>
            option.Value == "medical" && option.Label == "شهادة طبية");
        Assert.False(vm.CanEditRange);
        Assert.Contains("تعديل:", vm.FormTitle, StringComparison.Ordinal);

        await ExecuteAsync(vm.SaveCommand);

        StaffAttendanceSaveRequest request = Assert.Single(service.UpdateCalls);
        Assert.Equal<int?>(7, request.Id);
        Assert.Equal(new DateOnly(2025, 10, 1), request.From);
        // Legacy edit fills date-to with the record date; UpdateAsync writes one record and ignores To.
        Assert.Equal(new DateOnly(2025, 10, 1), request.To);
        Assert.Equal(AbsencePeriod.Morning, request.Period);
        Assert.Equal("medical", request.Reason);
        Assert.Equal("تم تعديل السجل بنجاح", prompts.ToastCalls.Single().Message);
        Assert.Empty(service.SaveCalls);
    }

    [Fact]
    public async Task EditRowAddsAnUnknownTeacherToTheDropdown()
    {
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أحمد العلمي")] };
        StaffAttendanceRecord record = MakeRecord(9, new DateOnly(2025, 10, 2), teacherId: 42,
            teacherName: "أستاذ غير مسجل", subject: "فيزياء");
        service.QueryHandler = _ => new StaffAttendancePage(
            1, [new StaffAttendanceRow(record, [])]);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.EditRowCommand, vm.Rows[0]);

        Assert.NotNull(vm.SelectedTeacher);
        Assert.Equal("أستاذ غير مسجل", vm.SelectedTeacher!.Name);
        Assert.Equal<int?>(42, vm.SelectedTeacher.Id);
        Assert.Contains(vm.TeacherOptions, option => option.Id == 42);
    }

    [Fact]
    public async Task DeleteAsksForConfirmationThenDeletesAndReloads()
    {
        FakeStaffAttendanceService service = new();
        StaffAttendanceRecord record = MakeRecord(11, new DateOnly(2025, 10, 3));
        service.QueryHandler = _ => new StaffAttendancePage(
            1, [new StaffAttendanceRow(record, [])]);
        FakeUserPrompts prompts = new() { ConfirmResult = true };
        StaffAttendanceViewModel vm = CreateViewModel(
            service, prompts, new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.DeleteRowCommand, vm.Rows[0]);

        Assert.Single(prompts.ConfirmCalls);
        Assert.Equal(11, Assert.Single(service.DeleteCalls));
        Assert.Equal("تم حذف السجل", prompts.ToastCalls.Single().Message);
        Assert.True(service.QueryCalls.Count >= 2);
    }

    [Fact]
    public async Task DeleteRefusalKeepsTheRecord()
    {
        FakeStaffAttendanceService service = new();
        StaffAttendanceRecord record = MakeRecord(11, new DateOnly(2025, 10, 3));
        service.QueryHandler = _ => new StaffAttendancePage(
            1, [new StaffAttendanceRow(record, [])]);
        FakeUserPrompts prompts = new() { ConfirmResult = false };
        StaffAttendanceViewModel vm = CreateViewModel(
            service, prompts, new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.DeleteRowCommand, vm.Rows[0]);

        Assert.Empty(service.DeleteCalls);
        Assert.Empty(prompts.ToastCalls);
    }

    [Fact]
    public async Task FiltersBuildTheRepositoryFilterAndDebounceTheQuery()
    {
        FakeStaffAttendanceService service = new();
        FakeTimeProvider time = new(Now);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.FilterTypeCode = AttendanceTypeCodes.Late;
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.FilterDebouncePending;
        vm.FilterDate = "2025-10-05";
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.FilterDebouncePending;

        StaffAttendanceEntryFilter filter = service.QueryCalls[^1];
        Assert.Equal<AttendanceType?>(AttendanceType.Late, filter.Type);
        Assert.Equal<DateOnly?>(new DateOnly(2025, 10, 5), filter.From);
        Assert.Equal<DateOnly?>(new DateOnly(2025, 10, 5), filter.To);
        Assert.Equal(1, filter.Page);
    }

    [Fact]
    public async Task ViewerIsReadOnly()
    {
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أحمد العلمي")] };
        StaffAttendanceRecord record = MakeRecord(3, new DateOnly(2025, 10, 3));
        service.QueryHandler = _ => new StaffAttendancePage(
            1, [new StaffAttendanceRow(record, [])]);
        var viewer = new TestActorProvider(new ActorContext(
            99, CycleCodes.Collegial, new HashSet<string> { Roles.Viewer }));
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(), viewer,
            new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        Assert.False(vm.CanWrite);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.EditRowCommand.CanExecute(vm.Rows[0]));
        Assert.False(vm.DeleteRowCommand.CanExecute(vm.Rows[0]));
    }

    [Fact]
    public async Task DaysPillCountsTheInclusiveRange()
    {
        FakeStaffAttendanceService service = new();
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        vm.FromDate = "2025-10-15";
        vm.ToDate = "2025-10-17";

        Assert.Equal("3 يوم", vm.DaysCountText);

        vm.TypeCode = AttendanceTypeCodes.Late;
        Assert.Equal(string.Empty, vm.DaysCountText);
    }

    [Fact]
    public async Task SubjectFilterOptionsPrependAllSubjectsOption()
    {
        FakeStaffAttendanceService service = new()
        {
            SubjectOptions = ["رياضيات", "فيزياء"],
        };
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        Assert.Equal(3, vm.SubjectFilterOptions.Count);
        Assert.Equal(string.Empty, vm.SubjectFilterOptions[0].Code);
        Assert.Equal("كل المواد", vm.SubjectFilterOptions[0].Label);
        Assert.Equal("رياضيات", vm.SubjectFilterOptions[1].Code);
        Assert.Equal("فيزياء", vm.SubjectFilterOptions[2].Code);
    }
}
