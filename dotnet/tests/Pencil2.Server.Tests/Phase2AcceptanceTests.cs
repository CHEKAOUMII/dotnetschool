using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Xunit;

namespace Pencil2.Server.Tests;

/// <summary>
/// Phase 2 acceptance over live HTTP on the in-process host: a lost response after a
/// committed absence write, and two office sessions overlapping without mixing actor or cycle.
/// </summary>
public sealed class Phase2AcceptanceTests : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory;

    public Phase2AcceptanceTests(Pencil2ServerTestFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LostResponseAfterCommittedAbsenceWriteReplaysOriginalResponseAndOneAudit()
    {
        await Phase2AcceptanceScenarios.AssertLostResponseReplaysSingleAbsenceMutationAsync(
            Phase2AcceptanceSession.ForSqlite(_factory),
            nonSundayDaysBack: 0);
    }

    [Fact]
    public async Task OverlappingOfficeSessionsIsolateActorContextAndAbsenceData()
    {
        await Phase2AcceptanceScenarios.AssertOverlappingOfficesStayIsolatedAsync(
            Phase2AcceptanceSession.ForSqlite(_factory),
            nonSundayDaysBack: 1);
    }
}

public sealed record Phase2AcceptanceSession(
    string CurrentSchoolYear,
    long GuardianUserId,
    long SupervisorUserId,
    long PrincipalUserId,
    Func<DelegatingHandler?, HttpClient> CreateHttpClient,
    Func<Pencil2DbContext> CreateDbContext,
    Func<ServerOperationalDbContext> CreateOperationalDbContext)
{
    public static Phase2AcceptanceSession ForSqlite(Pencil2ServerTestFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return new Phase2AcceptanceSession(
            factory.CurrentSchoolYear,
            factory.GuardianUserId,
            factory.SupervisorUserId,
            factory.PrincipalUserId,
            handler => Phase2AcceptanceHttp.Create(factory, handler),
            factory.CreateDbContext,
            () => factory.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>().CreateDbContext());
    }

    public static Phase2AcceptanceSession ForHost(
        WebApplicationFactory<Program> factory,
        string currentSchoolYear,
        long guardianUserId,
        long supervisorUserId,
        long principalUserId)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return new Phase2AcceptanceSession(
            currentSchoolYear,
            guardianUserId,
            supervisorUserId,
            principalUserId,
            handler => Phase2AcceptanceHttp.Create(factory, handler),
            () => factory.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContext(),
            () => factory.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>().CreateDbContext());
    }
}

internal static class Phase2AcceptanceHttp
{
    public static HttpClient Create(WebApplicationFactory<Program> factory, DelegatingHandler? outer)
    {
        ArgumentNullException.ThrowIfNull(factory);
        HttpMessageHandler serverHandler = factory.Server.CreateHandler();
        if (outer is null)
        {
            return new HttpClient(serverHandler)
            {
                BaseAddress = factory.Server.BaseAddress,
            };
        }

        outer.InnerHandler = serverHandler;
        return new HttpClient(outer)
        {
            BaseAddress = factory.Server.BaseAddress,
        };
    }
}

internal static class Phase2AcceptanceScenarios
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task AssertLostResponseReplaysSingleAbsenceMutationAsync(
        Phase2AcceptanceSession session,
        int nonSundayDaysBack)
    {
        LostDailySaveResponseHandler lostResponse = new();
        using HttpClient http = session.CreateHttpClient(lostResponse);
        Pencil2HttpPilotClient client = new(http);
        await client.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.GuardianUserName,
            Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);

        DateOnly absenceDate = Pencil2ServerTestFactory.GetValidAbsenceDate(nonSundayDaysBack);
        string operationId = "phase2-lost-" + Guid.NewGuid().ToString("N");
        SaveDailyAbsencesRequest request = CollegialSave(
            session.CurrentSchoolYear,
            absenceDate,
            Pencil2ServerTestFactory.CollegialStudent1Code,
            AbsenceTypeText.Unjustified,
            hours: 2.0,
            slotKey: "8-9");

        HttpRequestException lost = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.SaveDailyAbsencesAsync(request, operationId));
        Assert.Contains("lost response", lost.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(lostResponse.CapturedBody));

        SaveDailyAbsencesResponse original = ReadSaveResponse(lostResponse.CapturedBody);
        Assert.Equal(operationId, original.OperationId);
        Assert.True(original.SavedCount >= 1);

        await AssertCommittedOutcomeAsync(session, operationId, session.GuardianUserId, original);
        await AssertSingleAbsenceMutationAsync(
            session,
            absenceDate,
            Pencil2ServerTestFactory.CollegialStudent1Code,
            CycleCodes.Collegial,
            AbsenceType.Unjustified,
            expectedHours: 2.0,
            session.GuardianUserId);

        SaveDailyAbsencesResponse replay = await client.SaveDailyAbsencesAsync(request, operationId);
        Assert.Equal(original, replay);

        await AssertCommittedOutcomeAsync(session, operationId, session.GuardianUserId, original);
        await AssertSingleAbsenceMutationAsync(
            session,
            absenceDate,
            Pencil2ServerTestFactory.CollegialStudent1Code,
            CycleCodes.Collegial,
            AbsenceType.Unjustified,
            expectedHours: 2.0,
            session.GuardianUserId);
    }

    public static async Task AssertOverlappingOfficesStayIsolatedAsync(
        Phase2AcceptanceSession session,
        int nonSundayDaysBack)
    {
        using HttpClient supervisorHttp = session.CreateHttpClient(null);
        using HttpClient principalHttp = session.CreateHttpClient(null);
        Pencil2HttpPilotClient supervisor = new(supervisorHttp);
        Pencil2HttpPilotClient principal = new(principalHttp);

        await Task.WhenAll(
            supervisor.LoginAsync(new LoginRequest(
                Pencil2ServerTestFactory.SupervisorUserName,
                Pencil2ServerTestFactory.TestPassword)),
            principal.LoginAsync(new LoginRequest(
                Pencil2ServerTestFactory.PrincipalUserName,
                Pencil2ServerTestFactory.TestPassword)));

        Assert.False(string.IsNullOrWhiteSpace(supervisor.SessionToken));
        Assert.False(string.IsNullOrWhiteSpace(principal.SessionToken));
        Assert.NotEqual(supervisor.SessionToken, principal.SessionToken);

        supervisor.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);
        principal.SetDestination(CycleCodes.Qualifiant, session.CurrentSchoolYear);

        DateOnly absenceDate = Pencil2ServerTestFactory.GetValidAbsenceDate(nonSundayDaysBack);
        string operationId = "phase2-offices-" + Guid.NewGuid().ToString("N");
        SaveDailyAbsencesRequest supervisorRequest = CollegialSave(
            session.CurrentSchoolYear,
            absenceDate,
            Pencil2ServerTestFactory.CollegialStudent1Code,
            AbsenceTypeText.Unjustified,
            hours: 1.0,
            slotKey: "8-9");
        SaveDailyAbsencesRequest principalRequest = new(
            session.CurrentSchoolYear,
            Pencil2ServerTestFactory.QualifiantSection,
            absenceDate,
            [
                new DailyAbsenceRowDto(
                    Pencil2ServerTestFactory.QualifiantStudent1Code,
                    AbsenceTypeText.Justified,
                    Hours: 3.0,
                    IsFullDay: false,
                    SlotKey: "10-11"),
            ],
            []);

        Task<SaveDailyAbsencesResponse> supervisorSave = supervisor.SaveDailyAbsencesAsync(
            supervisorRequest,
            operationId);
        Task<SaveDailyAbsencesResponse> principalSave = principal.SaveDailyAbsencesAsync(
            principalRequest,
            operationId);
        Task<SessionInfoDto> supervisorMe = supervisor.GetMeAsync();
        Task<SessionInfoDto> principalMe = principal.GetMeAsync();
        await Task.WhenAll(supervisorSave, principalSave, supervisorMe, principalMe);

        SaveDailyAbsencesResponse supervisorSaved = await supervisorSave;
        SaveDailyAbsencesResponse principalSaved = await principalSave;
        SessionInfoDto supervisorSession = await supervisorMe;
        SessionInfoDto principalSession = await principalMe;

        Assert.Equal(operationId, supervisorSaved.OperationId);
        Assert.Equal(operationId, principalSaved.OperationId);
        Assert.True(supervisorSaved.SavedCount >= 1);
        Assert.True(principalSaved.SavedCount >= 1);
        Assert.Equal(session.SupervisorUserId, supervisorSession.UserId);
        Assert.Equal(Roles.Censeur, supervisorSession.Role);
        Assert.Equal(session.PrincipalUserId, principalSession.UserId);
        Assert.Equal(Roles.Directeur, principalSession.Role);
        // ADR 0004: every role selects every supported cycle without assignments.
        Assert.Contains(CycleCodes.Collegial, supervisorSession.AllowedCycles);
        Assert.Contains(CycleCodes.Qualifiant, supervisorSession.AllowedCycles);
        Assert.Contains(CycleCodes.Collegial, principalSession.AllowedCycles);
        Assert.Contains(CycleCodes.Qualifiant, principalSession.AllowedCycles);

        SaveDailyAbsencesResponse supervisorReplay = await supervisor.SaveDailyAbsencesAsync(
            supervisorRequest,
            operationId);
        SaveDailyAbsencesResponse principalReplay = await principal.SaveDailyAbsencesAsync(
            principalRequest,
            operationId);
        Assert.Equal(supervisorSaved, supervisorReplay);
        Assert.Equal(principalSaved, principalReplay);

        await AssertCommittedOutcomeAsync(session, operationId, session.SupervisorUserId, supervisorSaved);
        await AssertCommittedOutcomeAsync(session, operationId, session.PrincipalUserId, principalSaved);
        await AssertSingleAbsenceMutationAsync(
            session,
            absenceDate,
            Pencil2ServerTestFactory.CollegialStudent1Code,
            CycleCodes.Collegial,
            AbsenceType.Unjustified,
            expectedHours: 1.0,
            session.SupervisorUserId);
        await AssertSingleAbsenceMutationAsync(
            session,
            absenceDate,
            Pencil2ServerTestFactory.QualifiantStudent1Code,
            CycleCodes.Qualifiant,
            AbsenceType.Justified,
            expectedHours: 3.0,
            session.PrincipalUserId);

        DailyAbsencesScreenResponse collegialScreen = await supervisor.GetDailyAbsencesScreenAsync(
            session.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate);
        DailyAbsenceRowDto collegialRow = Assert.Single(collegialScreen.AbsenceDays);
        Assert.Equal(Pencil2ServerTestFactory.CollegialStudent1Code, collegialRow.StudentCode);
        Assert.Equal(1.0, collegialRow.Hours, precision: 6);
        Assert.Equal(CycleCodes.Collegial, collegialScreen.CycleCode);
        Assert.DoesNotContain(
            collegialScreen.Students,
            student => student.Code == Pencil2ServerTestFactory.QualifiantStudent1Code);

        DailyAbsencesScreenResponse qualifiantScreen = await principal.GetDailyAbsencesScreenAsync(
            session.CurrentSchoolYear,
            Pencil2ServerTestFactory.QualifiantSection,
            absenceDate);
        DailyAbsenceRowDto qualifiantRow = Assert.Single(qualifiantScreen.AbsenceDays);
        Assert.Equal(Pencil2ServerTestFactory.QualifiantStudent1Code, qualifiantRow.StudentCode);
        Assert.Equal(3.0, qualifiantRow.Hours, precision: 6);
        Assert.Equal(AbsenceTypeText.Justified, qualifiantRow.AbsenceType);
        Assert.Equal(CycleCodes.Qualifiant, qualifiantScreen.CycleCode);
        Assert.DoesNotContain(
            qualifiantScreen.Students,
            student => student.Code == Pencil2ServerTestFactory.CollegialStudent1Code);

        StudentListResponse collegialRoster = await supervisor.ListStudentsAsync(
            new StudentListRequest(session.CurrentSchoolYear));
        Assert.Contains(
            collegialRoster.Items,
            student => student.Code == Pencil2ServerTestFactory.CollegialStudent1Code);
        Assert.DoesNotContain(
            collegialRoster.Items,
            student => student.Code == Pencil2ServerTestFactory.QualifiantStudent1Code);
        Assert.All(collegialRoster.Items, student => Assert.Equal(CycleCodes.Collegial, student.CycleCode));

        StudentListResponse qualifiantRoster = await principal.ListStudentsAsync(
            new StudentListRequest(session.CurrentSchoolYear));
        Assert.Contains(
            qualifiantRoster.Items,
            student => student.Code == Pencil2ServerTestFactory.QualifiantStudent1Code);
        Assert.DoesNotContain(
            qualifiantRoster.Items,
            student => student.Code == Pencil2ServerTestFactory.CollegialStudent1Code);
        Assert.All(qualifiantRoster.Items, student => Assert.Equal(CycleCodes.Qualifiant, student.CycleCode));

        // ADR 0004: selecting the other supported cycle needs no assignment row.
        supervisor.ActiveCycleCode = CycleCodes.Qualifiant;
        StudentListResponse supervisorQualifiant = await supervisor.ListStudentsAsync(
            new StudentListRequest(session.CurrentSchoolYear));
        Assert.Contains(
            supervisorQualifiant.Items,
            student => student.Code == Pencil2ServerTestFactory.QualifiantStudent1Code);
        supervisor.ActiveCycleCode = CycleCodes.Collegial;

        await using (ServerOperationalDbContext beforeLogout = session.CreateOperationalDbContext())
        {
            Assert.Equal(1, await beforeLogout.Sessions.CountAsync(row => row.UserId == session.SupervisorUserId));
            Assert.Equal(1, await beforeLogout.Sessions.CountAsync(row => row.UserId == session.PrincipalUserId));
        }

        await principal.LogoutAsync();

        SessionInfoDto supervisorStillIn = await supervisor.GetMeAsync();
        Assert.Equal(session.SupervisorUserId, supervisorStillIn.UserId);
        Pencil2ApiException principalSignedOut = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => principal.GetMeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, principalSignedOut.StatusCode);

        await using ServerOperationalDbContext afterLogout = session.CreateOperationalDbContext();
        Assert.Equal(1, await afterLogout.Sessions.CountAsync(row => row.UserId == session.SupervisorUserId));
        Assert.Equal(0, await afterLogout.Sessions.CountAsync(row => row.UserId == session.PrincipalUserId));
    }

    private static SaveDailyAbsencesRequest CollegialSave(
        string schoolYear,
        DateOnly absenceDate,
        string studentCode,
        string absenceType,
        double hours,
        string slotKey)
    {
        return new SaveDailyAbsencesRequest(
            schoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate,
            [
                new DailyAbsenceRowDto(
                    studentCode,
                    absenceType,
                    hours,
                    IsFullDay: false,
                    SlotKey: slotKey),
            ],
            []);
    }

    private static SaveDailyAbsencesResponse ReadSaveResponse(string json)
    {
        SaveDailyAbsencesResponse? response = JsonSerializer.Deserialize<SaveDailyAbsencesResponse>(json, JsonOptions);
        Assert.NotNull(response);
        return response;
    }

    internal static async Task AssertCommittedOutcomeAsync(
        Phase2AcceptanceSession session,
        string operationId,
        long userId,
        SaveDailyAbsencesResponse expected)
    {
        await using ServerOperationalDbContext operational = session.CreateOperationalDbContext();
        List<ServerIdempotencyRow> rows = await operational.IdempotencyOutcomes
            .AsNoTracking()
            .Where(row => row.OperationId == operationId && row.UserId == userId)
            .ToListAsync();
        ServerIdempotencyRow stored = Assert.Single(rows);
        Assert.Equal("absences.daily-save", stored.RouteKey);
        Assert.False(stored.IsInFlight);
        Assert.Equal(StatusCodes.Status200OK, stored.StatusCode);
        Assert.Equal(expected, ReadSaveResponse(stored.ResponseBodyJson));
    }

    internal static async Task AssertSingleAbsenceMutationAsync(
        Phase2AcceptanceSession session,
        DateOnly absenceDate,
        string studentCode,
        string cycleCode,
        AbsenceType absenceType,
        double expectedHours,
        long actorUserId)
    {
        await using Pencil2DbContext db = session.CreateDbContext();
        string month = absenceDate.Month.ToString(CultureInfo.InvariantCulture);

        List<AbsenceDay> monthDays = await db.AbsenceDays
            .AsNoTracking()
            .Where(day =>
                day.SchoolYear == session.CurrentSchoolYear &&
                day.StudentCode == studentCode &&
                day.CycleCode == cycleCode &&
                day.DeletedAt == null &&
                day.AbsenceDate.Year == absenceDate.Year &&
                day.AbsenceDate.Month == absenceDate.Month)
            .ToListAsync();
        AbsenceDay savedDay = Assert.Single(monthDays, day => day.AbsenceDate == absenceDate);
        Assert.Equal(expectedHours, savedDay.Hours, precision: 6);
        Assert.Equal(absenceType, savedDay.AbsenceType);
        Assert.Equal(cycleCode, savedDay.CycleCode);

        List<Absence> totals = await db.Absences
            .AsNoTracking()
            .Where(row =>
                row.SchoolYear == session.CurrentSchoolYear &&
                row.StudentCode == studentCode &&
                row.CycleCode == cycleCode &&
                row.AbsenceType == absenceType &&
                row.Month == month &&
                row.DeletedAt == null)
            .ToListAsync();
        Absence total = Assert.Single(totals);
        Assert.Equal(monthDays.Sum(day => day.Hours), total.Hours, precision: 6);

        string entityId = savedDay.Id.ToString(CultureInfo.InvariantCulture);
        List<AuditLogEntry> audits = await db.AuditLog
            .AsNoTracking()
            .Where(row => row.EntityType == nameof(AbsenceDay) && row.EntityId == entityId)
            .ToListAsync();
        AuditLogEntry audit = Assert.Single(audits);
        Assert.Equal(AuditAction.Created, audit.Action);
        Assert.Equal(actorUserId, audit.ActorUserId);
        Assert.Equal(cycleCode, audit.CycleCode);
    }

    internal sealed class LostDailySaveResponseHandler : DelegatingHandler
    {
        private int _remaining = 1;

        public string? CapturedBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
            if (!ShouldDrop(request, response))
            {
                return response;
            }

            try
            {
                CapturedBody = await response.Content.ReadAsStringAsync(cancellationToken);
            }
            finally
            {
                response.Dispose();
            }

            throw new HttpRequestException("Simulated lost response after the absence write committed.");
        }

        private bool ShouldDrop(HttpRequestMessage request, HttpResponseMessage response)
        {
            if (_remaining == 0 || !response.IsSuccessStatusCode || request.Method != HttpMethod.Post)
            {
                return false;
            }

            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (!path.EndsWith("/api/v1/absences/daily-save", StringComparison.Ordinal))
            {
                return false;
            }

            _remaining--;
            return true;
        }
    }
}
