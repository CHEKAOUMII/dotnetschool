using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

/// <summary>Rebuild plan §6.5b: mention search caps and save-only-when-still-present.</summary>
public sealed class MentionIndexTests
{
    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        public List<Teacher> Teachers { get; } = [];

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) => Teachers;
        public Teacher? Find(int id, CancellationToken ct = default) =>
            Teachers.FirstOrDefault(teacher => teacher.Id == id);
        public int Add(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void Update(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void SoftDelete(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeInspectorRepository : IInspectorRepository
    {
        public List<Inspector> Inspectors { get; } = [];

        public Task<IReadOnlyList<Inspector>> ListAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Inspector>>(Inspectors);

        public Task<InspectorStats> GetStatsAsync(
            string schoolYear, DateOnly today, CancellationToken ct = default) =>
            Task.FromResult(new InspectorStats(0, 0, 0, 0));

        public Task<Inspector?> GetAsync(int id, CancellationToken ct = default) =>
            Task.FromResult<Inspector?>(null);

        public Task<IReadOnlyList<string>> GetSpecialtiesAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task AddAsync(Inspector inspector, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateAsync(Inspector inspector, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(int id, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSectionCatalog : IStaffSectionCatalog
    {
        public List<string> Sections { get; } = [];

        public Task<IReadOnlyList<string>> ListAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Sections);
    }

    private sealed class FakeSchoolYear : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>("2025/2026");
    }

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private static (MentionIndex Index, FakeTeacherRepository Teachers,
        FakeInspectorRepository Inspectors, FakeSectionCatalog Sections) Create()
    {
        FakeTeacherRepository teachers = new();
        FakeInspectorRepository inspectors = new();
        FakeSectionCatalog sections = new();
        for (int i = 1; i <= 10; i++)
        {
            teachers.Teachers.Add(new Teacher
            {
                Id = i, FullName = $"أستاذ رقم {i}", SchoolYear = "2025/2026",
            });
        }

        inspectors.Inspectors.Add(new Inspector
        {
            Id = 1, LastName = "العلمي", FirstName = "أحمد", SchoolYear = "2025/2026",
            Specialty = "رياضيات",
        });
        sections.Sections.AddRange(["1AS", "2AS", "3AS"]);

        var actor = new ActorStub(new ActorContext(
            1, CycleCodes.Collegial, new HashSet<string> { Roles.Admin }));
        return (new MentionIndex(teachers, inspectors, sections, actor, new FakeSchoolYear()),
            teachers, inspectors, sections);
    }

    [Fact]
    public async Task SearchTeachersFiltersAndHonoursTheCallerLimit()
    {
        (MentionIndex index, FakeTeacherRepository teachers, _, _) = Create();
        teachers.Teachers.Add(new Teacher { Id = 99, FullName = "غير مطابق", SchoolYear = "2025/2026" });

        IReadOnlyList<MentionCandidate> results =
            await index.SearchAsync("أستاذ", MentionIndex.Teacher, MentionLimits.Teachers);

        Assert.Equal(MentionLimits.Teachers, results.Count);
        Assert.All(results, candidate => Assert.Equal(MentionIndex.Teacher, candidate.Type));
        Assert.Contains(results, candidate => candidate.Id is not null);
        Assert.DoesNotContain(results, candidate => candidate.Name == "غير مطابق");
    }

    [Fact]
    public async Task SearchInspectorsUsesTheInspectorCap()
    {
        (MentionIndex index, _, FakeInspectorRepository inspectors, _) = Create();
        for (int i = 2; i <= 8; i++)
        {
            inspectors.Inspectors.Add(new Inspector
            {
                Id = i, LastName = $"مفتش {i}", FirstName = "اسم",
                SchoolYear = "2025/2026", Specialty = "رياضيات",
            });
        }

        IReadOnlyList<MentionCandidate> results =
            await index.SearchAsync("", MentionIndex.Inspector, MentionLimits.Inspectors);

        Assert.Equal(MentionLimits.Inspectors, results.Count);
    }

    [Fact]
    public async Task SearchSubjectsUsesTheSubjectCap()
    {
        (MentionIndex index, _, _, _) = Create();

        IReadOnlyList<MentionCandidate> results =
            await index.SearchAsync("ال", MentionIndex.Subject, MentionLimits.Subjects);

        Assert.Equal(MentionLimits.Subjects, results.Count);
        Assert.All(results, candidate => Assert.Null(candidate.Id));
    }

    [Fact]
    public async Task SearchSectionsReturnsEverySection()
    {
        (MentionIndex index, _, _, FakeSectionCatalog sections) = Create();
        for (int i = 4; i <= 12; i++)
        {
            sections.Sections.Add($"{i}AS");
        }

        IReadOnlyList<MentionCandidate> results =
            await index.SearchAsync("", MentionIndex.Section, MentionLimits.Sections);

        Assert.Equal(sections.Sections.Count, results.Count);
    }

    [Fact]
    public async Task ResolveReturnsOnlyMentionsStillPresentInTheText()
    {
        (MentionIndex index, _, _, _) = Create();

        IReadOnlyList<MentionCandidate> results =
            await index.ResolveAsync("عقدنا اجتماعاً مع @أستاذ رقم 1 و@1AS فقط");

        Assert.Equal(2, results.Count);
        Assert.Contains(results, candidate =>
            candidate.Type == MentionIndex.Teacher && candidate.Name == "أستاذ رقم 1");
        Assert.Contains(results, candidate =>
            candidate.Type == MentionIndex.Section && candidate.Name == "1AS");
        Assert.DoesNotContain(results, candidate => candidate.Name == "أستاذ رقم 2");
    }

    [Fact]
    public async Task ResolveCapsTeachersAtEight()
    {
        (MentionIndex index, FakeTeacherRepository teachers, _, _) = Create();
        string text = string.Join(' ', teachers.Teachers.Select(teacher => $"@{teacher.FullName}"));

        IReadOnlyList<MentionCandidate> results = await index.ResolveAsync(text);

        Assert.Equal(MentionLimits.Teachers, results.Count);
    }

    [Fact]
    public async Task ResolveKeepsEverySectionMention()
    {
        (MentionIndex index, _, _, FakeSectionCatalog sections) = Create();
        for (int i = 4; i <= 12; i++)
        {
            sections.Sections.Add($"{i}AS");
        }

        string text = string.Join(' ', sections.Sections.Select(section => $"@{section}"));
        IReadOnlyList<MentionCandidate> results = await index.ResolveAsync(text);

        Assert.Equal(sections.Sections.Count, results.Count);
        Assert.All(results, candidate => Assert.Equal(MentionIndex.Section, candidate.Type));
    }

    [Fact]
    public async Task RemovedAndUnknownMentionsAreNotResolved()
    {
        (MentionIndex index, _, _, _) = Create();

        Assert.Empty(await index.ResolveAsync("لا يوجد أي وسم هنا"));
        Assert.Empty(await index.ResolveAsync(""));
        Assert.Empty(await index.ResolveAsync("@شخص غير موجود"));
    }
}
