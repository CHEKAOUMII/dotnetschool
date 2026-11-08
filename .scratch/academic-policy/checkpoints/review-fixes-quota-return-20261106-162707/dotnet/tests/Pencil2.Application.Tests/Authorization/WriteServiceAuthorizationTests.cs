// Task 12: every Application write boundary rejects a viewer before touching its
// port, so an authorization failure surfaces ahead of UnavailablePort/storage errors.
// One test per service keeps the rule visible next to the converted code.
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Teachers;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Authorization;

public sealed class WriteServiceAuthorizationTests
{
    private static readonly ActorContext Viewer =
        new(10, CycleCodes.Collegial, new HashSet<string> { Roles.Viewer });

    private static readonly ActorContext Writer =
        new(11, CycleCodes.Collegial, new HashSet<string> { Roles.Teacher });

    private static readonly ActorContext Principal =
        new(13, CycleCodes.Collegial, new HashSet<string> { Roles.Principal });

    private static readonly ActorContext CyclelessWriter =
        new(12, " ", new HashSet<string> { Roles.Teacher });

    private static void Forbidden(Action act)
    {
        AuthorizationException error = Assert.Throws<AuthorizationException>(act);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
    }

    private static async Task ForbiddenAsync(Func<Task> act)
    {
        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(act);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
    }

    private static TeacherUpsert Upsert() =>
        new("Teacher", "2025/2026", null, null, null, null, null);

    // ---------------------------------------------------------------- teachers

    private sealed class CountingTeacherRepository : ITeacherRepository
    {
        public int Writes { get; private set; }

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) => [];

        public Teacher? Find(int id, CancellationToken ct = default) => new()
        {
            Id = id,
            FullName = "Existing",
            SchoolYear = "2025/2026",
        };

        public int Add(Teacher teacher, CancellationToken ct = default) => ++Writes;

        public void Update(Teacher teacher, CancellationToken ct = default) => Writes++;

        public void SoftDelete(int id, CancellationToken ct = default) => Writes++;

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => ++Writes;
    }

    [Fact]
    public void TeacherWritesAreForbiddenForViewer()
    {
        var repo = new CountingTeacherRepository();
        var service = new TeacherService(repo, new StubActorProvider(Viewer));

        Forbidden(() => service.Add(Upsert()));
        Forbidden(() => service.Update(1, Upsert()));
        Forbidden(() => service.Delete(1));

        Assert.Equal(0, repo.Writes);
    }

    [Fact]
    public void TeacherDeleteStaysAdminOnly()
    {
        var repo = new CountingTeacherRepository();
        var service = new TeacherService(repo, new StubActorProvider(Writer));

        Forbidden(() => service.Delete(1));

        Assert.Equal(0, repo.Writes);
    }

    // ------------------------------------------------------------ affiliations

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class CountingAffiliationRepository : IAffiliationRepository
    {
        public int Writes { get; private set; }

        public Task<TeacherCycleAffiliation?> FindAsync(
            int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TeacherCycleAffiliation?>(null);

        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherCycleAffiliation>>([]);

        public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
            Task.FromResult<Teacher?>(new Teacher
            {
                Id = teacherId,
                SchoolYear = "2025/2026",
            });

        public Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task DeleteManualAsync(
            int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task AuditAsync(
            string kind, int teacherId, string schoolYear, string source,
            IReadOnlyList<string> cycles, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AffiliationWritesAreForbiddenForViewer()
    {
        var repo = new CountingAffiliationRepository();
        var service = new AffiliationService(
            repo, new StubActorProvider(Viewer), new StubUnitOfWork());

        await ForbiddenAsync(() => service.AddManualAsync(
            1, "2025/2026", CycleCodes.Collegial, null));
        await ForbiddenAsync(() => service.RemoveManualAsync(
            1, "2025/2026", CycleCodes.Collegial));
        await ForbiddenAsync(() => service.ApplyMinistryImportAsync(new MinistryAffiliationImport(
            1, "2025/2026", [CycleCodes.Collegial], "import")));

        Assert.Equal(0, repo.Writes);
    }

    // ----------------------------------------------------------- staff records

    private sealed class CountingStaffRepository : IStaffRecordsRepository
    {
        public int Writes { get; private set; }

        public IReadOnlyList<TeacherAbsence> ListAbsences(
            int teacherId, string schoolYear, CancellationToken ct = default) => [];

        public void AddAbsence(TeacherAbsence absence, CancellationToken ct = default) => Writes++;

        public void DeleteAbsence(int id, CancellationToken ct = default) => Writes++;
    }

    [Fact]
    public async Task StaffRecordWritesAreForbiddenForViewer()
    {
        var repo = new CountingStaffRepository();
        var service = new StaffRecordsService(repo, new StubActorProvider(Viewer));

        Forbidden(() => service.AddAbsence(new TeacherAbsence
        {
            TeacherId = 1,
            SchoolYear = "2025/2026",
            Hours = 1,
        }));
        await ForbiddenAsync(() => service.DeleteAbsenceAsync(1));

        Assert.Equal(0, repo.Writes);
    }

    // ----------------------------------------------------------- small domains

    private sealed class CountingSmallDomainRepository : ISmallDomainRepository
    {
        public int Writes { get; private set; }

        public IReadOnlyList<SchoolEvent> ListEvents(
            string schoolYear, CancellationToken ct = default) => [];

        public void UpsertEvent(SchoolEvent schoolEvent, CancellationToken ct = default) => Writes++;

        public void DeleteEvent(int id, CancellationToken ct = default) => Writes++;

        public IReadOnlyList<Notification> ListNotifications(
            bool unreadOnly, CancellationToken ct = default) => [];

        public void AddNotification(Notification notification, CancellationToken ct = default) =>
            Writes++;

        public void MarkRead(int id, CancellationToken ct = default) => Writes++;
    }

    [Fact]
    public void SmallDomainWritesAreForbiddenForViewer()
    {
        var repo = new CountingSmallDomainRepository();
        var service = new SmallDomainService(repo, new StubActorProvider(Viewer));

        Forbidden(() => service.Notify("title", null, null, null));
        Forbidden(() => service.MarkRead(1));

        Assert.Equal(0, repo.Writes);
    }

    // ---------------------------------------------------------------- profile

    private sealed class CountingProfileRepository : IProfileRepository
    {
        public int Writes { get; private set; }

        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(
            string studentCode, string schoolYear, string cycleCode,
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ProfileTabRow>>([]);

        public Task<SaveTabOutcome> SaveTabAsync(
            string studentCode, string schoolYear, string cycleCode, string tabKey,
            string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt = null, CancellationToken ct = default)
        {
            Writes++;
            return Task.FromResult(new SaveTabOutcome(SaveTabStatus.Saved, DateTime.UtcNow));
        }

        public Task SaveRiskSnapshotAsync(
            string studentCode, string schoolYear, string cycleCode, long? riskScore, string? riskLevel,
            string? updatedBy, CancellationToken ct = default) { Writes++; return Task.CompletedTask; }
    }

    [Fact]
    public async Task ProfileWritesAreForbiddenForViewer()
    {
        var repo = new CountingProfileRepository();
        var service = new ProfileTabService(repo, new StubActorProvider(Viewer));

        await Assert.ThrowsAsync<AuthorizationException>(() => service.SaveTabAsync(new SaveTabRequest(
            "S1", "2025/2026", "general", "{}", null)));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.SaveRiskSnapshotAsync(new SaveRiskSnapshotRequest(
            "S1", "2025/2026", 5, "low", null)));

        Assert.Equal(0, repo.Writes);
    }

    [Fact]
    public async Task ProfileTabReadRejectsAnotherCycle()
    {
        var repo = new CountingProfileRepository();
        var service = new ProfileTabService(repo, new StubActorProvider(Writer));

        await Assert.ThrowsAsync<AuthorizationException>(() => service.GetAllTabsAsync("S1", "2025/2026", CycleCodes.Primary));
    }

    [Fact]
    public async Task ProfileTabSaveRequiresAnActiveCycle()
    {
        var repo = new CountingProfileRepository();
        var service = new ProfileTabService(repo, new StubActorProvider(CyclelessWriter));

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.SaveTabAsync(new SaveTabRequest("S1", "2025/2026", "general", "{}", null)));

        Assert.Equal(AuthorizationErrorCodes.CycleRequired, error.Code);
        Assert.Equal(0, repo.Writes);
    }

    // --------------------------------------------------------------- settings

    private sealed class CountingSettingsStore : ISettingsStore
    {
        public int Writes { get; private set; }

        public Task<string?> GetAsync(string key, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task SettingsWritesFollowTheSchoolSettingsCapability()
    {
        var store = new CountingSettingsStore();
        var viewer = new SettingsMinService(store, new StubActorProvider(Viewer));
        var teacher = new SettingsMinService(store, new StubActorProvider(Writer));
        var principal = new SettingsMinService(store, new StubActorProvider(Principal));

        await ForbiddenAsync(() => viewer.SetAsync(AllowedSettingsKeys.SchoolYear, "2025/2026"));
        await ForbiddenAsync(() => viewer.SetSchoolYearAsync("2026/2027"));
        await ForbiddenAsync(() => teacher.SetAsync(AllowedSettingsKeys.SchoolYear, "2025/2026"));
        await ForbiddenAsync(() => teacher.SetSchoolYearAsync("2026/2027"));

        Assert.Equal(0, store.Writes);

        await principal.SetAsync(AllowedSettingsKeys.SchoolYear, "2025/2026");
        await principal.SetSchoolYearAsync("2026/2027");
        Assert.Equal(2, store.Writes);
    }

    // ------------------------------------------------------------- user admin

    private sealed class CountingUserAdminStore : IUserAdminStore
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<UserAdminDto>>([]);
        }

        public Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<UserAdminDto?>(new UserAdminDto(
                id, "Target", "target@example.test", WellKnownRoles.Teacher,
                false, false, [CycleCodes.Collegial], null));
        }

        public Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(2L);
        }

        public Task SetRoleAsync(long id, string role, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }

        public Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }

        public Task SetCycleAccessAsync(
            long id, IReadOnlyList<string> cycleCodes, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }

        public Task ResetPasswordAsync(
            long id, string newPassword, bool mustChange, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task UserAdminWritesAreForbiddenForViewer()
    {
        var store = new CountingUserAdminStore();
        var service = new UserAdminService(store, new StubActorProvider(Viewer));

        await ForbiddenAsync(() => service.ListAsync());
        await ForbiddenAsync(() => service.CreateAsync(new CreateUserRequest(
            "new", "new@example.test", WellKnownRoles.Teacher, "ValidPass123!",
            [CycleCodes.Collegial])));
        await ForbiddenAsync(() => service.SetRoleAsync(1, WellKnownRoles.Teacher));
        await ForbiddenAsync(() => service.SetDisabledAsync(2, true));
        await ForbiddenAsync(() => service.SetCycleAccessAsync(1, [CycleCodes.Collegial]));
        await ForbiddenAsync(() => service.ResetPasswordAsync(1, "ValidPass123!"));

        Assert.Equal(0, store.Calls);
    }

    // ----------------------------------------------------------------- grades

    private sealed class CountingGradeStore : IGradeStore
    {
        public int Writes { get; private set; }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new GradePage());

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(
            int id, string? actor, string? reason, CancellationToken ct = default)
        {
            Writes++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task GradeWritesAreForbiddenForViewer()
    {
        var store = new CountingGradeStore();
        var service = new GradeService(store, new StubActorProvider(Viewer));
        var record = new GradeRecord
        {
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
            StudentCode = "S1",
            Subject = "MATH",
            Grade = 15,
        };

        await ForbiddenAsync(() => service.SaveAsync(record));
        await ForbiddenAsync(() => service.SaveManyAsync([record]));
        await ForbiddenAsync(() => service.DeleteAsync(1, "reason"));

        Assert.Equal(0, store.Writes);
    }

    // -------------------------------------------------------------- orientation

    private sealed class CountingOrientationRepository : IOrientationRepository
    {
        public int Writes { get; private set; }

        public IReadOnlyList<OrientationRecord> List(
            string schoolYear, CancellationToken ct = default) => [];

        public OrientationImportResult BulkUpsert(
            string schoolYear, IReadOnlyList<OrientationRecord> records,
            CancellationToken ct = default)
        {
            Writes++;
            return new OrientationImportResult(true, null, 0, 0, 0, 0, []);
        }

        public int ClearYear(string schoolYear, CancellationToken ct = default)
        {
            Writes++;
            return 0;
        }

        public bool Delete(string studentCode, string schoolYear, CancellationToken ct = default)
        {
            Writes++;
            return true;
        }
    }

    [Fact]
    public void OrientationWritesAreForbiddenForViewer()
    {
        var repo = new CountingOrientationRepository();
        var service = new OrientationService(repo, new StubActorProvider(Viewer));

        Forbidden(() => service.BulkUpsert("2025/2026", []));
        Forbidden(() => service.ClearYear("2025/2026"));
        Forbidden(() => service.Delete("S1", "2025/2026"));

        Assert.Equal(0, repo.Writes);
    }

    // --------------------------------------------------------- stage transition

    private sealed class CountingStageTransitionRepository : IStageTransitionRepository
    {
        public int Calls { get; private set; }

        public StageTransitionResult Apply(
            StageTransitionRequest request, CancellationToken ct = default)
        {
            Calls++;
            return new StageTransitionResult(true, null, null);
        }
    }

    [Fact]
    public void StageTransitionIsForbiddenForViewer()
    {
        var repo = new CountingStageTransitionRepository();
        var service = new StageTransitionService(repo, new StubActorProvider(Viewer));

        Forbidden(() => service.Apply(new StageTransitionRequest(
            TransitionTypes.InterYear,
            "S1",
            "2025/2026",
            "2026/2027",
            CycleCodes.Collegial,
            CycleCodes.Qualifiant,
            "key-1",
            null,
            null)));

        Assert.Equal(0, repo.Calls);
    }
}
