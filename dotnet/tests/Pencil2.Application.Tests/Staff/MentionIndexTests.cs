using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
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
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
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

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public List<Student> Students { get; } = [];

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(Students);

        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string Section, string? Level)>>([]);

        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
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
    }

    private static (MentionIndex Index, FakeTeacherRepository Teachers,
        FakeInspectorRepository Inspectors, FakeSectionCatalog Sections,
        FakeStudentRepository Students) CreateWithStudents()
    {
        FakeTeacherRepository teachers = new();
        FakeInspectorRepository inspectors = new();
        FakeSectionCatalog sections = new();
        FakeStudentRepository students = new();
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
            1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));
        return (new MentionIndex(teachers, inspectors, sections, actor, new FakeSchoolYear(), students),
            teachers, inspectors, sections, students);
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
            1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));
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

    [Fact]
    public async Task SearchStudentsFiltersByQueryAndHonoursTheLimit()
    {
        (MentionIndex index, _, _, _, FakeStudentRepository students) = CreateWithStudents();
        for (int i = 1; i <= 10; i++)
        {
            students.Students.Add(new Student
            {
                Id = i,
                FullName = $"تلميذ رقم {i}",
                SchoolYear = "2025/2026",
                CycleCode = CycleCodes.Collegial,
                Status = StudentStatus.Active,
            });
        }
        students.Students.Add(new Student
        {
            Id = 99,
            FullName = "سارة أحمد",
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
            Status = StudentStatus.Active,
        });

        IReadOnlyList<MentionCandidate> results =
            await index.SearchAsync("تلميذ", MentionIndex.Student, MentionLimits.Students);

        Assert.Equal(MentionLimits.Students, results.Count);
        Assert.All(results, candidate => Assert.Equal(MentionIndex.Student, candidate.Type));
        Assert.All(results, candidate => Assert.NotNull(candidate.Id));
        Assert.DoesNotContain(results, candidate => candidate.Name == "سارة أحمد");
    }

    [Fact]
    public async Task SearchStudentsExcludesDeletedAndNonActiveStudents()
    {
        (MentionIndex index, _, _, _, FakeStudentRepository students) = CreateWithStudents();
        students.Students.AddRange(
        [
            new Student { Id = 1, FullName = "تلميذ نشط", Status = StudentStatus.Active, SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial },
            new Student { Id = 2, FullName = "تلميذ محذوف", Status = StudentStatus.Active, DeletedAt = DateTime.UtcNow, SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial },
            new Student { Id = 3, FullName = "تلميذ منقطع", Status = StudentStatus.Dropout, SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial },
            new Student { Id = 4, FullName = "تلميذ مفصول", Status = StudentStatus.Expelled, SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial },
            new Student { Id = 5, FullName = "تلميذ غير ملتحق", Status = StudentStatus.NotEnrolled, SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial },
            new Student { Id = 6, FullName = "تلميذ غير نشط", Status = StudentStatus.Inactive, SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial },
        ]);

        IReadOnlyList<MentionCandidate> results =
            await index.SearchAsync("", MentionIndex.Student, MentionLimits.Students);

        MentionCandidate candidate = Assert.Single(results);
        Assert.Equal("تلميذ نشط", candidate.Name);
        Assert.Equal(1, candidate.Id);
    }

    [Fact]
    public async Task SearchStudentsReturnsEmptyWhenStudentRepositoryNotProvided()
    {
        (MentionIndex index, _, _, _) = Create();

        IReadOnlyList<MentionCandidate> results =
            await index.SearchAsync("", MentionIndex.Student, MentionLimits.Students);

        Assert.Empty(results);
    }

    [Fact]
    public async Task ResolveStudentsResolvesMentionsAndCapsAtLimit()
    {
        (MentionIndex index, _, _, _, FakeStudentRepository students) = CreateWithStudents();
        for (int i = 1; i <= 10; i++)
        {
            students.Students.Add(new Student
            {
                Id = i,
                FullName = $"تلميذ {i}",
                SchoolYear = "2025/2026",
                CycleCode = CycleCodes.Collegial,
                Status = StudentStatus.Active,
            });
        }

        string text = string.Join(' ', students.Students.Select(s => $"@{s.FullName}"));
        IReadOnlyList<MentionCandidate> results = await index.ResolveAsync(text);

        List<MentionCandidate> studentResults = results.Where(c => c.Type == MentionIndex.Student).ToList();
        Assert.Equal(MentionLimits.Students, studentResults.Count);
    }

    [Fact]
    public async Task ResolveStudentsExcludesDeletedAndNonActiveStudents()
    {
        (MentionIndex index, _, _, _, FakeStudentRepository students) = CreateWithStudents();
        students.Students.AddRange(
        [
            new Student { Id = 1, FullName = "فاطمة الزهراء", Status = StudentStatus.Active, SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial },
            new Student { Id = 2, FullName = "علي علوي", Status = StudentStatus.Active, DeletedAt = DateTime.UtcNow, SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial },
            new Student { Id = 3, FullName = "عمر فاروق", Status = StudentStatus.Expelled, SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial },
        ]);

        IReadOnlyList<MentionCandidate> results =
            await index.ResolveAsync("حضر @فاطمة الزهراء و@علي علوي و@عمر فاروق");

        MentionCandidate candidate = Assert.Single(results);
        Assert.Equal(MentionIndex.Student, candidate.Type);
        Assert.Equal("فاطمة الزهراء", candidate.Name);
        Assert.Equal(1, candidate.Id);
    }

    [Fact]
    public async Task ResolveStudentsReturnsEmptyWhenStudentRepositoryNotProvided()
    {
        (MentionIndex index, _, _, _) = Create();

        IReadOnlyList<MentionCandidate> results =
            await index.ResolveAsync("حضر @فاطمة الزهراء");

        Assert.DoesNotContain(results, c => c.Type == MentionIndex.Student);
    }
}
