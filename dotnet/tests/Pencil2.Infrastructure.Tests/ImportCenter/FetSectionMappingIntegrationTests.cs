using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.ImportCenter.Readers.Fet;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class FetSectionMappingIntegrationTests
{
    private const string Year = "2026/2027";
    private const string Cycle = CycleCodes.Qualifiant;
    private static readonly TimeProvider Clock = new TestClock();

    [Fact]
    public async Task MappingPersistsAnnualIdentityAndStaffReaderKeepsSimultaneousGroups()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(db);
        FetSectionMappingService service = CreateService(db, db.AuditSink);
        FetSectionMappingReport report = await service.GetAllAsync();

        await service.SaveAsync([("source", "CANONICAL")], Assert.IsType<FetSectionReview>(report.Review));

        await using Pencil2DbContext check = db.Open();
        FetSectionMapping mapping = Assert.Single(await check.FetSectionMappings.AsNoTracking().ToListAsync());
        Assert.Equal((Year, Cycle, "source", "CANONICAL"),
            (mapping.SchoolYear, mapping.CycleCode, mapping.SourceName, mapping.SectionCode));
        Assert.Equal("Canonical class", (await check.Sections.SingleAsync()).RawName);
        var stored = await check.TimetableData.AsNoTracking().SingleAsync();
        TimetableDocument document = TimetableDocumentCodec.Decode(stored.DataJson);
        Assert.Equal(2, document.Activities.Count);
        Assert.Equal(["source:G1", "source:G2"],
            document.Activities.Select(activity => Assert.Single(activity.StudentGroups).OriginalLabel));
        Assert.Equal(["CANONICAL:G1", "CANONICAL:G2"],
            document.Activities.Select(activity => Assert.Single(activity.StudentGroups).FormattedLabel));
        Assert.False(document.Activities[0].OverlapsStudentGroups(document.Activities[1]));
        Assert.Equal(2, stored.Revision);
        Assert.Single(await check.AuditLog.Where(row => row.EntityType == "FetSectionMapping").ToListAsync());

        var reader = new JsonStaffTimetableReader(db.Factory);
        IReadOnlyList<StaffLesson> lessons = await reader.GetTeacherLessonsAsync(null, "Teacher", Year, Cycle);
        Assert.Equal(["CANONICAL:G1", "CANONICAL:G2"], lessons.Select(lesson => lesson.Section));

        string xml = TimetableXmlExporter.Export(document);
        FetProject exported = FetDocumentParser.Parse(XDocument.Parse(xml));
        FetTimetableSlot[] exportedSlots = exported.Slots
            .Where(slot => slot.Teacher == "Teacher" && slot.Day == DayOfWeek.Monday && slot.SlotKey == "H1")
            .OrderBy(slot => slot.ActivityId, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, exportedSlots.Length);
        Assert.Equal(("a1", "source:G1"), (exportedSlots[0].ActivityId, Assert.Single(exportedSlots[0].Students)));
        Assert.Equal(("a2", "source:G2"), (exportedSlots[1].ActivityId, Assert.Single(exportedSlots[1].Students)));
    }

    [Fact]
    public async Task AuditFailureRollsBackMappingAndTimetableTogether()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(db);
        FetSectionMappingService service = CreateService(db, new FailingAudit());
        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SaveAsync([("source", "CANONICAL")], review));

        await using Pencil2DbContext check = db.Open();
        Assert.Empty(await check.FetSectionMappings.ToListAsync());
        var stored = await check.TimetableData.AsNoTracking().SingleAsync();
        Assert.Equal(1, stored.Revision);
        Assert.Equal("source", Assert.Single(TimetableDocumentCodec.Decode(stored.DataJson)
            .Activities[0].StudentGroups).ClassName);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetSectionMapping").ToListAsync());
    }

    [Fact]
    public async Task AnnualTargetsAreIsolatedAndDeactivatedReviewTargetIsRejected()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(db);
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.Cycles.Add(new Cycle { Code = CycleCodes.Collegial, LabelAr = "Other cycle" });
            seed.EducationLevels.Add(new EducationLevel
            {
                LevelCode = "L2", CycleCode = CycleCodes.Collegial, LabelAr = "L2",
            });
            await seed.SaveChangesAsync();
            seed.Sections.Add(new Section
            {
                SectionCode = "OTHER-YEAR", RawName = "Other year", NormalizedName = "other year",
                SchoolYear = "2025/2026", CycleCode = Cycle, LevelCode = "L1", IsActive = true,
            });
            seed.Sections.Add(new Section
            {
                SectionCode = "OTHER-CYCLE", RawName = "Other cycle", NormalizedName = "other cycle",
                SchoolYear = Year, CycleCode = CycleCodes.Collegial, LevelCode = "L2", IsActive = true,
            });
            await seed.SaveChangesAsync();
        }

        FetSectionMappingService service = CreateService(db, db.AuditSink);
        FetSectionMappingReport report = await service.GetAllAsync();
        FetSectionReview review = Assert.IsType<FetSectionReview>(report.Review);
        Assert.DoesNotContain(report.CanonicalSections, section => section.SectionCode == "OTHER-YEAR");
        Assert.DoesNotContain(report.CanonicalSections, section => section.SectionCode == "OTHER-CYCLE");
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync([("source", "OTHER-YEAR")], review));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync([("source", "OTHER-CYCLE")], review));

        await using (Pencil2DbContext update = db.Open())
        {
            Section section = await update.Sections.SingleAsync(item => item.SectionCode == "CANONICAL");
            section.IsActive = false;
            await update.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync([("source", "CANONICAL")], review));
        await using Pencil2DbContext check = db.Open();
        Assert.Empty(await check.FetSectionMappings.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetSectionMapping").ToListAsync());
    }

    [Fact]
    public async Task ChangedTimetableRejectsReviewedMappingWithoutSavingAnything()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(db);
        FetSectionMappingService service = CreateService(db, db.AuditSink);
        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        TimetableDataRow original = Assert.IsType<TimetableDataRow>(await store.GetAsync(Year, Cycle));
        await store.UpsertAsync(Year, Cycle, original.DataJson,
            expectedRevision: original.Revision, expectedGenerationId: original.GenerationId);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SaveAsync([("source", "CANONICAL")], review));

        await using Pencil2DbContext check = db.Open();
        Assert.Empty(await check.FetSectionMappings.ToListAsync());
        Assert.Equal(2, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetSectionMapping").ToListAsync());
    }

    [Fact]
    public async Task HistoricalReviewIsReadableButOrdinaryMappingSaveIsRefused()
    {
        const string historicalYear = "2025/2026";
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(db, historicalYear);
        FetSectionMappingService service = CreateService(db, db.AuditSink, historicalYear);
        FetSectionMappingReport report = await service.GetAllAsync();
        FetSectionReview review = Assert.IsType<FetSectionReview>(report.Review);
        Assert.Contains(report.Items, item => item.SourceName == "source");

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.SaveAsync([("source", "CANONICAL")], review));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        await using Pencil2DbContext check = db.Open();
        Assert.Empty(await check.FetSectionMappings.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetSectionMapping").ToListAsync());
    }

    [Fact]
    public async Task DatabaseRejectsMappingToSectionInAnotherYear()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(db);
        await using Pencil2DbContext context = db.Open();
        context.FetSectionMappings.Add(new FetSectionMapping
        {
            SchoolYear = "2025/2026", CycleCode = Cycle,
            SourceName = "source", SectionCode = "CANONICAL",
        });

        DbUpdateException error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Contains("FOREIGN KEY", error.InnerException?.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StaffReaderRejectsInvalidTypedActivitiesInsteadOfFlatteningToLegacyProjection()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(db);
        const string invalid = """
        {"teacherMetaByKey":{"T1":{"displayName":"Teacher"}},
         "timetables":{"T1":{"الاثنين":{"morning":{"H1":{"subject":"Math","students":"source:G1"}}}}},
         "activities":[{"id":"broken"}]}
        """;
        await new EfTimetableDataStore(db.Factory, db.Scope).UpsertAsync(Year, Cycle, invalid);

        var reader = new JsonStaffTimetableReader(db.Factory);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.GetTeacherLessonsAsync(null, "Teacher", Year, Cycle));
    }

    private static async Task SeedAsync(ImportBatchTestDatabase db, string year = Year)
    {
        await using (Pencil2DbContext context = db.Open())
        {
            context.Cycles.Add(new Cycle { Code = Cycle, LabelAr = "Cycle" });
            context.EducationLevels.Add(new EducationLevel { LevelCode = "L1", CycleCode = Cycle, LabelAr = "L1" });
            await context.SaveChangesAsync();
            context.Sections.Add(new Section
            {
                SectionCode = "CANONICAL", RawName = "Canonical class", NormalizedName = "canonical class",
                SchoolYear = year, CycleCode = Cycle, LevelCode = "L1", IsActive = true,
            });
            await context.SaveChangesAsync();
        }

        var teacher = new Pencil2.Application.Timetable.TeacherIdentity("T1", null, "Teacher", "Teacher");
        var document = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "T1", DisplayName = "Teacher", SourceName = "Teacher" }],
            TeacherMetaByKey = new Dictionary<string, TimetableTeacherMeta>(StringComparer.Ordinal)
            {
                ["T1"] = new TimetableTeacherMeta { Key = "T1", DisplayName = "Teacher", SourceName = "Teacher" },
            },
            Activities = [Activity("a1", "G1", teacher), Activity("a2", "G2", teacher)],
        };
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        await store.UpsertAsync(year, Cycle, TimetableDocumentCodec.Encode(document));
    }

    private static TimetableActivity Activity(string id, string subgroup, Pencil2.Application.Timetable.TeacherIdentity teacher) =>
        new(id, "T1", new SubjectIdentity("MATH", "Math"), $"source:{subgroup}", RoomIdentity.Unassigned,
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1), teacher,
            [new StudentGroupReference("source", subgroup, $"source:{subgroup}")],
            ActivitySourceMetadata.FromFet(id, null));

    private static FetSectionMappingService CreateService(
        ImportBatchTestDatabase db, IImportLifecycleAuditSink audit, string year = Year)
    {
        var actor = new TestActor();
        return new FetSectionMappingService(new EfSectionStore(db.Factory, db.Scope),
            new EfTimetableDataStore(db.Factory, db.Scope), new TestYear(year), actor, db.Unit, audit,
            new EfFetSectionMappingStore(db.Factory, db.Scope),
            new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, Clock));
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class TestYear(string year) : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(year);
    }

    private sealed class TestActor : IActorProvider
    {
        public ActorContext Current => new(7, Cycle, new HashSet<string> { Roles.Directeur });
    }

    private sealed class FailingAudit : IImportLifecycleAuditSink
    {
        public Task RecordFetSectionMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode,
            long actorUserId, CancellationToken ct = default) => throw new InvalidOperationException("audit failed");
        public Task RecordFetTeacherMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode,
            long actorUserId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordFetTimetableClearedAsync(string schoolYear, string cycleCode, long actorUserId,
            CancellationToken ct = default) => Task.CompletedTask;
    }
}
