using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Data;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Teachers;

public sealed class TeachersViewModelListTests
{
    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        private readonly IReadOnlyList<Teacher> _teachers;

        public FakeTeacherRepository(IReadOnlyList<Teacher> teachers) => _teachers = teachers;

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) => _teachers;

        public Teacher? Find(int id, CancellationToken ct = default) =>
            _teachers.FirstOrDefault(t => t.Id == id);

        public int Add(Teacher teacher, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void Update(Teacher teacher, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void SoftDelete(int id, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeAffiliationRepository : IAffiliationRepository
    {
        public Task<TeacherCycleAffiliation?> FindAsync(int teacherId, string schoolYear,
            string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TeacherCycleAffiliation?>(null);

        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherCycleAffiliation>>([]);

        public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
            Task.FromResult<Teacher?>(null);

        public Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteManualAsync(int teacherId, string schoolYear, string cycleCode,
            CancellationToken ct = default) => Task.CompletedTask;

        public Task AuditAsync(string kind, int teacherId, string schoolYear, string source,
            IReadOnlyList<string> cycles, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static Teacher MakeTeacher(int id, string name, string? gender = null,
        string? cadre = null, string? subject = null, string? source = null,
        string? functionTitle = null, bool surplus = false) =>
        new()
        {
            Id = id,
            SchoolYear = "2025/2026",
            FullName = name,
            Gender = gender,
            Cadre = cadre,
            Subject = subject,
            Source = source,
            FunctionTitle = functionTitle,
            IsSurplus = surplus
        };

    private static TeachersViewModel CreateViewModel(
        IReadOnlyList<Teacher> teachers,
        TimeProvider? timeProvider = null)
    {
        var service = new TeacherService(
            new FakeTeacherRepository(teachers), TestActorProvider.Admin());
        var affiliations = new AffiliationService(
            new FakeAffiliationRepository(), TestActorProvider.Admin(), new StubUnitOfWork());
        return new TeachersViewModel(
            service, affiliations, new RecordingErrorSink(), timeProvider: timeProvider)
        {
            SchoolYear = "2025/2026",
        };
    }

    private static List<Teacher> ManyTeachers(int count)
    {
        var list = new List<Teacher>(count);
        for (int i = 1; i <= count; i++)
        {
            list.Add(MakeTeacher(i, $"أستاذ {i}", gender: i % 2 == 0 ? "أنثى" : "ذكر",
                cadre: "إطار", subject: "رياضيات", source: "manual", functionTitle: "مدرس"));
        }

        return list;
    }

    [Fact]
    public async Task RefreshLoadsFirstPageWithStatsAndRowNumbers()
    {
        var vm = CreateViewModel(ManyTeachers(45));

        await vm.RefreshAsync();

        Assert.Equal(45, vm.TotalCount);
        Assert.Equal(45, vm.FilteredCount);
        Assert.Equal(new TeacherStats(45, 0, 23, 22, 0), vm.Stats);
        Assert.Equal("45 / 45 أستاذ", vm.CounterText);
        Assert.Equal(1, vm.Page);
        Assert.Equal(3, vm.TotalPages);
        Assert.True(vm.ShowPager);
        Assert.Equal(20, vm.PagedRows.Count);
        Assert.Equal(1, vm.PagedRows[0].RowNumber);
        Assert.Equal(20, vm.PagedRows[19].RowNumber);
        Assert.Equal("1–20 من 45", vm.RangeText);
        Assert.Equal("صفحة 1 / 3", vm.PageText);
    }

    [Fact]
    public async Task PagingKeepsGlobalRowNumbers()
    {
        var vm = CreateViewModel(ManyTeachers(45));
        await vm.RefreshAsync();

        vm.SetPage(2);

        Assert.Equal(2, vm.Page);
        Assert.Equal(21, vm.PagedRows[0].RowNumber);
        Assert.Equal("21–40 من 45", vm.RangeText);

        vm.SetPage(99);

        Assert.Equal(3, vm.Page);
        Assert.Equal(5, vm.PagedRows.Count);
        Assert.Equal(45, vm.PagedRows[^1].RowNumber);
    }

    [Fact]
    public async Task GenderFilterResetsToFirstPage()
    {
        var vm = CreateViewModel(ManyTeachers(45));
        await vm.RefreshAsync();
        vm.SetPage(3);

        vm.GenderFilter = TeacherQuery.GenderFemale;

        Assert.Equal(1, vm.Page);
        Assert.Equal(22, vm.FilteredCount);
        Assert.Equal(22, vm.Items.Count);
        Assert.Equal("22 / 45 أستاذ", vm.CounterText);
        // Stats stay over the unfiltered loaded set.
        Assert.Equal(45, vm.Stats.Total);
    }

    [Fact]
    public async Task SearchAppliesAfterDebounce()
    {
        var teachers = ManyTeachers(10);
        teachers.Add(MakeTeacher(99, "خديجة بنعيسى", gender: "أنثى"));
        var time = new FakeTimeProvider();
        var vm = CreateViewModel(teachers, time);
        await vm.RefreshAsync();

        vm.SearchText = "خديجة";
        time.Advance(TimeSpan.FromMilliseconds(TeachersViewModel.SearchDebounceMs));
        await vm.SearchDebouncePending;

        Assert.Equal(11, vm.TotalCount);
        Assert.Single(vm.PagedRows);
        Assert.Equal("خديجة بنعيسى", vm.PagedRows[0].Teacher.FullName);
    }

    [Fact]
    public async Task SurplusToggleFiltersAndMarksCounter()
    {
        var teachers = ManyTeachers(10);
        teachers[0].IsSurplus = true;
        teachers[1].Position = "Enseignant en surnombre";
        var vm = CreateViewModel(teachers);
        await vm.RefreshAsync();

        vm.ToggleSurplusOnly();

        Assert.True(vm.SurplusOnly);
        Assert.Equal(2, vm.FilteredCount);
        Assert.Equal("2 / 10 أستاذ (فائضون)", vm.CounterText);
        Assert.Equal(2, vm.Stats.Surplus);
    }

    [Fact]
    public async Task ChangingFilterClearsSurplusOnly()
    {
        var vm = CreateViewModel(ManyTeachers(10));
        await vm.RefreshAsync();

        vm.ToggleSurplusOnly();
        vm.GenderFilter = TeacherQuery.GenderMale;

        Assert.False(vm.SurplusOnly);
        Assert.Equal(5, vm.FilteredCount);
    }

    [Fact]
    public async Task EmptyResultShowsEmptyState()
    {
        var vm = CreateViewModel(ManyTeachers(5));
        await vm.RefreshAsync();

        vm.SearchText = "zzzz-no-match";
        vm.ApplyFilters();

        Assert.False(vm.HasResults);
        Assert.True(vm.HasNoResults);
        Assert.False(vm.ShowPager);
        Assert.Empty(vm.PagedRows);
        Assert.Equal("لا توجد بيانات بخصوص معايير البحث المحددة", TeachersViewModel.EmptyText);
        Assert.Equal("0 / 5 أستاذ", vm.CounterText);
    }

    [Fact]
    public async Task CadreOptionsComeFromLoadedRows()
    {
        var teachers = new[]
        {
            MakeTeacher(1, "a", cadre: "ب"),
            MakeTeacher(2, "b", cadre: "ا"),
            MakeTeacher(3, "c"),
        };
        var vm = CreateViewModel(teachers);

        await vm.RefreshAsync();

        Assert.Equal(
            new[] { string.Empty, "ا", "ب" },
            vm.CadreOptions.Select(o => o.Value));
        Assert.Equal("كل الأطر", vm.CadreOptions[0].Label);
    }

    [Fact]
    public async Task SelectingRowSyncsSelectedTeacher()
    {
        var vm = CreateViewModel(ManyTeachers(5));
        await vm.RefreshAsync();

        vm.SelectedRow = vm.PagedRows[2];

        Assert.NotNull(vm.SelectedTeacher);
        Assert.Equal(vm.PagedRows[2].Teacher.Id, vm.SelectedTeacher.Id);
    }

    [Fact]
    public async Task ActivationSeedsActiveYearAndLoadsTeachers()
    {
        var service = new TeacherService(
            new FakeTeacherRepository(ManyTeachers(3)), TestActorProvider.Admin());
        var affiliations = new AffiliationService(
            new FakeAffiliationRepository(), TestActorProvider.Admin(), new StubUnitOfWork());
        var vm = new TeachersViewModel(service, affiliations, new RecordingErrorSink(), null, new FakeYearProvider());

        await vm.ActivateAsync();

        // H17: the page used to open with an empty school year and no rows.
        Assert.Equal("2025/2026", vm.SchoolYear);
        Assert.Equal(3, vm.TotalCount);
        Assert.Null(vm.StatusMessage);
    }

    [Fact]
    public async Task RefreshSurfacesStoreFailureInsteadOfThrowing()
    {
        var service = new TeacherService(
            new ThrowingTeacherRepository(), TestActorProvider.Admin());
        var affiliations = new AffiliationService(
            new FakeAffiliationRepository(), TestActorProvider.Admin(), new StubUnitOfWork());
        var vm = new TeachersViewModel(service, affiliations, new RecordingErrorSink(), null, new FakeYearProvider());

        await vm.ActivateAsync();

        Assert.Equal("تعذر تحميل قائمة الأساتذة. حاول مرة أخرى.", vm.ErrorMessage);
        Assert.Null(vm.StatusMessage);
        Assert.True(vm.HasNoResults);
        Assert.Empty(vm.Items);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ClearFiltersCommandResetsSearchDropdownsAndSurplus()
    {
        var vm = CreateViewModel(ManyTeachers(10));
        await vm.RefreshAsync();
        vm.SearchText = "أستاذ";
        vm.GenderFilter = TeacherQuery.GenderMale;
        vm.SubjectFilter = "رياضيات";
        vm.SurplusOnly = true;

        vm.ClearFiltersCommand.Execute(null);

        Assert.Equal(string.Empty, vm.SearchText);
        Assert.Equal(string.Empty, vm.GenderFilter);
        Assert.Equal(string.Empty, vm.SubjectFilter);
        Assert.False(vm.SurplusOnly);
        Assert.Equal(10, vm.FilteredCount);
    }

    private sealed class FakeYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2025/2026";
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([ActiveYear!]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingTeacherRepository : ITeacherRepository
    {
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            throw new InvalidOperationException("store down");
        public Teacher? Find(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public int Add(Teacher teacher, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void Update(Teacher teacher, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void SoftDelete(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
