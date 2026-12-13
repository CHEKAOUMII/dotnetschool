using System.Net;
using Microsoft.EntityFrameworkCore;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.TestSupport;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class OperationReplayPhase2PostgreSqlAcceptanceTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task LegacyReplacementAndCheckedEditsShareStateAndRejectAmbiguousCommands()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var client = new Pencil2HttpPilotClient(http);
        await client.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        string year = session.CurrentSchoolYear;
        client.SetDestination(CycleCodes.Qualifiant, year);
        DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate();
        const string section = Pencil2ServerTestFactory.QualifiantSection;
        const string slot = "8-9";
        var legacy = new SaveDailyAbsencesRequest(year, section, date, [], [],
            [new(slot, ClassSessionStatus.NotHeld)]);
        await client.SaveDailyAbsencesAsync(legacy);
        var edit = legacy with
        {
            SessionStatuses = null,
            SessionStatusChanges = [new(slot, ClassSessionStatus.NotHeld, ClassSessionStatus.NoAbsence)],
        };

        foreach (var invalid in new[]
        {
            edit with { SessionStatuses = [] },
            edit with { SessionStatusChanges = [.. edit.SessionStatusChanges!, new(" 8-9 ", null, null)] },
        })
        {
            var error = await Assert.ThrowsAsync<Pencil2ApiException>(() => client.SaveDailyAbsencesAsync(invalid));
            Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
            Assert.Equal("INVALID_SESSION_STATUS", error.ErrorCode);
        }

        await client.SaveDailyAbsencesAsync(edit);
        await client.SaveDailyAbsencesAsync(legacy with { SessionStatuses = [] });
        var stale = await Assert.ThrowsAsync<Pencil2ApiException>(() => client.SaveDailyAbsencesAsync(edit));
        Assert.Equal("ABSENCE_SESSION_CONFLICT", stale.ErrorCode);
        Assert.Empty((await client.GetDailyAbsencesScreenAsync(year, section, date)).SessionStatuses);

        await client.SaveDailyAbsencesAsync(edit with
        {
            SessionStatusChanges = [new(slot, null, ClassSessionStatus.NoAbsence)],
        });
        var screen = await client.GetDailyAbsencesScreenAsync(year, section, date);
        Assert.Equal(ClassSessionStatus.NoAbsence, Assert.Single(screen.SessionStatuses).Status);
    }

    [PostgreSql19Fact]
    public async Task SameOperationArrivingAtTwoHostsCommitsOnceAndRejectsChangedPayload()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var secondHost = fixture.CreateSecondHost();
        using var firstHttp = session.CreateHttpClient(null);
        using var secondHttp = secondHost.CreateClient();
        var first = new Pencil2HttpPilotClient(firstHttp);
        var second = new Pencil2HttpPilotClient(secondHttp);
        var login = new LoginRequest(Pencil2ServerTestFactory.GuardianUserName, Pencil2ServerTestFactory.TestPassword);
        await first.LoginAsync(login);
        await second.LoginAsync(login);
        string year = session.CurrentSchoolYear;
        first.SetDestination(CycleCodes.Collegial, year);
        second.SetDestination(CycleCodes.Collegial, year);

        string code = Pencil2ServerTestFactory.CollegialStudent1Code;
        DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate();
        string id = Guid.NewGuid().ToString("N");
        var row = new DailyAbsenceRowDto(code, AbsenceTypeText.Unjustified, 1, false, SlotKey: "8-9");
        var request = new SaveDailyAbsencesRequest(year, Pencil2ServerTestFactory.CollegialSection, date,
            [row], [])
        {
            ExpectedDayRows = [],
            SessionStatusChanges = [new("9-10", null, ClassSessionStatus.NotHeld)],
        };

        // Block both INSERTs before either host claims the key in this disposable database.
        await using var blocker = session.CreateDbContext();
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlRawAsync("LOCK TABLE server_idempotency_outcomes IN SHARE MODE");
        var results = await ConcurrentOfficeWrites.ReleaseTogetherAsync<SaveDailyAbsencesResponse>(blocker,
            [first.SaveDailyAbsencesAsync(request, id), second.SaveDailyAbsencesAsync(request, id)]);
        Assert.Equal(id, results[0].OperationId);
        Assert.Equal(results[0], results[1]);

        var changed = request with { SessionStatusChanges = [new("9-10", null, ClassSessionStatus.NoAbsence)] };
        var conflict = await Assert.ThrowsAsync<Pencil2ApiException>(() => second.SaveDailyAbsencesAsync(changed, id));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("OPERATION_ID_PAYLOAD_MISMATCH", conflict.ErrorCode);
        await Phase2AcceptanceScenarios.AssertCommittedOutcomeAsync(session, id, session.GuardianUserId, results[0]);
        await Phase2AcceptanceScenarios.AssertSingleAbsenceMutationAsync(session, date, code, CycleCodes.Collegial,
            AbsenceType.Unjustified, 1, session.GuardianUserId);
        var screen = await second.GetDailyAbsencesScreenAsync(year, request.Section, date);
        var slot = Assert.Single(screen.SessionStatuses);
        Assert.Equal("9-10", slot.SlotKey);
        Assert.Equal(ClassSessionStatus.NotHeld, slot.Status);
    }
}
