using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Persistence;
using Xunit;

namespace Pencil2.Server.Tests;

/// <summary>
/// Opt-in Phase 2 acceptance on PostgreSQL 19. Set <see cref="Phase2PostgreSqlAcceptanceFixture.ConnectionStringVariable"/>
/// to an administrator connection string. Each run creates and drops a database named
/// <c>pencil2_phase2_</c> plus a GUID, seeds only synthetic rows, and never opens a deployed server.
/// When the variable is unset, the tests are skipped unless required mode
/// (<see cref="PostgreSqlRequiredMode.EnvVar"/>=1, as in the CI <c>postgres19</c> job) is on,
/// in which case the fixture fails explicitly instead of skipping (DB-04).
/// </summary>
public sealed class Phase2PostgreSqlAcceptanceTests : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    private readonly Phase2PostgreSqlAcceptanceFixture _fixture;

    public Phase2PostgreSqlAcceptanceTests(Phase2PostgreSqlAcceptanceFixture fixture)
    {
        _fixture = fixture;
    }

    [PostgreSql19Fact]
    public async Task ImportFenceStaysLockedUntilCommitAndRejectsAnExpiredWorker()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(_fixture.Session);
        var clock = new LeaseClock();
        var manager = new DbImportLeaseManager(new LeaseContextFactory(session), clock);
        const long attemptId = 70001;
        ImportLeaseResponse lease = await manager.AcquireLeaseAsync(
            attemptId, session.PrincipalUserId, CycleCodes.Collegial, session.CurrentSchoolYear,
            "massar-roster", TimeSpan.FromMinutes(2));
        await using var data = session.CreateDbContext();
        await using (var transaction = await data.Database.BeginTransactionAsync())
        {
            Assert.True(await manager.VerifyAndLockFencingTokenInTransactionAsync(
                data.Database.GetDbConnection(), transaction.GetDbTransaction(), attemptId,
                lease.FencingToken, session.PrincipalUserId, CycleCodes.Collegial, session.CurrentSchoolYear));

            // A second connection cannot take the fence even after wall-clock expiry.
            clock.Advance(TimeSpan.FromMinutes(3));
            await using var recovery = session.CreateOperationalDbContext();
            PostgresException blocked = await Assert.ThrowsAsync<PostgresException>(() =>
                recovery.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM public.server_import_attempt_fences WHERE attempt_id = {attemptId} FOR UPDATE NOWAIT"));
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, blocked.SqlState);
            await transaction.CommitAsync();
        }

        Assert.True(await manager.FenceAndMarkExpiredAttemptInterruptedAsync(attemptId));
        await using var retry = await data.Database.BeginTransactionAsync();
        Assert.False(await manager.VerifyAndLockFencingTokenInTransactionAsync(
            data.Database.GetDbConnection(), retry.GetDbTransaction(), attemptId, lease.FencingToken,
            session.PrincipalUserId, CycleCodes.Collegial, session.CurrentSchoolYear));
    }

    private sealed class LeaseContextFactory(Phase2AcceptanceSession session) : IDbContextFactory<ServerOperationalDbContext>
    {
        public ServerOperationalDbContext CreateDbContext() => session.CreateOperationalDbContext();
    }

    private sealed class LeaseClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan elapsed) => _now += elapsed;
    }

    [PostgreSql19Fact]
    public async Task PostgreSql19LostResponseAfterCommittedAbsenceWriteReplaysOriginalResponseAndOneAudit()
    {
        Phase2AcceptanceSession session = _fixture.Session
            ?? throw new InvalidOperationException("The PostgreSQL acceptance fixture did not initialize.");

        await Phase2AcceptanceScenarios.AssertLostResponseReplaysSingleAbsenceMutationAsync(
            session,
            nonSundayDaysBack: 0);
    }

    [PostgreSql19Fact]
    public async Task PostgreSql19OverlappingOfficeSessionsIsolateActorContextAndAbsenceData()
    {
        Phase2AcceptanceSession session = _fixture.Session
            ?? throw new InvalidOperationException("The PostgreSQL acceptance fixture did not initialize.");

        await Phase2AcceptanceScenarios.AssertOverlappingOfficesStayIsolatedAsync(
            session,
            nonSundayDaysBack: 1);
    }

    [PostgreSql19Fact]
    public async Task PostgreSql19WritesSchoolIdentityAndInspectorsThroughTheServer()
    {
        Phase2AcceptanceSession session = _fixture.Session
            ?? throw new InvalidOperationException("The PostgreSQL acceptance fixture did not initialize.");
        using HttpClient http = session.CreateHttpClient(null);
        var client = new Pencil2HttpPilotClient(http);
        await client.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        string year = session.CurrentSchoolYear;
        client.SetDestination(CycleCodes.Collegial, year);

        long configVersion = (await client.GetSettingsBootstrapAsync()).ConfigVersion;
        SchoolIdentityResponse first = await client.GetSchoolIdentityAsync();
        SchoolIdentity existing = first.Identity;
        SchoolIdentityUpdateRequest update = new(first.Revision, new SchoolIdentitySaveCommand
        {
            Country = existing.Country, Ministry = existing.Ministry, Academy = "أكاديمية اصطناعية",
            Directorate = "مديرية اصطناعية", SchoolName = "مؤسسة اختبار PostgreSQL", SchoolCode = "SYN-001",
            City = "مدينة اصطناعية", DirectorName = existing.DirectorName, DirectorTitle = existing.DirectorTitle,
            Commune = existing.Commune, FooterText = existing.FooterText,
            MinistryLogoBase64 = existing.MinistryLogoBase64, MinistryLogoScale = existing.MinistryLogoScale,
            LogoBase64 = existing.LogoBase64, LogoScale = existing.LogoScale,
            SealBase64 = existing.SealBase64, SealScale = existing.SealScale,
        });
        string operationId = Guid.NewGuid().ToString();
        SchoolIdentityResponse saved = await client.SaveSchoolIdentityAsync(update, operationId);
        Assert.Equal(update.Change.SchoolName, saved.Identity.SchoolName);
        Assert.NotEqual(first.Revision, saved.Revision);
        Assert.Equal(saved, await client.SaveSchoolIdentityAsync(update, operationId));
        Assert.Equal(configVersion + 1, (await client.GetSettingsBootstrapAsync()).ConfigVersion);

        var inspector = new Inspector { SchoolYear = year, FirstName = "محمد", LastName = "اصطناعي", Specialty = "الرياضيات" };
        string addOperation = Guid.NewGuid().ToString();
        Inspector entry = Assert.IsType<Inspector>((await client.SaveInspectorAsync(inspector, addOperation)).Saved);
        Assert.Equal(entry.Id, (await client.SaveInspectorAsync(inspector, addOperation)).Saved?.Id);
        Assert.Contains("الرياضيات", await client.GetInspectorSpecialtiesAsync(year));
        Assert.Equal(entry.Id, Assert.Single((await client.QueryInspectorsAsync(new(year, "اصطناعي", null, null))).Rows).Inspector.Id);
        Assert.True((await client.GetInspectorStatsAsync(year)).Total > 0);
        Assert.True(await client.RemoveInspectorAsync(new(year, entry.Id), Guid.NewGuid().ToString()));
        Assert.Empty((await client.QueryInspectorsAsync(new(year, "اصطناعي", null, null))).Rows);
        await client.LogoutAsync();
    }

    [PostgreSql19Fact]
    public async Task PostgreSql19RoomTimetableOnlyReturnsActivitiesInTheSelectedCycle()
    {
        Phase2AcceptanceSession session = _fixture.Session
            ?? throw new InvalidOperationException("The PostgreSQL acceptance fixture did not initialize.");
        await using (Pencil2DbContext db = session.CreateDbContext())
        {
            db.TimetableData.AddRange(
                RoomTimetable(session.CurrentSchoolYear, CycleCodes.Collegial, "collegial-room-activity", "Lab 1"),
                RoomTimetable(session.CurrentSchoolYear, CycleCodes.Qualifiant, "qualifiant-room-activity", " lab   1 "));
            await db.SaveChangesAsync();
        }

        using HttpClient http = session.CreateHttpClient(null);
        Pencil2HttpPilotClient client = new(http);
        LoginResponse login = await client.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword));
        try
        {
            client.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);
            Assert.True((await client.GetSettingsBootstrapAsync()).SupportsTimetableRoomScope);

            TimetableReadScreenResponse screen = await new TimetableReadSliceHttpClient(http).GetScreenAsync(
                session.CurrentSchoolYear,
                TimetableReadScopeKinds.Room,
                " LAB   1 ",
                new TimetableReadSliceCallScope(login.SessionToken, CycleCodes.Collegial, session.CurrentSchoolYear, client.AppVersion));

            Assert.Equal(new TimetableRoomOptionDto("lab 1", "Lab 1"), Assert.Single(screen.AvailableRooms));
            Assert.Equal("lab 1", screen.ResolvedKey);
            Assert.Equal("collegial-room-activity", Assert.Single(screen.Activities).ActivityId);
        }
        finally
        {
            await client.LogoutAsync();
        }
    }

    [PostgreSql19Fact]
    public async Task PostgreSql19TwoHostsCannotBothRemoveTheLastDirecteur()
    {
        Phase2AcceptanceSession session = _fixture.Session
            ?? throw new InvalidOperationException("The PostgreSQL acceptance fixture did not initialize.");
        using Phase2PostgreSqlServerFactory secondHost = _fixture.CreateSecondHost();

        string stamp = Guid.NewGuid().ToString("N")[..8];
        string hash = _fixture.PasswordHasher.Hash(Pencil2ServerTestFactory.TestPassword);
        UserAccount MakeDirecteur(string suffix) => new()
        {
            Name = $"race-dir-{suffix}-{stamp}",
            FullName = $"race-dir-{suffix}-{stamp}",
            Email = $"race-dir-{suffix}-{stamp}@pencil2.test",
            Role = Roles.Directeur,
            PasswordHash = hash,
            Disabled = false,
            MustChangePassword = false,
            CreatedAt = DateTime.UtcNow,
        };

        UserAccount directorA = MakeDirecteur("a");
        UserAccount directorB = MakeDirecteur("b");
        await using (Pencil2DbContext db = session.CreateDbContext())
        {
            db.Users.AddRange(directorA, directorB);
            await db.SaveChangesAsync();
        }

        try
        {
            // Leave only A and B as active Directeurs, one per host.
            await using (Pencil2DbContext db = session.CreateDbContext())
            {
                UserAccount principal = await db.Users.SingleAsync(u => u.Id == session.PrincipalUserId);
                principal.Disabled = true;
                await db.SaveChangesAsync();
            }

            var clientA = new Pencil2HttpPilotClient(session.CreateHttpClient(null));
            await clientA.LoginAsync(new LoginRequest(directorA.Name, Pencil2ServerTestFactory.TestPassword));
            clientA.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);

            var clientB = new Pencil2HttpPilotClient(secondHost.CreateClient());
            await clientB.LoginAsync(new LoginRequest(directorB.Name, Pencil2ServerTestFactory.TestPassword));
            clientB.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);

            // Each host tries to demote the other host's signed-in Directeur.
            (UserAdminDto? Updated, Pencil2ApiException? Error)[] results = await Task.WhenAll(
                UserLifecycleTestSupport.AttemptAsync(() => clientA.SetUserRoleAsync(
                    directorB.Id, new ChangeUserRoleRequest(Roles.Censeur, 0), Guid.NewGuid().ToString("N"))),
                UserLifecycleTestSupport.AttemptAsync(() => clientB.SetUserRoleAsync(
                    directorA.Id, new ChangeUserRoleRequest(Roles.Censeur, 0), Guid.NewGuid().ToString("N"))));

            UserAdminDto updated = Assert.Single(results, r => r.Updated is not null).Updated!;
            Pencil2ApiException loser = Assert.Single(results, r => r.Error is not null).Error!;
            // The winning commit changes the role and revokes the session atomically.
            // Which check rejects the loser depends on how far its request has progressed.
            Assert.Contains((loser.StatusCode, loser.ErrorCode), new[]
            {
                (HttpStatusCode.Unauthorized, "UNAUTHENTICATED"), // Revoked before token validation.
                (HttpStatusCode.Unauthorized, "ACCOUNT_DISABLED"), // Role changed before the live account read.
                (HttpStatusCode.Forbidden, AuthorizationErrorCodes.Forbidden), // Actor re-read under the lock.
            });

            await using Pencil2DbContext verify = session.CreateDbContext();
            List<UserAccount> directors = await verify.Users.AsNoTracking()
                .Where(u => u.Id == directorA.Id || u.Id == directorB.Id)
                .ToListAsync();
            Assert.Single(directors, u => u.Role == Roles.Directeur && !u.Disabled);
            UserAccount demoted = Assert.Single(directors, u => u.Role == Roles.Censeur);
            Assert.Equal(results[0].Updated is not null ? directorB.Id : directorA.Id, demoted.Id);
            Assert.Equal((demoted.Id, demoted.Role, demoted.Revision), (updated.Id, updated.Role, updated.Revision));

            // After both requests complete there is no race: the old session must be revoked.
            Pencil2HttpPilotClient demotedClient = demoted.Id == directorA.Id ? clientA : clientB;
            Pencil2ApiException revoked = await Assert.ThrowsAsync<Pencil2ApiException>(() => demotedClient.GetMeAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
            Assert.Equal("UNAUTHENTICATED", revoked.ErrorCode);

            // The survivor is now the last Directeur and cannot demote themselves.
            UserAccount survivor = directors.Single(u => u.Role == Roles.Directeur);
            Pencil2HttpPilotClient survivorClient = survivor.Id == directorA.Id ? clientA : clientB;
            Pencil2ApiException lastDirecteur = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
                survivorClient.SetUserRoleAsync(
                    survivor.Id, new ChangeUserRoleRequest(Roles.Surveillant, survivor.Revision),
                    Guid.NewGuid().ToString("N")));
            Assert.Equal(UserAdminException.LastDirecteurCode, lastDirecteur.ErrorCode);
        }
        finally
        {
            await using Pencil2DbContext db = session.CreateDbContext();
            UserAccount principal = await db.Users.SingleAsync(u => u.Id == session.PrincipalUserId);
            principal.Disabled = false;
            await db.SaveChangesAsync();
        }
    }

    [PostgreSql19Fact]
    public async Task PostgreSql19TwoHostsCannotClaimTheSameIdentifierAcrossFields()
    {
        Phase2AcceptanceSession session = _fixture.Session
            ?? throw new InvalidOperationException("The PostgreSQL acceptance fixture did not initialize.");
        using Phase2PostgreSqlServerFactory secondHost = _fixture.CreateSecondHost();

        var clientA = new Pencil2HttpPilotClient(session.CreateHttpClient(null));
        await clientA.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        clientA.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);

        var clientB = new Pencil2HttpPilotClient(secondHost.CreateClient());
        await clientB.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        clientB.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);

        string shared = $"shared-{Guid.NewGuid():N}@pencil2.test";
        (AdminCreateUserResponse? Created, Pencil2ApiException? Error)[] results = await Task.WhenAll(
            UserLifecycleTestSupport.AttemptAsync(() => clientA.CreateUserAsync(
                new CreateUserRequest("سباق المعرف", shared, Roles.Censeur, "Temp#2026Pass"),
                Guid.NewGuid().ToString("N"))),
            UserLifecycleTestSupport.AttemptAsync(() => clientB.CreateUserAsync(
                new CreateUserRequest(
                    "سباق المعرف", $"other-{Guid.NewGuid():N}", Roles.Surveillant, "Temp#2026Pass",
                    shared.ToUpperInvariant()),
                Guid.NewGuid().ToString("N"))));

        Assert.Single(results, r => r.Created is not null);
        Pencil2ApiException loser = Assert.Single(results, r => r.Error is not null).Error!;
        Assert.Contains(loser.ErrorCode, new[] { UserAdminException.IdentifierTakenCode, "DB_DUPLICATE" });

        await using Pencil2DbContext db = session.CreateDbContext();
        List<(string Name, string? Email)> identifiers = await db.Users.AsNoTracking()
            .Select(u => new ValueTuple<string, string?>(u.Name, u.Email))
            .ToListAsync();
        Assert.Equal(1, identifiers.Count(row =>
            string.Equals(row.Name, shared, StringComparison.OrdinalIgnoreCase)
            || string.Equals(row.Email, shared, StringComparison.OrdinalIgnoreCase)));
        await clientA.LogoutAsync();
        await clientB.LogoutAsync();
    }

    [PostgreSql19Fact]
    public async Task PostgreSql19StaleEditFromTheSecondHostConflictsAfterTheFirstHostSaves()
    {
        Phase2AcceptanceSession session = _fixture.Session
            ?? throw new InvalidOperationException("The PostgreSQL acceptance fixture did not initialize.");
        using Phase2PostgreSqlServerFactory secondHost = _fixture.CreateSecondHost();

        var clientA = new Pencil2HttpPilotClient(session.CreateHttpClient(null));
        await clientA.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        clientA.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);

        var clientB = new Pencil2HttpPilotClient(secondHost.CreateClient());
        await clientB.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        clientB.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);

        string userName = $"stale-{Guid.NewGuid():N}";
        AdminCreateUserResponse created = await clientA.CreateUserAsync(
            new CreateUserRequest("حساب متقادم", userName, Roles.Surveillant, "Temp#2026Pass"),
            Guid.NewGuid().ToString("N"));
        UserAdminDto loaded = await clientA.GetUserByIdAsync(created.Id)
            ?? throw new InvalidOperationException("Created user was not returned.");

        UserAdminDto savedBySecondHost = await clientB.UpdateUserProfileAsync(
            created.Id,
            new UpdateUserProfileRequest("حساب محدث من المضيف الثاني", userName, null, loaded.Revision),
            Guid.NewGuid().ToString("N"));
        Assert.Equal(loaded.Revision + 1, savedBySecondHost.Revision);

        Pencil2ApiException stale = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            clientA.SetUserRoleAsync(
                created.Id, new ChangeUserRoleRequest(Roles.Censeur, loaded.Revision),
                Guid.NewGuid().ToString("N")));
        Assert.Equal(UserAdminException.RevisionConflictCode, stale.ErrorCode);
        Assert.Equal(Roles.Surveillant, (await clientA.GetUserByIdAsync(created.Id))!.Role);
        await clientA.LogoutAsync();
        await clientB.LogoutAsync();
    }

    private static TimetableDataRow RoomTimetable(string year, string cycle, string activityId, string roomLabel) => new()
    {
        SchoolYear = year,
        CycleCode = cycle,
        Revision = 1,
        GenerationId = Guid.NewGuid().ToString("N"),
        UpdatedAt = DateTime.UtcNow,
        DataJson = TimetableDocumentCodec.Encode(new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity(
                    activityId, "audit-teacher", new SubjectIdentity("MATH", "الرياضيات"), "Audit section",
                    RoomIdentity.Create(roomLabel), TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    null, [new StudentGroupReference("Audit section", null, "Audit section")]),
            ],
        }),
    };
}

internal sealed class PostgreSql19FactAttribute : FactAttribute
{
    public PostgreSql19FactAttribute()
    {
        // In required mode (CI postgres19 job) a missing connection string must fail
        // in the fixture instead of silently skipping every acceptance test.
        if (!PostgreSqlRequiredMode.IsRequired
            && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Phase2PostgreSqlAcceptanceFixture.ConnectionStringVariable)))
        {
            Skip = "Set PENCIL2_TEST_POSTGRES19_CS to a disposable PostgreSQL 19 test server.";
        }
    }
}

internal static class PostgreSqlRequiredMode
{
    public const string EnvVar = "PENCIL2_REQUIRE_POSTGRES_TESTS";

    public static bool IsRequired => IsRequiredValue(Environment.GetEnvironmentVariable(EnvVar));

    public static bool IsRequiredValue(string? raw)
    {
        string? trimmed = raw?.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal)
            || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class Phase2PostgreSqlAcceptanceFixture : IAsyncLifetime, IDisposable
{
    public const string ConnectionStringVariable = "PENCIL2_TEST_POSTGRES19_CS";

    private readonly string _databaseName = "pencil2_phase2_" + Guid.NewGuid().ToString("N");
    private string? _adminConnectionString;
    private string? _testConnectionString;
    private Phase2PostgreSqlServerFactory? _factory;
    private int _disposed;

    public Phase2AcceptanceSession? Session { get; private set; }

    /// <summary>A second, independent server host over the same disposable database.</summary>
    internal Phase2PostgreSqlServerFactory CreateSecondHost() =>
        new(_testConnectionString ?? throw new InvalidOperationException("The PostgreSQL acceptance fixture did not initialize."));

    public IPasswordHasher PasswordHasher =>
        (_factory ?? throw new InvalidOperationException("The PostgreSQL acceptance fixture did not initialize."))
        .Services.GetRequiredService<IPasswordHasher>();

    public async Task InitializeAsync()
    {
        string? raw = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (PostgreSqlRequiredMode.IsRequired)
            {
                throw new InvalidOperationException(
                    $"PostgreSQL 19 acceptance tests are required ({PostgreSqlRequiredMode.EnvVar}=1), but {ConnectionStringVariable} is not set. "
                    + "Point it at a disposable synthetic PostgreSQL 19 server (for example the CI postgres:19.0-alpine container), "
                    + $"or unset {PostgreSqlRequiredMode.EnvVar} to skip live acceptance tests.");
            }

            return;
        }

        string maintenanceConnectionString = raw.Trim();
        try
        {
            string testConnectionString = await Phase2NpgsqlAdmin.CreateDisposableDatabaseAsync(
                maintenanceConnectionString, _databaseName);
            _adminConnectionString = maintenanceConnectionString;
            _testConnectionString = testConnectionString;
            await Phase2NpgsqlAdmin.RequireDeterministicCollationAsync(testConnectionString);

            Pencil2DbContextFactory schemaFactory = Pencil2DbContextFactory.CreatePostgreSql(testConnectionString);
            await using (Pencil2DbContext schema = schemaFactory.CreateDbContext())
            {
                await schema.Database.MigrateAsync();
            }

            _factory = new Phase2PostgreSqlServerFactory(testConnectionString);
            SyntheticSchoolIds ids = await SyntheticSchoolSeed.SeedAsync(_factory);
            await AssertInProcessPostgreSqlAsync(_factory);
            Session = Phase2AcceptanceSession.ForHost(
                _factory,
                ids.CurrentSchoolYear,
                ids.GuardianUserId,
                ids.SupervisorUserId,
                ids.PrincipalUserId);
        }
        catch (Exception)
        {
            try
            {
                await DisposeAsync();
            }
            catch (Exception)
            {
                // Keep the original provisioning failure when cleanup also fails.
            }

            throw;
        }
    }

    public void Dispose()
    {
        DisposeAsync().GetAwaiter().GetResult();
    }

    public async Task DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        if (_factory is not null)
        {
            await _factory.DisposeAsync();
            _factory = null;
        }

        if (_adminConnectionString is not null)
        {
            await Phase2NpgsqlAdmin.DropDisposableDatabaseAsync(_adminConnectionString, _databaseName);
        }
    }

    private static async Task AssertInProcessPostgreSqlAsync(Phase2PostgreSqlServerFactory factory)
    {
        using HttpClient http = factory.CreateClient();
        Pencil2HttpPilotClient client = new(http);
        HealthStatusResponse health = await client.GetHealthAsync();
        if (!string.Equals(health.Status, "ok", StringComparison.Ordinal)
            || !string.Equals(health.Provider, nameof(DatabaseProvider.PostgreSql), StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The in-process host reported '{health.Status}' / '{health.Provider}' instead of ok / PostgreSql.");
        }
    }
}

internal sealed record SyntheticSchoolIds(
    string CurrentSchoolYear,
    long PrincipalUserId,
    long SupervisorUserId,
    long GuardianUserId);

internal static class SyntheticSchoolSeed
{
    public static async Task<SyntheticSchoolIds> SeedAsync(WebApplicationFactory<Program> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        IDbContextFactory<Pencil2DbContext> dbFactory =
            factory.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        IPasswordHasher passwordHasher = factory.Services.GetRequiredService<IPasswordHasher>();
        ISchoolCalendar schoolCalendar = factory.Services.GetRequiredService<ISchoolCalendar>();
        string currentSchoolYear = SchoolYearCalendar.FromDateTime(DateTimeOffset.UtcNow);
        string historicalSchoolYear = SchoolYearCalendar.GetPreviousYear(
            SchoolYearCalendar.GetPreviousYear(currentSchoolYear));

        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync();
        db.Cycles.AddRange(
            new Cycle
            {
                Code = CycleCodes.Collegial,
                LabelAr = "الثانوي الإعدادي",
                SortOrder = 2,
                IsActive = true,
            },
            new Cycle
            {
                Code = CycleCodes.Qualifiant,
                LabelAr = "الثانوي التأهيلي",
                SortOrder = 3,
                IsActive = true,
            });
        db.EducationLevels.AddRange(
            new EducationLevel
            {
                LevelCode = "1AC",
                CycleCode = CycleCodes.Collegial,
                LabelAr = "الأولى إعدادي",
                SortOrder = 1,
                IsActive = true,
            },
            new EducationLevel
            {
                LevelCode = "2BAC",
                CycleCode = CycleCodes.Qualifiant,
                LabelAr = "الثانية بكالوريا",
                SortOrder = 1,
                IsActive = true,
            });

        SchoolYearCalendar currentCalendar = SchoolYearCalendar.CreateDefault(currentSchoolYear);
        SchoolYearCalendar historicalCalendar = SchoolYearCalendar.CreateDefault(historicalSchoolYear);
        db.SchoolYears.AddRange(
            new SchoolYearRow
            {
                SchoolYear = currentCalendar.SchoolYear,
                State = SchoolYearState.Active,
                StartDate = currentCalendar.StartDate,
                EndDate = currentCalendar.EndDate,
            },
            new SchoolYearRow
            {
                SchoolYear = historicalCalendar.SchoolYear,
                State = SchoolYearState.Closed,
                StartDate = historicalCalendar.StartDate,
                EndDate = historicalCalendar.EndDate,
                ClosedAt = DateTime.UtcNow.AddYears(-2),
            });
        await db.SaveChangesAsync();
        await schoolCalendar.RefreshAsync();

        db.Sections.AddRange(
            new Section
            {
                SectionCode = Pencil2ServerTestFactory.CollegialSection,
                RawName = Pencil2ServerTestFactory.CollegialSection,
                NormalizedName = "1ac-1",
                CycleCode = CycleCodes.Collegial,
                LevelCode = "1AC",
                SchoolYear = currentSchoolYear,
                IsActive = true,
            },
            new Section
            {
                SectionCode = Pencil2ServerTestFactory.QualifiantSection,
                RawName = Pencil2ServerTestFactory.QualifiantSection,
                NormalizedName = "2bac-1",
                CycleCode = CycleCodes.Qualifiant,
                LevelCode = "2BAC",
                SchoolYear = currentSchoolYear,
                IsActive = true,
            });

        string passwordHash = passwordHasher.Hash(Pencil2ServerTestFactory.TestPassword);
        UserAccount principal = new()
        {
            Name = Pencil2ServerTestFactory.PrincipalUserName,
            FullName = Pencil2ServerTestFactory.PrincipalUserName,
            Email = "principal@school.local",
            Role = Roles.Directeur,
            PasswordHash = passwordHash,
            Disabled = false,
            MustChangePassword = false,
            CreatedAt = DateTime.UtcNow,
        };
        UserAccount supervisor = new()
        {
            Name = Pencil2ServerTestFactory.SupervisorUserName,
            FullName = Pencil2ServerTestFactory.SupervisorUserName,
            Email = "supervisor@school.local",
            Role = Roles.Censeur,
            PasswordHash = passwordHash,
            Disabled = false,
            MustChangePassword = false,
            CreatedAt = DateTime.UtcNow,
        };
        UserAccount guardian = new()
        {
            Name = Pencil2ServerTestFactory.GuardianUserName,
            FullName = Pencil2ServerTestFactory.GuardianUserName,
            Email = "guardian@school.local",
            Role = Roles.Surveillant,
            PasswordHash = passwordHash,
            Disabled = false,
            MustChangePassword = false,
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.AddRange(principal, supervisor, guardian);
        await db.SaveChangesAsync();
        db.Students.AddRange(
            SyntheticStudent(
                Pencil2ServerTestFactory.CollegialStudent1Code,
                "تلميذ إعدادي أول",
                "الأول",
                Pencil2ServerTestFactory.CollegialSection,
                "1AC",
                currentSchoolYear,
                CycleCodes.Collegial),
            SyntheticStudent(
                Pencil2ServerTestFactory.CollegialStudent2Code,
                "تلميذ إعدادي ثان",
                "الثاني",
                Pencil2ServerTestFactory.CollegialSection,
                "1AC",
                currentSchoolYear,
                CycleCodes.Collegial),
            SyntheticStudent(
                Pencil2ServerTestFactory.QualifiantStudent1Code,
                "تلميذ تأهيلي أول",
                "التأهيلي",
                Pencil2ServerTestFactory.QualifiantSection,
                "2BAC",
                currentSchoolYear,
                CycleCodes.Qualifiant));
        await db.SaveChangesAsync();
        await schoolCalendar.RefreshAsync();

        return new SyntheticSchoolIds(currentSchoolYear, principal.Id, supervisor.Id, guardian.Id);
    }

    private static Student SyntheticStudent(
        string code,
        string fullName,
        string familyName,
        string section,
        string level,
        string schoolYear,
        string cycleCode)
    {
        if (!code.StartsWith("STU-", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Phase 2 PostgreSQL coverage only seeds synthetic student codes.");
        }

        return new Student
        {
            Code = code,
            FullName = fullName,
            FamilyName = familyName,
            Section = section,
            Level = level,
            SchoolName = "Test School",
            SchoolYear = schoolYear,
            Status = StudentStatus.Active,
            RegistrationType = "new",
            CycleCode = cycleCode,
        };
    }
}

internal sealed class Phase2PostgreSqlServerFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _stagedUploadsDir;

    public Phase2PostgreSqlServerFactory(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _stagedUploadsDir = Path.Combine(Path.GetTempPath(), "pencil2-phase2-uploads-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_stagedUploadsDir);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:Provider", nameof(DatabaseProvider.PostgreSql));
        builder.UseSetting("Database:ConnectionString", _connectionString);
        builder.UseSetting("Database:AutoCreateOperationalSchema", "true");
        builder.UseSetting("Server:MinClientVersion", "0.2.0");
        builder.UseSetting("Server:AuthRateLimitPermitLimit", "10000");
        builder.UseSetting("StagedUploads:RootDirectory", _stagedUploadsDir);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(_stagedUploadsDir))
        {
            Directory.Delete(_stagedUploadsDir, recursive: true);
        }
    }
}

internal static class Phase2NpgsqlAdmin
{
    private const string DatabasePrefix = "pencil2_phase2_";

    public static async Task<string> CreateDisposableDatabaseAsync(string maintenanceConnectionString, string databaseName)
    {
        RequireDisposableName(databaseName);
        NpgsqlConnectionStringBuilder maintenance = new(maintenanceConnectionString) { Pooling = false };
        if (string.IsNullOrWhiteSpace(maintenance.Database))
        {
            maintenance.Database = "postgres";
        }

        if (maintenance.Database == databaseName)
        {
            throw new InvalidOperationException("The maintenance database cannot be the disposable test database.");
        }

        await using NpgsqlConnection connection = new(maintenance.ConnectionString);
        await connection.OpenAsync();
        int version = await ReadServerVersionAsync(connection);
        if (version is < 190000 or >= 200000)
        {
            throw new InvalidOperationException($"Phase 2 acceptance requires PostgreSQL 19. The server reported {version}.");
        }

        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE {databaseName} WITH ENCODING = 'UTF8' LC_COLLATE = 'C' LC_CTYPE = 'C' TEMPLATE = template0;";
        await command.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(maintenance.ConnectionString) { Database = databaseName }.ConnectionString;
    }

    public static async Task DropDisposableDatabaseAsync(string maintenanceConnectionString, string databaseName)
    {
        RequireDisposableName(databaseName);
        NpgsqlConnectionStringBuilder maintenance = new(maintenanceConnectionString) { Pooling = false };
        if (string.IsNullOrWhiteSpace(maintenance.Database))
        {
            maintenance.Database = "postgres";
        }

        await using NpgsqlConnection connection = new(maintenance.ConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        // Concurrent PostgreSQL 19 database drops can wait for a checkpoint on Windows.
        // Allow that maintenance work to finish without changing any workload timeout.
        command.CommandTimeout = Math.Max(120, command.CommandTimeout);
        command.CommandText = $"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE);";
        await command.ExecuteNonQueryAsync();
    }

    public static async Task RequireDeterministicCollationAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(
            "SELECT datcollate || '/' || datctype FROM pg_database WHERE datname = current_database()", connection);
        object? collation = await command.ExecuteScalarAsync();
        if (collation is not "C/C")
        {
            throw new InvalidOperationException($"The disposable database requires LC_COLLATE/LC_CTYPE C/C. Got '{collation}'.");
        }
    }

    private static async Task<int> ReadServerVersionAsync(NpgsqlConnection connection)
    {
        await using NpgsqlCommand command = new("SELECT current_setting('server_version_num')::integer", connection);
        return (int)(await command.ExecuteScalarAsync()
            ?? throw new InvalidOperationException("PostgreSQL did not report a server version."));
    }

    private static void RequireDisposableName(string name)
    {
        if (!name.StartsWith(DatabasePrefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(name.AsSpan(DatabasePrefix.Length), "N", out _))
        {
            throw new InvalidOperationException("Refusing to modify a database outside the pencil2_phase2_ namespace.");
        }
    }
}
