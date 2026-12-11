using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

public sealed class PostgresLiveIntegrationTests
{
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    [Fact]
    public async Task EnsureCreatedCreatesSchemaWithDeterministicCCollation()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync();
        if (env is null)
        {
            return;
        }

        await using Pencil2DbContext db = env.Factory.CreateDbContext();
        Assert.True(await db.Database.CanConnectAsync());

        await db.Database.OpenConnectionAsync();
        try
        {
            await using DbCommand collationCmd = db.Database.GetDbConnection().CreateCommand();
            collationCmd.CommandText =
                "SELECT datcollate, datctype FROM pg_database WHERE datname = current_database();";
            await using DbDataReader reader = await collationCmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("C", reader.GetString(0));
            Assert.Equal("C", reader.GetString(1));
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        await db.Database.OpenConnectionAsync();
        try
        {
            await using DbCommand tableCmd = db.Database.GetDbConnection().CreateCommand();
            tableCmd.CommandText = """
                SELECT COUNT(*)
                FROM information_schema.tables
                WHERE table_schema = 'public'
                  AND table_name IN ('students', 'users', 'absences', 'audit_log', 'school_years');
                """;
            long count = Convert.ToInt64(
                await tableCmd.ExecuteScalarAsync(),
                System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(5L, count);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    [Fact]
    public async Task EfUserCredentialStoreFindsUsersCaseInsensitivelyOnPostgreSql()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync();
        if (env is null)
        {
            return;
        }

        long userId;
        await using (Pencil2DbContext seed = env.Factory.CreateDbContext())
        {
            var user = new UserAccount
            {
                Name = "Director.Atlas",
                Email = "Director.Atlas@School.MA",
                Role = "admin",
                PasswordHash = "scrypt$test",
                Disabled = false,
                MustChangePassword = false,
                CreatedAt = DateTime.UtcNow,
            };
            seed.Users.Add(user);
            await seed.SaveChangesAsync();
            userId = user.Id;
        }

        var store = new EfUserCredentialStore(env.Factory, TimeProvider.System);

        UserCredential? byLowerName = await store.FindByNameAsync("director.atlas");
        Assert.NotNull(byLowerName);
        Assert.Equal(userId, byLowerName.Id);
        Assert.Equal("Director.Atlas", byLowerName.Name);

        UserCredential? byUpperEmail = await store.FindByNameAsync("  DIRECTOR.ATLAS@SCHOOL.MA ");
        Assert.NotNull(byUpperEmail);
        Assert.Equal(userId, byUpperEmail.Id);
    }

    [Fact]
    public async Task EfStudentRepositorySearchUsesILikeAndDisplayNamesWorkOnPostgreSql()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync();
        if (env is null)
        {
            return;
        }

        await using (Pencil2DbContext seed = env.Factory.CreateDbContext())
        {
            seed.Cycles.Add(new Cycle
            {
                Code = CycleCodes.Collegial,
                LabelAr = "الثانوي الإعدادي",
                IsActive = true,
            });
            await seed.SaveChangesAsync();
        }

        var repo = new EfStudentRepository(env.Factory);
        await repo.InsertAsync(new Student
        {
            Code = "M130042AbC",
            FullName = "Sara Bennani",
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
            Section = "1AC-1",
            Level = "1AC",
            Status = StudentStatus.Active,
            RegistrationType = "new",
        });

        IReadOnlyList<Student> found = await repo.SearchAsync(
            "2025/2026",
            CycleCodes.Collegial,
            name: string.Empty,
            className: string.Empty,
            code: "m130042abc");

        Student match = Assert.Single(found);
        Assert.Equal("M130042AbC", match.Code);

        IReadOnlyList<(string Code, string Name)> displayNames = await repo.ListDisplayNamesAsync(
            ["m130042abc"],
            "2025/2026",
            CycleCodes.Collegial);

        (string Code, string Name) display = Assert.Single(displayNames);
        Assert.Equal("M130042AbC", display.Code);
        Assert.Equal("Sara Bennani", display.Name);
    }

    [Fact]
    public async Task EfStudentListPageStoreQuotedAliasesWorkOnPostgreSql()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync();
        if (env is null)
        {
            return;
        }

        await using (Pencil2DbContext seed = env.Factory.CreateDbContext())
        {
            seed.Cycles.Add(new Cycle
            {
                Code = CycleCodes.Collegial,
                LabelAr = "الثانوي الإعدادي",
                IsActive = true,
            });
            await seed.SaveChangesAsync();
        }

        var repo = new EfStudentRepository(env.Factory);
        await repo.InsertAsync(new Student
        {
            Code = "M20001",
            FullName = "Amine Idrissi",
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
            Section = "2AC-1",
            Level = "2AC",
            Status = StudentStatus.Active,
            RegistrationType = "new",
        });

        var pageStore = new EfStudentListPageStore(env.Factory);
        StudentListScopeReadResult result = await pageStore.ReadAsync(new StudentListScopeRead(
            "2025/2026",
            CycleCodes.Collegial,
            ClassName: string.Empty,
            Page: 1,
            PageSize: 25,
            DatabasePage: true));

        Assert.Equal(1, result.Total);
        Assert.Single(result.Rows);
        Assert.True(result.Choices.FirstStoredLevelBySection.TryGetValue("2AC-1", out string? storedLevel));
        Assert.Equal("2AC", storedLevel);
    }

    [Fact]
    public async Task EfAbsenceRepositoryAnalyticsRunsInRepeatableReadSnapshotOnPostgreSql()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync();
        if (env is null)
        {
            return;
        }

        await using (Pencil2DbContext seed = env.Factory.CreateDbContext())
        {
            seed.Cycles.Add(new Cycle
            {
                Code = CycleCodes.Collegial,
                LabelAr = "الثانوي الإعدادي",
                IsActive = true,
            });
            await seed.SaveChangesAsync();
        }

        var studentRepo = new EfStudentRepository(env.Factory);
        await studentRepo.InsertAsync(new Student
        {
            Code = "M30001",
            FullName = "Kenza Tazi",
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
            Section = "3AC-1",
            Level = "3AC",
            Status = StudentStatus.Active,
            RegistrationType = "new",
        });

        var absenceRepo = new EfAbsenceRepository(env.Factory);
        await absenceRepo.UpsertAsync(new Absence
        {
            StudentCode = "M30001",
            Month = "2025-10",
            AbsenceType = AbsenceType.Unjustified,
            Hours = 4,
            Days = 1,
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
        });

        AbsenceAnalyticsDto analytics = await absenceRepo
            .GetAnalyticsAsync("2025/2026", CycleCodes.Collegial)
            ;

        Assert.Equal(4d, analytics.Stats.TotalHours);
        Assert.Single(analytics.StudentAbsenceHours);
        Assert.Equal(4d, analytics.StudentAbsenceHours[0]);
    }

    [Fact]
    public async Task PostgresAdvisoryLocksBlockAndGuaranteePostLockCommittedReads()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync();
        if (env is null)
        {
            return;
        }

        await using Pencil2DbContext dbWriter = env.Factory.CreateDbContext();
        await using Pencil2DbContext dbReader = env.Factory.CreateDbContext();

        await using IDbContextTransaction writerTx = await dbWriter.Database.BeginTransactionAsync();
        await PostgresAdvisoryLocks.AcquireExclusiveYearLockAsync(dbWriter, "2025/2026");

        var readerStartedTx = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<SchoolYearState?> readerTask = Task.Run(async () =>
        {
            await using IDbContextTransaction readerTx = await dbReader.Database
                .BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted)
                ;
            readerStartedTx.SetResult();

            // Must block until writer commits and releases the exclusive year lock.
            await PostgresAdvisoryLocks.AcquireSharedYearLockAsync(dbReader, "2025/2026");

            // Post-lock read under ReadCommitted must observe writer's committed row.
            SchoolYearRow? row = await dbReader.SchoolYears
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.SchoolYear == "2025/2026")
                ;

            await readerTx.CommitAsync();
            return row?.State;
        });

        await readerStartedTx.Task;
        Task completedEarly = await Task.WhenAny(readerTask, Task.Delay(250));
        Assert.NotSame(readerTask, completedEarly);
        Assert.False(readerTask.IsCompleted);

        dbWriter.SchoolYears.Add(new SchoolYearRow
        {
            SchoolYear = "2025/2026",
            State = SchoolYearState.Closed,
            StartDate = new DateOnly(2025, 8, 1),
            EndDate = new DateOnly(2026, 7, 31),
            ClosedAt = new DateTime(2025, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        });
        await dbWriter.SaveChangesAsync();
        await writerTx.CommitAsync();

        SchoolYearState? observedState = await readerTask;
        Assert.Equal(SchoolYearState.Closed, observedState);

        // Verify ClosedYearBackstop re-reads school_years post-lock even with a permissive cached snapshot.
        var fixedClock = new FixedTimeProvider(new DateTimeOffset(2025, 10, 15, 12, 0, 0, TimeSpan.Zero));
        Pencil2DbContextFactory guardedFactory = env.CreateFactory(
            clock: fixedClock,
            snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);

        await using Pencil2DbContext guardedDb = guardedFactory.CreateDbContext();
        guardedDb.Students.Add(new Student
        {
            Code = "M-BLOCKED",
            FullName = "Blocked Student",
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
            Level = "1AC",
            Status = StudentStatus.Active,
            RegistrationType = "new",
        });

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => guardedDb.SaveChangesAsync());
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
    }

    [Fact]
    public async Task EfUnitOfWorkExecuteImmediateAsyncUsesSerializableIsolationAndHandlesRollback()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync();
        if (env is null)
        {
            return;
        }

        var scope = new AmbientDbScope(env.Factory);
        var unit = new EfUnitOfWork(scope);

        string isolationLevel = await unit.ExecuteImmediateAsync(async ct =>
        {
            await using DbContextLease lease = scope.Lease();
            Pencil2DbContext db = lease.Context;
            Assert.NotNull(db.Database.CurrentTransaction);

            await using DbCommand cmd = db.Database.GetDbConnection().CreateCommand();
            cmd.Transaction = db.Database.CurrentTransaction.GetDbTransaction();
            cmd.CommandText = "SHOW transaction_isolation;";
            string? level = Convert.ToString(
                await cmd.ExecuteScalarAsync(ct),
                System.Globalization.CultureInfo.InvariantCulture);

            db.Settings.Add(new SettingRow { Key = "pg.immediate.commit", Value = "ok" });
            await db.SaveChangesAsync(ct);
            return level ?? string.Empty;
        });

        Assert.Equal("serializable", isolationLevel, ignoreCase: true);

        await using (Pencil2DbContext verify = env.Factory.CreateDbContext())
        {
            SettingRow? committed = await verify.Settings
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == "pg.immediate.commit")
                ;
            Assert.NotNull(committed);
            Assert.Equal("ok", committed.Value);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unit.ExecuteImmediateAsync<int>(async ct =>
            {
                await using DbContextLease lease = scope.Lease();
                Pencil2DbContext db = lease.Context;
                db.Settings.Add(new SettingRow { Key = "pg.immediate.rollback", Value = "should-not-persist" });
                await db.SaveChangesAsync(ct);
                throw new InvalidOperationException("forced rollback");
            }));

        Assert.True(unit.LastDataTransactionRolledBack);

        await using (Pencil2DbContext verifyRollback = env.Factory.CreateDbContext())
        {
            SettingRow? rolledBack = await verifyRollback.Settings
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == "pg.immediate.rollback")
                ;
            Assert.Null(rolledBack);
        }
    }
}
