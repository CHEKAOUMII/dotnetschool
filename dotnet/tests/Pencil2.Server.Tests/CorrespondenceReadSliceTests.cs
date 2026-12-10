using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Persistence;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class CorrespondenceReadSliceTests : IAsyncLifetime
{
    private const string CurrentYear = "2026/2027";
    private const string HistoricalYear = "2025/2026";
    private const string TestPassword = "TestPassword#2026";
    private const string PrincipalUser = "corr-principal";
    private const string SupervisorUser = "corr-supervisor";
    private const string ViewerUser = "corr-viewer";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private CorrespondenceSliceHost _host = null!;

    public async Task InitializeAsync() =>
        _host = await CorrespondenceSliceHost.StartAsync();

    public async Task DisposeAsync() =>
        await _host.DisposeAsync();

    [Fact]
    public async Task EndpointUsesAuthoritativeListingEnforcesCycleYearSoftDeletesAndExposesMinimalFields()
    {
        LoginResponse login = await _host.LoginAsync(PrincipalUser, TestPassword);

        CorrespondenceReadHttpClient client = new(_host.Client);
        long? observedConfigVersion = null;
        client.ConfigVersionChanged += v => observedConfigVersion = v;

        CorrespondenceListResponse collegial = await client.ListLettersAsync(
            CurrentYear,
            new CorrespondenceCallScope(login.SessionToken, CycleCodes.Collegial, CurrentYear, "0.1.0"));

        Assert.Equal(CycleCodes.Collegial, collegial.CycleCode);
        Assert.Equal(CurrentYear, collegial.SchoolYear);
        Assert.True(client.HasObservedConfigVersion);
        Assert.True(client.LastObservedConfigVersion >= 1);
        Assert.Equal(client.LastObservedConfigVersion, observedConfigVersion);

        // Only the 2 active, non-deleted Collegial letters in CurrentYear must appear.
        Assert.Equal(2, collegial.Letters.Count);
        Assert.Contains(collegial.Letters, l =>
            l.StudentCode == "STU-C-1"
            && l.FullName == "تلميذ إعدادي أول"
            && l.Section == "1AC-1"
            && l.LetterType == "convocation"
            && l.LetterDate == new DateOnly(2026, 12, 1)
            && l.TotalHours == 6
            && !l.Printed);
        Assert.Contains(collegial.Letters, l =>
            l.StudentCode == "STU-C-2"
            && l.FullName == "تلميذ إعدادي ثان"
            && l.Section == "1AC-2"
            && l.LetterType == "rappel"
            && l.LetterDate == new DateOnly(2026, 12, 3)
            && l.TotalHours == 10
            && l.Printed);
        Assert.DoesNotContain(collegial.Letters, l => l.StudentCode is "STU-Q-1" or "STU-C-HIST" or "STU-C-DEL");

        // Verify wire JSON exposes only the page-required fields (no studentId, deletedAt, createdAt, or per-row schoolYear/cycleCode).
        using HttpRequestMessage rawReq = CorrespondenceSliceHost.CreateGet(
            $"/api/v1/correspondence/letters?schoolYear={Uri.EscapeDataString(CurrentYear)}",
            login.SessionToken,
            CycleCodes.Collegial,
            CurrentYear);
        using HttpResponseMessage rawRes = await _host.Client.SendAsync(rawReq);
        string rawJson = await rawRes.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, rawRes.StatusCode);

        using JsonDocument doc = JsonDocument.Parse(rawJson);
        JsonElement lettersArray = doc.RootElement.GetProperty("letters");
        Assert.Equal(2, lettersArray.GetArrayLength());
        foreach (JsonElement item in lettersArray.EnumerateArray())
        {
            Assert.False(item.TryGetProperty("studentId", out _));
            Assert.False(item.TryGetProperty("schoolYear", out _));
            Assert.False(item.TryGetProperty("cycleCode", out _));
            Assert.False(item.TryGetProperty("deletedAt", out _));
            Assert.False(item.TryGetProperty("createdAt", out _));
            Assert.True(item.TryGetProperty("id", out _));
            Assert.True(item.TryGetProperty("studentCode", out _));
            Assert.True(item.TryGetProperty("fullName", out _));
            Assert.True(item.TryGetProperty("section", out _));
            Assert.True(item.TryGetProperty("letterType", out _));
            Assert.True(item.TryGetProperty("letterDate", out _));
            Assert.True(item.TryGetProperty("totalHours", out _));
            Assert.True(item.TryGetProperty("printed", out _));
        }

        // Switching cycle to Qualifiant returns only Qualifiant letters.
        CorrespondenceListResponse qualifiant = await client.ListLettersAsync(
            CurrentYear,
            new CorrespondenceCallScope(login.SessionToken, CycleCodes.Qualifiant, CurrentYear, "0.1.0"));
        Assert.Equal(CycleCodes.Qualifiant, qualifiant.CycleCode);
        CorrespondenceLetterSummaryDto qItem = Assert.Single(qualifiant.Letters);
        Assert.Equal("STU-Q-1", qItem.StudentCode);
        Assert.Equal("تلميذ تأهيلي أول", qItem.FullName);

        // Switching session school year to HistoricalYear returns only HistoricalYear letters.
        CorrespondenceListResponse historical = await client.ListLettersAsync(
            HistoricalYear,
            new CorrespondenceCallScope(login.SessionToken, CycleCodes.Collegial, HistoricalYear, "0.1.0"));
        Assert.Equal(HistoricalYear, historical.SchoolYear);
        CorrespondenceLetterSummaryDto hItem = Assert.Single(historical.Letters);
        Assert.Equal("STU-C-HIST", hItem.StudentCode);
    }

    [Fact]
    public async Task EndpointEnforcesAuthCyclePageAccessOverridesAndSessionSchoolYear()
    {
        CorrespondenceReadHttpClient client = new(_host.Client);

        // 1. Unauthenticated request -> 401 UNAUTHENTICATED.
        Pencil2ApiException unauthEx = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.ListLettersAsync(
                CurrentYear,
                new CorrespondenceCallScope(null, CycleCodes.Collegial, CurrentYear, "0.1.0")));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthEx.StatusCode);
        Assert.Equal("UNAUTHENTICATED", unauthEx.ErrorCode);

        // 2. Viewer is denied absence-correspondence by default -> 403 FORBIDDEN.
        LoginResponse viewerLogin = await _host.LoginAsync(ViewerUser, TestPassword);
        Pencil2ApiException viewerEx = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.ListLettersAsync(
                CurrentYear,
                new CorrespondenceCallScope(viewerLogin.SessionToken, CycleCodes.Collegial, CurrentYear, "0.1.0")));
        Assert.Equal(HttpStatusCode.Forbidden, viewerEx.StatusCode);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, viewerEx.ErrorCode);

        // 3. Principal with multi-cycle access omitting X-Cycle-Code -> 403 CYCLE_REQUIRED.
        LoginResponse principalLogin = await _host.LoginAsync(PrincipalUser, TestPassword);
        Pencil2ApiException noCycleEx = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.ListLettersAsync(
                CurrentYear,
                new CorrespondenceCallScope(principalLogin.SessionToken, null, CurrentYear, "0.1.0")));
        Assert.Equal(HttpStatusCode.Forbidden, noCycleEx.StatusCode);
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, noCycleEx.ErrorCode);

        // 4. Supervisor without Qualifiant cycle grant requesting Qualifiant -> 403 CYCLE_FORBIDDEN.
        LoginResponse supervisorLogin = await _host.LoginAsync(SupervisorUser, TestPassword);
        Pencil2ApiException badCycleEx = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.ListLettersAsync(
                CurrentYear,
                new CorrespondenceCallScope(supervisorLogin.SessionToken, CycleCodes.Qualifiant, CurrentYear, "0.1.0")));
        Assert.Equal(HttpStatusCode.Forbidden, badCycleEx.StatusCode);
        Assert.Equal("CYCLE_FORBIDDEN", badCycleEx.ErrorCode);

        // 5. Missing X-School-Year session header -> 400 SCHOOL_YEAR_REQUIRED.
        Pencil2ApiException noSessionYearEx = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.ListLettersAsync(
                CurrentYear,
                new CorrespondenceCallScope(principalLogin.SessionToken, CycleCodes.Collegial, null, "0.1.0")));
        Assert.Equal(HttpStatusCode.BadRequest, noSessionYearEx.StatusCode);
        Assert.Equal("SCHOOL_YEAR_REQUIRED", noSessionYearEx.ErrorCode);

        // 6. Query schoolYear mismatching X-School-Year -> 400 CORRESPONDENCE_SCOPE_MISMATCH.
        Pencil2ApiException mismatchEx = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.ListLettersAsync(
                HistoricalYear,
                new CorrespondenceCallScope(principalLogin.SessionToken, CycleCodes.Collegial, CurrentYear, "0.1.0")));
        Assert.Equal(HttpStatusCode.BadRequest, mismatchEx.StatusCode);
        Assert.Equal("CORRESPONDENCE_SCOPE_MISMATCH", mismatchEx.ErrorCode);

        // 7. PageRoleAccess override denying Supervisor -> 403 FORBIDDEN for Supervisor, 200 OK for Principal.
        await using (Pencil2DbContext db = _host.CreateDbContext())
        {
            db.PageRoleAccess.AddRange(
                new PageRoleAccessRow { PageKey = CorrespondenceEndpoints.CorrespondencePageKey, Role = Roles.Principal, Allowed = true },
                new PageRoleAccessRow { PageKey = CorrespondenceEndpoints.CorrespondencePageKey, Role = Roles.Supervisor, Allowed = false });
            await db.SaveChangesAsync();
        }

        try
        {
            Pencil2ApiException overrideDenied = await Assert.ThrowsAsync<Pencil2ApiException>(
                () => client.ListLettersAsync(
                    CurrentYear,
                    new CorrespondenceCallScope(supervisorLogin.SessionToken, CycleCodes.Collegial, CurrentYear, "0.1.0")));
            Assert.Equal(HttpStatusCode.Forbidden, overrideDenied.StatusCode);
            Assert.Equal(AuthorizationErrorCodes.Forbidden, overrideDenied.ErrorCode);

            CorrespondenceListResponse principalAllowed = await client.ListLettersAsync(
                CurrentYear,
                new CorrespondenceCallScope(principalLogin.SessionToken, CycleCodes.Collegial, CurrentYear, "0.1.0"));
            Assert.Equal(2, principalAllowed.Letters.Count);
        }
        finally
        {
            await using Pencil2DbContext cleanup = _host.CreateDbContext();
            List<PageRoleAccessRow> rows = await cleanup.PageRoleAccess
                .Where(r => r.PageKey == CorrespondenceEndpoints.CorrespondencePageKey)
                .ToListAsync();
            cleanup.PageRoleAccess.RemoveRange(rows);
            await cleanup.SaveChangesAsync();
        }
    }

    private sealed class CorrespondenceSliceHost : IAsyncDisposable
    {
        private readonly string _dbPath;
        private readonly WebApplicationFactory<Program> _factory;

        private CorrespondenceSliceHost(string dbPath, WebApplicationFactory<Program> factory, HttpClient client)
        {
            _dbPath = dbPath;
            _factory = factory;
            Client = client;
        }

        public HttpClient Client { get; }

        public Pencil2DbContext CreateDbContext() =>
            _factory.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContext();

        private static Pencil2DbContext CreateUnguardedDbContext(string dbPath)
        {
            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
            return new Pencil2DbContext(options, TimeProvider.System, SystemCurrentUser.Instance);
        }

        public async Task<LoginResponse> LoginAsync(string userName, string password)
        {
            using HttpResponseMessage response = await Client.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest(userName, password));
            response.EnsureSuccessStatusCode();
            LoginResponse? payload = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
            Assert.NotNull(payload);
            return payload;
        }

        public static HttpRequestMessage CreateGet(string path, string token, string cycleCode, string schoolYear)
        {
            HttpRequestMessage req = new(HttpMethod.Get, path);
            req.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
            req.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, cycleCode);
            req.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolYear, schoolYear);
            req.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, "0.1.0");
            return req;
        }

        public static async Task<CorrespondenceSliceHost> StartAsync()
        {
            string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-corr-slice-{Guid.NewGuid():N}.db");
            CorrespondenceServerFactory factory = new(dbPath);
            try
            {
                await SeedAsync(factory.Services, dbPath);
                return new CorrespondenceSliceHost(dbPath, factory, factory.CreateClient());
            }
            catch
            {
                await factory.DisposeAsync();
                throw;
            }
        }

        private sealed class CorrespondenceServerFactory(string dbPath) : WebApplicationFactory<Program>
        {
            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                builder.UseSetting("Database:Provider", "Sqlite");
                builder.UseSetting("Database:ConnectionString", dbPath);
                builder.UseSetting("Server:MinClientVersion", "0.1.0");
                builder.UseSetting("Server:AuthRateLimitPermitLimit", "10000");
            }
        }

        private static async Task SeedAsync(IServiceProvider services, string dbPath)
        {
            await using Pencil2DbContext db = CreateUnguardedDbContext(dbPath);
            await db.Database.EnsureCreatedAsync();

            IDbContextFactory<ServerOperationalDbContext> opFactory =
                services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
            await using ServerOperationalDbContext opDb = await opFactory.CreateDbContextAsync();
            await opDb.EnsureOperationalSchemaAsync();

            db.Cycles.AddRange(
                new Cycle { Code = CycleCodes.Collegial, LabelAr = "الثانوي الإعدادي", SortOrder = 1, IsActive = true },
                new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "الثانوي التأهيلي", SortOrder = 2, IsActive = true });

            db.EducationLevels.AddRange(
                new EducationLevel { LevelCode = "1AC", CycleCode = CycleCodes.Collegial, LabelAr = "الأولى إعدادي", SortOrder = 1, IsActive = true },
                new EducationLevel { LevelCode = "2BAC", CycleCode = CycleCodes.Qualifiant, LabelAr = "الثانية بكالوريا", SortOrder = 1, IsActive = true });

            SchoolYearCalendar curCal = SchoolYearCalendar.CreateDefault(CurrentYear);
            SchoolYearCalendar histCal = SchoolYearCalendar.CreateDefault(HistoricalYear);
            db.SchoolYears.AddRange(
                new SchoolYearRow
                {
                    SchoolYear = curCal.SchoolYear,
                    State = SchoolYearState.Active,
                    StartDate = curCal.StartDate,
                    EndDate = curCal.EndDate,
                },
                new SchoolYearRow
                {
                    SchoolYear = histCal.SchoolYear,
                    State = SchoolYearState.Closed,
                    StartDate = histCal.StartDate,
                    EndDate = histCal.EndDate,
                    ClosedAt = DateTime.UtcNow.AddYears(-1),
                });

            db.Sections.AddRange(
                new Section
                {
                    SectionCode = "1AC-1",
                    RawName = "1AC-1",
                    NormalizedName = "1ac-1",
                    CycleCode = CycleCodes.Collegial,
                    LevelCode = "1AC",
                    SchoolYear = CurrentYear,
                    IsActive = true,
                },
                new Section
                {
                    SectionCode = "1AC-2",
                    RawName = "1AC-2",
                    NormalizedName = "1ac-2",
                    CycleCode = CycleCodes.Collegial,
                    LevelCode = "1AC",
                    SchoolYear = CurrentYear,
                    IsActive = true,
                },
                new Section
                {
                    SectionCode = "2BAC-1",
                    RawName = "2BAC-1",
                    NormalizedName = "2bac-1",
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "2BAC",
                    SchoolYear = CurrentYear,
                    IsActive = true,
                },
                new Section
                {
                    SectionCode = "1AC-1",
                    RawName = "1AC-1",
                    NormalizedName = "1ac-1",
                    CycleCode = CycleCodes.Collegial,
                    LevelCode = "1AC",
                    SchoolYear = HistoricalYear,
                    IsActive = true,
                });

            IPasswordHasher hasher = services.GetRequiredService<IPasswordHasher>();
            string hash = hasher.Hash(TestPassword);
            UserAccount principal = new()
            {
                Name = PrincipalUser,
                Email = "principal@corr.test",
                Role = Roles.Principal,
                PasswordHash = hash,
                CreatedAt = DateTime.UtcNow,
            };
            UserAccount supervisor = new()
            {
                Name = SupervisorUser,
                Email = "supervisor@corr.test",
                Role = Roles.Supervisor,
                PasswordHash = hash,
                CreatedAt = DateTime.UtcNow,
            };
            UserAccount viewer = new()
            {
                Name = ViewerUser,
                Email = "viewer@corr.test",
                Role = Roles.Viewer,
                PasswordHash = hash,
                CreatedAt = DateTime.UtcNow,
            };
            db.Users.AddRange(principal, supervisor, viewer);
            await db.SaveChangesAsync();

            db.UserCycleAccess.AddRange(
                new UserCycleAccessRow { UserId = principal.Id, CycleCode = CycleCodes.Collegial },
                new UserCycleAccessRow { UserId = principal.Id, CycleCode = CycleCodes.Qualifiant },
                new UserCycleAccessRow { UserId = supervisor.Id, CycleCode = CycleCodes.Collegial },
                new UserCycleAccessRow { UserId = viewer.Id, CycleCode = CycleCodes.Collegial });

            Student c1 = new()
            {
                Code = "STU-C-1",
                FullName = "تلميذ إعدادي أول",
                Section = "1AC-1",
                Level = "1AC",
                SchoolYear = CurrentYear,
                CycleCode = CycleCodes.Collegial,
                Status = StudentStatus.Active,
                RegistrationType = "new",
            };
            Student c2 = new()
            {
                Code = "STU-C-2",
                FullName = "تلميذ إعدادي ثان",
                Section = "1AC-2",
                Level = "1AC",
                SchoolYear = CurrentYear,
                CycleCode = CycleCodes.Collegial,
                Status = StudentStatus.Active,
                RegistrationType = "new",
            };
            Student q1 = new()
            {
                Code = "STU-Q-1",
                FullName = "تلميذ تأهيلي أول",
                Section = "2BAC-1",
                Level = "2BAC",
                SchoolYear = CurrentYear,
                CycleCode = CycleCodes.Qualifiant,
                Status = StudentStatus.Active,
                RegistrationType = "new",
            };
            Student cHist = new()
            {
                Code = "STU-C-HIST",
                FullName = "تلميذ سنة سابقة",
                Section = "1AC-1",
                Level = "1AC",
                SchoolYear = HistoricalYear,
                CycleCode = CycleCodes.Collegial,
                Status = StudentStatus.Active,
                RegistrationType = "new",
            };
            db.Students.AddRange(c1, c2, q1, cHist);
            await db.SaveChangesAsync();

            db.CorrespondenceLetters.AddRange(
                new CorrespondenceLetter
                {
                    StudentId = c1.Id,
                    StudentCode = c1.Code,
                    LetterType = "convocation",
                    LetterDate = new DateOnly(2026, 12, 1),
                    TotalHours = 6,
                    SchoolYear = CurrentYear,
                    CycleCode = CycleCodes.Collegial,
                    Printed = false,
                },
                new CorrespondenceLetter
                {
                    StudentId = c2.Id,
                    StudentCode = c2.Code,
                    LetterType = "rappel",
                    LetterDate = new DateOnly(2026, 12, 3),
                    TotalHours = 10,
                    SchoolYear = CurrentYear,
                    CycleCode = CycleCodes.Collegial,
                    Printed = true,
                },
                new CorrespondenceLetter
                {
                    StudentId = q1.Id,
                    StudentCode = q1.Code,
                    LetterType = "convocation",
                    LetterDate = new DateOnly(2026, 12, 2),
                    TotalHours = 8,
                    SchoolYear = CurrentYear,
                    CycleCode = CycleCodes.Qualifiant,
                    Printed = false,
                },
                new CorrespondenceLetter
                {
                    StudentId = cHist.Id,
                    StudentCode = cHist.Code,
                    LetterType = "convocation",
                    LetterDate = new DateOnly(2026, 2, 10),
                    TotalHours = 4,
                    SchoolYear = HistoricalYear,
                    CycleCode = CycleCodes.Collegial,
                    Printed = true,
                },
                new CorrespondenceLetter
                {
                    StudentId = c1.Id,
                    StudentCode = "STU-C-DEL",
                    LetterType = "convocation",
                    LetterDate = new DateOnly(2026, 12, 4),
                    TotalHours = 12,
                    SchoolYear = CurrentYear,
                    CycleCode = CycleCodes.Collegial,
                    Printed = false,
                    DeletedAt = DateTime.UtcNow,
                });

            await db.SaveChangesAsync();
            await services.GetRequiredService<ISchoolCalendar>().RefreshAsync();
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (File.Exists(_dbPath))
            {
                File.Delete(_dbPath);
            }
        }
    }
}
