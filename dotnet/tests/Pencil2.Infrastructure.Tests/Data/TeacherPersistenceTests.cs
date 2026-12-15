using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>
/// Phase 1a: teachers and their cycle affiliations are real EF-backed rows. The
/// tests run on a migrated SQLCipher database so the partial PPR index, the
/// teacher FKs and the audit interceptor are all in play.
/// </summary>
public sealed class TeacherPersistenceTests
{
    private const string Year = "2025/2026";
    private const string NextYear = "2026/2027";
    private const long ActorId = 7;

    [Fact]
    public async Task CertificateNumberBelongsToOneEmployeeAndSurvivesDeletion()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var certificates = new EfWorkCertificateRepository(db.Scope);
        await using (Pencil2DbContext context = db.Factory.CreateDbContext())
        {
            context.Teachers.AddRange(
                new Teacher { Id = 1, SchoolYear = Year, FullName = "Test teacher A" },
                new Teacher { Id = 2, SchoolYear = NextYear, FullName = "Test teacher B" });
            await context.SaveChangesAsync();
        }

        WorkCertificate Entry(string year, int teacherId, WorkCertificateLanguage language) => new()
        {
            SchoolYear = year,
            Number = 1,
            IssueDate = new DateOnly(2025, 11, 4),
            TeacherId = teacherId,
            Language = language,
            EmployeeName = "موظف تجريبي",
            Gender = language == WorkCertificateLanguage.Arabic ? "1" : null,
        };

        WorkCertificate saved = await db.Unit.ExecuteAsync(ct =>
            certificates.IssueAsync(Entry(Year, 1, WorkCertificateLanguage.Arabic), ct));
        Assert.Equal("1", saved.Gender);
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.Unit.ExecuteAsync(ct =>
            certificates.IssueAsync(Entry(Year, 1, WorkCertificateLanguage.Arabic), ct)));
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.Unit.ExecuteAsync(ct =>
            certificates.IssueAsync(Entry(Year, 2, WorkCertificateLanguage.French), ct)));

        WorkCertificate translation = await db.Unit.ExecuteAsync(ct =>
            certificates.IssueAsync(Entry(Year, 1, WorkCertificateLanguage.French), ct));
        WorkCertificate followingYear = await db.Unit.ExecuteAsync(ct =>
            certificates.IssueAsync(Entry(NextYear, 2, WorkCertificateLanguage.Arabic), ct));
        await certificates.RemoveAsync(Year, [saved.Id, followingYear.Id], CancellationToken.None);
        Assert.Equal(translation.Id, Assert.Single(await certificates.ListAsync(Year, CancellationToken.None)).Id);
        Assert.Equal(followingYear.Id, Assert.Single(await certificates.ListAsync(NextYear, CancellationToken.None)).Id);

        await certificates.RemoveAsync(Year, [translation.Id], CancellationToken.None);
        Assert.Empty(await certificates.ListAsync(Year, CancellationToken.None));
        Assert.Equal(2, await certificates.NextNumberAsync(Year, CancellationToken.None));
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.Unit.ExecuteAsync(ct =>
            certificates.IssueAsync(Entry(Year, 1, WorkCertificateLanguage.Arabic), ct)));
    }

    [Fact]
    public async Task TeacherRoundTripSoftDeletesAndWritesAuditRows()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var teachers = new EfTeacherRepository(db.Factory, db.Scope);

        int id = teachers.Add(new Teacher
        {
            SchoolYear = Year,
            FullName = "أحمد العلوي",
            Ppr = "A-1",
            Subject = "الرياضيات",
            FunctionCode = "E001",
        });

        Assert.True(id > 0);
        Teacher loaded = Assert.Single(teachers.List(Year));
        Assert.Equal("أحمد العلوي", loaded.FullName);
        Assert.Equal("E001", loaded.FunctionCode);
        Assert.NotEqual(default, loaded.CreatedAt);
        Assert.NotEqual(default, loaded.UpdatedAt);

        loaded.Phone = "0612345678";
        teachers.Update(loaded);
        Assert.Equal("0612345678", teachers.Find(id)!.Phone);

        teachers.SoftDelete(id);
        Assert.Empty(teachers.List(Year));
        Assert.Null(teachers.Find(id));

        await using Pencil2DbContext verify = db.Factory.CreateDbContext();
        Teacher deleted = await verify.Teachers.IgnoreQueryFilters().SingleAsync(t => t.Id == id);
        Assert.NotNull(deleted.DeletedAt);

        List<AuditLogEntry> audits = await verify.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(Teacher)
                && a.EntityId == id.ToString(CultureInfo.InvariantCulture))
            .OrderBy(a => a.Id)
            .ToListAsync();
        Assert.Contains(audits, a => a.Action == AuditAction.Created);
        Assert.Contains(audits, a => a.Action == AuditAction.Updated);
        Assert.Contains(audits, a => a.Action == AuditAction.Deleted);
        Assert.All(audits, a => Assert.Equal(ActorId, a.ActorUserId));
    }

    [Fact]
    public async Task PprUniqueIndexOnlyCoversLiveNonBlankRows()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var teachers = new EfTeacherRepository(db.Factory, db.Scope);

        int first = teachers.Add(NewTeacher("A-1"));
        Assert.True(first > 0);
        BusinessRuleException duplicateError = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Task.Run(() => teachers.Add(NewTeacher("A-1"))));
        Assert.Equal("DUPLICATE_PPR", duplicateError.Code);
        Assert.IsType<DbUpdateException>(duplicateError.InnerException);

        // Blank/null PPR rows are importable and never block one another.
        Assert.True(teachers.Add(NewTeacher(null)) > 0);
        Assert.True(teachers.Add(NewTeacher(null)) > 0);
        Assert.True(teachers.Add(NewTeacher(string.Empty)) > 0);
        Assert.True(teachers.Add(NewTeacher(string.Empty)) > 0);

        // Same PPR in another school year is a different identity.
        Assert.True(teachers.Add(new Teacher
        {
            SchoolYear = NextYear,
            FullName = "أستاذ آخر",
            Ppr = "A-1",
        }) > 0);

        teachers.SoftDelete(first);

        // The partial index excludes deleted rows, so the PPR is free again.
        Assert.True(teachers.Add(NewTeacher("A-1")) > 0);

        await using Pencil2DbContext verify = db.Factory.CreateDbContext();
        Assert.Equal(2, await verify.Teachers.IgnoreQueryFilters()
            .CountAsync(t => t.Ppr == "A-1" && t.SchoolYear == Year));
    }

    [Fact]
    public async Task ManualAffiliationWritesAndRemovalAreAudited()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var teachers = new EfTeacherRepository(db.Factory, db.Scope);
        var affiliations = new EfAffiliationRepository(db.Factory, db.Scope);
        AffiliationService service = CreateService(db, affiliations);

        int teacherId = teachers.Add(NewTeacher("A-1"));

        Assert.Null(await service.AddManualAsync(teacherId, Year, "C", "تكليف"));
        TeacherCycleAffiliation row = Assert.Single(
            await affiliations.ListForTeacherAsync(teacherId, Year));
        Assert.Equal(AffiliationSource.Manual, row.Source);
        Assert.Equal("تكليف", row.Note);
        Assert.True(row.IsActive);

        AuditLogEntry added = await LastAffiliationAuditAsync(db, teacherId);
        Assert.Equal("manual_upsert", added.Reason);
        Assert.Equal(AuditAction.Updated, added.Action);
        Assert.Equal("TeacherCycleAffiliation", added.EntityType);

        Assert.Null(await service.RemoveManualAsync(teacherId, Year, "C"));
        Assert.Empty(await affiliations.ListForTeacherAsync(teacherId, Year));

        AuditLogEntry removed = await LastAffiliationAuditAsync(db, teacherId);
        Assert.Equal("manual_delete", removed.Reason);
        Assert.Equal(AuditAction.Updated, removed.Action);
    }

    [Fact]
    public async Task MinistryImportOwnsItsRowsAndManualRowsWin()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var teachers = new EfTeacherRepository(db.Factory, db.Scope);
        var affiliations = new EfAffiliationRepository(db.Factory, db.Scope);
        AffiliationService service = CreateService(db, affiliations);

        int manualTeacher = teachers.Add(NewTeacher("A-1"));
        int ministryTeacher = teachers.Add(NewTeacher("A-2"));

        Assert.Null(await service.AddManualAsync(manualTeacher, Year, "C", "يدوي"));
        Assert.Null(await service.ApplyMinistryImportAsync(
            new MinistryAffiliationImport(manualTeacher, Year, ["C"], "xml")));

        TeacherCycleAffiliation manual = Assert.Single(
            await affiliations.ListForTeacherAsync(manualTeacher, Year));
        Assert.Equal(AffiliationSource.Manual, manual.Source);
        Assert.Equal("يدوي", manual.Note);
        Assert.True(manual.IsActive);

        Assert.Null(await service.ApplyMinistryImportAsync(
            new MinistryAffiliationImport(ministryTeacher, Year, ["C"], "xml")));
        TeacherCycleAffiliation ministry = Assert.Single(
            await affiliations.ListForTeacherAsync(ministryTeacher, Year));
        Assert.Equal(AffiliationSource.Ministry, ministry.Source);
        Assert.True(ministry.IsActive);

        AffiliationFailure? refused = await service.RemoveManualAsync(
            ministryTeacher, Year, "C");
        Assert.NotNull(refused);
        Assert.Equal(AffiliationErrors.AffiliationNotManual, refused.Code);

        // A vanished ministry cycle is disabled, never deleted.
        Assert.Null(await service.ApplyMinistryImportAsync(
            new MinistryAffiliationImport(ministryTeacher, Year, [], "xml-2")));
        ministry = Assert.Single(await affiliations.ListForTeacherAsync(ministryTeacher, Year));
        Assert.False(ministry.IsActive);

        AuditLogEntry audit = await LastAffiliationAuditAsync(db, ministryTeacher);
        Assert.Equal("ministry_import", audit.Reason);
    }

    [Fact]
    public async Task CycleRulesSeeSoftDeletedMastersButRequireInstitutionCycles()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var teachers = new EfTeacherRepository(db.Factory, db.Scope);
        var affiliations = new EfAffiliationRepository(db.Factory, db.Scope);
        AffiliationService InCycle(string cycle) => CreateService(db, affiliations,
            new StubActorProvider(new ActorContext(ActorId, cycle, new HashSet<string> { Roles.Directeur })));

        int teacherId = teachers.Add(NewTeacher("A-1"));

        Assert.True(await affiliations.IsKnownCycleAsync("D"));
        Assert.False(await affiliations.IsInstitutionCycleAsync("D"));

        AffiliationFailure? deletedCycle = await InCycle("D").AddManualAsync(
            teacherId, Year, "D", null);
        Assert.NotNull(deletedCycle);
        Assert.Equal(AffiliationErrors.CycleNotInInstitution, deletedCycle.Code);

        AffiliationFailure? unknown = await InCycle("ZZZ").AddManualAsync(
            teacherId, Year, "ZZZ", null);
        Assert.NotNull(unknown);
        Assert.Equal(AffiliationErrors.UnknownCycle, unknown.Code);
    }

    [Fact]
    public async Task RestrictedActorCannotModifyOrDeactivateAnotherCycle()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        await using (Pencil2DbContext setup = db.Factory.CreateDbContext())
        {
            setup.Cycles.Add(new Cycle { Code = "E", LabelAr = "E", IsActive = true });
            await setup.SaveChangesAsync();
        }

        var teachers = new EfTeacherRepository(db.Factory, db.Scope);
        var affiliations = new EfAffiliationRepository(db.Factory, db.Scope);
        int teacherId = teachers.Add(NewTeacher("A-1"));
        AffiliationService admin = CreateService(db, affiliations);
        await Assert.ThrowsAsync<AuthorizationException>(() =>
            admin.ApplyMinistryImportAsync(new MinistryAffiliationImport(teacherId, Year, ["C", "E"], "xml")));
        // Historical assignments can span cycles. Seed them independently of the guarded import.
        foreach (string cycle in new[] { "C", "E" })
        {
            await affiliations.UpsertAsync(new TeacherCycleAffiliation
            {
                TeacherId = teacherId, SchoolYear = Year, CycleCode = cycle, Source = AffiliationSource.Ministry,
            });
        }

        var actor = new StubActorProvider(new ActorContext(ActorId, "C", new HashSet<string> { Roles.Censeur }));
        AffiliationService restricted = CreateService(db, affiliations, actor);
        await Assert.ThrowsAsync<AuthorizationException>(() => restricted.AddManualAsync(teacherId, Year, "E", "note"));
        await Assert.ThrowsAsync<AuthorizationException>(() =>
            restricted.ApplyMinistryImportAsync(new MinistryAffiliationImport(teacherId, Year, ["C"], "xml-2")));
        IReadOnlyList<TeacherCycleAffiliation> rows = await affiliations.ListForTeacherAsync(teacherId, Year);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.True(row.IsActive));
        await Assert.ThrowsAsync<AuthorizationException>(() =>
            restricted.ApplyMinistryImportAsync(new MinistryAffiliationImport(teacherId, Year, ["C", "E"], "xml-3")));
        int anotherTeacher = teachers.Add(NewTeacher("A-2"));
        Assert.Null(await restricted.AddManualAsync(anotherTeacher, Year, "C", "note"));
    }

    private static Teacher NewTeacher(string? ppr) => new()
    {
        SchoolYear = Year,
        FullName = "أستاذ " + (ppr ?? "(بلا رقم)"),
        Ppr = ppr,
    };

    private static AffiliationService CreateService(
        TestDatabase db, IAffiliationRepository repo, IActorProvider? actor = null)
    {
        actor ??= new StubActorProvider(new ActorContext(
            ActorId, "C", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }));
        return new(repo, actor, db.Unit, new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, new FixedClock()));
    }

    private static async Task<AuditLogEntry> LastAffiliationAuditAsync(
        TestDatabase db, int teacherId)
    {
        await using Pencil2DbContext verify = db.Factory.CreateDbContext();
        return await verify.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "TeacherCycleAffiliation"
                && a.EntityId == teacherId.ToString(CultureInfo.InvariantCulture))
            .OrderByDescending(a => a.Id)
            .FirstAsync();
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class FixedUser : ICurrentUser
    {
        public long? UserId => ActorId;

        public string? UserName => "teacher-tests";
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(
            Pencil2DbContextFactory factory, AmbientDbScope scope, EfUnitOfWork unit, string dbPath)
        {
            Factory = factory;
            Scope = scope;
            Unit = unit;
            DbPath = dbPath;
        }

        public Pencil2DbContextFactory Factory { get; }

        public AmbientDbScope Scope { get; }

        public EfUnitOfWork Unit { get; }

        public string DbPath { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-teacher-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(
                dbPath, () => (byte[])key.Clone(), true, TimeProvider.System, new FixedUser());

            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Cycle { Code = "C", LabelAr = "C", IsActive = true },
                    new Cycle { Code = "D", LabelAr = "D", IsActive = true });
                await context.SaveChangesAsync();

                // Soft-deleted master: known for history, not available to new rows.
                Cycle deleted = context.Cycles.Single(c => c.Code == "D");
                context.Cycles.Remove(deleted);
                await context.SaveChangesAsync();
            }

            var scope = new AmbientDbScope(factory);
            return new TestDatabase(factory, scope, new EfUnitOfWork(scope), dbPath);
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(DbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = DbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
