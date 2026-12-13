using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class AuthAndSessionIsolationTests : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory;

    public AuthAndSessionIsolationTests(Pencil2ServerTestFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HealthEndpointsReportOkAndReady()
    {
        using HttpClient http = _factory.CreateClient();

        HttpResponseMessage healthResponse = await http.GetAsync(new Uri("/healthz", UriKind.Relative));
        HttpResponseMessage readyResponse = await http.GetAsync(new Uri("/readyz", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);
    }

    [Fact]
    public async Task LoginMeAndLogoutRevokesOpaqueTokenImmediately()
    {
        Pencil2HttpPilotClient client = _factory.CreatePilotClient();

        LoginResponse login = await client.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword));

        Assert.False(string.IsNullOrWhiteSpace(login.SessionToken));
        Assert.Equal(Pencil2ServerTestFactory.SupervisorUserName, login.Session.UserName);

        SessionInfoDto me = await client.GetMeAsync();

        Assert.Equal(_factory.SupervisorUserId, me.UserId);
        Assert.Equal(Roles.Censeur, me.Role);

        await client.LogoutAsync();

        Pencil2ApiException unauthorized = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.GetMeAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
    }

    [Fact]
    public async Task EveryRoleCanSelectAnotherSupportedEducationCycleButNotAnUnknownOne()
    {
        Pencil2HttpPilotClient client = _factory.CreatePilotClient();

        await client.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword));

        // ADR 0004: the Censeur holds no cycle assignment, yet may select Qualifiant.
        client.ActiveCycleCode = CycleCodes.Qualifiant;
        StudentListResponse qualifiant = await client.ListStudentsAsync(
            new StudentListRequest(_factory.CurrentSchoolYear));
        Assert.Contains(
            qualifiant.Items,
            student => student.Code == Pencil2ServerTestFactory.QualifiantStudent1Code);
        Assert.All(qualifiant.Items, student => Assert.Equal(CycleCodes.Qualifiant, student.CycleCode));

        // An unsupported cycle code is still refused before the endpoint runs.
        client.ActiveCycleCode = "cycle-inexistant";
        Pencil2ApiException forbidden = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.ListStudentsAsync(new StudentListRequest(_factory.CurrentSchoolYear)));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal("CYCLE_FORBIDDEN", forbidden.ErrorCode);
    }

    [Fact]
    public async Task OutdatedClientAppVersionReturns426UpgradeRequired()
    {
        Pencil2HttpPilotClient client = _factory.CreatePilotClient();
        client.AppVersion = "0.1.0";
        await client.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword));

        client.AppVersion = "0.0.1";

        Pencil2ApiException upgradeRequired = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.GetMeAsync());

        Assert.Equal(HttpStatusCode.UpgradeRequired, upgradeRequired.StatusCode);
    }

    [Fact]
    public async Task ConcurrentLoggedInUsersRecordSeparateAuditActors()
    {
        Pencil2HttpPilotClient supervisorClient = _factory.CreatePilotClient();
        Pencil2HttpPilotClient guardianClient = _factory.CreatePilotClient();

        await Task.WhenAll(
            supervisorClient.LoginAsync(
                new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword)),
            guardianClient.LoginAsync(
                new LoginRequest(Pencil2ServerTestFactory.GuardianUserName, Pencil2ServerTestFactory.TestPassword)));

        supervisorClient.ActiveCycleCode = CycleCodes.Collegial;
        guardianClient.ActiveCycleCode = CycleCodes.Collegial;

        DateOnly absenceDate = Pencil2ServerTestFactory.GetValidAbsenceDate();

        SaveDailyAbsencesRequest supervisorRequest = new(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate,
            [
                new DailyAbsenceRowDto(
                    Pencil2ServerTestFactory.CollegialStudent1Code,
                    AbsenceTypeText.Unjustified,
                    Hours: 1.0,
                    IsFullDay: false,
                    SlotKey: "8-9"),
            ],
            []);

        SaveDailyAbsencesRequest guardianRequest = new(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate,
            [
                new DailyAbsenceRowDto(
                    Pencil2ServerTestFactory.CollegialStudent2Code,
                    AbsenceTypeText.Justified,
                    Hours: 2.0,
                    IsFullDay: false,
                    SlotKey: "9-10"),
            ],
            []);

        Task<SaveDailyAbsencesResponse> supervisorSave = supervisorClient.SaveDailyAbsencesAsync(
            supervisorRequest,
            operationId: $"op-concurrent-supervisor-{Guid.NewGuid():N}");
        Task<SaveDailyAbsencesResponse> guardianSave = guardianClient.SaveDailyAbsencesAsync(
            guardianRequest,
            operationId: $"op-concurrent-guardian-{Guid.NewGuid():N}");

        await Task.WhenAll(supervisorSave, guardianSave);

        await using Pencil2DbContext db = _factory.CreateDbContext();

        AbsenceDay supervisorDay = await db.AbsenceDays
            .AsNoTracking()
            .SingleAsync(d =>
                d.SchoolYear == _factory.CurrentSchoolYear &&
                d.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code &&
                d.AbsenceDate == absenceDate);

        AbsenceDay guardianDay = await db.AbsenceDays
            .AsNoTracking()
            .SingleAsync(d =>
                d.SchoolYear == _factory.CurrentSchoolYear &&
                d.StudentCode == Pencil2ServerTestFactory.CollegialStudent2Code &&
                d.AbsenceDate == absenceDate);

        string supervisorDayEntityId = supervisorDay.Id.ToString(CultureInfo.InvariantCulture);
        string guardianDayEntityId = guardianDay.Id.ToString(CultureInfo.InvariantCulture);

        AuditLogEntry supervisorAudit = await db.AuditLog
            .AsNoTracking()
            .SingleAsync(a =>
                a.EntityType == nameof(AbsenceDay) &&
                a.EntityId == supervisorDayEntityId);

        AuditLogEntry guardianAudit = await db.AuditLog
            .AsNoTracking()
            .SingleAsync(a =>
                a.EntityType == nameof(AbsenceDay) &&
                a.EntityId == guardianDayEntityId);

        Assert.Equal(_factory.SupervisorUserId, supervisorAudit.ActorUserId);
        Assert.Equal(_factory.GuardianUserId, guardianAudit.ActorUserId);
        Assert.NotEqual(supervisorAudit.ActorUserId, guardianAudit.ActorUserId);
    }
}
