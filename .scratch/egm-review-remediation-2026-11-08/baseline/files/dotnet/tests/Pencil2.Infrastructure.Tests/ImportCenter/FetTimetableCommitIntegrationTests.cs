using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class FetTimetableCommitIntegrationTests
{
    private const string SchoolYear = "2025/2026";
    private const long ActorId = 51;
    private const string Institution = "10401E";

    private sealed class TestClock : TimeProvider
    {
        public static readonly TestClock Instance = new();
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 15, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task CommittedDocumentIsReadBackAsStaffLessons()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var teacherStore = new EfTeacherImportStore(db.Factory, db.Scope);
        var timetableStore = new EfTimetableDataStore(db.Factory, db.Scope);
        int teacherId = await teacherStore.AddAsync(new Teacher
        {
            SchoolYear = SchoolYear,
            FullName = "مريم العلمي",
            Cin = "Z12345",
            Source = "agent_xml",
        });
        var committer = new FetTimetableCommitter(
            timetableStore, teacherStore, db.Unit, TestClock.Instance);
        ImportRow[] rows = [Row()];
        ImportContext context = Context();

        ImportCommitResult result = await committer.CommitAsync(
            rows, Review(rows), context, Metadata(), "HASH");

        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
        var reader = new JsonStaffTimetableReader(db.Factory);
        IReadOnlyList<StaffLesson> lessons = await reader.GetTeacherLessonsAsync(
            teacherId, "مريم العلمي", SchoolYear, CycleCodes.Qualifiant);
        StaffLesson lesson = Assert.Single(lessons);
        Assert.Equal(DayOfWeek.Monday, lesson.Day);
        Assert.Equal(DayPeriod.Morning, lesson.Period);
        Assert.Equal("H1", lesson.SlotKey);
        Assert.Equal("الرياضيات", lesson.Subject);
        Assert.Equal("TCSF-1:G1", lesson.Section);
    }

    [Fact]
    public async Task PipelineAuditFailureRollsBackTheTimetableWrite()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var teacherStore = new EfTeacherImportStore(db.Factory, db.Scope);
        var timetableStore = new EfTimetableDataStore(db.Factory, db.Scope);
        var committer = new FetTimetableCommitter(
            timetableStore, teacherStore, db.Unit, TestClock.Instance);
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            [new PassingFetValidator()],
            [committer],
            new StubActorProvider(Writer()),
            auditSink: new ThrowingAuditSink(),
            unitOfWork: db.Unit,
            clock: TestClock.Instance);
        ImportRow[] rows = [Row()];
        ImportReviewReport review = Review(rows);
        ImportContext context = Context();
        ImportStageToken stage = pipeline.RegisterStageForTesting(
            ImportKind.FetTimetable, review.FileName, rows, review, context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CommitAsync(stage));

        Assert.Null(await timetableStore.GetAsync(SchoolYear, CycleCodes.Qualifiant));
    }

    private static ImportRow Row() =>
        new(1, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["teacher_raw"] = "Z 012345",
            ["day_ar"] = "الاثنين",
            ["period"] = "morning",
            ["slot_key"] = "H1",
            ["class_cycle"] = CycleCodes.Qualifiant,
            ["subject"] = "الرياضيات",
            ["subject_raw"] = "0019",
            ["students"] = "TCSF-1:G1",
            ["students_all"] = "TCSF-1:G1",
            ["class"] = "TCSF-1",
            ["room"] = "قاعة 1",
            ["activity_id"] = "201",
            ["tag"] = null,
        });

    private static ImportContext Context() =>
        new(SchoolYear, Institution, CycleCodes.Qualifiant, ActorId);

    private static ImportReviewReport Review(ImportRow[] rows) =>
        new(
            ImportKind.FetTimetable,
            "sample.fet",
            rows.Length,
            rows.Length,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true);

    private static Dictionary<string, string?> Metadata() =>
        new(StringComparer.Ordinal)
        {
            ["format"] = "fet",
            ["source_kind"] = "fet",
            ["fet_version"] = "7.10.1",
            ["school_code"] = Institution,
        };

    private static ActorContext Writer() =>
        new(ActorId, CycleCodes.Qualifiant,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Supervisor });

    private sealed class PassingFetValidator : IImportValidator
    {
        public ImportKind Kind => ImportKind.FetTimetable;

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

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class FixedUser : ICurrentUser
    {
        public long? UserId => ActorId;

        public string? UserName => "fet-import-tests";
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
                Environment.CurrentDirectory, $"fet-commit-{Guid.NewGuid():N}.db");
            var factory = new Pencil2DbContextFactory(
                dbPath, () => (byte[])key.Clone(), true, TimeProvider.System, new FixedUser());

            try
            {
                await using Pencil2DbContext context = factory.CreateDbContext();
                await context.Database.MigrateAsync();
                context.Cycles.Add(new Cycle
                {
                    Code = CycleCodes.Qualifiant,
                    LabelAr = "ثانوي تأهيلي",
                    IsActive = true,
                });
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
