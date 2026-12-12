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
        var actor = ImportActor(Roles.Directeur);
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
    public async Task CommitNormalizesMixedCasePprToMatchExistingStoredTeacher()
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

        int existingId = await store.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "Old Name",
            Ppr = "AB12345",
            Source = "manual",
        });

        ImportRow updateRow = Row(1, ("ppr", "ab12345"), ("full_name", "New Name"));
        ImportRow insertRow = Row(2, ("ppr", "cd67890"), ("full_name", "Inserted Name"));
        ImportRow[] rows = [updateRow, insertRow];

        ImportCommitResult result = await committer.CommitAsync(rows, Review(rows), Context());

        Assert.Equal(2, result.CommittedRows);
        IReadOnlyList<Teacher> stored = await store.ListByYearAsync(SchoolYear);
        Assert.Equal(2, stored.Count);
        Teacher updated = Assert.Single(stored, teacher => teacher.Id == existingId);
        Assert.Equal("New Name", updated.FullName);
        Assert.Equal("AB12345", updated.Ppr);
        Teacher inserted = Assert.Single(stored, teacher => teacher.Id != existingId);
        Assert.Equal("CD67890", inserted.Ppr);
    }

    [Fact]
    public async Task CommitRejectsStoredPprConflictAndRollsBackEarlierRows()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor();
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var repository = new EfAffiliationRepository(db.Factory, db.Scope);
        var committer = new PprTeachersCommitter(store, CreateAffiliations(actor, db), repository, db.Unit, actor);
        await store.AddAsync(new Teacher { SchoolYear = SchoolYear, FullName = "Latin PPR", Ppr = "12345" });
        await store.AddAsync(new Teacher { SchoolYear = SchoolYear, FullName = "Localized PPR", Ppr = "١٢٣٤٥" });
        ImportRow[] rows =
        [
            Row(1, ("ppr", "54321"), ("full_name", "New Teacher")),
            Row(2, ("ppr", "12345"), ("full_name", "Ambiguous Update")),
        ];

        ImportCommitException error = await Assert.ThrowsAsync<ImportCommitException>(
            () => committer.CommitAsync(rows, Review(rows), Context()));

        Assert.Equal("PPR_STORED_CONFLICT", error.Code);
        IReadOnlyList<Teacher> teachers = await store.ListByYearAsync(SchoolYear);
        Assert.Equal([("12345", "Latin PPR"), ("١٢٣٤٥", "Localized PPR")],
            teachers.Select(teacher => (teacher.Ppr, teacher.FullName)));
    }

    [Fact]
    public async Task EmptyCycleListDoesNotDeactivateMinistryAffiliations()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor(Roles.Directeur);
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
        foreach (string cycle in new[] { "C", "D" })
        {
            await affiliationRepository.UpsertAsync(new TeacherCycleAffiliation
            {
                TeacherId = teacherId, SchoolYear = SchoolYear, CycleCode = cycle,
                Source = AffiliationSource.Ministry, Reason = "ministry_primary", IsActive = true,
            });
        }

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
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Specialiste }));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FrenchOnlyRowDoesNotOverwriteExistingArabicFullName(bool readerSuppliesFallback)
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor();
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var committer = new PprTeachersCommitter(
            store, CreateAffiliations(actor, db), affiliationRepository, db.Unit, actor);

        int teacherId = await store.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "الاسم العربي الموثوق",
            FullNameFr = "Old French",
            Ppr = "00000131",
            Source = "manual",
        });
        ImportRow row = readerSuppliesFallback
            ? Row(1,
                ("ppr", "00000131"),
                ("full_name", "French Name New"),
                ("full_name_ar", null),
                ("full_name_fr", "New French Name"))
            : Row(1, ("ppr", "00000131"), ("full_name_fr", "New French Name"));

        ImportCommitResult result = await committer.CommitAsync([row], Review([row]), Context());

        Assert.Equal(1, result.CommittedRows);
        Teacher stored = Assert.Single(
            await store.ListByYearAsync(SchoolYear), teacher => teacher.Id == teacherId);
        Assert.Equal("الاسم العربي الموثوق", stored.FullName);
        Assert.Equal("New French Name", stored.FullNameFr);
    }

    [Fact]
    public async Task FrenchOnlyRowCreatesTeacherWithFrenchName()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor();
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var committer = new PprTeachersCommitter(
            store, CreateAffiliations(actor, db), affiliationRepository, db.Unit, actor);

        ImportRow row = Row(1,
            ("ppr", "00000132"),
            ("full_name_fr", "Nouveau Professeur"));

        ImportCommitResult result = await committer.CommitAsync([row], Review([row]), Context());

        Assert.Equal(1, result.CommittedRows);
        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
        Assert.False(result.IsNoOp);
        Teacher inserted = Assert.Single(await store.ListByYearAsync(SchoolYear));
        Assert.Equal("Nouveau Professeur", inserted.FullName);
        Assert.Equal("Nouveau Professeur", inserted.FullNameFr);
    }

    [Fact]
    public async Task AffiliationOnlyChangeIsCommittedAndRepeatedImportIsNoOp()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor(Roles.Directeur);
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var affiliations = CreateAffiliations(actor, db);
        var committer = new PprTeachersCommitter(
            store, affiliations, affiliationRepository, db.Unit, actor);

        int teacherId = await store.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "TeacherOne",
            Ppr = "00000130",
            Source = "agent_xml",
            Active = true,
            ScopeType = "teaching_assignment",
        });
        await store.UpsertAliasAsync(teacherId, SchoolYear, "TeacherOne", "agent_xml");
        foreach (string cycle in new[] { "D" })
        {
            await affiliationRepository.UpsertAsync(new TeacherCycleAffiliation
            {
                TeacherId = teacherId, SchoolYear = SchoolYear, CycleCode = cycle,
                Source = AffiliationSource.Ministry, Reason = "ministry_primary", IsActive = true,
            });
        }

        ImportRow row = Row(1,
            ("ppr", "00000130"),
            ("full_name", "TeacherOne"),
            ("cycle_codes", "C"),
            ("affiliation_reason", "ministry_primary"));

        ImportCommitResult first = await committer.CommitAsync([row], Review([row]), Context());

        // Teacher fields and aliases are already identical; only the ministry
        // affiliation set changes (D deactivated, C activated).
        Assert.Equal(1, first.CommittedRows);
        Assert.Equal(ImportSaveState.FullySaved, first.SaveState);
        Assert.False(first.IsNoOp);
        IReadOnlyList<TeacherCycleAffiliation> storedAffiliations =
            await affiliationRepository.ListForTeacherAsync(teacherId, SchoolYear);
        Assert.True(Assert.Single(storedAffiliations, affiliation => affiliation.CycleCode == "C").IsActive);
        Assert.False(Assert.Single(storedAffiliations, affiliation => affiliation.CycleCode == "D").IsActive);

        int affiliationAuditCountBefore = await CountAffiliationAuditsAsync(db);
        ImportCommitResult repeated = await committer.CommitAsync([row], Review([row]), Context());

        Assert.Equal(0, repeated.CommittedRows);
        Assert.Equal(ImportSaveState.NoneSaved, repeated.SaveState);
        Assert.True(repeated.IsNoOp);
        Assert.Equal(affiliationAuditCountBefore, await CountAffiliationAuditsAsync(db));
    }

    [Fact]
    public async Task CommitWithRejectsIsNeverReportedAsNoOp()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor();
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var committer = new PprTeachersCommitter(
            store, CreateAffiliations(actor, db), affiliationRepository, db.Unit, actor);

        int teacherId = await store.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "TeacherOne",
            Ppr = "00000133",
            Source = "agent_xml",
            Active = true,
            ScopeType = "teaching_assignment",
        });
        await store.UpsertAliasAsync(teacherId, SchoolYear, "TeacherOne", "agent_xml");
        ImportRow row = Row(1, ("ppr", "00000133"), ("full_name", "TeacherOne"));
        var review = new ImportReviewReport(
            ImportKind.PprTeachers,
            "teachers.xml",
            TotalRows: 1,
            ValidRows: 1,
            Rejects: [new RowReject(9, ImportErrorCodes.PprDuplicate, "duplicate")],
            UnmappableCodes: [],
            CanCommit: true);

        ImportCommitResult result = await committer.CommitAsync([row], review, Context());

        Assert.Equal(0, result.CommittedRows);
        Assert.Equal(1, result.SkippedRows);
        Assert.Equal(ImportSaveState.NoneSaved, result.SaveState);
        Assert.False(result.IsNoOp);
    }

    [Fact]
    public async Task CommitNormalizesMinistryCycleAliasesButRetainsConfiguredCustomCodes()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor(Roles.Directeur);
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var affiliationRepository = new EfAffiliationRepository(db.Factory, db.Scope);
        var committer = new PprTeachersCommitter(
            store, CreateAffiliations(actor, db), affiliationRepository, db.Unit, actor);

        await using (Pencil2DbContext context = db.Factory.CreateDbContext())
        {
            if (!await context.Cycles.AnyAsync(cycle => cycle.Code == "secondary_collegial"))
            {
                context.Cycles.Add(new Cycle
                {
                    Code = "secondary_collegial",
                    LabelAr = "secondary_collegial",
                    IsActive = true,
                });
                await context.SaveChangesAsync();
            }
        }

        ImportRow row = Row(1,
            ("ppr", "00000134"),
            ("full_name", "Alias Teacher"),
            ("cycle_codes", "2A,D"),
            ("affiliation_reason", "ministry_primary"));

        await committer.CommitAsync([row], Review([row]), Context());

        Teacher inserted = Assert.Single(await store.ListByYearAsync(SchoolYear));
        IReadOnlyList<TeacherCycleAffiliation> affiliations =
            await affiliationRepository.ListForTeacherAsync(inserted.Id, SchoolYear);
        Assert.Contains(affiliations, affiliation =>
            affiliation.CycleCode == "secondary_collegial"
            && affiliation.Source == AffiliationSource.Ministry
            && affiliation.IsActive);
        Assert.Contains(affiliations, affiliation =>
            affiliation.CycleCode == "D"
            && affiliation.Source == AffiliationSource.Ministry
            && affiliation.IsActive);
        Assert.DoesNotContain(affiliations, affiliation => affiliation.CycleCode == "2A");
    }

    [Fact]
    public async Task InstitutionCycleChecksAreCachedWithinOneCommit()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor(Roles.Directeur);
        var store = new EfTeacherImportStore(db.Factory, db.Scope);
        var countingRepository = new CountingAffiliationRepository(
            new EfAffiliationRepository(db.Factory, db.Scope));
        var committer = new PprTeachersCommitter(
            store, CreateAffiliations(actor, db), countingRepository, db.Unit, actor);

        ImportRow[] rows =
        [
            Row(1, ("ppr", "00000135"), ("full_name", "Teacher One"), ("cycle_codes", "C,D")),
            Row(2, ("ppr", "00000136"), ("full_name", "Teacher Two"), ("cycle_codes", "D,C")),
            Row(3, ("ppr", "00000137"), ("full_name", "Teacher Three"), ("cycle_codes", "C,D,NOT_CONFIGURED")),
        ];

        ImportCommitResult result = await committer.CommitAsync(rows, Review(rows), Context());

        Assert.Equal(3, result.CommittedRows);
        // Distinct committer-side checks only: C, D, and the unconfigured code.
        Assert.Equal(3, countingRepository.InstitutionCycleChecks);
    }

    private static async Task<int> CountAffiliationAuditsAsync(TestDatabase db)
    {
        await using Pencil2DbContext context = db.Factory.CreateDbContext();
        return await context.AuditLog.CountAsync(
            entry => entry.EntityType == "TeacherCycleAffiliation");
    }

    [Theory]
    [InlineData(Roles.Censeur)]
    [InlineData(Roles.Surveillant)]
    public async Task CycleScopedImportCannotReconcileAnotherCycle(string role)
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var actor = ImportActor(role);
        var committer = new PprTeachersCommitter(
            new EfTeacherImportStore(db.Factory, db.Scope), CreateAffiliations(actor, db),
            new EfAffiliationRepository(db.Factory, db.Scope), db.Unit, actor);
        ImportRow row = Row(1, ("ppr", "00000135"), ("full_name", "Shared"), ("cycle_codes", "C,D"));

        await Assert.ThrowsAsync<AuthorizationException>(() =>
            committer.CommitAsync([row], Review([row]), Context()));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.False(await check.Teachers.AnyAsync(x => x.Ppr == "00000135"));
        Assert.False(await check.TeacherCycleAffiliations.AnyAsync());
    }

    [Fact]
    public async Task CommitChecksTheYearEvenWhenTheRowHasNoAffiliation()
    {
        await using TestDatabase database = await TestDatabase.CreateAsync();
        var store = new EfTeacherImportStore(database.Factory, database.Scope);
        var repository = new EfAffiliationRepository(database.Factory, database.Scope);
        var actor = ImportActor();
        var guard = new AcademicWriteGuard(actor, () => null, TestClock.Instance);
        var affiliations = new AffiliationService(repository, actor, database.Unit, guard);
        var committer = new PprTeachersCommitter(store, affiliations, repository, database.Unit, actor);
        ImportRow[] rows = [Row(1, ("ppr", "00000132"), ("full_name", "Teacher"))];

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(
            () => committer.CommitAsync(rows, Review(rows), Context()));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, error.Code);
        Assert.Empty(await store.ListByYearAsync(SchoolYear));
    }

    private static StubActorProvider ImportActor(string role = Roles.Censeur) =>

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

    private sealed class CountingAffiliationRepository(IAffiliationRepository inner) : IAffiliationRepository
    {
        public int InstitutionCycleChecks { get; private set; }

        public Task<TeacherCycleAffiliation?> FindAsync(
            int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.FindAsync(teacherId, schoolYear, cycleCode, ct);

        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            inner.ListForTeacherAsync(teacherId, schoolYear, ct);

        public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
            inner.FindTeacherAsync(teacherId, ct);

        public Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default) =>
            inner.IsKnownCycleAsync(cycleCode, ct);

        public Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default)
        {
            InstitutionCycleChecks++;
            return inner.IsInstitutionCycleAsync(cycleCode, ct);
        }

        public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default) =>
            inner.UpsertAsync(affiliation, ct);

        public Task DeleteManualAsync(
            int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            inner.DeleteManualAsync(teacherId, schoolYear, cycleCode, ct);

        public Task AuditAsync(
            string kind, int teacherId, string schoolYear, string source,
            IReadOnlyList<string> cycles, CancellationToken ct = default) =>
            inner.AuditAsync(kind, teacherId, schoolYear, source, cycles, ct);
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
