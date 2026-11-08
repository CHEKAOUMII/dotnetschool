using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class TimetableSaveServiceIntegrationTests
{
    private const string Year = "2025/2026";
    private static readonly SubjectIdentity MathSubject = new("MATH", "الرياضيات");

    [Fact]
    public async Task CrossCycleCompetingSavesRevalidateOccupancyInTransactionAndRejectDoubleBooking()
    {
        await using var db = await TestDatabase.CreateAsync();

        // 1. Cycle 1 (Collegial) books Teacher T1 on Monday morning H1
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var collegialDoc = new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("act-collegial-1", "T1", MathSubject, "1AC-1", RoomIdentity.Create("R1"), span),
            ],
        };
        await store.UpsertAsync(Year, CycleCodes.Collegial, TimetableDocumentCodec.Encode(collegialDoc));

        // 2. Cycle 2 (Qualifiant) attempts to book Teacher T1 at the exact same Monday morning H1
        var qualifiantDoc = new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("act-qualifiant-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R2"), span),
            ],
        };

        var actorProvider = new StubActorProvider(new ActorContext(
            1, CycleCodes.Qualifiant, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Principal }));
        var auditSink = new EfTimetableAuditSink(db.Factory, db.Scope);
        var service = new TimetableSaveService(
            db.Unit,
            store,
            new TimetableValidator(),
            new StubAcademicWriteGuard(isClosed: false),
            actorProvider,
            auditSink);

        var request = new TimetableSaveRequest(Year, CycleCodes.Qualifiant, qualifiantDoc);
        var result = await service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.ValidationFailed, result.Status);
        Assert.False(result.Success);
        Assert.NotNull(result.ValidationResult);
        Assert.False(result.ValidationResult.IsValid);
        Assert.Contains(result.ValidationResult.Violations, v =>
            v.Kind == TimetableViolationKind.TeacherOverlap && v.TeacherKey == "T1");

        // Verify Qualifiant timetable was NOT committed to the database
        TimetableDataRow? qualifiantRow = await store.GetAsync(Year, CycleCodes.Qualifiant);
        Assert.Null(qualifiantRow);
    }

    [Fact]
    public async Task AuditFailureRollsBackTimetableRowAndRevisionInDatabase()
    {
        await using var db = await TestDatabase.CreateAsync();
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        var failingAuditSink = new ThrowingAuditSink();

        var actorProvider = new StubActorProvider(new ActorContext(
            1, CycleCodes.Qualifiant, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Principal }));
        var service = new TimetableSaveService(
            db.Unit,
            store,
            new TimetableValidator(),
            new StubAcademicWriteGuard(isClosed: false),
            actorProvider,
            failingAuditSink);

        var doc = new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"),
                    TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2)),
            ],
        };

        var request = new TimetableSaveRequest(Year, CycleCodes.Qualifiant, doc);
        var result = await service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.AuditFailed, result.Status);
        Assert.False(result.Success);

        // Verify row was rolled back in SQLite
        TimetableDataRow? row = await store.GetAsync(Year, CycleCodes.Qualifiant);
        Assert.Null(row);

        // Verify audit log has no entries
        using DbContextLease lease = db.Scope.Lease();
        bool hasAudit = await lease.Context.AuditLog.AnyAsync(e => e.EntityId == $"{Year}:{CycleCodes.Qualifiant}");
        Assert.False(hasAudit);
    }

    [Fact]
    public async Task AuditSuccessCommitsBothTimetableDataRowAndAuditLogEntry()
    {
        await using var db = await TestDatabase.CreateAsync();
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        var auditSink = new EfTimetableAuditSink(db.Factory, db.Scope);

        var actorProvider = new StubActorProvider(new ActorContext(
            42, CycleCodes.Qualifiant, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Principal }));
        var service = new TimetableSaveService(
            db.Unit,
            store,
            new TimetableValidator(),
            new StubAcademicWriteGuard(isClosed: false),
            actorProvider,
            auditSink);

        var doc = new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"),
                    TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2)),
            ],
        };

        var request = new TimetableSaveRequest(Year, CycleCodes.Qualifiant, doc, ChangeSummary: "Initial save");
        var result = await service.SaveAsync(request);

        Assert.Equal(TimetableSaveStatus.Saved, result.Status);
        Assert.True(result.Success);
        Assert.Equal(1, result.CommittedRevision);
        Assert.False(string.IsNullOrWhiteSpace(result.CommittedGenerationId));

        // Verify database state
        TimetableDataRow? row = await store.GetAsync(Year, CycleCodes.Qualifiant);
        Assert.NotNull(row);
        Assert.Equal(1, row.Revision);
        Assert.Equal(result.CommittedGenerationId, row.GenerationId);

        // Verify audit log entry
        using DbContextLease lease = db.Scope.Lease();
        AuditLogEntry? entry = await lease.Context.AuditLog
            .FirstOrDefaultAsync(e => e.EntityId == $"{Year}:{CycleCodes.Qualifiant}");
        Assert.NotNull(entry);
        Assert.Equal(42L, entry.ActorUserId);
        Assert.Equal(AuditAction.Created, entry.Action);
        Assert.Equal("Timetable", entry.EntityType);
        Assert.Equal(CycleCodes.Qualifiant, entry.CycleCode);
        Assert.Contains("\"newRevision\":1", entry.AfterJson);
        Assert.Contains(result.CommittedGenerationId, entry.AfterJson);
    }

    [Fact]
    public async Task SuccessiveSavesAdvanceRevisionAndPreserveGenerationIdInRealDatabase()
    {
        await using var db = await TestDatabase.CreateAsync();
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        var auditSink = new EfTimetableAuditSink(db.Factory, db.Scope);

        var actorProvider = new StubActorProvider(new ActorContext(
            1, CycleCodes.Qualifiant, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Principal }));
        var service = new TimetableSaveService(
            db.Unit,
            store,
            new TimetableValidator(),
            new StubAcademicWriteGuard(isClosed: false),
            actorProvider,
            auditSink);

        var doc1 = new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"),
                    TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2)),
            ],
        };

        // First save -> revision 1
        var result1 = await service.SaveAsync(new TimetableSaveRequest(Year, CycleCodes.Qualifiant, doc1));
        Assert.Equal(TimetableSaveStatus.Saved, result1.Status);
        Assert.Equal(1, result1.CommittedRevision);
        string genId = result1.CommittedGenerationId!;

        // Second save -> revision 2
        var doc2 = new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("act-2", "T1", MathSubject, "TCSF-2", RoomIdentity.Create("R2"),
                    TimetableSpan.Create("الثلاثاء", DayPeriod.Morning, "H1", 2)),
            ],
        };

        var result2 = await service.SaveAsync(new TimetableSaveRequest(
            Year, CycleCodes.Qualifiant, doc2,
            ExpectedRevision: 1,
            ExpectedGenerationId: genId,
            ChangeSummary: "Moved to Tuesday"));

        Assert.Equal(TimetableSaveStatus.Saved, result2.Status);
        Assert.Equal(2, result2.CommittedRevision);
        Assert.Equal(genId, result2.CommittedGenerationId);

        // Verify in database
        TimetableDataRow? row = await store.GetAsync(Year, CycleCodes.Qualifiant);
        Assert.NotNull(row);
        Assert.Equal(2, row.Revision);
        Assert.Equal(genId, row.GenerationId);

        // Verify audit log has 2 entries (Created then Updated)
        using DbContextLease lease = db.Scope.Lease();
        List<AuditLogEntry> logs = await lease.Context.AuditLog
            .Where(e => e.EntityId == $"{Year}:{CycleCodes.Qualifiant}")
            .OrderBy(e => e.UtcAt)
            .ToListAsync();
        Assert.Equal(2, logs.Count);
        Assert.Equal(AuditAction.Created, logs[0].Action);
        Assert.Equal(AuditAction.Updated, logs[1].Action);
        Assert.Equal("{\"revision\":1}", logs[1].BeforeJson);
    }

    [Fact]
    public async Task EfTimetableDataStoreDirectConcurrencyProtections()
    {
        await using var db = await TestDatabase.CreateAsync();
        var store = new EfTimetableDataStore(db.Factory, db.Scope);

        // 1. Initial upsert creates row with revision 1 and valid generation ID
        await store.UpsertAsync(Year, CycleCodes.Qualifiant, "{}");
        TimetableDataRow? row = await store.GetAsync(Year, CycleCodes.Qualifiant);
        Assert.NotNull(row);
        Assert.Equal(1, row.Revision);
        Assert.True(Guid.TryParse(row.GenerationId, out _));
        string originalGenId = row.GenerationId;

        // 2. Upsert with mismatched expectedRevision throws
        await Assert.ThrowsAsync<TimetableConcurrencyException>(
            () => store.UpsertAsync(Year, CycleCodes.Qualifiant, "{}", expectedRevision: 99));

        // 3. Upsert with mismatched expectedGenerationId throws
        await Assert.ThrowsAsync<TimetableConcurrencyException>(
            () => store.UpsertAsync(Year, CycleCodes.Qualifiant, "{}", expectedRevision: 1, expectedGenerationId: "wrong-guid"));

        // 4. Upsert with matching revision and generation ID increments revision to 2 and preserves generation ID
        await store.UpsertAsync(Year, CycleCodes.Qualifiant, "{\"v\":2}", expectedRevision: 1, expectedGenerationId: originalGenId);
        row = await store.GetAsync(Year, CycleCodes.Qualifiant);
        Assert.NotNull(row);
        Assert.Equal(2, row.Revision);
        Assert.Equal(originalGenId, row.GenerationId);

        // 5. Upsert with newGenerationId (wholesale replacement) sets new generation ID
        string replacementGenId = Guid.NewGuid().ToString();
        await store.UpsertAsync(Year, CycleCodes.Qualifiant, "{\"v\":3}", expectedRevision: 2, expectedGenerationId: originalGenId, newGenerationId: replacementGenId);
        row = await store.GetAsync(Year, CycleCodes.Qualifiant);
        Assert.NotNull(row);
        Assert.Equal(3, row.Revision);
        Assert.Equal(replacementGenId, row.GenerationId);

        // 6. Delete row, then try to update with expectedRevision: 3 throws
        await store.DeleteAsync(Year, CycleCodes.Qualifiant);
        await Assert.ThrowsAsync<TimetableConcurrencyException>(
            () => store.UpsertAsync(Year, CycleCodes.Qualifiant, "{}", expectedRevision: 3));
    }

    [Fact]
    public async Task FetTimetableCommitterParticipatesInRevisionAdvancement()
    {
        await using var db = await TestDatabase.CreateAsync();
        var timetableStore = new EfTimetableDataStore(db.Factory, db.Scope);
        var teacherStore = new EfTeacherImportStore(db.Factory, db.Scope);

        var committer = new FetTimetableCommitter(
            timetableStore,
            teacherStore,
            db.Unit);

        ImportRow[] rows =
        [
            new ImportRow(1, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["teacher_raw"] = "Z 012345",
                ["day_ar"] = "الاثنين",
                ["period"] = "morning",
                ["slot_key"] = "H1",
                ["class_cycle"] = CycleCodes.Qualifiant,
                ["subject"] = "الرياضيات",
                ["subject_raw"] = "0019",
                ["students"] = "TCSF-1",
                ["class"] = "TCSF-1",
                ["room"] = "R1",
                ["activity_id"] = "1",
                ["tag"] = null,
            }),
        ];

        var review = new ImportReviewReport(
            ImportKind.FetTimetable,
            "sample.fet",
            rows.Length,
            rows.Length,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true);

        var context = new ImportContext(Year, "10401E", CycleCodes.Qualifiant, 7);
        var metadata = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["format"] = "fet+activities",
            ["source_kind"] = "massar",
            ["fet_version"] = "5.27.3-morocco",
            ["school_code"] = "10401E",
        };

        // First commit -> revision 1
        ImportCommitResult result1 = await committer.CommitAsync(rows, review, context, metadata, "HASH_1");
        Assert.Equal(ImportSaveState.FullySaved, result1.SaveState);

        TimetableDataRow? row1 = await timetableStore.GetAsync(Year, CycleCodes.Qualifiant);
        Assert.NotNull(row1);
        Assert.Equal(1, row1.Revision);
        string genId = row1.GenerationId;
        Assert.False(string.IsNullOrWhiteSpace(genId));

        // Second commit -> revision 2, genId preserved
        var replaceContext = context with { ChangesConfirmed = true };
        ImportCommitResult result2 = await committer.CommitAsync(rows, review, replaceContext, metadata, "HASH_2");
        Assert.Equal(ImportSaveState.FullySaved, result2.SaveState);

        TimetableDataRow? row2 = await timetableStore.GetAsync(Year, CycleCodes.Qualifiant);
        Assert.NotNull(row2);
        Assert.Equal(2, row2.Revision);
        Assert.Equal(genId, row2.GenerationId);
    }

    private sealed class ThrowingAuditSink : ITimetableAuditSink
    {
        public Task RecordAsync(
            ActorContext actor,
            string schoolYear,
            string cycleCode,
            int? previousRevision,
            int newRevision,
            string generationId,
            string? changedLessonsSummary,
            TimetableDocument document,
            bool isNew,
            CancellationToken ct = default)
        {
            throw new IOException("Simulated disk error while recording audit log.");
        }
    }

    private sealed class StubActorProvider : IActorProvider
    {
        public ActorContext Current { get; }

        public StubActorProvider(ActorContext actor)
        {
            Current = actor;
        }
    }

    private sealed class StubAcademicWriteGuard : IAcademicWriteGuard
    {
        private readonly bool _isClosed;

        public StubAcademicWriteGuard(bool isClosed)
        {
            _isClosed = isClosed;
        }

        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) =>
            _isClosed
                ? AcademicWriteDecision.Refused(AcademicWriteGuardErrorCodes.YearClosed, "Closed")
                : AcademicWriteDecision.Allowed;

        public string Require(AcademicWriteIntent intent)
        {
            if (_isClosed)
            {
                throw new BusinessRuleException("Closed", AcademicWriteGuardErrorCodes.YearClosed);
            }

            return CycleCodes.Qualifiant;
        }

        public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default)
        {
            if (_isClosed)
            {
                throw new BusinessRuleException("Closed", AcademicWriteGuardErrorCodes.YearClosed);
            }

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task IndependentContextsRejectStaleUpdateAndDelete()
    {
        await using var db = await TestDatabase.CreateAsync();
        var store = new EfTimetableDataStore(db.Factory);
        await store.UpsertAsync(Year, CycleCodes.Qualifiant, "first", expectedRevision: 0);
        await using var stale = db.Factory.CreateDbContext();
        TimetableDataRow row = await stale.TimetableData.SingleAsync();
        await store.UpsertAsync(Year, CycleCodes.Qualifiant, "second");
        row.DataJson = "stale";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        stale.Entry(row).State = EntityState.Deleted;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        await Assert.ThrowsAsync<TimetableConcurrencyException>(() =>
            store.UpsertAsync(Year, CycleCodes.Qualifiant, "duplicate", expectedRevision: 0));
        Assert.Equal("second", (await store.GetAsync(Year, CycleCodes.Qualifiant))!.DataJson);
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
                Path.GetTempPath(), "pencil2-timetable-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Cycle { Code = CycleCodes.Primary, LabelAr = "الابتدائي" },
                    new Cycle { Code = CycleCodes.Collegial, LabelAr = "الإعدادي" },
                    new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "التأهيلي" });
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
