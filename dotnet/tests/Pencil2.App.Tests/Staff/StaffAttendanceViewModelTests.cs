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
        public int GetSubjectOptionsCalls { get; private set; }

        public StaffAttendanceMonthStats Stats { get; set; } = new(0, 0, 0);
        public bool HasTimetable { get; set; } = true;
        public List<string> SubjectOptions { get; set; } = [];
        public List<StaffTeacherOption> TeacherOptions { get; set; } = [];

        public Func<StaffAttendanceSaveRequest, StaffAttendanceSaveOutcome>? SaveHandler { get; set; }
        public Func<StaffAttendanceEntryFilter, StaffAttendancePage>? QueryHandler { get; set; }
        public Func<string?, Task<IReadOnlyList<StaffTeacherOption>>>? TeacherOptionsHandler { get; set; }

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
            if (TeacherOptionsHandler is not null)
            {
                return TeacherOptionsHandler(subject);
            }

            IReadOnlyList<StaffTeacherOption> rows = TeacherOptions;
            if (!string.IsNullOrWhiteSpace(subject))
            {
                rows = [.. TeacherOptions.Where(option =>
                    option.Subject?.Contains(subject, StringComparison.Ordinal) == true)];
            }

            return Task.FromResult(rows);
        }

        public Task<IReadOnlyList<string>> GetSubjectOptionsAsync(CancellationToken ct = default)
        {
            GetSubjectOptionsCalls++;
            return Task.FromResult<IReadOnlyList<string>>(SubjectOptions);
        }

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

        public List<(int? TeacherId, string TeacherName, DateOnly From, DateOnly Through, AbsencePeriod Period)> PreviewImpactCalls { get; } = [];
        public Func<int?, string, DateOnly, DateOnly, AbsencePeriod, CancellationToken, Task<StaffAbsenceImpact>>? PreviewImpactHandler { get; set; }

        public Task<StaffAbsenceImpact> PreviewAbsenceImpactAsync(
            int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period,
            CancellationToken ct = default)
        {
            PreviewImpactCalls.Add((teacherId, teacherName, from, through, period));
            if (PreviewImpactHandler is not null)
            {
                return PreviewImpactHandler(teacherId, teacherName, from, through, period, ct);
            }

            if (!HasTimetable)
            {
                return Task.FromResult(StaffAbsenceImpact.Empty);
            }

            return Task.FromResult(new StaffAbsenceImpact(
                HasTimetableData: true,
                TeacherInTimetable: true,
                AffectedDates: [from],
                Sections: ["1AS"],
                Sessions: [new StaffLostSession(from, "الأربعاء", "1AS", "p1", "08:30-09:30", "رياضيات")]));
        }
    }

    private sealed class FakeUserPrompts : IUserPrompts
    {
        public bool ConfirmResult { get; set; } = true;
        public Func<string, string, Task<bool>>? ConfirmHandler { get; set; }
        public List<(string Title, string Message)> ConfirmCalls { get; } = [];
        public List<(string Message, bool IsError)> ToastCalls { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
        {
            ConfirmCalls.Add((title, message));
            return ConfirmHandler is not null
                ? ConfirmHandler(title, message)
                : Task.FromResult(ConfirmResult);
        }

        public void Toast(string message, bool isError = false) => ToastCalls.Add((message, isError));
    }

    private sealed class RefusingWriteGuard(string reason) : IAcademicWriteGuard
    {
        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) =>
            AcademicWriteDecision.Refused(AcademicWriteGuardErrorCodes.YearClosed, reason);

        public string Require(AcademicWriteIntent intent) =>
            throw new InvalidOperationException(reason);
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
        TimeProvider? timeProvider = null,
        IAcademicWriteGuard? writeGuard = null)
    {
        return new StaffAttendanceViewModel(
            service,
            errors,
            new ResxLocalizer(),
            prompts,
            actor ?? TestActorProvider.Admin(),
            schoolYears,
            timeProvider ?? new FakeTimeProvider(Now),
            writeGuard: writeGuard);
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
        Assert.Equal("14/10/2025", vm.Rows[0].DateText);
        Assert.Equal("غياب", vm.Rows[0].TypeLabel);
        Assert.Equal("يوم كامل", vm.Rows[0].PeriodLabel);
        Assert.Equal("1AS, 2AS", vm.Rows[0].SectionsText);
        Assert.Equal("08:30-10:30, 14:30-15:30", vm.Rows[0].TimeText);
        Assert.Equal("15/10/2025", vm.FromDate);
        Assert.Equal(0, service.GetSubjectOptionsCalls);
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
    public async Task StaffAttendanceDraftKeepsChangesMadeDuringSave()
    {
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أستاذ")] };
        using var vm = CreateViewModel(service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();
        vm.SelectedTeacher = service.TeacherOptions[0];
        vm.FromDate = vm.ToDate = "2025-10-15";
        vm.SelectedReason = "رخصة";
        vm.Notes = "before";
        service.SaveHandler = request =>
        {
            vm.Notes = "after";
            return new(1, [request.From], [], [request.From], TimetableFiltered: true);
        };
        await ExecuteAsync(vm.SaveCommand);
        Assert.Equal("before", Assert.Single(service.SaveCalls).Notes);
        Assert.Equal("after", vm.Notes);
        Assert.True(vm.IsDirty);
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
        Assert.Equal("15/10/2025", vm.ToDate);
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
        Assert.Equal("01/10/2025", vm.FromDate);
        Assert.Equal("01/10/2025", vm.ToDate);
        Assert.Equal(AbsencePeriod.Morning, vm.SelectedPeriod);
        Assert.Equal("medical", vm.SelectedReason);
        Assert.Contains(vm.ReasonOptions, option =>
            option.Value == "medical" && option.Label == "شهادة طبية");
        Assert.False(vm.CanEditRange);
        Assert.Equal("التاريخ", vm.DateFieldLabel);
        Assert.Equal("حفظ التعديلات", vm.SaveButtonText);
        Assert.True(vm.Rows[0].IsBeingEdited);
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
            99, CycleCodes.Collegial, new HashSet<string> { Roles.Specialiste }));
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

    [Fact]
    public async Task TriggerImpactReloadPopulatesImpactPanelWhenAbsenceTeacherSelected()
    {
        FakeStaffAttendanceService service = new()
        {
            TeacherOptions = [Teacher(1, "أحمد العلمي")],
        };
        FakeTimeProvider time = new(Now);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;

        Assert.True(vm.ShowImpactPanel);
        Assert.True(vm.HasImpactRows);
        AbsenceImpactRow row = Assert.Single(vm.ImpactRows);
        Assert.Equal("1AS", row.Section);
        Assert.Equal("رياضيات", row.Subject);
        Assert.Contains("1 حصة ضائعة", vm.ImpactSummary, StringComparison.Ordinal);
        Assert.Equal("1AS", vm.ImpactSections);
        Assert.False(vm.HasImpactNotice);
        Assert.Contains("1 يوم تقويمي (1 يوم تدريس)", vm.DaysCountText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TriggerImpactReloadNoTimetableNoticeWhenTimetableMissing()
    {
        FakeStaffAttendanceService service = new()
        {
            HasTimetable = false,
            TeacherOptions = [Teacher(1, "أحمد العلمي")],
        };
        FakeTimeProvider time = new(Now);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;

        Assert.True(vm.ShowImpactPanel);
        Assert.False(vm.HasImpactRows);
        Assert.True(vm.HasImpactNotice);
        Assert.Equal("لا توجد بيانات لجدول الحصص للمؤسسة — لا يمكن احتساب الأثر تلقائياً", vm.ImpactNotice);
        Assert.True(vm.ShowNoTimetableAck);
    }

    [Fact]
    public async Task TriggerImpactReloadTeacherMismatchNoticeWhenTeacherNotInTimetable()
    {
        FakeStaffAttendanceService service = new()
        {
            TeacherOptions = [Teacher(1, "أحمد العلمي")],
        };
        service.PreviewImpactHandler = (_, _, _, _, _, _) => Task.FromResult(new StaffAbsenceImpact(
            HasTimetableData: true,
            TeacherInTimetable: false,
            AffectedDates: [],
            Sections: [],
            Sessions: []));

        FakeTimeProvider time = new(Now);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;

        Assert.True(vm.ShowImpactPanel);
        Assert.False(vm.HasImpactRows);
        Assert.True(vm.HasImpactNotice);
        Assert.Equal("الأستاذ(ة) غير مدرج في جدول الحصص أو لا توجد حصص مسندة له", vm.ImpactNotice);
    }

    [Fact]
    public async Task TriggerImpactReloadNoLessonsNoticeWhenNoLessonsInRange()
    {
        FakeStaffAttendanceService service = new()
        {
            TeacherOptions = [Teacher(1, "أحمد العلمي")],
        };
        service.PreviewImpactHandler = (_, _, _, _, _, _) => Task.FromResult(new StaffAbsenceImpact(
            HasTimetableData: true,
            TeacherInTimetable: true,
            AffectedDates: [],
            Sections: [],
            Sessions: []));

        FakeTimeProvider time = new(Now);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;

        Assert.True(vm.ShowImpactPanel);
        Assert.False(vm.HasImpactRows);
        Assert.True(vm.HasImpactNotice);
        Assert.Equal("لا توجد حصص مجدولة للأستاذ(ة) خلال هذه الفترة", vm.ImpactNotice);
    }

    [Fact]
    public async Task TriggerImpactReloadClearsImpactWhenSwitchingToLateOrReset()
    {
        FakeStaffAttendanceService service = new()
        {
            TeacherOptions = [Teacher(1, "أحمد العلمي")],
        };
        FakeTimeProvider time = new(Now);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;

        Assert.True(vm.HasImpactRows);

        vm.TypeCode = AttendanceTypeCodes.Late;
        Assert.False(vm.ShowImpactPanel);
        Assert.Empty(vm.ImpactRows);
        Assert.Empty(vm.ImpactSummary);
        Assert.Empty(vm.ImpactNotice);
        Assert.False(vm.IsImpactLoading);

        vm.TypeCode = AttendanceTypeCodes.Absence;
        vm.SelectedTeacher = service.TeacherOptions[0];
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;
        Assert.True(vm.HasImpactRows);

        vm.ResetForm();
        Assert.False(vm.ShowImpactPanel);
        Assert.Empty(vm.ImpactRows);
        Assert.Null(vm.SelectedTeacher);
    }

    [Fact]
    public async Task TriggerImpactReloadStaleAsyncResultDoesNotOverwriteNewSelection()
    {
        FakeStaffAttendanceService service = new()
        {
            TeacherOptions = [Teacher(1, "أحمد العلمي"), Teacher(2, "فاطمة الزهراء")],
        };
        var slowTcs = new TaskCompletionSource<StaffAbsenceImpact>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.PreviewImpactHandler = (teacherId, _, _, _, _, _) =>
        {
            if (teacherId == 1)
            {
                firstStarted.SetResult();
                return slowTcs.Task;
            }

            return Task.FromResult(new StaffAbsenceImpact(
                HasTimetableData: true,
                TeacherInTimetable: true,
                AffectedDates: [new DateOnly(2025, 10, 15)],
                Sections: ["3AS"],
                Sessions: [new StaffLostSession(new DateOnly(2025, 10, 15), "الأربعاء", "3AS", "p2", "09:30-10:30", "فيزياء")]));
        };

        FakeTimeProvider time = new(Now);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        // 1. Select Teacher 1 (slow)
        vm.SelectedTeacher = service.TeacherOptions[0];
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));

        await firstStarted.Task;
        Task stalePreview = vm.ImpactDebouncePending;

        // 2. Switch to Teacher 2 before slow request finishes
        vm.SelectedTeacher = service.TeacherOptions[1];
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;

        Assert.Equal("3AS", vm.ImpactSections);

        // 3. Now slow request for Teacher 1 completes
        slowTcs.SetResult(new StaffAbsenceImpact(
            HasTimetableData: true,
            TeacherInTimetable: true,
            AffectedDates: [new DateOnly(2025, 10, 15)],
            Sections: ["1AS"],
            Sessions: [new StaffLostSession(new DateOnly(2025, 10, 15), "الأربعاء", "1AS", "p1", "08:30-09:30", "رياضيات")]));

        await stalePreview;
        Assert.Equal("3AS", vm.ImpactSections);
    }

    [Theory]
    [InlineData(AttendanceTypeCodes.Absence)]
    [InlineData(AttendanceTypeCodes.Late)]
    public async Task ManualNoTimetableRequiresExplicitAcknowledgementAndPassesFlag(string typeCode)
    {
        FakeStaffAttendanceService service = new()
        {
            HasTimetable = false,
            TeacherOptions = [Teacher(1, "أحمد العلمي")],
        };
        FakeUserPrompts prompts = new();
        StaffAttendanceViewModel vm = CreateViewModel(
            service, prompts, new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        vm.TypeCode = typeCode;
        vm.ArrivalTime = "09:00";
        vm.LateMinutesText = "30";
        Assert.True(vm.ShowNoTimetableAck);
        Assert.False(vm.AcknowledgeNoTimetable);

        // Attempt save without acknowledgement
        await ExecuteAsync(vm.SaveCommand);
        Assert.Equal("يجب تأكيد الإقرار بالتسجيل اليدوي لعدم توفر جدول الحصص", vm.FormError);
        Assert.Empty(service.SaveCalls);

        // Explicit acknowledgement checked
        vm.AcknowledgeNoTimetable = true;
        await ExecuteAsync(vm.SaveCommand);

        StaffAttendanceSaveRequest request = Assert.Single(service.SaveCalls);
        Assert.True(request.AcknowledgeNoTimetable);
        Assert.Null(vm.FormError);
    }

    [Fact]
    public async Task ChangingTeacherClearsPreviouslyCompletedImpactBeforeTheNextResponse()
    {
        FakeStaffAttendanceService service = new()
        {
            TeacherOptions = [Teacher(1, "أحمد العلمي"), Teacher(2, "فاطمة الزهراء")],
        };
        FakeTimeProvider time = new(Now);
        using StaffAttendanceViewModel vm = CreateViewModel(service, new FakeUserPrompts(),
            new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();
        vm.SelectedTeacher = service.TeacherOptions[0];
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;
        Assert.True(vm.HasImpactRows);

        vm.SelectedTeacher = service.TeacherOptions[1];

        Assert.Empty(vm.ImpactRows);
        Assert.Empty(vm.ImpactSummary);
        Assert.True(vm.IsImpactLoading);
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;
        Assert.True(vm.HasImpactRows);
    }

    [Fact]
    public async Task RefreshReloadsImpactForTheSelectedTeacher()
    {
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أحمد العلمي")] };
        FakeTimeProvider time = new(Now);
        using StaffAttendanceViewModel vm = CreateViewModel(service, new FakeUserPrompts(),
            new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();
        vm.SelectedTeacher = service.TeacherOptions[0];
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;

        service.PreviewImpactHandler = (_, _, from, _, _, _) => Task.FromResult(new StaffAbsenceImpact(
            true, true, [from], ["UPDATED"],
            [new StaffLostSession(from, "الأربعاء", "UPDATED", "h1", "08:30-09:30", "رياضيات")]));
        await vm.RefreshAsync();
        Assert.Empty(vm.ImpactRows);
        Assert.True(vm.IsImpactLoading);
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.ImpactDebouncePending;

        Assert.Equal("UPDATED", vm.ImpactSections);
        Assert.False(vm.IsImpactLoading);
    }

    [Fact]
    public async Task ManualNoTimetableContextChangeResetsAcknowledgement()
    {
        FakeStaffAttendanceService service = new()
        {
            HasTimetable = false,
            TeacherOptions = [Teacher(1, "أحمد العلمي"), Teacher(2, "فاطمة الزهراء")],
        };
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        vm.AcknowledgeNoTimetable = true;

        vm.SelectedTeacher = service.TeacherOptions[1];
        Assert.False(vm.AcknowledgeNoTimetable);

        vm.AcknowledgeNoTimetable = true;
        vm.FromDate = "2025-10-20";
        Assert.False(vm.AcknowledgeNoTimetable);

        vm.AcknowledgeNoTimetable = true;
        vm.ToDate = "2025-10-22";
        Assert.False(vm.AcknowledgeNoTimetable);

        vm.AcknowledgeNoTimetable = true;
        vm.SelectedPeriod = AbsencePeriod.Morning;
        Assert.False(vm.AcknowledgeNoTimetable);

        vm.AcknowledgeNoTimetable = true;
        vm.TypeCode = AttendanceTypeCodes.Late;
        Assert.False(vm.AcknowledgeNoTimetable);
    }

    [Fact]
    public async Task InvalidFilterDateSetsInlineErrorWithoutWipingRowsOrQueryingAllRecords()
    {
        FakeStaffAttendanceService service = new();
        StaffAttendanceRecord existing = MakeRecord(1, new DateOnly(2025, 10, 14));
        service.QueryHandler = _ => new StaffAttendancePage(1, [new StaffAttendanceRow(existing, [])]);
        FakeTimeProvider time = new(Now);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        int queryCountAfterActivate = service.QueryCalls.Count;

        vm.FilterDate = "invalid-date-format";
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));

        Assert.True(vm.HasFilterDateError);
        Assert.Equal("تاريخ التصفية غير صحيح (الصيغة: dd/MM/yyyy)", vm.FilterDateError);
        // Does NOT wipe existing rows or hijack StateView with a page-level error while typing:
        Assert.Null(vm.ErrorMessage);
        Assert.Single(vm.Rows);
        Assert.Equal(1, vm.Total);
        // Did NOT query all records silently:
        Assert.Equal(queryCountAfterActivate, service.QueryCalls.Count);

        // Clearing filters restores normal query
        await ExecuteAsync(vm.ClearFiltersCommand);
        Assert.False(vm.HasFilterDateError);
        Assert.Null(vm.ErrorMessage);
        Assert.True(service.QueryCalls.Count > queryCountAfterActivate);
    }

    [Fact]
    public async Task StatCardsClarifiesRecordsAndHistoricalYear()
    {
        FakeStaffAttendanceService service = new()
        {
            Stats = new StaffAttendanceMonthStats(3, 2, 10),
        };
        FakeTimeProvider time = new(Now); // Now is 2025-10-15
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        Assert.Contains("سجلات غياب", vm.AbsencesStatLabel, StringComparison.Ordinal);
        Assert.Contains("سجلات تأخر", vm.LatesStatLabel, StringComparison.Ordinal);
        Assert.Equal("إجمالي سجلات السنة", vm.YearTotalStatLabel);
        Assert.Equal("سجلات الشهر الحالي", vm.AbsencesStatHint);

        // Switch to historical school year
        vm.SchoolYear = "2020/2021";
        Assert.False(vm.IsCurrentYearSelected);
        Assert.Contains("سنة البيانات: 2020/2021", vm.AbsencesStatHint, StringComparison.Ordinal);
        Assert.Contains("سنة البيانات: 2020/2021", vm.LatesStatHint, StringComparison.Ordinal);
        Assert.Contains("2020/2021", vm.YearTotalStatHint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DayMonthYearDatesParseWithoutSwappingAndRejectUsOrder()
    {
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أحمد العلمي")] };
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        vm.SelectedTeacher = service.TeacherOptions[0];
        vm.FromDate = "05/11/2025";
        vm.ToDate = "07/11/2025";
        await ExecuteAsync(vm.SaveCommand);

        StaffAttendanceSaveRequest saved = Assert.Single(service.SaveCalls);
        Assert.Equal(new DateOnly(2025, 11, 5), saved.From);
        Assert.Equal(new DateOnly(2025, 11, 7), saved.To);

        // US-ordered MM/dd/yyyy where day > 12 must be rejected, never silently swapped
        vm.SelectedTeacher = service.TeacherOptions[0];
        vm.FromDate = "11/25/2025";
        await ExecuteAsync(vm.SaveCommand);

        Assert.Single(service.SaveCalls);
        Assert.Contains("تاريخ غير صحيح", vm.DateError, StringComparison.Ordinal);
        Assert.False(vm.ShowFormErrorBanner);
    }

    [Fact]
    public async Task FilterDateValueAndTeacherQuerySyncAndDistinguishEmptyStates()
    {
        FakeStaffAttendanceService service = new();
        FakeTimeProvider time = new(Now);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        Assert.False(vm.HasActiveFilters);
        Assert.Equal("لا توجد سجلات حضور وغياب بعد", vm.EmptyTitle);
        Assert.False(vm.ShowEmptyClearFilters);
        Assert.True(vm.ShowEmptyAddAction);

        vm.FilterDateValue = new DateTime(2025, 10, 5);
        Assert.Equal("05/10/2025", vm.FilterDate);
        vm.FilterTeacherQuery = "أحمد";
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.FilterDebouncePending;

        Assert.True(vm.HasActiveFilters);
        Assert.Equal("لا توجد سجلات مطابقة", vm.EmptyTitle);
        Assert.True(vm.ShowEmptyClearFilters);
        Assert.False(vm.ShowEmptyAddAction);

        StaffAttendanceEntryFilter filter = service.QueryCalls[^1];
        Assert.Equal<DateOnly?>(new DateOnly(2025, 10, 5), filter.From);
        Assert.Equal<DateOnly?>(new DateOnly(2025, 10, 5), filter.To);
        Assert.Equal("أحمد", filter.TeacherQuery);
    }

    [Fact]
    public async Task OlderSubjectResultCannotReplaceTeachersForCurrentSubject()
    {
        StaffTeacherOption mathTeacher = Teacher(1, "أحمد العلمي", "رياضيات");
        StaffTeacherOption physicsTeacher = Teacher(2, "ليلى الإدريسي", "الفيزياء");
        var mathRequestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mathResult = new TaskCompletionSource<IReadOnlyList<StaffTeacherOption>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        FakeStaffAttendanceService service = new()
        {
            TeacherOptionsHandler = subject =>
            {
                if (subject == "رياضيات")
                {
                    mathRequestStarted.SetResult();
                    return mathResult.Task;
                }

                return Task.FromResult<IReadOnlyList<StaffTeacherOption>>(
                    subject is null ? [mathTeacher, physicsTeacher] : [physicsTeacher]);
            },
        };
        FakeTimeProvider time = new(Now);
        using StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        vm.SubjectFilter = "رياضيات";
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs));
        await mathRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task olderRequest = vm.SubjectDebouncePending;

        vm.SubjectFilter = "الفيزياء";
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs));
        await vm.SubjectDebouncePending;
        vm.SelectedTeacher = physicsTeacher;

        mathResult.SetResult([mathTeacher]);
        await olderRequest;

        Assert.Equal(physicsTeacher, Assert.Single(vm.TeacherOptions));
        Assert.Equal(physicsTeacher, vm.SelectedTeacher);
    }

    [Fact]
    public async Task EditRowAndResetFormRestoreFullTeacherOptionsAfterSubjectFilter()
    {
        StaffTeacherOption mathTeacher = Teacher(1, "أحمد العلمي", "رياضيات");
        StaffTeacherOption frenchTeacher = Teacher(2, "هاجر الكاموس", "اللغة الفرنسية");
        FakeStaffAttendanceService service = new()
        {
            TeacherOptions = [mathTeacher, frenchTeacher],
        };
        StaffAttendanceRecord frenchRecord = MakeRecord(
            10, new DateOnly(2025, 10, 10), teacherId: 2, teacherName: "هاجر الكاموس", subject: "اللغة الفرنسية");
        service.QueryHandler = _ => new StaffAttendancePage(1, [new StaffAttendanceRow(frenchRecord, [])]);
        FakeTimeProvider time = new(Now);
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider(), timeProvider: time);
        await vm.ActivateAsync();

        // Filter form teachers down to Math only
        vm.SubjectFilter = "رياضيات";
        time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs + 50));
        await vm.SubjectDebouncePending;
        Assert.Single(vm.TeacherOptions);

        // Collapse form, then click Edit on French teacher's record
        vm.IsFormExpanded = false;
        await ExecuteAsync(vm.EditRowCommand, vm.Rows[0]);

        Assert.True(vm.IsFormExpanded);
        Assert.Equal(string.Empty, vm.SubjectFilter);
        Assert.Equal(2, vm.TeacherOptions.Count);
        Assert.Equal(frenchTeacher.Id, vm.SelectedTeacher?.Id);

        // Cancelling edit keeps full teacher options intact and clears row editing badge
        await ExecuteAsync(vm.CancelEditCommand);
        Assert.Equal(2, vm.TeacherOptions.Count);
        Assert.False(vm.Rows[0].IsBeingEdited);
    }

    [Fact]
    public async Task DeletingLastRowOnPageTwoClampsPageBeforeNumberingRows()
    {
        List<StaffAttendanceRecord> stored =
        [
            .. Enumerable.Range(1, 21).Select(i => MakeRecord(i, new DateOnly(2025, 10, 1).AddDays(i % 20))),
        ];
        FakeStaffAttendanceService service = new()
        {
            QueryHandler = filter =>
            {
                int total = stored.Count;
                int totalPages = Math.Max(1, (int)Math.Ceiling((double)total / filter.PageSize));
                int page = Math.Clamp(filter.Page, 1, totalPages);
                List<StaffAttendanceRow> rows = stored
                    .Skip((page - 1) * filter.PageSize)
                    .Take(filter.PageSize)
                    .Select(r => new StaffAttendanceRow(r, []))
                    .ToList();
                return new StaffAttendancePage(total, rows);
            },
        };
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts { ConfirmResult = true }, new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.NextPageCommand);
        Assert.Equal(2, vm.Page);
        Assert.Single(vm.Rows);
        Assert.Equal(21, vm.Rows[0].Index);

        // Simulate deleting the only record on page 2
        stored.RemoveAt(20);
        await ExecuteAsync(vm.DeleteRowCommand, vm.Rows[0]);

        Assert.Equal(1, vm.Page);
        Assert.Equal(20, vm.Rows.Count);
        Assert.Equal(1, vm.Rows[0].Index);
        Assert.Equal(20, vm.Rows[^1].Index);
    }

    [Fact]
    public async Task DeleteConfirmationKeepsListVisibleInsteadOfShowingListSpinner()
    {
        FakeStaffAttendanceService service = new();
        StaffAttendanceRecord record = MakeRecord(11, new DateOnly(2025, 10, 3));
        service.QueryHandler = _ => new StaffAttendancePage(1, [new StaffAttendanceRow(record, [])]);

        bool? loadingDuringConfirm = null;
        FakeUserPrompts prompts = new();
        StaffAttendanceViewModel vm = CreateViewModel(
            service, prompts, new RecordingErrorSink(), schoolYears: new FakeSchoolYearProvider());
        prompts.ConfirmHandler = (_, _) =>
        {
            loadingDuringConfirm = vm.IsLoadingList;
            return Task.FromResult(false);
        };

        await vm.ActivateAsync();
        await ExecuteAsync(vm.DeleteRowCommand, vm.Rows[0]);

        Assert.Equal(false, loadingDuringConfirm);
    }

    [Fact]
    public async Task ClosedSchoolYearGuardDisablesWritesAndCollapsesFormWithReason()
    {
        const string closedReason = "السنة الدراسية مغلقة للقراءة فقط.";
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أحمد العلمي")] };
        StaffAttendanceViewModel vm = CreateViewModel(
            service,
            new FakeUserPrompts(),
            new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider { ActiveYear = "2024/2025" },
            writeGuard: new RefusingWriteGuard(closedReason));

        await vm.ActivateAsync();

        Assert.True(vm.IsReadOnlyYear);
        Assert.True(vm.HasReadOnlyReason);
        Assert.Equal(closedReason, vm.ReadOnlyReason);
        Assert.False(vm.CanWrite);
        Assert.False(vm.ShowFormCard);
        Assert.False(vm.ShowHeaderAddAction);
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task MultipleFieldErrorsShowSummaryBannerAndRequestFocusOnFirstInvalidField()
    {
        FakeStaffAttendanceService service = new() { TeacherOptions = [Teacher(1, "أحمد العلمي")] };
        StaffAttendanceViewModel vm = CreateViewModel(
            service, new FakeUserPrompts(), new RecordingErrorSink(),
            schoolYears: new FakeSchoolYearProvider());
        await vm.ActivateAsync();

        string? focusedField = null;
        vm.FocusFieldRequested += (_, field) => focusedField = field;

        vm.TypeCode = AttendanceTypeCodes.Late;
        vm.SelectedTeacher = null;
        vm.ArrivalTime = string.Empty;
        vm.LateMinutesText = "999";

        await ExecuteAsync(vm.SaveCommand);

        Assert.NotNull(vm.TeacherError);
        Assert.NotNull(vm.ArrivalTimeError);
        Assert.NotNull(vm.LateMinutesError);
        Assert.True(vm.ShowFormErrorBanner);
        Assert.Equal("Teacher", focusedField);
        Assert.Empty(service.SaveCalls);
    }
}
