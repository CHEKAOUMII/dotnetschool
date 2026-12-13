using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class StudentReadSliceEndpointTests : IAsyncLifetime
{
    private const string Year = "2025/2026";
    private const string PriorYear = "2024/2025";
    private const string StudentCode = "STU-READ-1";
    private const string FullName = "تلميذ القراءة";
    private const string OtherName = "تلميذ خارج السلك";
    private const string FamilySecret = "FAMILY-SECRET-9f3a";
    private const string HealthSecret = "HEALTH-SECRET-9f3a";
    private const string MovementSecret = "MOVEMENT-SECRET-9f3a";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private StudentReadSliceTestHost _open = null!;
    private StudentReadSliceTestHost _restricted = null!;

    public async Task InitializeAsync()
    {
        _open = await StudentReadSliceTestHost.StartAsync(restrictPages: false);
        _restricted = await StudentReadSliceTestHost.StartAsync(restrictPages: true);
    }

    public async Task DisposeAsync()
    {
        await _open.DisposeAsync();
        await _restricted.DisposeAsync();
    }

    [Fact]
    public async Task DashboardSummaryIsScopedToSessionYearAndEducationCycle()
    {
        using HttpRequestMessage request = _open.CreateRequest(
            "/api/v1/students/dashboard-summary?schoolYear=" + Uri.EscapeDataString(Year),
            CycleCodes.Collegial,
            Roles.Specialiste);
        using HttpResponseMessage response = await _open.Client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        StudentDashboardSummaryResponse? summary = JsonSerializer.Deserialize<StudentDashboardSummaryResponse>(body, JsonOptions);
        Assert.NotNull(summary);
        Assert.Equal(CycleCodes.Collegial, summary.CycleCode);
        Assert.Equal(Year, summary.SchoolYear);
        Assert.Equal(4, summary.Total);
        Assert.Equal(2, summary.Active);
        Assert.Equal(2, summary.Sections);
        Assert.Equal(1, summary.Levels);
        Assert.Equal(2, summary.AveragePerSection);
        Assert.Equal(1, summary.NotEnrolled);
        Assert.Equal(1, summary.Dropouts);
        Assert.Equal(1, summary.Males);
        Assert.Equal(1, summary.Females);
        Assert.Equal(1, summary.Arrivals);
        Assert.Equal(0, summary.Departures);
        StudentDashboardLevelSummaryDto level = Assert.Single(summary.LevelBreakdowns);
        Assert.Equal("1AC", level.LevelCode);
        Assert.Equal("الأولى ثانوي إعدادي", level.Name);
        Assert.Equal(4, level.TotalStudents);
        Assert.Equal(2, level.ActiveStudents);
        Assert.Contains(summary.Ages, age => age.Age == 14 && age.Males == 1 && age.Females == 0);
        Assert.Equal(["Success", "Success", "Danger"], summary.Milestones.Select(item => item.Kind).ToArray());
        Assert.DoesNotContain(OtherName, body, StringComparison.Ordinal);
        Assert.DoesNotContain(FamilySecret, body, StringComparison.Ordinal);
        Assert.DoesNotContain(HealthSecret, body, StringComparison.Ordinal);
        Assert.DoesNotContain(MovementSecret, body, StringComparison.Ordinal);

        using HttpRequestMessage otherCycle = _open.CreateRequest(
            "/api/v1/students/dashboard-summary?schoolYear=" + Uri.EscapeDataString(Year),
            CycleCodes.Qualifiant,
            Roles.Specialiste);
        using HttpResponseMessage otherResponse = await _open.Client.SendAsync(otherCycle);
        StudentDashboardSummaryResponse? otherSummary =
            await otherResponse.Content.ReadFromJsonAsync<StudentDashboardSummaryResponse>(JsonOptions);
        Assert.NotNull(otherSummary);
        Assert.Equal(CycleCodes.Qualifiant, otherSummary.CycleCode);
        Assert.Equal(1, otherSummary.Total);
        Assert.Equal(1, otherSummary.Active);
        Assert.Equal("الثانية بكالوريا", Assert.Single(otherSummary.LevelBreakdowns).Name);
    }

    [Fact]
    public async Task ProfileOverviewReturnsHeaderAndHidesSensitiveFields()
    {
        string path = "/api/v1/students/profile-overview?studentCode="
            + Uri.EscapeDataString(StudentCode)
            + "&schoolYear="
            + Uri.EscapeDataString(Year);
        using HttpRequestMessage request = _open.CreateRequest(path, CycleCodes.Collegial, Roles.Specialiste);
        using HttpResponseMessage response = await _open.Client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        StudentProfileOverviewResponse? overview = JsonSerializer.Deserialize<StudentProfileOverviewResponse>(body, JsonOptions);
        Assert.NotNull(overview);
        Assert.True(overview.Found);
        Assert.True(overview.IdentityAvailable);
        Assert.Equal(FullName, overview.Header?.FullName);
        Assert.Equal("1AC-1", overview.Header?.Section);
        Assert.Equal("1AC", overview.Header?.Level);
        Assert.Equal("active", overview.Header?.Status);
        Assert.Equal("ذكر", overview.Header?.Gender);
        Assert.Equal("2012-01-01", overview.Header?.BirthDate);
        Assert.Equal(Year, Assert.Single(overview.History).SchoolYear);
        Assert.DoesNotContain(FamilySecret, body, StringComparison.Ordinal);
        Assert.DoesNotContain(HealthSecret, body, StringComparison.Ordinal);
        Assert.DoesNotContain(MovementSecret, body, StringComparison.Ordinal);
        Assert.DoesNotContain("familyName", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dataJson", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("justifiedHours", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("subjectAverages", body, StringComparison.OrdinalIgnoreCase);

        using HttpRequestMessage missing = _open.CreateRequest(
            "/api/v1/students/profile-overview?studentCode="
            + Uri.EscapeDataString("STU-OTHER-1")
            + "&schoolYear="
            + Uri.EscapeDataString(Year),
            CycleCodes.Collegial,
            Roles.Specialiste);
        using HttpResponseMessage missingResponse = await _open.Client.SendAsync(missing);
        string missingBody = await missingResponse.Content.ReadAsStringAsync();
        StudentProfileOverviewResponse? hidden =
            JsonSerializer.Deserialize<StudentProfileOverviewResponse>(missingBody, JsonOptions);
        Assert.NotNull(hidden);
        Assert.False(hidden.Found);
        Assert.True(hidden.IdentityAvailable);
        Assert.Null(hidden.Header);
        Assert.Empty(hidden.History);
        Assert.DoesNotContain(OtherName, missingBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MismatchedSessionYearAndMissingCycleAreRejected()
    {
        using HttpRequestMessage mismatch = _open.CreateRequest(
            "/api/v1/students/dashboard-summary?schoolYear=" + Uri.EscapeDataString(PriorYear),
            CycleCodes.Collegial,
            Roles.Specialiste);
        using HttpResponseMessage mismatchResponse = await _open.Client.SendAsync(mismatch);
        ApiErrorResponse? mismatchError = await mismatchResponse.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, mismatchResponse.StatusCode);
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", mismatchError?.Code);

        using HttpRequestMessage noCycle = new(HttpMethod.Get, "/api/v1/students/profile-overview?studentCode=STU-READ-1&schoolYear=" + Uri.EscapeDataString(Year));
        noCycle.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolYear, Year);
        noCycle.Headers.TryAddWithoutValidation("X-Test-Role", Roles.Specialiste);
        using HttpResponseMessage noCycleResponse = await _open.Client.SendAsync(noCycle);
        ApiErrorResponse? cycleError = await noCycleResponse.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, noCycleResponse.StatusCode);
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, cycleError?.Code);
    }

    [Fact]
    public async Task LegacyPageRowsAreInertAndRetiredRolesAreDenied()
    {
        // The restricted host carries legacy rows denying Spécialiste on both
        // pages; under the fixed matrix they must not restrict anything.
        using HttpRequestMessage dashboard = _restricted.CreateRequest(
            "/api/v1/students/dashboard-summary?schoolYear=" + Uri.EscapeDataString(Year),
            CycleCodes.Collegial,
            Roles.Specialiste);
        using HttpResponseMessage dashboardResponse = await _restricted.Client.SendAsync(dashboard);
        Assert.Equal(HttpStatusCode.OK, dashboardResponse.StatusCode);

        using HttpRequestMessage profile = _restricted.CreateRequest(
            "/api/v1/students/profile-overview?studentCode=" + Uri.EscapeDataString(StudentCode) + "&schoolYear=" + Uri.EscapeDataString(Year),
            CycleCodes.Collegial,
            Roles.Specialiste);
        using HttpResponseMessage profileResponse = await _restricted.Client.SendAsync(profile);
        Assert.Equal(HttpStatusCode.OK, profileResponse.StatusCode);

        // A retired role slug ("viewer") is not a stored role and is denied.
        using HttpRequestMessage retired = _restricted.CreateRequest(
            "/api/v1/students/dashboard-summary?schoolYear=" + Uri.EscapeDataString(Year),
            CycleCodes.Collegial,
            "viewer");
        using HttpResponseMessage retiredResponse = await _restricted.Client.SendAsync(retired);
        ApiErrorResponse? retiredError = await retiredResponse.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, retiredResponse.StatusCode);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, retiredError?.Code);
    }

    [Fact]
    public async Task CompanionClientReadsTheDashboardSummary()
    {
        StudentReadSliceHttpClient client = new(_open.Client)
        {
            SessionToken = "slice-token",
            ActiveCycleCode = CycleCodes.Collegial,
            SelectedSchoolYear = Year,
            AppVersion = "0.1.0",
        };

        StudentDashboardSummaryResponse summary = await client.GetDashboardSummaryAsync(Year);

        Assert.Equal(4, summary.Total);
        Assert.Equal(CycleCodes.Collegial, summary.CycleCode);
    }

    private sealed class StudentReadSliceTestHost : IAsyncDisposable
    {
        private readonly string _dbPath;
        private readonly WebApplication _app;

        private StudentReadSliceTestHost(string dbPath, WebApplication app, HttpClient client)
        {
            _dbPath = dbPath;
            _app = app;
            Client = client;
        }

        public HttpClient Client { get; }

        public static async Task<StudentReadSliceTestHost> StartAsync(bool restrictPages)
        {
            string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-student-slice-{Guid.NewGuid():N}.db");
            WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Development",
                ContentRootPath = AppContext.BaseDirectory,
                ApplicationName = "Pencil2.Server.Tests",
            });
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<TimeProvider>(new FixedClock());
            builder.Services.AddSingleton<AmbientCurrentUser>();
            builder.Services.AddSingleton<ICurrentUser>(sp => sp.GetRequiredService<AmbientCurrentUser>());
            builder.Services.AddPencil2Data(dbPath, static () => null, encryptionEnabled: false);
            builder.Services.AddSingleton<ServerRequestContextAccessor>();
            builder.Services.AddSingleton<ServerActorProvider>();
            builder.Services.AddSingleton<IActorProvider>(sp => sp.GetRequiredService<ServerActorProvider>());
            builder.Services.AddExceptionHandler<Pencil2.Server.Reliability.ApiExceptionHandler>();
            builder.Services.AddProblemDetails();

            WebApplication app = builder.Build();
            app.UseExceptionHandler();
            app.Use(async (context, next) =>
            {
                ServerRequestContextAccessor accessor = context.RequestServices.GetRequiredService<ServerRequestContextAccessor>();
                AmbientCurrentUser ambient = context.RequestServices.GetRequiredService<AmbientCurrentUser>();
                string role = context.Request.Headers["X-Test-Role"].FirstOrDefault() ?? Roles.Specialiste;
                string? cycle = context.Request.Headers[Pencil2HttpHeaders.CycleCode].FirstOrDefault();
                string? year = context.Request.Headers[Pencil2HttpHeaders.SchoolYear].FirstOrDefault();
                OpaqueSessionRecord session = new(
                    "test",
                    1,
                    "synthetic-user",
                    null,
                    role,
                    [CycleCodes.Collegial, CycleCodes.Qualifiant],
                    1,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow.AddHours(1),
                    DateTimeOffset.UtcNow.AddHours(1));
                using IDisposable userScope = ambient.BeginScope(new RequestCurrentUser(1, "synthetic-user"));
                using IDisposable requestScope = accessor.BeginScope(new ServerRequestContext(session, cycle, year, null));
                await next(context);
            });
            app.MapStudentReadSliceEndpoints();
            await SeedAsync(app.Services, restrictPages);
            await app.StartAsync();
            return new StudentReadSliceTestHost(dbPath, app, app.GetTestClient());
        }

#pragma warning disable CA1822 // Request headers do not depend on host instance state.
        public HttpRequestMessage CreateRequest(string path, string cycleCode, string role)
        {
            HttpRequestMessage request = new(HttpMethod.Get, path);
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, cycleCode);
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolYear, Year);
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, "0.1.0");
            request.Headers.TryAddWithoutValidation("X-Test-Role", role);
            return request;
        }
#pragma warning restore CA1822

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (File.Exists(_dbPath))
            {
                File.Delete(_dbPath);
            }
        }

        private static async Task SeedAsync(IServiceProvider services, bool restrictPages)
        {
            IDbContextFactory<Pencil2DbContext> factory = services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
            await using Pencil2DbContext db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();
            db.Cycles.AddRange(
                new Cycle { Code = CycleCodes.Collegial, LabelAr = "الثانوي الإعدادي", SortOrder = 1, IsActive = true },
                new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "الثانوي التأهيلي", SortOrder = 2, IsActive = true });
            db.EducationLevels.AddRange(
                new EducationLevel { LevelCode = "1AC", CycleCode = CycleCodes.Collegial, LabelAr = "الأولى إعدادي", SortOrder = 1, IsActive = true },
                new EducationLevel { LevelCode = "2BAC", CycleCode = CycleCodes.Qualifiant, LabelAr = "الثانية بكالوريا", SortOrder = 1, IsActive = true });
            db.Sections.AddRange(
                SectionRow("1AC-1", Year, CycleCodes.Collegial, "1AC"),
                SectionRow("1AC-2", Year, CycleCodes.Collegial, "1AC"),
                SectionRow("1AC-9", Year, CycleCodes.Collegial, "1AC"),
                SectionRow("2BAC-1", Year, CycleCodes.Qualifiant, "2BAC"));
            await db.SaveChangesAsync();

            Student current = StudentRow(StudentCode, FullName, Year, CycleCodes.Collegial, "1AC-1", StudentStatus.Active, "ذكر", new DateOnly(2012, 1, 1), FamilySecret);
            Student female = StudentRow("STU-READ-2", "تلميذة القراءة", Year, CycleCodes.Collegial, "1AC-1", StudentStatus.Active, "أنثى", new DateOnly(2013, 6, 1), null);
            Student dropout = StudentRow("STU-READ-3", "تلميذ منقطع", Year, CycleCodes.Collegial, "1AC-2", StudentStatus.Dropout, null, null, null);
            Student absent = StudentRow("STU-READ-4", "تلميذ غير ملتحق", Year, CycleCodes.Collegial, "1AC-1", StudentStatus.NotEnrolled, "unknown", null, null);
            Student archived = StudentRow("STU-READ-5", "تلميذ مؤرشف", Year, CycleCodes.Collegial, "1AC-9", StudentStatus.Active, "ذكر", null, null);
            archived.ArchivedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Student otherCycle = StudentRow("STU-OTHER-1", OtherName, Year, CycleCodes.Qualifiant, "2BAC-1", StudentStatus.Active, "ذكر", null, null);
            db.Students.AddRange(current, female, dropout, absent, archived, otherCycle);
            await db.SaveChangesAsync();

            db.StudentProfileData.Add(new StudentProfileData
            {
                StudentId = checked((int)current.Id),
                StudentCode = current.Code,
                TabKey = "health",
                DataJson = "{\"health_gen\":\"" + HealthSecret + "\"}",
                SchoolYear = Year,
                CycleCode = CycleCodes.Collegial,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });
            db.StudentMovements.Add(new StudentMovement
            {
                StudentId = checked((int)current.Id),
                MovementType = MovementType.Arrival,
                MovementDate = new DateOnly(2025, 9, 1),
                Notes = MovementSecret,
                SchoolYear = Year,
                CycleCode = CycleCodes.Collegial,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });
            if (restrictPages)
            {
                // Legacy rows denying Spécialiste: inert history under ADR 0004.
                db.PageRoleAccess.AddRange(
                    new PageRoleAccessRow { PageKey = StudentReadSliceEndpoints.DashboardPageKey, Role = Roles.Specialiste, Allowed = false },
                    new PageRoleAccessRow { PageKey = StudentReadSliceEndpoints.ProfilePageKey, Role = Roles.Specialiste, Allowed = false });
            }

            await db.SaveChangesAsync();
        }

        private static Section SectionRow(string code, string schoolYear, string cycleCode, string levelCode) => new()
        {
            SectionCode = code,
            RawName = code,
            NormalizedName = code.ToLowerInvariant(),
            CycleCode = cycleCode,
            LevelCode = levelCode,
            SchoolYear = schoolYear,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        private static Student StudentRow(
            string code,
            string fullName,
            string schoolYear,
            string cycleCode,
            string section,
            StudentStatus status,
            string? gender,
            DateOnly? birthDate,
            string? familyName) => new()
        {
            Code = code,
            FullName = fullName,
            FamilyName = familyName,
            Section = section,
            Level = cycleCode == CycleCodes.Qualifiant ? "2BAC" : "1AC",
            SchoolName = "Test School",
            SchoolYear = schoolYear,
            Status = status,
            RegistrationType = "new",
            CycleCode = cycleCode,
            Gender = gender,
            BirthDate = birthDate,
            BirthPlace = "فاس",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        private sealed class FixedClock : TimeProvider
        {
            public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

            public override DateTimeOffset GetUtcNow() => new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        }
    }
}
