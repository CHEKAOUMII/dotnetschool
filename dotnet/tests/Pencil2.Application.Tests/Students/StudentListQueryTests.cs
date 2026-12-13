using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class StudentListFilteringTests
{
    private static StudentDto Dto(
        long id,
        string code = "C1",
        string fullName = "أحمد",
        string? familyName = null,
        string? birthDate = null,
        string? gender = null,
        string? section = null,
        string level = "",
        string year = "2025/2026",
        string cycle = "C")
    {
        return new StudentDto(id, code, fullName, familyName, birthDate, "", gender, section,
            level, "", year, "active", "new", cycle);
    }

    private static Dictionary<string, string> Map(params (string Section, string Level)[] entries)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach ((string section, string level) in entries)
        {
            map[section] = level;
        }

        return map;
    }

    [Fact]
    public void ApplyTextMatchesNameFamilyAndCode()
    {
        List<StudentDto> rows =
        [
            Dto(1, "M100", "أحمد بن علي"),
            Dto(2, "M200", "كريم", familyName: "الزهراء"),
            Dto(3, "X300", "بدر"),
        ];

        Assert.Equal([1], ApplyIds(rows, "أحمد"));
        Assert.Equal([2], ApplyIds(rows, "الزهراء"));
        Assert.Equal([3], ApplyIds(rows, "X30"));
        Assert.Equal([1, 2], ApplyIds(rows, "m"));
    }

    [Fact]
    public void ApplyTextFallsBackToBirthDateWhenNoNameOrCodeMatches()
    {
        List<StudentDto> rows =
        [
            Dto(1, "M100", "أحمد", birthDate: "2015-03-10"),
            Dto(2, "M200", "بدر", birthDate: "2016-07-22"),
        ];

        Assert.Equal([2], ApplyIds(rows, "2016"));
        Assert.Equal([1], ApplyIds(rows, "03-10"));
        Assert.Empty(ApplyIds(rows, "2019"));
    }

    [Theory]
    [InlineData("2015-3-10")]
    [InlineData("2015/03/10")]
    [InlineData("10/03/2015")]
    public void ApplyTextBirthDateUsesNormalizedDateEquality(string query)
    {
        List<StudentDto> rows = [Dto(1, "M100", "أحمد", birthDate: "2015-03-10")];

        Assert.Equal([1], ApplyIds(rows, query));
    }

    [Fact]
    public void ApplyBirthDateFallbackSkippedWhenNameMatches()
    {
        List<StudentDto> rows =
        [
            Dto(1, "M100", "سامي 2016", birthDate: "2010-01-01"),
            Dto(2, "M200", "بدر", birthDate: "2016-07-22"),
        ];

        // Name match wins; the birth-date row is NOT pulled in (legacy behavior).
        Assert.Equal([1], ApplyIds(rows, "2016"));
    }

    [Fact]
    public void ApplyClassRequiresExactSectionMatch()
    {
        List<StudentDto> rows =
        [
            Dto(1, section: "الأولى 1"),
            Dto(2, section: "الأولى 12"),
            Dto(3, section: null),
        ];

        IReadOnlyList<StudentDto> result = StudentListFiltering.Apply(
            rows, "", "", "الأولى 1", "", Map());
        Assert.Equal([1], result.Select(s => s.Id).ToList());
    }

    [Fact]
    public void ApplyLevelPrefersOfficialThenSectionMap()
    {
        List<StudentDto> rows =
        [
            Dto(1, section: "S1", level: "الأولى"),
            Dto(2, section: "S2", level: ""),
            Dto(3, section: "S9", level: ""),
        ];
        Dictionary<string, string> map = Map(("S2", "الثانية"));

        Assert.Equal([1], ApplyIds(rows, "", "الأولى", map));
        Assert.Equal([2], ApplyIds(rows, "", "الثانية", map));
        Assert.Empty(ApplyIds(rows, "", "الثالثة", map));
    }

    [Theory]
    [InlineData("M", new[] { "m", "M", "male", "Male", "ذكر", " ذكر " })]
    [InlineData("F", new[] { "f", "F", "female", "Female", "أنثى" })]
    public void ApplyGenderMatchesLegacyVariants(string filter, string[] variants)
    {
        List<StudentDto> rows = variants
            .Select((g, i) => Dto(i + 1, gender: g))
            .Concat([Dto(99, gender: filter == "M" ? "f" : "m"), Dto(100, gender: null)])
            .ToList();

        IReadOnlyList<StudentDto> result = StudentListFiltering.Apply(
            rows, "", "", "", filter, Map());
        Assert.Equal(variants.Length, result.Count);
        Assert.All(result, r => Assert.NotEqual(99, r.Id));
    }

    [Fact]
    public void ApplyUnknownGenderFilterKeepsAllRows()
    {
        List<StudentDto> rows = [Dto(1, gender: "m"), Dto(2, gender: null)];

        Assert.Equal(2, StudentListFiltering.Apply(rows, "", "", "", "X", Map()).Count);
        Assert.Equal(2, StudentListFiltering.Apply(rows, "", "", "", "", Map()).Count);
    }

    [Fact]
    public void ApplyCombinesAllFilters()
    {
        List<StudentDto> rows =
        [
            Dto(1, "M1", "أحمد", gender: "m", section: "S1", level: "الأولى"),
            Dto(2, "M2", "أحمد", gender: "f", section: "S1", level: "الأولى"),
            Dto(3, "M3", "أحمد", gender: "m", section: "S2", level: "الأولى"),
        ];

        IReadOnlyList<StudentDto> result = StudentListFiltering.Apply(
            rows, "أحمد", "الأولى", "S1", "M", Map());
        Assert.Equal([1], result.Select(s => s.Id).ToList());
    }

    [Fact]
    public void SortUsesArabicOrdering()
    {
        List<StudentDto> rows = [Dto(1, fullName: "كريم"), Dto(2, fullName: "بدر"), Dto(3, fullName: "أحمد")];

        List<StudentDto> sorted = StudentListFiltering.Sort(rows, StudentListSortColumns.FullName, false);
        Assert.Equal(["أحمد", "بدر", "كريم"], sorted.Select(s => s.FullName).ToList());

        List<StudentDto> descending = StudentListFiltering.Sort(rows, StudentListSortColumns.FullName, true);
        Assert.Equal(["كريم", "بدر", "أحمد"], descending.Select(s => s.FullName).ToList());
    }

    [Fact]
    public void SortIsStableForEqualKeys()
    {
        List<StudentDto> rows = Enumerable.Range(1, 50)
            .Select(i => Dto(i, code: "C" + i.ToString("D2", CultureInfo.InvariantCulture), fullName: "بدر"))
            .ToList();

        List<long> ascending = StudentListFiltering.Sort(rows, StudentListSortColumns.FullName, false)
            .Select(s => s.Id).ToList();
        List<long> descending = StudentListFiltering.Sort(rows, StudentListSortColumns.FullName, true)
            .Select(s => s.Id).ToList();

        Assert.Equal(rows.Select(s => s.Id), ascending);
        Assert.Equal(rows.Select(s => s.Id), descending);
    }

    [Theory]
    [InlineData("index")]
    [InlineData("unknown")]
    [InlineData(null)]
    [InlineData("")]
    public void SortUnsortableColumnsKeepOrder(string? column)
    {
        List<StudentDto> rows = [Dto(2, fullName: "بدر"), Dto(1, fullName: "أحمد")];

        List<StudentDto> sorted = StudentListFiltering.Sort(rows, column, true);
        Assert.Equal([2, 1], sorted.Select(s => s.Id).ToList());
    }

    [Fact]
    public void SortSupportsEveryWhitelistedColumn()
    {
        List<StudentDto> rows =
        [
            Dto(1, "B", "ب", gender: "m", section: "S2", birthDate: "2016-01-01"),
            Dto(2, "A", "أ", gender: "f", section: "S1", birthDate: "2015-01-01"),
        ];

        Assert.Equal([2, 1], StudentListFiltering.Sort(rows, StudentListSortColumns.Code, false).Select(s => s.Id).ToList());
        Assert.Equal([2, 1], StudentListFiltering.Sort(rows, StudentListSortColumns.FullName, false).Select(s => s.Id).ToList());
        Assert.Equal([2, 1], StudentListFiltering.Sort(rows, StudentListSortColumns.ClassName, false).Select(s => s.Id).ToList());
        Assert.Equal([2, 1], StudentListFiltering.Sort(rows, StudentListSortColumns.Gender, false).Select(s => s.Id).ToList());
        Assert.Equal([2, 1], StudentListFiltering.Sort(rows, StudentListSortColumns.BirthDate, false).Select(s => s.Id).ToList());
    }

    [Fact]
    public void PageDefaultsTo20AndReportsOnePageWhenEmpty()
    {
        List<StudentDto> rows = Enumerable.Range(1, 30).Select(i => Dto(i)).ToList();

        PagedResult<StudentDto> paged = StudentListFiltering.Page(rows, 1, 0);
        Assert.Equal(20, paged.PageSize);
        Assert.Equal(2, paged.TotalPages);
        Assert.Equal(20, paged.Rows.Count);

        PagedResult<StudentDto> empty = StudentListFiltering.Page([], 1, 20);
        Assert.Equal(1, empty.TotalPages);
        Assert.Equal(1, empty.Page);
    }

    [Fact]
    public void PageClampsIntoRange()
    {
        List<StudentDto> rows = Enumerable.Range(1, 26).Select(i => Dto(i)).ToList();

        Assert.Equal(2, StudentListFiltering.Page(rows, 99, 25).Page);
        Assert.Equal(1, StudentListFiltering.Page(rows, 0, 25).Page);
        PagedResult<StudentDto> second = StudentListFiltering.Page(rows, 2, 25);
        Assert.Equal([26], second.Rows.Select(s => s.Id).ToList());
    }

    [Fact]
    public void FilterOptionsDeriveLevelsClassesAndMap()
    {
        List<StudentDto> rows =
        [
            Dto(1, section: "S1", level: "الأولى"),
            Dto(2, section: "S2", level: ""),
            Dto(3, section: null, level: "الثانية"),
        ];
        Dictionary<string, string> map = StudentListFiltering.SectionLevelMap(rows);

        Assert.Equal("الأولى", map["S1"]);
        Assert.False(map.ContainsKey("S2"));
        Assert.Equal(["الأولى", "الثانية"], StudentListFiltering.DistinctLevels(rows, map).ToList());
        Assert.Equal(["S1"], StudentListFiltering.DistinctClasses(rows, "الأولى", map).ToList());
        Assert.Equal(["S1", "S2"], StudentListFiltering.DistinctClasses(rows, "", map).ToList());
    }

    [Theory]
    [InlineData("index", false)]
    [InlineData("massar_code", true)]
    [InlineData("full_name", true)]
    [InlineData("class_name", true)]
    [InlineData("gender", true)]
    [InlineData("birth_date", true)]
    [InlineData("nope", false)]
    [InlineData(null, false)]
    public void SortColumnsWhitelist(string? column, bool expected) =>
        Assert.Equal(expected, StudentListSortColumns.IsSortable(column));

    [Theory]
    [InlineData("m", "ذكر")]
    [InlineData("F", "أنثى")]
    [InlineData("ذكر", "ذكر")]
    [InlineData(null, "-")]
    [InlineData("x", "-")]
    public void GenderLabel(string? gender, string expected) =>
        Assert.Equal(expected, StudentGender.Label(gender));

    [Theory]
    [InlineData(20.0, StudentGradeBand.Excellent)]
    [InlineData(16.0, StudentGradeBand.Excellent)]
    [InlineData(15.99, StudentGradeBand.Good)]
    [InlineData(14.0, StudentGradeBand.Good)]
    [InlineData(12.0, StudentGradeBand.Average)]
    [InlineData(10.0, StudentGradeBand.Pass)]
    [InlineData(9.99, StudentGradeBand.Poor)]
    [InlineData(0.0, StudentGradeBand.Poor)]
    public void GradeBandsThresholds(double value, StudentGradeBand expected) =>
        Assert.Equal(expected, StudentGradeBands.Classify(value));

    private static List<long> ApplyIds(
        List<StudentDto> rows, string text, string level = "", Dictionary<string, string>? map = null) =>
        StudentListFiltering.Apply(rows, text, level, "", "", map ?? Map())
            .Select(s => s.Id).ToList();
}

public sealed class StudentListQueryServiceTests
{
    private static readonly ActorContext Actor = new(7, "C", new HashSet<string> { "directeur" });
    private static readonly StubActorProvider Provider = new(Actor);

    [Fact]
    public async Task QueryAsyncRequiresCycle()
    {
        FakeStudentRepository repo = new([]);
        StudentListQueryService service = new(
            repo, new StubActorProvider(new ActorContext(7, " ", new HashSet<string>())));

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.QueryAsync(new StudentListFilter(), "2025/2026"));
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, error.Code);
    }

    [Fact]
    public async Task QueryAsyncFiltersSortsAndPages()
    {
        FakeStudentRepository repo = new(
        [
            FakeStudent(1, "M1", "كريم", "m", "S1", "الأولى"),
            FakeStudent(2, "M2", "بدر", "m", "S1", "الأولى"),
            FakeStudent(3, "M3", "أحمد", "f", "S2", "الثانية"),
        ]);
        StudentListQueryService service = new(repo, Provider);

        PagedResult<StudentDto> paged = await service.QueryAsync(
            new StudentListFilter(Text: "", Level: "الأولى", SortColumn: StudentListSortColumns.FullName),
            "2025/2026");

        Assert.Equal(2, paged.Total);
        Assert.Equal(["بدر", "كريم"], paged.Rows.Select(s => s.FullName).ToList());
    }

    [Fact]
    public async Task ListAllAsyncReturnsEveryFilteredRowForPrint()
    {
        List<Student> students = Enumerable.Range(1, 30)
            .Select(i => FakeStudent(i, $"M{i}", $"طالب {i}", "m", "S1", "الأولى"))
            .ToList();
        StudentListQueryService service = new(new FakeStudentRepository(students), Provider);

        IReadOnlyList<StudentDto> all = await service.ListAllAsync(
            new StudentListFilter(ClassName: "S1"), "2025/2026");

        Assert.Equal(30, all.Count);
    }

    [Fact]
    public async Task GetFilterOptionsAsyncReturnsLevelsClassesAndMap()
    {
        FakeStudentRepository repo = new(
        [
            FakeStudent(1, "M1", "أ", "m", "S1", "الأولى"),
            FakeStudent(2, "M2", "ب", "f", "S2", ""),
        ]);
        StudentListQueryService service = new(repo, Provider);

        StudentListFilterOptions options = await service.GetFilterOptionsAsync("2025/2026");

        Assert.Equal(["الأولى"], options.Levels.ToList());
        Assert.Equal(["S1", "S2"], options.Classes.ToList());
        Assert.Equal("الأولى", options.SectionToLevel["S1"]);
    }

    [Fact]
    public async Task QueryAsyncQueryServiceBackingLoadsTheSameRoster()
    {
        FakeStudentRepository repo = new([FakeStudent(1, "M1", "أحمد", "m", "S1", "الأولى")]);
        StudentListQueryService service = new(new StudentQueryService(repo, Provider), Provider);

        PagedResult<StudentDto> paged = await service.QueryAsync(
            new StudentListFilter(Text: "أحمد"), "2025/2026");

        Assert.Equal(1, paged.Total);
    }

    [Fact]
    public async Task LoadListAsyncRequiresCycle()
    {
        FakeStudentRepository repo = new([]);
        StudentListQueryService service = new(
            repo, new StubActorProvider(new ActorContext(7, " ", new HashSet<string>())));

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.LoadListAsync("2025/2026"));
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, error.Code);
    }

    [Fact]
    public async Task LoadListAsyncReadsRosterAndDerivedLevelsExactlyOncePerCall()
    {
        FakeStudentRepository repo = new(
        [
            FakeStudent(1, "M1", "أ", "m", "S1", ""),
            FakeStudent(2, "M2", "ب", "f", "S2", ""),
        ]);
        Dictionary<string, string> derived = new(StringComparer.Ordinal)
        {
            ["S1"] = "الأولى",
            ["S2"] = "الثانية",
        };
        CountingSectionLevelProvider sections = new(derived);
        StudentListQueryService service = new(repo, Provider, sections);

        StudentListLoad load = await service.LoadListAsync("2025/2026");

        // Candidate 07: one scoped load = one roster read + one derived-level read.
        Assert.Equal(1, repo.ListByYearCalls);
        Assert.Equal(1, sections.Calls);
        Assert.Equal([1, 2], load.Roster.Select(s => s.Id).ToList());
        Assert.Equal(["الأولى", "الثانية"], load.Options.Levels.ToList());
        Assert.Equal(["S1", "S2"], load.Options.Classes.ToList());
        Assert.Equal(derived, load.Options.DerivedLevels);

        // A refresh is another single combined load, not a pile of reads.
        await service.LoadListAsync("2025/2026");
        Assert.Equal(2, repo.ListByYearCalls);
        Assert.Equal(2, sections.Calls);
    }

    [Fact]
    public async Task LoadListAsyncWithoutProviderMakesOneRosterReadAndNoDerivedRead()
    {
        FakeStudentRepository repo = new([FakeStudent(1, "M1", "أحمد", "m", "S1", "الأولى")]);
        StudentListQueryService service = new(repo, Provider);

        StudentListLoad load = await service.LoadListAsync("2025/2026");

        Assert.Equal(1, repo.ListByYearCalls);
        Assert.Null(load.Options.DerivedLevels);
        Assert.Equal(["الأولى"], load.Options.Levels.ToList());
        Assert.Single(load.Roster);
    }

    [Fact]
    public async Task LoadListAsyncMatchesTheSeparateRosterAndOptionsReads()
    {
        FakeStudentRepository repo = new(
        [
            FakeStudent(1, "M1", "كريم", "m", "S1", "الأولى"),
            FakeStudent(2, "M2", "بدر", "f", "S2", ""),
            FakeStudent(3, "M3", "أحمد", "m", "S2", ""),
        ]);
        Dictionary<string, string> derived = new(StringComparer.Ordinal) { ["S2"] = "الثانية" };
        CountingSectionLevelProvider sections = new(derived);
        StudentListQueryService service = new(repo, Provider, sections);

        StudentListLoad load = await service.LoadListAsync("2025/2026");
        IReadOnlyList<StudentDto> roster = await service.ListAllAsync(new StudentListFilter(), "2025/2026");
        StudentListFilterOptions options = await service.GetFilterOptionsAsync("2025/2026");

        Assert.Equal(roster.Select(s => s.Id), load.Roster.Select(s => s.Id));
        Assert.Equal(options.Levels.ToList(), load.Options.Levels.ToList());
        Assert.Equal(options.Classes.ToList(), load.Options.Classes.ToList());
        Assert.Equal(options.SectionToLevel, load.Options.SectionToLevel);
        Assert.Equal(options.DerivedLevels, load.Options.DerivedLevels);
    }

    [Fact]
    public async Task LoadListAsyncUsesTheSameCycleForLevelsWhenTheSessionChangesDuringRosterRead()
    {
        MutableActorProvider actor = new(Provider.Current);
        FakeStudentRepository repo = new([FakeStudent(1, "M1", "أحمد", "m", "S1", "")])
        {
            RosterRead = () => actor.Current = actor.Current with { CycleCode = "B" },
        };
        CountingSectionLevelProvider sections = new(new Dictionary<string, string> { ["S1"] = "الأولى" });
        StudentListQueryService service = new(new StudentQueryService(repo, actor), actor, sections);

        StudentListLoad load = await service.LoadListAsync("2025/2026");

        Assert.Equal("B", actor.Current.CycleCode);
        Assert.Equal(Provider.Current.CycleCode, sections.LastCycle);
        Assert.Equal(["الأولى"], load.Options.Levels.ToList());
    }

    private sealed class MutableActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; set; } = actor;
    }

    private sealed class CountingSectionLevelProvider(
        IReadOnlyDictionary<string, string> levels) : ISectionLevelProvider
    {
        public int Calls { get; private set; }
        public string? LastCycle { get; private set; }

        public Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Calls++;
            LastCycle = cycleCode;
            return Task.FromResult(levels);
        }
    }

    private static Student FakeStudent(int id, string code, string name, string gender, string section, string level)
    {
        return new Student
        {
            Id = id,
            Code = code,
            FullName = name,
            Gender = gender,
            Section = section,
            Level = level,
            SchoolYear = "2025/2026",
            CycleCode = "C",
        };
    }

    private sealed class FakeStudentRepository : IStudentRepository
    {
        private readonly IReadOnlyList<Student> _rows;

        public FakeStudentRepository(IReadOnlyList<Student> rows) => _rows = rows;

        public int ListByYearCalls { get; private set; }
        public Action? RosterRead { get; init; }

        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListByYearCalls++;
            RosterRead?.Invoke();
            return Task.FromResult(_rows);
        }

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) =>
            throw new NotImplementedException();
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
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
