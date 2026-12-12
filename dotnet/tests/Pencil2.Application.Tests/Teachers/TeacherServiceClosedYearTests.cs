using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Teachers;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

public sealed class TeacherServiceClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = CycleCodes.Collegial;

    private static readonly ActorContext Admin =
        new(1, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        public List<Teacher> Added { get; } = [];
        public List<Teacher> Updated { get; } = [];
        public List<int> SoftDeleted { get; } = [];
        public Dictionary<int, Teacher> Existing { get; } = [];

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            Existing.Values.Where(t => string.Equals(t.SchoolYear, schoolYear, StringComparison.Ordinal) && t.DeletedAt is null).ToList();

        public Teacher? Find(int id, CancellationToken ct = default) =>
            Existing.TryGetValue(id, out Teacher? t) ? t : null;

        public int Add(Teacher teacher, CancellationToken ct = default)
        {
            teacher.Id = Existing.Count + 1;
            Existing[teacher.Id] = teacher;
            Added.Add(teacher);
            return teacher.Id;
        }

        public void Update(Teacher teacher, CancellationToken ct = default)
        {
            Existing[teacher.Id] = teacher;
            Updated.Add(teacher);
        }

        public void SoftDelete(int id, CancellationToken ct = default)
        {
            if (Existing.TryGetValue(id, out Teacher? t))
            {
                t.DeletedAt = DateTime.UtcNow;
            }

            SoftDeleted.Add(id);
        }

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private static (TeacherService Service, FakeTeacherRepository Repo) CreateService()
    {
        var repo = new FakeTeacherRepository();
        var actor = new StubActorProvider(Admin);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new TeacherService(repo, actor, guard: guard);
        return (service, repo);
    }

    private static TeacherUpsert Upsert(string year, string name = "أستاذ تجريبي") =>
        new(name, year, "PPR123", "MATH", "ENS", "0600000000", "teacher@test.local");

    [Fact]
    public void AddRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            service.Add(Upsert(ClosedYear)));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Added);

        TeacherFailure? failure = service.Add(Upsert(ActiveYear));
        Assert.Null(failure);
        Assert.Single(repo.Added);
        Assert.Equal(ActiveYear, repo.Added[0].SchoolYear);
    }

    [Fact]
    public async Task AddAsyncRefusesClosedYear()
    {
        var (service, repo) = CreateService();

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.AddAsync(Upsert(ClosedYear)));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Added);
    }

    [Fact]
    public void UpdateRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        var closedTeacher = new Teacher
        {
            Id = 1,
            FullName = "أستاذ مغلق",
            SchoolYear = ClosedYear,
        };
        repo.Existing[1] = closedTeacher;

        var activeTeacher = new Teacher
        {
            Id = 2,
            FullName = "أستاذ نشط",
            SchoolYear = ActiveYear,
        };
        repo.Existing[2] = activeTeacher;

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            service.Update(1, Upsert(ClosedYear, "أستاذ مغلق معدل")));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Updated);

        TeacherFailure? failure = service.Update(2, Upsert(ActiveYear, "أستاذ نشط معدل"));
        Assert.Null(failure);
        Assert.Single(repo.Updated);
        Assert.Equal("أستاذ نشط معدل", repo.Updated[0].FullName);
    }

    [Fact]
    public async Task UpdateAsyncRefusesClosedYear()
    {
        var (service, repo) = CreateService();

        var closedTeacher = new Teacher
        {
            Id = 1,
            FullName = "أستاذ مغلق",
            SchoolYear = ClosedYear,
        };
        repo.Existing[1] = closedTeacher;

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateAsync(1, Upsert(ClosedYear, "أستاذ مغلق معدل")));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Updated);
    }

    [Fact]
    public void DeleteRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        var closedTeacher = new Teacher
        {
            Id = 1,
            FullName = "أستاذ مغلق",
            SchoolYear = ClosedYear,
        };
        repo.Existing[1] = closedTeacher;

        var activeTeacher = new Teacher
        {
            Id = 2,
            FullName = "أستاذ نشط",
            SchoolYear = ActiveYear,
        };
        repo.Existing[2] = activeTeacher;

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            service.Delete(1));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.SoftDeleted);

        TeacherFailure? failure = service.Delete(2);
        Assert.Null(failure);
        Assert.Single(repo.SoftDeleted);
        Assert.Equal(2, repo.SoftDeleted[0]);
    }

    [Fact]
    public async Task DeleteAsyncRefusesClosedYear()
    {
        var (service, repo) = CreateService();

        var closedTeacher = new Teacher
        {
            Id = 1,
            FullName = "أستاذ مغلق",
            SchoolYear = ClosedYear,
        };
        repo.Existing[1] = closedTeacher;

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.DeleteAsync(1));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.SoftDeleted);
    }

    [Fact]
    public void ReadsStillWorkOnClosedYear()
    {
        var (service, repo) = CreateService();

        var closedTeacher = new Teacher
        {
            Id = 1,
            FullName = "أستاذ مغلق",
            SchoolYear = ClosedYear,
            FunctionCode = string.Empty,
        };
        repo.Existing[1] = closedTeacher;

        IReadOnlyList<TeacherListItem> list = service.List(ClosedYear);
        Assert.Single(list);

        TeacherStats stats = service.Stats(ClosedYear);
        Assert.Equal(1, stats.Total);

        IReadOnlyList<TeacherListItem> queue = service.ReviewQueue(ClosedYear);
        Assert.Single(queue);
    }

    [Fact]
    public void OmittingGuardDefaultsToFailClosed()
    {
        var repo = new FakeTeacherRepository();
        var actor = new StubActorProvider(Admin);
        var service = new TeacherService(repo, actor);

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            service.Add(Upsert(ActiveYear)));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Added);
    }

    [Fact]
    public async Task CaptureCorrectionValidatesNullInputsWithoutNullReference()
    {
        var (service, _) = CreateService();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            service.CaptureCorrectionAsync(1, null!, DateTime.UtcNow));

        BusinessRuleException missingName = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.CaptureCorrectionAsync(1, new TeacherUpsert(null!, ClosedYear, null, null, null, null, null), DateTime.UtcNow));
        Assert.Equal("INVALID_RECORD", missingName.Code);

        BusinessRuleException missingYear = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.CaptureCorrectionAsync(1, new TeacherUpsert("أستاذ", null!, null, null, null, null, null), DateTime.UtcNow));
        Assert.Equal("INVALID_SCHOOL_YEAR", missingYear.Code);
    }

    [Fact]
    public async Task CorrectHistoricalTeacherRejectsNullFieldsAndReasonWithoutNullReference()
    {
        var (service, _) = CreateService();
        var clock = new FixedTestClock(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));
        var session = new CorrectionSession(Admin);
        var execution = new CorrectionExecution(session, clock);

        var validRequest = new TeacherCorrectionRequest(
            1,
            new TeacherUpsert("أستاذ", ClosedYear, null, null, null, null, null),
            DateTime.UtcNow,
            ActorCycle,
            string.Empty);

        async Task RunWithConfirmationAsync(TeacherCorrectionRequest request)
        {
            using PendingCorrection pending = execution.Prepare(TeacherCorrection.For(validRequest, ActorCycle));
            using ConfirmedCorrection confirmed = pending.Confirm("سبب صحيح");
            await confirmed.ExecuteAsync(token => service.CorrectHistoricalTeacherAsync(request, token));
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunWithConfirmationAsync(validRequest with { Fields = null! }));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunWithConfirmationAsync(validRequest with { Reason = null! }));

        BusinessRuleException invalidFields = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            RunWithConfirmationAsync(validRequest with { Fields = new TeacherUpsert(null!, ClosedYear, null, null, null, null, null) }));
        Assert.Equal("INVALID_RECORD", invalidFields.Code);
    }

    private sealed class CorrectionSession(ActorContext current) : ICorrectionSession
    {
        public ActorContext Current => current;
        public CorrectionSessionStamp CorrectionStamp { get; } = new(1, 1, ClosedYear);
    }
}
