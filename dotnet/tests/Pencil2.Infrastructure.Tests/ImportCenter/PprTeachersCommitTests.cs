using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Ppr;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class PprTeachersCommitTests
{
    private const string SchoolYear = "2025/2026";
    private const long ActorId = 41;

    private sealed class TestClock : TimeProvider
    {
        public static readonly TestClock Instance = new();
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 15, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static AffiliationService CreateAffiliations(
        StubActorProvider actor, TestDatabase db) =>
        new(
            new EfAffiliationRepository(db.Factory, db.Scope),
            actor,
            db.Unit,
            guard: new AcademicWriteGuard(
                actor, PermissiveSchoolYearCalendarSnapshot.Instance, TestClock.Instance),
            clock: TestClock.Instance);

    [Fact]
    public async Task UpsertAliasRejectsInvalidInput()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var store = new EfTeacherImportStore(db.Factory, db.Scope);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.UpsertAliasAsync(0, SchoolYear, "Teacher Name", "agent_xml"));
        await Assert.ThrowsAsync<ArgumentException>(
            () => store.UpsertAliasAsync(1, " ", "Teacher Name", "agent_xml"));
        await Assert.ThrowsAsync<ArgumentException>(
            () => store.UpsertAliasAsync(1, SchoolYear, "!!!", "agent_xml"));
        await Assert.ThrowsAsync<ArgumentException>(
            () => store.UpsertAliasAsync(1, SchoolYear, "Teacher Name", " "));
    }

    [Fact]
    public async Task CommitMergesByPprSeedsAliasesAndReplacesOnlyMinistryAffiliations()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor(Roles.Admin);
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var affiliations = CreateAffiliations(actor, db);
        var committer = new PprTeachersCommitter(
            store, affiliations, affiliationRepository, db.Unit, actor);

        int existingId = await store.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "Old Name",
            Ppr = "00000123",
            Subject = "Manual Subject",
            SpecialtySubject = "Old specialty",
            Phone = "0612345678",
            Source = "manual",
            Active = false,
        });
        Assert.Null(await affiliations.AddManualAsync(existingId, SchoolYear, "C", "manual assignment"));

        int otherTeacherId = await store.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "Protected Name",
            Source = "manual",
        });

        ImportRow existingRow = Row(1,
            ("ppr", "00000123"),
            ("full_name", "New Name"),
            ("full_name_fr", "Protected Name"),
            ("subject", "Imported Subject"),
            ("specialty_subject", "Ministry Specialty"),
            ("phone", " "),
            ("function_code", "E001"),
            ("function_title", "مدرس"),
            ("is_surplus", "true"),
            ("cycle_codes", "C,D,NOT_CONFIGURED"),
            ("affiliation_reason", "ministry_assignment"));
        ImportRow newRow = Row(2,
            ("ppr", "00000124"),
            ("full_name", "Third Teacher"),
            ("specialty_subject", "Mathematics"),
            ("cycle_codes", "D"),
            ("affiliation_reason", "ministry_primary"));
        ImportRow[] rows = [existingRow, newRow];
        ImportContext context = Context();

        ImportCommitResult committed = await committer.CommitAsync(rows, Review(rows), context);
        Assert.Equal(2, committed.CommittedRows);
        Assert.Equal(0, committed.SkippedRows);

        IReadOnlyList<Teacher> teachers = await store.ListByYearAsync(SchoolYear);
        Teacher imported = Assert.Single(teachers, teacher => teacher.Id == existingId);
        Teacher inserted = Assert.Single(teachers, teacher => teacher.Ppr == "00000124");
        Assert.Equal("New Name", imported.FullName);
        Assert.Equal("Manual Subject", imported.Subject);
        Assert.Equal("Ministry Specialty", imported.SpecialtySubject);
        Assert.Equal("0612345678", imported.Phone);
        Assert.Equal("agent_xml", imported.Source);
        Assert.True(imported.Active);
        Assert.True(imported.IsSurplus);
        Assert.Equal("Mathematics", inserted.Subject);
        Assert.Equal("agent_xml", inserted.Source);

        IReadOnlyList<TeacherAlias> savedAliases = await store.ListAliasesAsync(SchoolYear);
        Assert.Contains(savedAliases, alias =>
            alias.TeacherId == existingId
            && alias.AliasName == "Old Name"
            && alias.Source == "agent_xml:rename");
        Assert.Contains(savedAliases, alias =>
            alias.TeacherId == existingId
            && alias.AliasNormalized == TeacherNameKey.NormalizeIdentityKey("New Name")
            && alias.Source == "agent_xml");
        Assert.DoesNotContain(savedAliases, alias =>
            alias.TeacherId == existingId
            && alias.AliasNormalized == TeacherNameKey.NormalizeIdentityKey("Protected Name"));
        Assert.Contains(teachers, teacher => teacher.Id == otherTeacherId);

        IReadOnlyList<TeacherCycleAffiliation> storedAffiliations =
            await affiliationRepository.ListForTeacherAsync(existingId, SchoolYear);
        TeacherCycleAffiliation manual = Assert.Single(
            storedAffiliations, row => row.CycleCode == "C");
        Assert.Equal(AffiliationSource.Manual, manual.Source);
        Assert.Equal("manual assignment", manual.Note);
        TeacherCycleAffiliation ministry = Assert.Single(
            storedAffiliations, row => row.CycleCode == "D");
        Assert.Equal(AffiliationSource.Ministry, ministry.Source);
        Assert.True(ministry.IsActive);
        Assert.DoesNotContain(storedAffiliations, row => row.CycleCode == "NOT_CONFIGURED");

        ImportCommitResult repeated = await committer.CommitAsync(rows, Review(rows), context);
        Assert.Equal(0, repeated.CommittedRows);

        ImportRow withoutFormerCycle = Row(1,
            ("ppr", "00000123"),
            ("full_name", "New Name"),
            ("full_name_fr", "Protected Name"),
            ("subject", "Imported Subject"),
            ("specialty_subject", "Ministry Specialty"),
            ("phone", " "),
            ("function_code", "E001"),
            ("function_title", "مدرس"),
            ("is_surplus", "true"),
            ("cycle_codes", "C"),
            ("affiliation_reason", "ministry_assignment"));
        await committer.CommitAsync([withoutFormerCycle], Review([withoutFormerCycle]), context);

        storedAffiliations = await affiliationRepository.ListForTeacherAsync(existingId, SchoolYear);
        Assert.False(Assert.Single(storedAffiliations, row => row.CycleCode == "D").IsActive);
        manual = Assert.Single(storedAffiliations, row => row.CycleCode == "C");
        Assert.Equal(AffiliationSource.Manual, manual.Source);
        Assert.Equal("manual assignment", manual.Note);
    }

    [Fact]
    public async Task OutOfRangeBirthDateDoesNotOverwriteStoredBirthDate()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor();
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var affiliations = CreateAffiliations(actor, db);
        var committer = new PprTeachersCommitter(
            store, affiliations, affiliationRepository, db.Unit, actor);

        int existingId = await store.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "اسم تجريبي 4 أستاذ",
            Ppr = "100004",
            BirthDate = "1975-01-01",
            Source = "manual",
            Active = true,
        });

        ImportReadResult readResult = await new PprXmlReader().ReadWithMetadataAsync(
            FixturePath("ppr-mini.xml"));
        ImportRow persona4Row = readResult.Rows.Single(r => r.Values["ppr"] == "100004");

        Assert.Null(persona4Row.Values["birth_date"]);
        Assert.Equal("true", persona4Row.Values["birth_date_out_of_range"]);
        Assert.Equal("1850-08-18", persona4Row.Values["birth_date_raw"]);

        ImportCommitResult result = await committer.CommitAsync(
            [persona4Row], Review([persona4Row]), Context());

        Assert.Equal(1, result.CommittedRows);
        IReadOnlyList<Teacher> teachers = await store.ListByYearAsync(SchoolYear);
        Teacher stored = Assert.Single(teachers, t => t.Id == existingId);
        Assert.Equal("1975-01-01", stored.BirthDate);
    }

    [Fact]
    public async Task CommitDerivesScopeTypeEvenWhenTheRowHasNoFunctionCode()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor();
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var committer = new PprTeachersCommitter(
            store,
            CreateAffiliations(actor, db),
            affiliationRepository,
            db.Unit,
            actor);

        int teacherId = await store.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "Stale Scope",
            Ppr = "00000126",
            ScopeType = "institution_wide",
            Source = "manual",
        });
        ImportRow row = Row(1, ("ppr", "00000126"), ("full_name", "Stale Scope"));

        await committer.CommitAsync([row], Review([row]), Context());

        Teacher stored = Assert.Single(
            await store.ListByYearAsync(SchoolYear), teacher => teacher.Id == teacherId);
        Assert.Equal("teaching_assignment", stored.ScopeType);
    }

    [Fact]
    public async Task EmptyCycleListDoesNotDeactivateMinistryAffiliations()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor(Roles.Admin);
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var affiliations = CreateAffiliations(actor, db);
        var committer = new PprTeachersCommitter(
            store, affiliations, affiliationRepository, db.Unit, actor);

        int teacherId = await store.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "Affiliated Teacher",
            Ppr = "00000127",
            Source = "agent_xml",
        });
        Assert.Null(await affiliations.ApplyMinistryImportAsync(
            new MinistryAffiliationImport(teacherId, SchoolYear, ["C", "D"], "ministry_primary")));

        ImportRow row = Row(1, ("ppr", "00000127"), ("full_name", "Affiliated Teacher"));
        await committer.CommitAsync([row], Review([row]), Context());

        IReadOnlyList<TeacherCycleAffiliation> stored =
            await affiliationRepository.ListForTeacherAsync(teacherId, SchoolYear);
        Assert.All(stored, affiliation => Assert.True(affiliation.IsActive));
        Assert.Equal(2, stored.Count);
    }

    [Fact]
    public async Task SoftDeletedTeacherWithTheSamePprDoesNotBlockTheImport()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor();
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var committer = new PprTeachersCommitter(
            store,
            CreateAffiliations(actor, db),
            affiliationRepository,
            db.Unit,
            actor);

        int deletedId = await store.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "Deleted Teacher",
            Ppr = "00000129",
            DeletedAt = DateTime.UtcNow,
            Source = "manual",
        });
        ImportRow row = Row(1, ("ppr", "00000129"), ("full_name", "Restored Teacher"));

        ImportCommitResult result = await committer.CommitAsync([row], Review([row]), Context());

        Assert.Equal(1, result.CommittedRows);
        Teacher inserted = Assert.Single(
            await store.ListByYearAsync(SchoolYear), teacher => teacher.Ppr == "00000129");
        Assert.NotEqual(deletedId, inserted.Id);
        Assert.Equal("Restored Teacher", inserted.FullName);

        await using Pencil2DbContext context = db.Factory.CreateDbContext();
        Assert.Equal(
            2,
            await context.Teachers
                .IgnoreQueryFilters()
                .CountAsync(teacher => teacher.Ppr == "00000129"));
    }

    [Fact]
    public async Task CommitRequiresTheTeacherWriteCapability()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var readOnlyActor = new StubActorProvider(new ActorContext(
            7,
            "C",
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Viewer }));
        var committer = new PprTeachersCommitter(
            store,
            CreateAffiliations(readOnlyActor, db),
            affiliationRepository,
            db.Unit,
            readOnlyActor);

        ImportRow[] rows = [Row(1, ("ppr", "00000128"), ("full_name", "Forbidden"))];

        await Assert.ThrowsAsync<AuthorizationException>(
            () => committer.CommitAsync(rows, Review(rows), Context()));
        Assert.Empty(await store.ListByYearAsync(SchoolYear));
    }

    [Fact]
    public async Task PipelineAuditFailureRollsBackPprTeacherAndAliasWrites()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor();
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var committer = new PprTeachersCommitter(
            store,
            CreateAffiliations(actor, db),
            affiliationRepository,
            db.Unit,
            actor);
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            [new PassingPprValidator()],
            [committer],
            actor,
            auditSink: new ThrowingAuditSink(),
            unitOfWork: db.Unit,
            clock: TestClock.Instance);
        ImportRow row = Row(1,
            ("ppr", "00000125"),
            ("full_name", "Rollback Teacher"),
            ("cycle_codes", "C"));
        ImportReviewReport review = Review([row]);
        ImportContext context = Context();
        ImportStageToken stage = pipeline.RegisterStageForTesting(
            ImportKind.PprTeachers, review.FileName, [row], review, context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CommitAsync(stage));

        Assert.DoesNotContain(
            await store.ListByYearAsync(SchoolYear),
            teacher => teacher.Ppr == "00000125");
        Assert.Empty(await store.ListAliasesAsync(SchoolYear));
        Assert.Empty(await affiliationRepository.ListForTeacherAsync(1, SchoolYear));
    }

    private static StubActorProvider ImportActor(string role = Roles.Supervisor) =>
        new(new ActorContext(
            ActorId,
            "C",
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { role }));

    private static ImportContext Context() =>
        new(SchoolYear, "school", "C", ActorId);

    private static string FixturePath(string fileName)
    {
        string copiedPath = Path.Combine(
            AppContext.BaseDirectory,
            "ImportCenter",
            "Fixtures",
            fileName);
        if (File.Exists(copiedPath))
        {
            return copiedPath;
        }

        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(
                dir.FullName, "dotnet", "tests", "Pencil2.Infrastructure.Tests", "ImportCenter", "Fixtures", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"Fixture '{fileName}' not found.");
    }

    private static ImportReviewReport Review(ImportRow[] rows) =>
        new(
            ImportKind.PprTeachers,
            "teachers.xml",
            rows.Length,
            rows.Length,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true);

    private static ImportRow Row(int rowNumber, params (string Key, string? Value)[] values) =>
        new(
            rowNumber,
            values.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class PassingPprValidator : IImportValidator
    {
        public ImportKind Kind => ImportKind.PprTeachers;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            CancellationToken ct = default) =>
            Task.FromResult(Review(rows.ToArray()));
    }

    private sealed class ThrowingAuditSink : IImportAuditSink
    {
        public Task RecordCommittedAsync(
            ImportCommitResult result,
            ImportContext context,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("audit insert failed");
    }

    private sealed class FixedUser : ICurrentUser
    {
        public long? UserId => ActorId;

        public string? UserName => "ppr-import-tests";
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(
            Pencil2DbContextFactory factory,
            AmbientDbScope scope,
            EfUnitOfWork unit,
            string dbPath)
        {
            Factory = factory;
            Scope = scope;
            Unit = unit;
            DbPath = dbPath;
        }

        public Pencil2DbContextFactory Factory { get; }

        public AmbientDbScope Scope { get; }

        public EfUnitOfWork Unit { get; }

        private string DbPath { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Environment.CurrentDirectory, $"ppr-teachers-{Guid.NewGuid():N}.db");
            var factory = new Pencil2DbContextFactory(
                dbPath, () => (byte[])key.Clone(), true, TimeProvider.System, new FixedUser());

            try
            {
                await using Pencil2DbContext context = factory.CreateDbContext();
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Cycle { Code = "C", LabelAr = "C", IsActive = true },
                    new Cycle { Code = "D", LabelAr = "D", IsActive = true });
                await context.SaveChangesAsync();
            }
            catch
            {
                DeleteDatabase(dbPath);
                throw;
            }

            var scope = new AmbientDbScope(factory);
            return new TestDatabase(factory, scope, new EfUnitOfWork(scope), dbPath);
        }

        public ValueTask DisposeAsync()
        {
            DeleteDatabase(DbPath);
            return ValueTask.CompletedTask;
        }

        private static void DeleteDatabase(string dbPath)
        {
            TestDb.ClearPool(dbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = dbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }
}
