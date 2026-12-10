using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>
/// DB-01 synthetic regression: normal teacher writes must save through the
/// asynchronous PostgreSQL year-lock path (<c>SaveChangesAsync</c>), which
/// acquires the shared advisory lock and re-reads <c>school_years</c> inside
/// the write transaction, instead of the synchronous cached-snapshot guard.
/// SQLite cannot exercise the advisory lock itself (the PostgreSQL
/// concurrency test owns that); this test proves the routing on a migrated
/// synthetic database by recording whether EF entered the sync or async
/// save pipeline.
/// </summary>
public sealed class TeacherYearLockRoutingTests
{
    private const string Year = "2025/2026";
    private const long ActorId = 7;

    [Fact]
    public async Task NormalTeacherWritesUseAsyncSavePath()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        EfTeacherRepository teachers = fixture.Teachers;

        fixture.Recorder.Reset();
        int id = teachers.Add(new Teacher
        {
            SchoolYear = Year,
            FullName = "DB01 routing teacher",
            Ppr = "DB01-1",
            Subject = "الرياضيات",
            FunctionCode = "E001",
        });
        Assert.True(id > 0);
        Assert.True(fixture.Recorder.AsyncSaves > 0, "Teacher Add must save asynchronously through the year-lock path.");
        Assert.Equal(0, fixture.Recorder.SyncSaves);

        Teacher loaded = Assert.Single(teachers.List(Year));
        loaded.Phone = "0612345678";
        fixture.Recorder.Reset();
        teachers.Update(loaded);
        Assert.True(fixture.Recorder.AsyncSaves > 0, "Teacher Update must save asynchronously through the year-lock path.");
        Assert.Equal(0, fixture.Recorder.SyncSaves);
        Assert.Equal("0612345678", teachers.Find(id)!.Phone);

        fixture.Recorder.Reset();
        teachers.SoftDelete(id);
        Assert.True(fixture.Recorder.AsyncSaves > 0, "Teacher SoftDelete must save asynchronously through the year-lock path.");
        Assert.Equal(0, fixture.Recorder.SyncSaves);
        Assert.Null(teachers.Find(id));

        await using (Pencil2DbContext verify = fixture.Factory.CreateDbContext())
        {
            Teacher deleted = await verify.Teachers.IgnoreQueryFilters().SingleAsync(t => t.Id == id);
            Assert.NotNull(deleted.DeletedAt);
        }

        teachers.Add(NewTeacher("DB01-2"));
        teachers.Add(NewTeacher("DB01-3"));
        fixture.Recorder.Reset();
        int deletedCount = teachers.SoftDeleteByYear(Year);
        Assert.Equal(2, deletedCount);
        Assert.True(fixture.Recorder.AsyncSaves > 0, "Teacher SoftDeleteByYear must save asynchronously through the year-lock path.");
        Assert.Equal(0, fixture.Recorder.SyncSaves);
        Assert.Empty(teachers.List(Year));
    }

    [Fact]
    public async Task TeacherWriteInsideAmbientUnitUsesAsyncSaveWithinTransaction()
    {
        await using Fixture fixture = await Fixture.CreateAsync();

        fixture.Recorder.Reset();
        int id = await fixture.Unit.ExecuteAsync(ct =>
        {
            int added = fixture.Teachers.Add(NewTeacher("DB01-UOW"), ct);
            return Task.FromResult(added);
        });

        Assert.True(id > 0);
        Assert.True(fixture.Recorder.AsyncSaves > 0, "Ambient-unit teacher write must save asynchronously through the year-lock path.");
        Assert.Equal(0, fixture.Recorder.SyncSaves);
        Assert.True(
            fixture.Recorder.AsyncSavesWithTransaction > 0,
            "Ambient-unit teacher write must enter the save pipeline inside the unit transaction so the year lock and the write share it.");
        Assert.NotNull(fixture.Teachers.Find(id));
    }

    [Fact]
    public async Task DuplicatePprStillMapsToBusinessRule()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        EfTeacherRepository teachers = fixture.Teachers;

        Assert.True(teachers.Add(NewTeacher("DB01-DUP")) > 0);
        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(
            () => Task.Run(() => teachers.Add(NewTeacher("DB01-DUP"))));
        Assert.Equal("DUPLICATE_PPR", error.Code);
    }

    private static Teacher NewTeacher(string ppr) => new()
    {
        SchoolYear = Year,
        FullName = "أستاذ " + ppr,
        Ppr = ppr,
    };

    private sealed class SaveModeRecorder : SaveChangesInterceptor
    {
        public int SyncSaves;
        public int AsyncSaves;
        public int AsyncSavesWithTransaction;

        public void Reset()
        {
            SyncSaves = 0;
            AsyncSaves = 0;
            AsyncSavesWithTransaction = 0;
        }

        public override InterceptionResult<int> SavingChanges(
            DbContextEventData eventData,
            InterceptionResult<int> result)
        {
            Interlocked.Increment(ref SyncSaves);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref AsyncSaves);
            if (eventData.Context?.Database.CurrentTransaction is not null)
            {
                Interlocked.Increment(ref AsyncSavesWithTransaction);
            }

            return new ValueTask<InterceptionResult<int>>(result);
        }
    }

    private sealed class FixedUser : ICurrentUser
    {
        public long? UserId => ActorId;

        public string? UserName => "db01-tests";
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 4, 12, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class RecordingFactory(
        DbContextOptions<Pencil2DbContext> options,
        TimeProvider clock,
        ICurrentUser currentUser,
        Func<ISchoolYearCalendarSnapshot?> snapshotAccessor,
        SaveModeRecorder recorder) : IDbContextFactory<Pencil2DbContext>
    {
        public SaveModeRecorder Recorder => recorder;

        public Pencil2DbContext CreateDbContext() => new(options, clock, currentUser, snapshotAccessor);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _dbPath;

        private Fixture(string dbPath, RecordingFactory factory, AmbientDbScope scope)
        {
            _dbPath = dbPath;
            Factory = factory;
            Scope = scope;
            Recorder = factory.Recorder;
            Teachers = new EfTeacherRepository(factory, scope);
            Unit = new EfUnitOfWork(scope);
        }

        public RecordingFactory Factory { get; }

        public AmbientDbScope Scope { get; }

        public SaveModeRecorder Recorder { get; }

        public EfTeacherRepository Teachers { get; }

        public EfUnitOfWork Unit { get; }

        public static async Task<Fixture> CreateAsync()
        {
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-teacher-yearlock-" + Guid.NewGuid().ToString("N") + ".db");
            var clock = new FixedClock();
            var user = new FixedUser();
            var recorder = new SaveModeRecorder();
            var audit = new AuditSaveChangesInterceptor(clock, user);
            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .AddInterceptors(
                    recorder,
                    new SqlitePragmaInterceptor(() => null, encryptionEnabled: false),
                    audit)
                .Options;
            var factory = new RecordingFactory(
                options, clock, user, () => PermissiveSchoolYearCalendarSnapshot.Instance, recorder);

            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.Add(new Cycle { Code = "C", LabelAr = "C", IsActive = true });
                await context.SaveChangesAsync();
            }

            var scope = new AmbientDbScope(factory);
            return new Fixture(dbPath, factory, scope);
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(_dbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = _dbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
