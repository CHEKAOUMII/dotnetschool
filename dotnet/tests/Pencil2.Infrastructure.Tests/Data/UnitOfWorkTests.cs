using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>Task 10: unit-of-work leasing, nested joins and audit rollback on a real SQLCipher file.</summary>
public sealed class UnitOfWorkTests
{
    private const string Year = "2025-2026";
    private const string CycleCode = "C";

    [Fact]
    public async Task TwoRepositoryWritesInOneUnitRollBackTogether()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var settings = new EfSettingsStore(db.Factory, db.Scope);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.Unit.ExecuteAsync(async ct =>
            {
                await students.InsertAsync(NewStudent("UOW-ROLLBACK"), ct);
                await settings.SetAsync("uow-theme", "dark", ct);
                throw new InvalidOperationException("forced failure");
            }));

        Assert.Null(await students.GetByCodeAsync("UOW-ROLLBACK", Year, CycleCode));
        Assert.Null(await settings.GetAsync("uow-theme"));
    }

    [Fact]
    public async Task SecondRepositoryWriteFailureRollsBackTheFirstWrite()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            db.Unit.ExecuteAsync(async ct =>
            {
                await students.InsertAsync(NewStudent("UOW-DUP"), ct);
                await students.InsertAsync(NewStudent("UOW-DUP"), ct);
            }));

        Assert.Null(await students.GetByCodeAsync("UOW-DUP", Year, CycleCode));
    }

    [Fact]
    public async Task NestedUnitJoinsTheOuterTransaction()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var settings = new EfSettingsStore(db.Factory, db.Scope);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.Unit.ExecuteAsync(async ct =>
            {
                await students.InsertAsync(NewStudent("UOW-OUTER"), ct);

                await db.Unit.ExecuteAsync(async innerCt =>
                {
                    await students.InsertAsync(NewStudent("UOW-INNER"), innerCt);
                    await settings.SetAsync("uow-inner", "1", innerCt);
                }, ct);

                // The nested unit's writes are visible inside the outer unit but
                // must not have been committed by the nested call.
                Assert.NotNull(await students.GetByCodeAsync("UOW-INNER", Year, CycleCode, ct));
                throw new InvalidOperationException("outer failure");
            }));

        Assert.Null(await students.GetByCodeAsync("UOW-OUTER", Year, CycleCode));
        Assert.Null(await students.GetByCodeAsync("UOW-INNER", Year, CycleCode));
        Assert.Null(await settings.GetAsync("uow-inner"));
    }

    [Fact]
    public async Task UnitCommitsWhenWorkCompletes()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var settings = new EfSettingsStore(db.Factory, db.Scope);

        await db.Unit.ExecuteAsync(async ct =>
        {
            await students.InsertAsync(NewStudent("UOW-COMMIT"), ct);
            await settings.SetAsync("uow-commit", "yes", ct);
        });

        Assert.NotNull(await students.GetByCodeAsync("UOW-COMMIT", Year, CycleCode));
        Assert.Equal("yes", await settings.GetAsync("uow-commit"));
    }

    [Fact]
    public async Task SequentialRepositoryReadsShareOneEncryptedConnection()
    {
        int opens = 0;
        await using TestDatabase db = await TestDatabase.CreateAsync(onConnectionOpened: () => opens++);
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        var settings = new EfSettingsStore(db.Factory, db.Scope);
        await students.InsertAsync(NewStudent("READ-SCOPE"));
        await settings.SetAsync("read-scope", "active");
        opens = 0;

        var (student, setting) = await db.Scope.ReadAsync(async ct =>
        {
            Assert.False(db.Scope.HasActiveUnit);
            return (await students.GetByCodeAsync("READ-SCOPE", Year, CycleCode, ct),
                await settings.GetAsync("read-scope", ct));
        });

        Assert.NotNull(student);
        Assert.Equal("active", setting);
        Assert.Equal(1, opens);
        Assert.NotNull(await students.GetByCodeAsync("READ-SCOPE", Year, CycleCode));
        Assert.Equal(2, opens);
    }

    [Fact]
    public async Task WithoutAUnitEachOperationStillCommitsOnItsOwn()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);

        await students.InsertAsync(NewStudent("UOW-STANDALONE"));
        Assert.NotNull(await students.GetByCodeAsync("UOW-STANDALONE", Year, CycleCode));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.Unit.ExecuteAsync(_ => throw new InvalidOperationException("forced failure")));

        // A failed unit must not leave the ambient scope behind for later calls.
        await students.InsertAsync(NewStudent("UOW-AFTER"));
        Assert.NotNull(await students.GetByCodeAsync("UOW-AFTER", Year, CycleCode));
    }

    private static async Task<long> SeedDirecteurAsync(TestDatabase db)
    {
        await using Pencil2DbContext context = db.Factory.CreateDbContext();
        var directeur = new UserAccount
        {
            Name = "directeur",
            FullName = "Directeur",
            Email = null,
            Role = Roles.Directeur,
            PasswordHash = "seed-hash",
            Disabled = false,
            Revision = 0,
        };
        context.Users.Add(directeur);
        await context.SaveChangesAsync();
        return directeur.Id;
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    [Fact]
    public async Task UserAdminCreateJoinsTheOuterUnit()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        long directeurId = await SeedDirecteurAsync(db);
        var store = new EfUserAdminStore(db.Factory, TimeProvider.System, db.Scope, db.Unit);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.Unit.ExecuteAsync(async ct =>
            {
                await store.CreateAsync(
                    new NewUserAccount("Joined User", "joined-user", Roles.Specialiste, "joined@example.com"),
                    "joined-hash",
                    directeurId,
                    ct);
                throw new InvalidOperationException("forced failure");
            }));

        Assert.DoesNotContain(await store.ListAsync(), u => u.Name == "joined-user");
    }

    [Fact]
    public async Task UserAdminCreateHashesBeforeOpeningTheUnit()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        long directeurId = await SeedDirecteurAsync(db);
        var unit = new TrackingUnitOfWork();
        var hasher = new TrackingPasswordHasher(unit);
        var store = new EfUserAdminStore(db.Factory, TimeProvider.System, db.Scope, unit);
        var service = new UserAdminService(
            store,
            new StubActorProvider(new ActorContext(directeurId, CycleCode, new HashSet<string> { Roles.Directeur })),
            hasher: hasher);

        long id = await service.CreateAsync(new CreateUserRequest(
            "Hash User", "hash-user", Roles.Specialiste, "Secret123!", "hash@example.com"));

        Assert.True(id > 0);
        Assert.Equal(1, hasher.HashCalls);
        Assert.False(hasher.HashedInsideUnit);
        Assert.Equal(1, unit.Executions);
    }

    [Fact]
    public async Task AuditRowsRollBackWithTheUnit()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var settings = new EfSettingsStore(db.Factory, db.Scope);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.Unit.ExecuteAsync(async ct =>
            {
                await settings.SetAsync("uow-audited", "value", ct);
                throw new InvalidOperationException("forced failure");
            }));

        await using Pencil2DbContext verify = db.Factory.CreateDbContext();
        Assert.Null(await verify.Settings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == "uow-audited"));
        Assert.Equal(0, await verify.AuditLog.AsNoTracking()
            .CountAsync(a => a.EntityType == nameof(SettingRow) && a.EntityId == "uow-audited"));
    }

    private static Student NewStudent(string code) => new()
    {
        Code = code,
        FullName = "Unit Student " + code,
        SchoolYear = Year,
        CycleCode = CycleCode,
        Section = "S1",
        Level = "1",
        SchoolName = "Unit School",
    };

    /// <summary>Records whether hashing ran while the fake unit was open.</summary>
    private sealed class TrackingPasswordHasher(TrackingUnitOfWork unit) : IPasswordHasher
    {
        public int HashCalls { get; private set; }

        public bool HashedInsideUnit { get; private set; }

        public string Hash(string password)
        {
            HashCalls++;
            HashedInsideUnit = unit.InUnit;
            return "tracked-hash";
        }

        public bool Verify(string password, string? storedHash) => false;

        public bool NeedsRehash(string? storedHash) => false;
    }

    private sealed class TrackingUnitOfWork : IUnitOfWork
    {
        public int Executions { get; private set; }

        public bool InUnit { get; private set; }

        public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            Executions++;
            InUnit = true;
            try
            {
                await work(ct);
            }
            finally
            {
                InUnit = false;
            }
        }

        public async Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            Executions++;
            InUnit = true;
            try
            {
                return await work(ct);
            }
            finally
            {
                InUnit = false;
            }
        }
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

        public static async Task<TestDatabase> CreateAsync(Action? onConnectionOpened = null)
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-uow-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(dbPath, () =>
            {
                onConnectionOpened?.Invoke();
                return (byte[])key.Clone();
            }, true);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.Add(new Cycle { Code = CycleCode, LabelAr = CycleCode });
                context.EducationLevels.Add(
                    new EducationLevel { LevelCode = "L1", CycleCode = CycleCode, LabelAr = "L1" });
                context.Sections.Add(new Section
                {
                    SectionCode = "S1",
                    RawName = "S1",
                    NormalizedName = "s1",
                    CycleCode = CycleCode,
                    LevelCode = "L1",
                    SchoolYear = Year,
                });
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
