using System.Net;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Issuance;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class OperationScopePostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task AuthenticatedIssuancePreparationReturnsOneIdAfterFailureAndHostReplacement()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var pilot = await LoginAsync(http, session.CurrentSchoolYear);
        var scope = new StudentProfileFullCallScope(pilot.SessionToken, CycleCodes.Collegial, session.CurrentSchoolYear, pilot.AppVersion);
        var client = new StudentProfileFullHttpClient(http);
        var profile = await client.GetProfileAsync(Pencil2ServerTestFactory.CollegialStudent1Code,
            session.CurrentSchoolYear, null, scope);
        Assert.False(string.IsNullOrWhiteSpace(profile.PreviewToken));
        var record = StudentProfileCalculationPreviewTests.BuildRecord(session.PrincipalUserId, profile, "ISS-SYNTHETIC");
        var request = new StudentProfilePrepareIssuanceRequest(record, profile.PreviewToken);
        const string op = CorrespondenceReplayPostgreSqlTests.FailedSaveOperationId;
        await CorrespondenceReplayPostgreSqlTests.RejectOutcomeAsync(session, "student-profile.issuance.prepare",
            () => client.PrepareIssuanceAsync(request, scope, op));
        await using var db = session.CreateDbContext();
        var rows = db.CalculationIssuances.AsNoTracking().Where(x => x.IssuanceKey == record.IssuanceKey);
        Assert.False(await rows.AnyAsync());
        var saved = await client.PrepareIssuanceAsync(request, scope, op);
        using var host = fixture.CreateSecondHost();
        using var other = host.CreateClient();
        var replay = await new StudentProfileFullHttpClient(other).PrepareIssuanceAsync(request, scope, op);
        Assert.Equal(saved.Id, replay.Id);
        Assert.Equal(saved.Id, (await rows.SingleAsync()).Id);
        await using var ledger = session.CreateOperationalDbContext();
        var outcome = await ledger.IdempotencyOutcomes.SingleAsync(x => x.OperationId == op);
        Assert.DoesNotContain(profile.PreviewToken, outcome.ResponseBodyJson);
    }

    [PostgreSql19Fact]
    public async Task BoundDomainBodyIsPartOfTheDigestEvenAfterModelBinding()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var client = await LoginAsync(http, session.CurrentSchoolYear);
        string id = Guid.NewGuid().ToString("N");
        var original = new Inspector
        {
            SchoolYear = session.CurrentSchoolYear, FirstName = "Test", LastName = "Synthetic", Specialty = "Math",
        };
        var saved = Assert.IsType<Inspector>((await client.SaveInspectorAsync(original, id)).Saved);
        Assert.Equal(saved.Id, (await client.SaveInspectorAsync(original, id)).Saved?.Id);
        original.FirstName = "Changed";
        await AssertMismatchAsync(() => client.SaveInspectorAsync(original, id));
        original.FirstName = "Test";
        original.SchoolYear = "2020/2021";
        await AssertMismatchAsync(() => client.SaveInspectorAsync(original, id));
        await using var db = session.CreateDbContext();
        var stored = await db.Inspectors.AsNoTracking().SingleAsync(x => x.LastName == "Synthetic");
        Assert.Equal(saved.Id, stored.Id);
        Assert.Equal("Test", stored.FirstName);
    }

    [PostgreSql19Fact]
    public async Task AnnualDeletionBindsBothTheRouteIdAndTheDataYearInTheQuery()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        string year = session.CurrentSchoolYear;
        var client = await LoginAsync(http, year);
        string id = Guid.NewGuid().ToString("N");
        var result = await client.DeleteAnnualAbsenceAsync(123, year, id);
        Assert.Equal(result, await client.DeleteAnnualAbsenceAsync(123, year, id));
        await AssertMismatchAsync(() => client.DeleteAnnualAbsenceAsync(124, year, id));
        await AssertMismatchAsync(() => client.DeleteAnnualAbsenceAsync(123, "2020/2021", id));
        client.SetDestination(CycleCodes.Collegial, "2020/2021");
        await AssertMismatchAsync(() => client.DeleteAnnualAbsenceAsync(123, year, id));
    }

    [PostgreSql19Fact]
    public async Task SeparateUsersAndIndependentIntentsHaveDistinctResultsAndRevocationBlocksReplay()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var firstHttp = session.CreateHttpClient(null);
        using var secondHost = fixture.CreateSecondHost();
        using var secondHttp = secondHost.CreateClient();
        var first = await LoginAsync(firstHttp, session.CurrentSchoolYear);
        var second = new Pencil2HttpPilotClient(secondHttp);
        var login = new LoginRequest(Pencil2ServerTestFactory.GuardianUserName, Pencil2ServerTestFactory.TestPassword);
        await second.LoginAsync(login);
        second.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);
        string id = Guid.NewGuid().ToString("N");
        var body = new Inspector
        {
            SchoolYear = session.CurrentSchoolYear, FirstName = "Test", LastName = "Offices", Specialty = "Math",
        };
        var a = Assert.IsType<Inspector>((await first.SaveInspectorAsync(body, id)).Saved);
        var b = Assert.IsType<Inspector>((await second.SaveInspectorAsync(body, id)).Saved);
        var c = Assert.IsType<Inspector>((await first.SaveInspectorAsync(body, Guid.NewGuid().ToString("N"))).Saved);
        Assert.Equal(3, new[] { a.Id, b.Id, c.Id }.Distinct().Count());
        await using var db = session.CreateDbContext();
        Assert.Equal(3, await db.Inspectors.CountAsync(x => x.LastName == "Offices"));
        await using var ledger = session.CreateOperationalDbContext();
        Assert.Equal(2, await ledger.IdempotencyOutcomes.CountAsync(x => x.OperationId == id && !x.IsInFlight));
        var user = await db.Users.SingleAsync(x => x.Id == session.GuardianUserId);
        user.Role = Roles.Specialiste;
        await db.SaveChangesAsync();
        var revoked = await Assert.ThrowsAsync<Pencil2ApiException>(() => second.SaveInspectorAsync(body, id));
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        await second.LoginAsync(login);
        second.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);
        var denied = await Assert.ThrowsAsync<Pencil2ApiException>(() => second.SaveInspectorAsync(body, id));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(a.Id, (await first.SaveInspectorAsync(body, id)).Saved?.Id);
        Assert.Equal(3, await db.Inspectors.CountAsync(x => x.LastName == "Offices"));
    }

    [PostgreSql19Fact]
    public async Task IssuanceTerminalRequestsAcrossHostsPreserveTheFirstDecisionAndAudit()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var firstHttp = session.CreateHttpClient(null);
        using var secondHost = fixture.CreateSecondHost();
        using var secondHttp = secondHost.CreateClient();
        var pilot = await LoginAsync(firstHttp, session.CurrentSchoolYear);
        var scope = new StudentProfileFullCallScope(pilot.SessionToken, CycleCodes.Collegial,
            session.CurrentSchoolYear, pilot.AppVersion);
        var first = new StudentProfileFullHttpClient(firstHttp);
        var second = new StudentProfileFullHttpClient(secondHttp);
        foreach (string status in new[] { CalculationIssuanceStatus.Submitted, CalculationIssuanceStatus.Cancelled,
                     CalculationIssuanceStatus.Failed })
        {
            await using var db = session.CreateDbContext();
            var record = new CalculationIssuanceRecord
            {
                IssuanceKey = Guid.NewGuid().ToString("N"), DocumentSchoolYear = session.CurrentSchoolYear,
                DataSchoolYear = session.CurrentSchoolYear, CycleCode = CycleCodes.Collegial,
                StudentCode = Pencil2ServerTestFactory.CollegialStudent1Code, StudentName = "Synthetic",
                Status = CalculationIssuanceStatus.Prepared, IsBlank = true, GradingSnapshotJson = "{}",
                GradingSnapshotHash = string.Empty, ActorUserId = session.PrincipalUserId.ToString(
                    System.Globalization.CultureInfo.InvariantCulture), ActorName = Pencil2ServerTestFactory.PrincipalUserName,
                PreparedAt = DateTime.UtcNow,
            };
            db.CalculationIssuances.Add(record);
            await db.SaveChangesAsync();
            string entity = record.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var audit = db.AuditLog.Where(x => x.EntityType == nameof(CalculationIssuanceRecord) && x.EntityId == entity);
            int before = await audit.CountAsync();
            Task<CalculationIssuanceRecord> MarkAsync(StudentProfileFullHttpClient client) => status switch
            {
                CalculationIssuanceStatus.Submitted => client.MarkIssuanceSubmittedAsync(record.Id, "Printer", scope),
                CalculationIssuanceStatus.Cancelled => client.MarkIssuanceCancelledAsync(record.Id, scope),
                _ => client.MarkIssuanceFailedAsync(record.Id, "Offline", scope),
            };
            var saved = await MarkAsync(first);
            var replay = await MarkAsync(second);
            Assert.Equal(saved.UpdatedAt, replay.UpdatedAt);
            Assert.Equal(status, replay.Status);
            var conflict = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
                status == CalculationIssuanceStatus.Cancelled
                    ? first.MarkIssuanceSubmittedAsync(record.Id, "Printer", scope)
                    : first.MarkIssuanceCancelledAsync(record.Id, scope));
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Equal(status, (await db.CalculationIssuances.AsNoTracking().SingleAsync(x => x.Id == record.Id)).Status);
            Assert.Equal(before + 1, await audit.CountAsync());
        }
    }

    private static async Task<Pencil2HttpPilotClient> LoginAsync(HttpClient http, string year)
    {
        var client = new Pencil2HttpPilotClient(http);
        await client.LoginAsync(new(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, year);
        return client;
    }

    private static async Task AssertMismatchAsync(Func<Task> send)
    {
        var conflict = await Assert.ThrowsAsync<Pencil2ApiException>(send);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("OPERATION_ID_PAYLOAD_MISMATCH", conflict.ErrorCode);
    }
}
