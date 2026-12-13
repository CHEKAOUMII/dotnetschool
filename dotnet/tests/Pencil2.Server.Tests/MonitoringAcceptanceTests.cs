using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Councils;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Monitoring;
using Xunit;
using static Pencil2.Server.Tests.UserLifecycleTestSupport;

namespace Pencil2.Server.Tests;

public sealed class MonitoringAcceptanceTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private static readonly Uri Https = new("https://localhost");
    private const string StaffName = "content-owner";
    private const string TechnicalPassword = "Synthetic monitoring test only!";

    [Theory]
    [InlineData(Pencil2ServerTestFactory.PrincipalUserName)]
    [InlineData(Pencil2ServerTestFactory.SupervisorUserName)]
    [InlineData(Pencil2ServerTestFactory.GuardianUserName)]
    [InlineData(Pencil2ServerTestFactory.SpecialisteUserName)]
    public async Task SchoolRolesHaveNoConsolePageOrTechnicalSession(string name)
    {
        LoginResponse login = await RawLoginAsync(factory, name, Pencil2ServerTestFactory.TestPassword);
        Assert.DoesNotContain(RoleCapabilities.AllowedPages(login.Session.Role),
            page => page.Contains("monitor", StringComparison.OrdinalIgnoreCase));
        await AssertSchoolSessionDeniedAsync(login.SessionToken);
    }

    [Fact]
    public async Task PersonalDirecteurCanEditApproveAndAdministerWithAttributionButNeverGrantMonitoring()
    {
        await ClassCouncilOverviewTests.SeedCouncilDataAsync(factory);
        Pencil2HttpPilotClient director = await LoginDirecteurAsync(factory);
        const string temporary = "Temporary#2026!";
        const string changed = "Changed#2026!";
        long actorId = await director.CreateUserIdAsync(
            new CreateUserRequest("مسؤول المحتوى", StaffName, Roles.Directeur, temporary), OpId());
        LoginResponse owner = await CompletePasswordChangeAsync(factory, StaffName, temporary, changed);
        Assert.Equal(actorId, owner.Session.UserId);
        Assert.Equal(Roles.Directeur, owner.Session.Role);
        Assert.Equal(RoleCapabilities.PageIds, RoleCapabilities.AllowedPages(owner.Session.Role));
        Assert.True(RoleCapabilities.AllFixed.SetEquals(RoleCapabilities.CapabilitiesFor(owner.Session.Role)));
        await AssertSchoolSessionDeniedAsync(owner.SessionToken);

        using HttpClient http = factory.CreateClient();
        Pencil2HttpPilotClient personal = new(http) { SessionToken = owner.SessionToken };
        personal.SetDestination(CycleCodes.Collegial, factory.CurrentSchoolYear);
        long employeeId = await personal.CreateUserIdAsync(
            new CreateUserRequest("موظف تجريبي", "other-staff", Roles.Censeur, temporary), OpId());
        UserAdminDto employee = await RequireUserAsync(personal, employeeId);
        await personal.SetUserRoleAsync(employeeId, new ChangeUserRoleRequest(Roles.Directeur, employee.Revision), OpId());
        LoginResponse promoted = await CompletePasswordChangeAsync(factory, employee.Name, temporary, changed);
        Assert.Equal(Roles.Directeur, promoted.Session.Role);
        await AssertSchoolSessionDeniedAsync(promoted.SessionToken);

        await using Pencil2DbContext db = factory.CreateDbContext();
        Student student = await db.Students.AsNoTracking().SingleAsync(s =>
            s.Code == Pencil2ServerTestFactory.CollegialStudent2Code);
        StudentManagementClient students = new(http);
        string year = factory.CurrentSchoolYear;
        StudentRegisterSaveResponse edit = await students.SaveStudentAsync(
            new(year, student.Id, new Dictionary<string, string?> { ["birth_place"] = "الرباط" }, student.UpdatedAt),
            OpId(), new StudentManagementCallScope(owner.SessionToken, CycleCodes.Collegial, year, personal.AppVersion));
        Assert.Equal(1, edit.Updated);

        ClassCouncilOverviewHttpClient council = new(http);
        ClassCouncilOverviewCallScope scope = new(owner.SessionToken, CycleCodes.Collegial, year, personal.AppVersion);
        ClassCouncilOverviewResponse preview = await council.GetOverviewAsync(
            year, ClassCouncilTermCodes.Term1, student.Section!, null, scope);
        var row = preview.Result.Rows.Single(r => r.StudentCode == student.Code);
        var approval = await council.ApproveDecisionsAsync(
            new(year, ClassCouncilTermCodes.Term1, student.Section!,
                [new(student.Code, row.LiveInputSnapshotHash, "PASS", "ناجح")]), scope, OpId());
        Assert.True(approval.Succeeded, string.Join(", ", approval.BlockedReasons));
        ClassCouncilDecision decision = await db.Set<ClassCouncilDecision>()
            .SingleAsync(d => d.StudentCode == student.Code && d.IsCurrent);
        Assert.Equal(actorId.ToString(CultureInfo.InvariantCulture), decision.ApprovedByUserId);
        Assert.Equal(StaffName, decision.ApprovedByName);
        var audit = await db.AuditLog.Where(a => a.ActorUserId == actorId).ToListAsync();
        Assert.Contains(audit, a => a.EntityType == nameof(Student) && a.Action == AuditAction.Updated
            && a.EntityId == student.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Contains(audit, a => a.EntityType == nameof(ClassCouncilDecision)
            && a.EntityId == decision.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Contains(audit, a => a.EntityType == nameof(UserAccount) && a.Action == AuditAction.Updated
            && a.EntityId == employeeId.ToString(CultureInfo.InvariantCulture));

        UserAdminDto account = await RequireUserAsync(director, actorId);
        await director.SetUserDisabledAsync(actorId, new SetUserDisabledRequest(true, account.Revision), OpId());
        Assert.Equal(HttpStatusCode.Unauthorized, await RawGetMeStatusAsync(factory, owner.SessionToken));
        await AssertTechnicalSessionIsSeparateAsync(owner.SessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized, await RawGetMeStatusAsync(factory, owner.SessionToken));
    }

    private async Task AssertSchoolSessionDeniedAsync(string token)
    {
        using HttpClient http = factory.CreateClient();
        http.BaseAddress = Https;
        http.DefaultRequestHeaders.Add(Pencil2HttpHeaders.SessionToken, token);
        using HttpResponseMessage me = await http.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        foreach (string path in new[] { "/monitor/", "/monitor/dashboard.js", "/monitor/snapshot", "/monitor/export" })
        {
            using HttpResponseMessage response = await http.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }
    }

    private WebApplicationFactory<Program> CreateTechnicalHost() => CreateTechnicalHost(factory);

    internal static WebApplicationFactory<Program> CreateTechnicalHost(WebApplicationFactory<Program> source)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] digest = Rfc2898DeriveBytes.Pbkdf2(TechnicalPassword, salt, 600_000, HashAlgorithmName.SHA256, 32);
        // Same spelling, independent credentials. RFC 6238 test vector at 59 seconds.
        return source.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("MonitoringAuth:Enabled", "true");
            builder.UseSetting("MonitoringAuth:Username", StaffName);
            builder.UseSetting("MonitoringAuth:PasswordHash", $"{Convert.ToBase64String(salt)}.{Convert.ToBase64String(digest)}");
            builder.UseSetting("MonitoringAuth:TotpSecret", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ");
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(new TotpClock()));
        });
    }

    internal static async Task LoginTechnicalAsync(HttpClient http)
    {
        http.BaseAddress = Https;
        using HttpResponseMessage login = await http.PostAsJsonAsync("/monitor/login",
            new { username = StaffName, password = TechnicalPassword, code = "287082" });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
    }

    [Fact]
    public async Task ConsoleAssetsAreServedOverHttpsWithoutCaching()
    {
        using var host = CreateTechnicalHost();
        using HttpClient insecureClient = host.CreateClient();
        using HttpResponseMessage insecure = await insecureClient.GetAsync("/monitor/login");
        Assert.Equal(HttpStatusCode.Forbidden, insecure.StatusCode);
        Assert.Contains("HTTPS", await insecure.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using HttpClient http = host.CreateClient();
        await LoginTechnicalAsync(http);
        foreach (string path in new[] { "login", "login.js", "styles.css", "", "dashboard.js" })
        {
            using HttpResponseMessage page = await http.GetAsync("/monitor/" + path);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.True(page.Headers.CacheControl?.NoStore);
            Assert.True(page.Headers.Contains("Content-Security-Policy"));
        }
    }

    [Theory]
    [InlineData("172.22.0.0/16", "::ffff:172.22.0.2", "https", 200)]
    [InlineData("172.22.0.0/16", "172.22.0.2", "http", 403)]
    [InlineData("172.22.0.0/16", "172.21.0.2", "https", 403)]
    [InlineData("", "172.22.0.2", "https", 403)]
    public async Task OnlyTrustedProxyCanForwardSecureLogin(
        string trusted, string peer, string protocol, int expected)
    {
        using var host = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Server:TrustedProxyNetworks", trusted));
        var context = await host.Server.SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(peer);
            http.Request.Scheme = "http";
            http.Request.Method = "GET";
            http.Request.Path = "/monitor/login";
            http.Request.Headers["X-Forwarded-Proto"] = protocol;
            http.Request.Headers["X-Forwarded-For"] = "192.0.2.12";
        });
        Assert.Equal(expected, context.Response.StatusCode);
        using StreamReader reader = new(context.Response.Body);
        string body = await reader.ReadToEndAsync();
        Assert.Equal(expected == 200, body.Contains("id=\"login-form\"", StringComparison.Ordinal));
    }

    private async Task AssertTechnicalSessionIsSeparateAsync(string disabledToken)
    {
        using var host = CreateTechnicalHost();
        using HttpClient http = host.CreateClient();
        await LoginTechnicalAsync(http);
        MonitoringSnapshot? snapshot = await http.GetFromJsonAsync<MonitoringSnapshot>("/monitor/snapshot");
        Assert.NotNull(snapshot);
        Assert.True(snapshot.DatabaseReady);
        using HttpResponseMessage export = await http.GetAsync("/monitor/export");
        Assert.Equal("attachment", export.Content.Headers.ContentDisposition?.DispositionType);
        Assert.DoesNotContain(StaffName, await export.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using HttpResponseMessage noSchool = await http.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, noSchool.StatusCode);
        http.DefaultRequestHeaders.Add(Pencil2HttpHeaders.SessionToken, disabledToken);
        using HttpResponseMessage disabled = await http.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
    }

    private sealed class TotpClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(59);
    }
}
