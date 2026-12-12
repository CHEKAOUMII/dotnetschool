using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.App.Staff;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Tests.Staff;

public sealed class InspectorsViewModelTests
{
    private sealed class FakeInspectorService : IInspectorService
    {
        public List<InspectorFilter> QueryCalls { get; } = [];
        public List<Inspector> AddCalls { get; } = [];
        public List<Inspector> UpdateCalls { get; } = [];
        public List<int> DeleteCalls { get; } = [];

        public InspectorFilter? LastFilter => QueryCalls.LastOrDefault();

        public InspectorStats Stats { get; set; } = new(0, 0, 0, 0);
        public List<string> SpecialtyOptions { get; set; } = [];
        public List<string> FilterSpecialties { get; set; } = [];

        public Func<InspectorFilter, InspectorPage>? QueryHandler { get; set; }
        public Func<Inspector, InspectorSaveResult>? AddHandler { get; set; }
        public Func<Inspector, InspectorSaveResult>? UpdateHandler { get; set; }
        public Func<int, Task>? DeleteHandler { get; set; }

        public Task<InspectorPage> QueryAsync(InspectorFilter filter, CancellationToken ct = default)
        {
            QueryCalls.Add(filter);
            if (QueryHandler is not null)
            {
                return Task.FromResult(QueryHandler(filter));
            }

            return Task.FromResult(new InspectorPage(0, []));
        }

        public Task<InspectorStats> GetStatsAsync(CancellationToken ct = default) =>
            Task.FromResult(Stats);

        public Task<IReadOnlyList<string>> GetSpecialtyOptionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(SpecialtyOptions);

        public Task<IReadOnlyList<string>> GetFilterSpecialtiesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(FilterSpecialties);

        public Task<InspectorSaveResult> AddAsync(Inspector inspector, CancellationToken ct = default)
        {
            AddCalls.Add(inspector);
            if (AddHandler is not null)
            {
                return Task.FromResult(AddHandler(inspector));
            }

            return Task.FromResult(new InspectorSaveResult(null, inspector));
        }

        public Task<InspectorSaveResult> UpdateAsync(Inspector inspector, CancellationToken ct = default)
        {
            UpdateCalls.Add(inspector);
            if (UpdateHandler is not null)
            {
                return Task.FromResult(UpdateHandler(inspector));
            }

            return Task.FromResult(new InspectorSaveResult(null, inspector));
        }

        public async Task DeleteAsync(int id, CancellationToken ct = default)
        {
            DeleteCalls.Add(id);
            if (DeleteHandler is not null)
            {
                await DeleteHandler(id);
            }
        }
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

        public void Toast(string message, bool isError = false)
        {
            ToastCalls.Add((message, isError));
        }
    }

    private sealed class FakeSchoolYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2024/2025";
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

    private static Inspector MakeInspector(
        int id,
        string lastName,
        string firstName,
        string specialty = "رياضيات",
        string? phone = "0612345678",
        string? email = "inspector@example.com",
        string status = InspectorsViewModel.StatusActive,
        string? lastVisitDate = "2024-10-15",
        string? notes = "ملاحظات تجريبية",
        string schoolYear = "2024/2025")
    {
        return new Inspector
        {
            Id = id,
            SchoolYear = schoolYear,
            LastName = lastName,
            FirstName = firstName,
            Specialty = specialty,
            Phone = phone,
            Email = email,
            Status = status,
            LastVisitDate = lastVisitDate,
            Notes = notes
        };
    }

    private static List<Inspector> ManyInspectors(int count, string schoolYear = "2024/2025")
    {
        List<Inspector> list = new(count);
        for (int i = 1; i <= count; i++)
        {
            list.Add(MakeInspector(
                i,
                $"مفتش_{i:00}",
                $"اسم_{i:00}",
                specialty: i % 2 == 0 ? "رياضيات" : "فيزياء",
                status: i % 5 == 0 ? InspectorsViewModel.StatusInactive : InspectorsViewModel.StatusActive,
                schoolYear: schoolYear));
        }

        return list;
    }

    private static InspectorPage PageInspectors(IReadOnlyList<Inspector> all, InspectorFilter filter)
    {
        IEnumerable<Inspector> filtered = all;
        if (!string.IsNullOrEmpty(filter.SchoolYear))
        {
            filtered = filtered.Where(i => string.Equals(i.SchoolYear, filter.SchoolYear, StringComparison.Ordinal));
        }

        if (!string.IsNullOrEmpty(filter.SearchText))
        {
            string query = filter.SearchText.ToLowerInvariant();
            filtered = filtered.Where(i =>
                i.FullName.ToLowerInvariant().Contains(query, StringComparison.Ordinal) ||
                i.Specialty.ToLowerInvariant().Contains(query, StringComparison.Ordinal) ||
                (i.Email is not null && i.Email.ToLowerInvariant().Contains(query, StringComparison.Ordinal)));
        }

        if (!string.IsNullOrEmpty(filter.Status))
        {
            filtered = filtered.Where(i => string.Equals(i.Status, filter.Status, StringComparison.Ordinal));
        }

        if (!string.IsNullOrEmpty(filter.Specialty))
        {
            filtered = filtered.Where(i => string.Equals(i.Specialty, filter.Specialty, StringComparison.Ordinal));
        }

        List<Inspector> list = filtered.ToList();
        int pageSize = filter.PageSize > 0 ? filter.PageSize : InspectorsViewModel.DefaultPageSize;
        int totalPages = (int)Math.Ceiling((double)list.Count / pageSize);
        if (totalPages == 0)
        {
            totalPages = 1;
        }

        int page = Math.Max(1, Math.Min(filter.Page, totalPages));
        int start = (page - 1) * pageSize;
        List<InspectorRow> rows = [];
        for (int i = start; i < Math.Min(start + pageSize, list.Count); i++)
        {
            rows.Add(new InspectorRow(list[i], i + 1));
        }

        return new InspectorPage(list.Count, rows);
    }

    private static InspectorsViewModel CreateViewModel(
        FakeInspectorService service,
        FakeUserPrompts prompts,
        RecordingErrorSink errors,
        IActorProvider actor,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null,
        ILocalizer? localizer = null)
    {
        return new InspectorsViewModel(
            service,
            errors,
            localizer ?? new ResxLocalizer(),
            prompts,
            actor,
            schoolYears,
            timeProvider);
    }

    private static async Task ExecuteCommandAsync(IRelayCommand command, object? parameter = null)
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

    private static async Task ExecuteCommandAsync<T>(IRelayCommand<T> command, T? parameter)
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
    public async Task Scenario01ActivationResolvesYearAndLoadsStatsAndOptionsAndPageOne()
    {
        FakeInspectorService service = new();
        service.Stats = new InspectorStats(10, 8, 3, 2);
        service.FilterSpecialties = ["رياضيات", "فيزياء"];
        service.SpecialtyOptions = ["رياضيات", "فيزياء", "علوم"];
        service.QueryHandler = filter => new InspectorPage(10,
        [
            new InspectorRow(MakeInspector(1, "العلمي", "أحمد"), 1)
        ]);

        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears);

        await vm.ActivateAsync();

        Assert.Equal("2024/2025", vm.SchoolYear);
        Assert.Equal(10, vm.TotalCount);
        Assert.Equal(8, vm.ActiveCount);
        Assert.Equal(3, vm.SpecialtiesCount);
        Assert.Equal(2, vm.VisitsThisMonthCount);
        Assert.Equal(["رياضيات", "فيزياء"], vm.FilterSpecialties);
        Assert.Equal(["رياضيات", "فيزياء", "علوم"], vm.SpecialtyOptions);
        Assert.Equal([InspectorsViewModel.StatusActive, InspectorsViewModel.StatusInactive], vm.StatusOptions);
        Assert.Single(vm.Rows);
        Assert.Equal(1, vm.Page);
        Assert.True(vm.HasResults);
        Assert.False(vm.HasNoResults);
        Assert.Null(vm.ErrorMessage);

        InspectorFilter filter = Assert.Single(service.QueryCalls);
        Assert.Equal("2024/2025", filter.SchoolYear);
        Assert.Equal(1, filter.Page);
        Assert.Equal(InspectorsViewModel.DefaultPageSize, filter.PageSize);
        Assert.True(string.IsNullOrEmpty(filter.SearchText));
        Assert.True(string.IsNullOrEmpty(filter.Status));
        Assert.True(string.IsNullOrEmpty(filter.Specialty));
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task Scenario02SearchIsDebouncedAndPassedUntrimmedAndResetsPageToOne()
    {
        FakeInspectorService service = new();
        List<Inspector> roster = ManyInspectors(45);
        service.QueryHandler = filter => PageInspectors(roster, filter);

        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        FakeTimeProvider time = new();
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears, time);

        await vm.ActivateAsync();

        await ExecuteCommandAsync(vm.NextPageCommand);
        Assert.Equal(2, vm.Page);

        int callsBeforeSearch = service.QueryCalls.Count;
        string untrimmedSearch = "  بن ";
        vm.SearchText = untrimmedSearch;

        time.Advance(TimeSpan.FromMilliseconds(InspectorsViewModel.SearchDebounceMs - 1));
        Assert.Equal(callsBeforeSearch, service.QueryCalls.Count);

        time.Advance(TimeSpan.FromMilliseconds(1));
        await vm.SearchDebouncePending;

        Assert.Equal(1, vm.Page);
        Assert.NotNull(service.LastFilter);
        Assert.Equal(untrimmedSearch, service.LastFilter!.SearchText);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task Scenario03StatusAndSpecialtyFiltersPassExactValuesAndResetPageToOne()
    {
        FakeInspectorService service = new();
        List<Inspector> roster = ManyInspectors(45);
        service.QueryHandler = filter => PageInspectors(roster, filter);

        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        FakeTimeProvider time = new();
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears, time);

        await vm.ActivateAsync();

        await ExecuteCommandAsync(vm.NextPageCommand);
        Assert.Equal(2, vm.Page);

        vm.StatusFilter = InspectorsViewModel.StatusActive;
        Assert.Equal(1, vm.Page);
        time.Advance(TimeSpan.FromMilliseconds(InspectorsViewModel.SearchDebounceMs));
        await vm.SearchDebouncePending;
        Assert.NotNull(service.LastFilter);
        Assert.Equal(InspectorsViewModel.StatusActive, service.LastFilter!.Status);

        await ExecuteCommandAsync(vm.NextPageCommand);
        Assert.Equal(2, vm.Page);

        vm.SpecialtyFilter = "رياضيات";
        Assert.Equal(1, vm.Page);
        time.Advance(TimeSpan.FromMilliseconds(InspectorsViewModel.SearchDebounceMs));
        await vm.SearchDebouncePending;
        Assert.NotNull(service.LastFilter);
        Assert.Equal("رياضيات", service.LastFilter!.Specialty);
        Assert.Equal(InspectorsViewModel.StatusActive, service.LastFilter!.Status);

        vm.StatusFilter = InspectorsViewModel.StatusInactive;
        Assert.Equal(1, vm.Page);
        time.Advance(TimeSpan.FromMilliseconds(InspectorsViewModel.SearchDebounceMs));
        await vm.SearchDebouncePending;
        Assert.NotNull(service.LastFilter);
        Assert.Equal(InspectorsViewModel.StatusInactive, service.LastFilter!.Status);
        Assert.Equal("رياضيات", service.LastFilter!.Specialty);

        await ExecuteCommandAsync(vm.ClearFiltersCommand);
        Assert.Equal(string.Empty, vm.SearchText);
        Assert.Equal(string.Empty, vm.StatusFilter);
        Assert.Equal(string.Empty, vm.SpecialtyFilter);
        Assert.Equal(1, vm.Page);
        Assert.Null(service.LastFilter!.Status);
        Assert.Null(service.LastFilter!.Specialty);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task Scenario04PagingWith45RowsRenders20And20And5WithGlobalRowNumbersAndRangeText()
    {
        FakeInspectorService service = new();
        List<Inspector> roster = ManyInspectors(45);
        service.QueryHandler = filter => PageInspectors(roster, filter);

        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears);

        await vm.ActivateAsync();

        Assert.Equal(1, vm.Page);
        Assert.Equal(3, vm.TotalPages);
        Assert.Equal(45, vm.Total);
        Assert.Equal(20, vm.Rows.Count);
        Assert.Equal(1, vm.Rows[0].RowNumber);
        Assert.Equal(20, vm.Rows[19].RowNumber);
        Assert.Equal("1–20 من 45", vm.RangeText);
        Assert.Equal("عدد المفتشين: 45", vm.CounterText);

        await ExecuteCommandAsync(vm.NextPageCommand);
        Assert.Equal(2, vm.Page);
        Assert.Equal(3, vm.TotalPages);
        Assert.Equal(20, vm.Rows.Count);
        Assert.Equal(21, vm.Rows[0].RowNumber);
        Assert.Equal(40, vm.Rows[19].RowNumber);
        Assert.Equal("21–40 من 45", vm.RangeText);

        await ExecuteCommandAsync(vm.NextPageCommand);
        Assert.Equal(3, vm.Page);
        Assert.Equal(3, vm.TotalPages);
        Assert.Equal(5, vm.Rows.Count);
        Assert.Equal(41, vm.Rows[0].RowNumber);
        Assert.Equal(45, vm.Rows[4].RowNumber);
        Assert.Equal("41–45 من 45", vm.RangeText);

        await ExecuteCommandAsync(vm.PrevPageCommand);
        Assert.Equal(2, vm.Page);
        Assert.Equal(21, vm.Rows[0].RowNumber);

        await ExecuteCommandAsync(vm.GoToPageCommand, 1);
        Assert.Equal(1, vm.Page);
        Assert.Equal(1, vm.Rows[0].RowNumber);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task Scenario05EditFillsFormAndTitleAndCancelEditReturnsToAddModeAndMarksClean()
    {
        FakeInspectorService service = new();
        Inspector inspector = MakeInspector(42, "العلمي", "أحمد", "رياضيات", "0611223344", "alami@example.com", InspectorsViewModel.StatusActive, "2024-10-15", "ملاحظة أصلية");
        InspectorRow row = new(inspector, 1);
        service.QueryHandler = _ => new InspectorPage(1, [row]);

        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears);

        await vm.ActivateAsync();

        Assert.False(vm.IsEditing);
        Assert.Null(vm.EditingId);
        Assert.Equal("إضافة مفتش", vm.FormTitle);

        await ExecuteCommandAsync(vm.EditRowCommand, row);

        Assert.True(vm.IsEditing);
        Assert.Equal(42, vm.EditingId);
        Assert.Equal("تعديل: العلمي أحمد", vm.FormTitle);
        Assert.Equal("العلمي", vm.LastName);
        Assert.Equal("أحمد", vm.FirstName);
        Assert.Equal("رياضيات", vm.Specialty);
        Assert.Equal("0611223344", vm.Phone);
        Assert.Equal("alami@example.com", vm.Email);
        Assert.Equal(InspectorsViewModel.StatusActive, vm.Status);
        Assert.Equal("2024-10-15", vm.LastVisitDate);
        Assert.Equal("ملاحظة أصلية", vm.Notes);
        Assert.False(vm.IsDirty);

        vm.Notes = "ملاحظة معدلة";
        Assert.True(vm.IsDirty);

        await ExecuteCommandAsync(vm.CancelEditCommand);

        Assert.False(vm.IsEditing);
        Assert.Null(vm.EditingId);
        Assert.Equal("إضافة مفتش", vm.FormTitle);
        Assert.False(vm.IsDirty);
        Assert.Equal(string.Empty, vm.LastName);
        Assert.Equal(string.Empty, vm.FirstName);
        Assert.Equal(string.Empty, vm.Specialty);
        Assert.Equal(InspectorsViewModel.StatusActive, vm.Status);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task Scenario06MissingLastNameFirstNameOrSpecialtyShowsRequiredFieldAndNeverCallsAddAsync()
    {
        FakeInspectorService service = new();
        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears);

        await vm.ActivateAsync();

        vm.LastName = string.Empty;
        vm.FirstName = string.Empty;
        vm.Specialty = string.Empty;
        await ExecuteCommandAsync(vm.SaveCommand);
        Assert.True(vm.HasFormError);
        Assert.Equal("هذا الحقل مطلوب.", vm.FormError);
        Assert.Empty(service.AddCalls);

        vm.LastName = "العلمي";
        vm.FirstName = string.Empty;
        vm.Specialty = string.Empty;
        await ExecuteCommandAsync(vm.SaveCommand);
        Assert.True(vm.HasFormError);
        Assert.Equal("هذا الحقل مطلوب.", vm.FormError);
        Assert.Empty(service.AddCalls);

        vm.FirstName = "أحمد";
        vm.Specialty = string.Empty;
        await ExecuteCommandAsync(vm.SaveCommand);
        Assert.True(vm.HasFormError);
        Assert.Equal("هذا الحقل مطلوب.", vm.FormError);
        Assert.Empty(service.AddCalls);

        vm.LastName = "   ";
        vm.FirstName = "أحمد";
        vm.Specialty = "رياضيات";
        await ExecuteCommandAsync(vm.SaveCommand);
        Assert.True(vm.HasFormError);
        Assert.Equal("هذا الحقل مطلوب.", vm.FormError);
        Assert.Empty(service.AddCalls);

        vm.LastName = "العلمي";
        vm.FirstName = "   ";
        vm.Specialty = "رياضيات";
        await ExecuteCommandAsync(vm.SaveCommand);
        Assert.True(vm.HasFormError);
        Assert.Equal("هذا الحقل مطلوب.", vm.FormError);
        Assert.Empty(service.AddCalls);

        vm.LastName = "العلمي";
        vm.FirstName = "أحمد";
        vm.Specialty = "   ";
        await ExecuteCommandAsync(vm.SaveCommand);
        Assert.True(vm.HasFormError);
        Assert.Equal("هذا الحقل مطلوب.", vm.FormError);
        Assert.Empty(service.AddCalls);
    }

    [Fact]
    public async Task Scenario07SuccessfulAddOrUpdateResetsFormMarksCleanAndReloadsAndServiceErrorSurfacesInFormError()
    {
        FakeInspectorService service = new();
        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears);

        await vm.ActivateAsync();

        vm.LastName = "الوزاني";
        vm.FirstName = "يوسف";
        vm.Specialty = "فيزياء";
        vm.Phone = "0612345678";
        string duplicateError = "اسم المفتش مكرر في هذه السنة الدراسية";
        service.AddHandler = _ => new InspectorSaveResult(duplicateError, null);

        await ExecuteCommandAsync(vm.SaveCommand);

        Assert.Single(service.AddCalls);
        Assert.True(vm.HasFormError);
        Assert.Equal(duplicateError, vm.FormError);
        Assert.Equal("الوزاني", vm.LastName);
        Assert.Equal("يوسف", vm.FirstName);
        Assert.Equal("فيزياء", vm.Specialty);
        Assert.Equal("0612345678", vm.Phone);

        service.AddHandler = i => new InspectorSaveResult(null, new Inspector
        {
            Id = 10,
            SchoolYear = i.SchoolYear,
            LastName = i.LastName,
            FirstName = i.FirstName,
            Specialty = i.Specialty
        });

        int queriesBefore = service.QueryCalls.Count;
        await ExecuteCommandAsync(vm.SaveCommand);

        Assert.Equal(2, service.AddCalls.Count);
        Assert.False(vm.HasFormError);
        Assert.Null(vm.FormError);
        Assert.False(vm.IsDirty);
        Assert.False(vm.IsEditing);
        Assert.Null(vm.EditingId);
        Assert.Equal(string.Empty, vm.LastName);
        Assert.Equal(string.Empty, vm.FirstName);
        Assert.Equal(string.Empty, vm.Specialty);
        Assert.Equal(InspectorsViewModel.StatusActive, vm.Status);
        Assert.Contains(prompts.ToastCalls, t => !t.IsError && t.Message.Contains("تم إضافة المفتش"));
        Assert.True(service.QueryCalls.Count > queriesBefore);

        Inspector existingInspector = MakeInspector(55, "العلوي", "حسن", "علوم");
        InspectorRow existingRow = new(existingInspector, 1);
        await ExecuteCommandAsync(vm.EditRowCommand, existingRow);
        Assert.True(vm.IsEditing);
        Assert.Equal(55, vm.EditingId);

        vm.FirstName = "محسن";
        string updateError = "فشل التحديث في الخادم";
        service.UpdateHandler = _ => new InspectorSaveResult(updateError, null);

        await ExecuteCommandAsync(vm.SaveCommand);

        Assert.Single(service.UpdateCalls);
        Assert.True(vm.HasFormError);
        Assert.Equal(updateError, vm.FormError);
        Assert.True(vm.IsEditing);
        Assert.Equal(55, vm.EditingId);
        Assert.Equal("محسن", vm.FirstName);

        service.UpdateHandler = i => new InspectorSaveResult(null, i);
        queriesBefore = service.QueryCalls.Count;

        await ExecuteCommandAsync(vm.SaveCommand);

        Assert.Equal(2, service.UpdateCalls.Count);
        Assert.False(vm.HasFormError);
        Assert.Null(vm.FormError);
        Assert.False(vm.IsDirty);
        Assert.False(vm.IsEditing);
        Assert.Null(vm.EditingId);
        Assert.Equal("إضافة مفتش", vm.FormTitle);
        Assert.Equal(string.Empty, vm.LastName);
        Assert.Equal(string.Empty, vm.FirstName);
        Assert.Contains(prompts.ToastCalls, t => !t.IsError && t.Message.Contains("تم التعديل بنجاح"));
        Assert.True(service.QueryCalls.Count > queriesBefore);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task Scenario08DeleteAsksConfirmationAndCancelAbortsAndConfirmCallsDeleteAndRefreshesAndDeletingEditedRowResetsForm()
    {
        FakeInspectorService service = new();
        Inspector inspector1 = MakeInspector(11, "المنصوري", "سعيد");
        Inspector inspector2 = MakeInspector(12, "التازي", "عمر");
        InspectorRow row1 = new(inspector1, 1);
        InspectorRow row2 = new(inspector2, 2);
        List<Inspector> roster = [inspector1, inspector2];
        service.QueryHandler = filter => PageInspectors(roster, filter);

        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears);

        await vm.ActivateAsync();

        prompts.ConfirmResult = false;
        await ExecuteCommandAsync(vm.DeleteRowCommand, row1);

        Assert.Single(prompts.ConfirmCalls);
        Assert.Contains("حذف المفتش", prompts.ConfirmCalls[0].Title);
        Assert.Contains("المنصوري سعيد", prompts.ConfirmCalls[0].Message);
        Assert.Empty(service.DeleteCalls);

        prompts.ConfirmResult = true;
        service.DeleteHandler = id =>
        {
            roster.RemoveAll(i => i.Id == id);
            return Task.CompletedTask;
        };

        int queriesBefore = service.QueryCalls.Count;
        await ExecuteCommandAsync(vm.DeleteRowCommand, row1);

        int deletedId = Assert.Single(service.DeleteCalls);
        Assert.Equal(11, deletedId);
        Assert.Contains(prompts.ToastCalls, t => !t.IsError && t.Message.Contains("تم حذف المفتش"));
        Assert.True(service.QueryCalls.Count > queriesBefore);

        await ExecuteCommandAsync(vm.EditRowCommand, row2);
        Assert.True(vm.IsEditing);
        Assert.Equal(12, vm.EditingId);
        Assert.Equal("تعديل: التازي عمر", vm.FormTitle);

        await ExecuteCommandAsync(vm.DeleteRowCommand, row2);

        Assert.False(vm.IsEditing);
        Assert.Null(vm.EditingId);
        Assert.Equal("إضافة مفتش", vm.FormTitle);
        Assert.Equal(string.Empty, vm.LastName);
        Assert.Equal(string.Empty, vm.FirstName);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task Scenario09CanWriteFalseForViewerExposesReadOnlyStateAndDisablesWriteCommands()
    {
        FakeInspectorService service = new();
        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };

        TestActorProvider viewerActor = new(new ActorContext(99, CycleCodes.Collegial, new HashSet<string> { Roles.Specialiste }));
        InspectorsViewModel vmViewer = CreateViewModel(service, prompts, errors, viewerActor, schoolYears);

        InspectorRow sampleRow = new(MakeInspector(1, "العلمي", "أحمد"), 1);

        Assert.False(vmViewer.CanWrite);
        Assert.False(vmViewer.SaveCommand.CanExecute(null));
        Assert.False(vmViewer.EditRowCommand.CanExecute(sampleRow));
        Assert.False(vmViewer.DeleteRowCommand.CanExecute(sampleRow));

        TestActorProvider adminActor = TestActorProvider.Admin();
        InspectorsViewModel vmAdmin = CreateViewModel(service, prompts, errors, adminActor, schoolYears);

        Assert.True(vmAdmin.CanWrite);
        Assert.True(vmAdmin.EditRowCommand.CanExecute(sampleRow));
        Assert.True(vmAdmin.DeleteRowCommand.CanExecute(sampleRow));
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task Scenario10ChangingSchoolYearResetsFormAndClearsEditingIdAndTitle()
    {
        FakeInspectorService service = new();
        Inspector inspector = MakeInspector(33, "الفاسي", "محمد");
        InspectorRow row = new(inspector, 1);
        service.QueryHandler = _ => new InspectorPage(1, [row]);

        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears);

        await vm.ActivateAsync();

        await ExecuteCommandAsync(vm.EditRowCommand, row);
        Assert.True(vm.IsEditing);
        Assert.Equal(33, vm.EditingId);
        Assert.Equal("تعديل: الفاسي محمد", vm.FormTitle);
        Assert.Equal("الفاسي", vm.LastName);
        Assert.Equal("محمد", vm.FirstName);

        vm.Notes = "ملاحظة غير محفوظة";
        Assert.True(vm.IsDirty);

        vm.SchoolYear = "2025/2026";

        Assert.False(vm.IsEditing);
        Assert.Null(vm.EditingId);
        Assert.Equal("إضافة مفتش", vm.FormTitle);
        Assert.Equal(string.Empty, vm.LastName);
        Assert.Equal(string.Empty, vm.FirstName);
        Assert.Equal(string.Empty, vm.Notes);
        Assert.False(vm.IsDirty);
        Assert.Equal(1, vm.Page);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task ActivationFailureSurfacesErrorMessageAndEmptyRows()
    {
        FakeInspectorService service = new();
        service.QueryHandler = _ => throw new InvalidOperationException("DB connection error");

        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears);

        await vm.ActivateAsync();

        Assert.NotNull(vm.ErrorMessage);
        Assert.Equal("تعذر تحميل قائمة المفتشين. حاول مرة أخرى.", vm.ErrorMessage);
        Assert.Single(errors.Described);
        Assert.Empty(errors.Reported);
        Assert.Empty(vm.Rows);
        Assert.False(vm.HasResults);
        Assert.False(vm.HasNoResults);
    }

    [Fact]
    public async Task EmptyListShowsHasNoResultsTrue()
    {
        FakeInspectorService service = new();
        service.QueryHandler = _ => new InspectorPage(0, []);

        FakeUserPrompts prompts = new();
        RecordingErrorSink errors = new();
        FakeSchoolYearProvider schoolYears = new() { ActiveYear = "2024/2025" };
        InspectorsViewModel vm = CreateViewModel(service, prompts, errors, TestActorProvider.Admin(), schoolYears);

        await vm.ActivateAsync();

        Assert.Null(vm.ErrorMessage);
        Assert.Equal(0, vm.Total);
        Assert.Empty(vm.Rows);
        Assert.True(vm.HasNoResults);
        Assert.False(vm.HasResults);
    }
}
