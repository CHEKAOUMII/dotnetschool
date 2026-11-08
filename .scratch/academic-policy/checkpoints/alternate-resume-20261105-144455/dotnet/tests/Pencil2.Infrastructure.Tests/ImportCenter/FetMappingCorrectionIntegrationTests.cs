using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class FetMappingCorrectionIntegrationTests
{
    private const string CurrentYear = "2026/2027";
    private const string HistoricalYear = "2025/2026";
    private const string Cycle = "qualifiant";
    private static readonly TimeProvider Clock = new TestClock();

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class TestYear(string year) : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(year);
    }

    private sealed class TestCorrectionSession : ICorrectionSession
    {
        public ActorContext Current { get; set; }
        public CorrectionSessionStamp CorrectionStamp { get; set; }

        public TestCorrectionSession(string cycle = Cycle, string? year = HistoricalYear, long userId = 7)
        {
            Current = new ActorContext(userId, cycle, new HashSet<string> { Roles.Admin });
            CorrectionStamp = new CorrectionSessionStamp(1, 1, year);
        }
    }

    private static (
        Pencil2DbContextFactory GuardedFactory,
        AmbientDbScope Scope,
        EfUnitOfWork Unit,
        EfImportAuditSink AuditSink,
        EfFetMappingCorrectionPlanScope PlanScope)
        CreateGuardedProductionHarness(ImportBatchTestDatabase db)
    {
        var factory = new Pencil2DbContextFactory(
            db.DbPath,
            () => (byte[])db.Key.Clone(),
            encryptionEnabled: true,
            currentUser: new TestCurrentUser(),
            clock: Clock,
            snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);
        var scope = new AmbientDbScope(factory);
        var unit = new EfUnitOfWork(scope);
        var auditSink = new EfImportAuditSink(factory, Clock, scope);
        var planScope = new EfFetMappingCorrectionPlanScope(scope);
        return (factory, scope, unit, auditSink, planScope);
    }

    [Fact]
    public async Task TeacherMappingCorrectionAppliesExactAliasAndTimetableRewriteAndAudit()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var teacherStore = new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope);
        var timetableStore = new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope);
        var service = new FetTeacherMappingService(
            teacherStore,
            timetableStore,
            new TestYear(HistoricalYear),
            session,
            guarded.Unit,
            guarded.AuditSink,
            guard: guard,
            planScope: guarded.PlanScope);

        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);

        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Corrected historical teacher match");

        await confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Corrected historical teacher match" }, review, token));

        // Verify database state under guarded context
        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        TeacherAlias alias = Assert.Single(await check.TeacherAliases.AsNoTracking().ToListAsync());
        Assert.Equal(teacherId, alias.TeacherId);
        Assert.Equal(HistoricalYear, alias.SchoolYear);
        Assert.Equal("Prof Unresolved", alias.AliasName);
        Assert.Equal("manual:fet", alias.Source);

        // Verify timetable data was rewritten and revision incremented
        TimetableDataRow timetable = await check.TimetableData.AsNoTracking().SingleAsync(r => r.SchoolYear == HistoricalYear && r.CycleCode == Cycle);
        Assert.Equal(2, timetable.Revision);
        using (var doc = JsonDocument.Parse(timetable.DataJson))
        {
            var unresolved = doc.RootElement.GetProperty("unresolvedTeacherKeys").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.DoesNotContain("T_UNRESOLVED", unresolved);
            var meta = doc.RootElement.GetProperty("teacherMetaByKey").GetProperty("T_UNRESOLVED");
            Assert.Equal("manual", meta.GetProperty("matchStatus").GetString());
            Assert.Equal(teacherId, meta.GetProperty("teacherId").GetInt32());
        }

        // Verify audit log entry
        AuditLogEntry audit = Assert.Single(await check.AuditLog.Where(a => a.EntityType == "FetTeacherMapping").ToListAsync());
        Assert.Equal(HistoricalYear, audit.EntityId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(AuditAction.Updated, audit.Action);
        Assert.Contains("Corrected historical teacher match", audit.Reason);
        Assert.NotNull(audit.BeforeJson);
        Assert.NotNull(audit.AfterJson);

        // Verify canonical teacher is completely unchanged
        Teacher teacher = await check.Teachers.AsNoTracking().SingleAsync(t => t.Id == teacherId);
        Assert.Equal("Official Teacher Name", teacher.FullName);
    }

    [Fact]
    public async Task SectionMappingCorrectionAppliesExactSectionMappingAndTimetableRewriteAndAudit()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedSectionAndTimetableAsync(db, HistoricalYear);

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var sectionStore = new EfSectionStore(guarded.GuardedFactory, guarded.Scope);
        var timetableStore = new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope);
        var mappingStore = new EfFetSectionMappingStore(guarded.GuardedFactory, guarded.Scope);
        var service = new FetSectionMappingService(
            sectionStore,
            timetableStore,
            new TestYear(HistoricalYear),
            session,
            guarded.Unit,
            guarded.AuditSink,
            mappingStore,
            guard,
            planScope: guarded.PlanScope);

        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("source", "CANONICAL")], review);

        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForSection(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Corrected historical section mapping");

        await confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Corrected historical section mapping" }, review, token));

        // Verify database state under guarded context
        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        FetSectionMapping mapping = Assert.Single(await check.FetSectionMappings.AsNoTracking().ToListAsync());
        Assert.Equal((HistoricalYear, Cycle, "source", "CANONICAL"),
            (mapping.SchoolYear, mapping.CycleCode, mapping.SourceName, mapping.SectionCode));

        // Canonical section was NOT renamed
        Section canonical = await check.Sections.SingleAsync(s => s.SectionCode == "CANONICAL");
        Assert.Equal("Canonical class", canonical.RawName);

        // Timetable updated and revision incremented
        TimetableDataRow timetable = await check.TimetableData.AsNoTracking().SingleAsync(r => r.SchoolYear == HistoricalYear && r.CycleCode == Cycle);
        Assert.Equal(2, timetable.Revision);
        TimetableDocument document = TimetableDocumentCodec.Decode(timetable.DataJson);
        Assert.Equal(["CANONICAL:G1", "CANONICAL:G2"],
            document.Activities.Select(a => Assert.Single(a.StudentGroups).FormattedLabel));

        // Verify audit log entry
        AuditLogEntry audit = Assert.Single(await check.AuditLog.Where(a => a.EntityType == "FetSectionMapping").ToListAsync());
        Assert.Equal(HistoricalYear, audit.EntityId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(AuditAction.Updated, audit.Action);
        Assert.Contains("Corrected historical section mapping", audit.Reason);
    }

    [Fact]
    public async Task TeacherAliasAnnualScopeIsVisibleAcrossCyclesWhileOtherCycleTimetableIsUntouched()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        // Also seed collegial cycle timetable for that historical year
        await using (Pencil2DbContext context = db.Open())
        {
            context.Cycles.Add(new Cycle { Code = CycleCodes.Collegial, LabelAr = "Collegial" });
            await context.SaveChangesAsync();
        }
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        const string collegialDoc = """{"timetables":{},"teachers":[],"teacherMetaByKey":{},"unresolvedTeacherKeys":[]}""";
        await store.UpsertAsync(HistoricalYear, CycleCodes.Collegial, collegialDoc);

        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new EfTeacherImportStore(db.Factory, db.Scope),
            store,
            new TestYear(HistoricalYear),
            session,
            db.Unit,
            db.AuditSink,
            guard: guard);

        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Annual scope verification");

        await confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Annual scope verification" }, review, token));

        await using Pencil2DbContext check = db.Open();
        // TeacherAlias is annual (has SchoolYear = HistoricalYear, but no CycleCode)
        TeacherAlias alias = Assert.Single(await check.TeacherAliases.AsNoTracking().ToListAsync());
        Assert.Equal(HistoricalYear, alias.SchoolYear);

        // Other cycle's timetable was NOT touched (still revision 1 and original content)
        TimetableDataRow collegialTimetable = await check.TimetableData.AsNoTracking().SingleAsync(r => r.SchoolYear == HistoricalYear && r.CycleCode == CycleCodes.Collegial);
        Assert.Equal(1, collegialTimetable.Revision);
        Assert.Equal(collegialDoc, collegialTimetable.DataJson);
    }

    [Fact]
    public async Task SectionMappingCorrectionRejectsStaleOrInactiveSection()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedSectionAndTimetableAsync(db, HistoricalYear);

        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetSectionMappingService(
            new EfSectionStore(db.Factory, db.Scope),
            new EfTimetableDataStore(db.Factory, db.Scope),
            new TestYear(HistoricalYear),
            session,
            db.Unit,
            db.AuditSink,
            new EfFetSectionMappingStore(db.Factory, db.Scope),
            guard);

        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("source", "CANONICAL")], review);

        // Deactivate canonical section before correction commit
        await using (Pencil2DbContext update = db.Open())
        {
            Section section = await update.Sections.SingleAsync(s => s.SectionCode == "CANONICAL");
            section.IsActive = false;
            await update.SaveChangesAsync();
        }

        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForSection(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Correction on inactive target");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Correction on inactive target" }, review, token)));

        // Verify nothing was saved
        await using Pencil2DbContext check = db.Open();
        Assert.Empty(await check.FetSectionMappings.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(a => a.EntityType == "FetSectionMapping").ToListAsync());
    }

    [Fact]
    public async Task ConfirmationWithoutBoundEffectPlanRejectsArbitraryTimetableJson()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        var factory = new Pencil2DbContextFactory(db.DbPath, () => (byte[])db.Key.Clone(),
            encryptionEnabled: true, clock: Clock,
            snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);
        await using Pencil2DbContext context = factory.CreateDbContext();
        TimetableDataRow timetable = await context.TimetableData.SingleAsync();
        string originalJson = timetable.DataJson;
        int originalAuditCount = await context.AuditLog.CountAsync();
        var request = new FetTeacherCorrectionRequest(HistoricalYear, Cycle,
            [new FetTeacherMappingEntry("T_UNRESOLVED", "Prof Unresolved", teacherId, "Official Teacher Name")],
            timetable.Revision, timetable.GenerationId,
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(originalJson))), "Confirmed alias only");
        var execution = new CorrectionExecution(new TestCorrectionSession(), Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        await confirmed.ExecuteAsync(async token =>
        {
            context.TeacherAliases.Add(new TeacherAlias
            {
                TeacherId = teacherId, SchoolYear = HistoricalYear, AliasName = "Prof Unresolved",
                AliasNormalized = TeacherNameKey.NormalizeIdentityKey("Prof Unresolved"),
                Source = "manual:fet", NormalizerVersion = 1,
            });
            timetable.Revision++;
            timetable.DataJson = "{\"arbitraryUnconfirmedContent\":true}";
            await Assert.ThrowsAsync<BusinessRuleException>(() => context.SaveChangesAsync(token));
            return true;
        });

        await using Pencil2DbContext check = db.Open();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(originalJson, (await check.TimetableData.SingleAsync()).DataJson);
        Assert.Equal(originalAuditCount, await check.AuditLog.CountAsync());
    }

    [Fact]
    public async Task ClosedYearBackstopRejectsUnrelatedEntitiesDuringCorrection()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var corrections = new CorrectionExecution(session, Clock);

        var request = new FetTeacherCorrectionRequest(
            HistoricalYear,
            Cycle,
            [new FetTeacherMappingEntry("T_UNRESOLVED", "Prof Unresolved", teacherId, "Official Teacher Name")],
            ExpectedRevision: 1,
            ExpectedGenerationId: "gen-1",
            ExpectedDataHash: "dummy",
            Reason: "Backstop test");

        CorrectionOperation operation = FetMappingCorrection.ForTeacher(request, Cycle);
        using PendingCorrection pending = corrections.Prepare(operation);
        using ConfirmedCorrection confirmed = pending.Confirm("Backstop test");

        await confirmed.ExecuteAsync(async token =>
        {
            var backstopFactory = new Pencil2DbContextFactory(
                db.DbPath,
                () => (byte[])db.Key.Clone(),
                encryptionEnabled: true,
                clock: Clock,
                snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);
            await using Pencil2DbContext context = backstopFactory.CreateDbContext();
            // Attempt to insert an unrelated student into a closed year under the teacher mapping correction
            context.Students.Add(new Student
            {
                Code = "MASSAR123",
                FullName = "Student Closed",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                Status = StudentStatus.Active,
            });

            await Assert.ThrowsAsync<BusinessRuleException>(() => context.SaveChangesAsync(token));
            return true;
        });
    }

    [Fact]
    public async Task CorrectionOneShotEnforcedReplayDenied()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var corrections = new CorrectionExecution(session, Clock);

        var request = new FetTeacherCorrectionRequest(
            HistoricalYear,
            Cycle,
            [new FetTeacherMappingEntry("T_UNRESOLVED", "Prof Unresolved", teacherId, "Official Teacher Name")],
            ExpectedRevision: 1,
            ExpectedGenerationId: "gen-1",
            ExpectedDataHash: "dummy",
            Reason: "One shot test");

        CorrectionOperation operation = FetMappingCorrection.ForTeacher(request, Cycle);
        using PendingCorrection pending = corrections.Prepare(operation);
        using ConfirmedCorrection confirmed = pending.Confirm("One shot test");

        await confirmed.ExecuteAsync(token => Task.FromResult(42));

        // Replay of consumed confirmation throws InvalidOperationException
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(token => Task.FromResult(42)));
    }

    private static async Task<int> SeedTeacherAndTimetableAsync(ImportBatchTestDatabase db, string year)
    {
        int teacherId;
        await using (Pencil2DbContext context = db.Open())
        {
            var teacher = new Teacher
            {
                FullName = "Official Teacher Name",
                SchoolYear = year,
                Cin = "AB123456",
                Subject = "MATH",
            };
            context.Teachers.Add(teacher);
            await context.SaveChangesAsync();
            teacherId = teacher.Id;
        }

        var timetable = new
        {
            timetables = new
            {
                T_UNRESOLVED = new
                {
                    الاثنين = new
                    {
                        morning = new
                        {
                            H1 = new { subject = "Math", students = "3APIC-1" }
                        }
                    }
                }
            },
            teachers = new[]
            {
                new
                {
                    key = "T_UNRESOLVED",
                    name = "T_UNRESOLVED",
                    displayName = "Prof Unresolved",
                    sourceName = "Prof Unresolved",
                    matchStatus = "unmatched",
                    teacherId = (int?)null,
                    candidateTeacherIds = Array.Empty<int>()
                }
            },
            teacherMetaByKey = new Dictionary<string, object>
            {
                ["T_UNRESOLVED"] = new
                {
                    key = "T_UNRESOLVED",
                    name = "T_UNRESOLVED",
                    displayName = "Prof Unresolved",
                    sourceName = "Prof Unresolved",
                    matchStatus = "unmatched",
                    teacherId = (int?)null,
                    candidateTeacherIds = Array.Empty<int>()
                }
            },
            unresolvedTeacherKeys = new[] { "T_UNRESOLVED" }
        };

        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        await store.UpsertAsync(year, Cycle, JsonSerializer.Serialize(timetable));
        return teacherId;
    }

    private static async Task SeedSectionAndTimetableAsync(ImportBatchTestDatabase db, string year)
    {
        await using (Pencil2DbContext context = db.Open())
        {
            context.EducationLevels.Add(new EducationLevel { LevelCode = "L1", CycleCode = Cycle, LabelAr = "L1" });
            await context.SaveChangesAsync();
            context.Sections.Add(new Section
            {
                SectionCode = "CANONICAL",
                RawName = "Canonical class",
                NormalizedName = "canonical class",
                SchoolYear = year,
                CycleCode = Cycle,
                LevelCode = "L1",
                IsActive = true,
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
}
