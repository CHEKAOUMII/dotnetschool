using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Xunit;
using static Pencil2.Server.Tests.CorrespondenceReplayPostgreSqlTests;

namespace Pencil2.Server.Tests;

public sealed class RosterReplayPostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task AffiliationChangesNeverRepeatTheirAuditOrOverwriteALaterChange()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var client = new Pencil2HttpPilotClient(http);
        string year = session.CurrentSchoolYear;
        await SignInAsync(client, year);
        int id = (await client.AddTeacherAsync(new Teacher { SchoolYear = year, FullName = "Synthetic affiliation" }, "affiliation")).Id;
        var row = new TeacherCycleAffiliation
        {
            TeacherId = id, SchoolYear = year, CycleCode = CycleCodes.Collegial,
            Source = AffiliationSource.Manual, IsActive = true, Note = "First",
        };
        Task<bool> Save() => client.UpsertTeacherAffiliationAsync(row, FailedSaveOperationId);
        Task<bool> Remove() => client.DeleteManualTeacherAffiliationAsync(id, year, CycleCodes.Collegial, FailedSaveOperationId);
        await using var db = session.CreateDbContext();
        var entries = db.TeacherCycleAffiliations.AsNoTracking().Where(x => x.TeacherId == id);
        string key = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var audits = db.AuditLog.Where(x => x.EntityType == "TeacherCycleAffiliation" && x.EntityId == key);
        int initial = await audits.CountAsync();
        await RejectOutcomeAsync(session, "teachers.affiliations.upsert", Save);
        Assert.Equal(initial, await audits.CountAsync());
        Assert.True(await Save());
        Assert.True(await Save());
        Assert.Equal(initial + 1, await audits.CountAsync());
        await RejectOutcomeAsync(session, "teachers.affiliations.delete", Remove);
        Assert.Equal("First", (await entries.SingleAsync()).Note);
        Assert.True(await Remove());
        Assert.True(await Remove());
        Assert.False(await entries.AnyAsync());
        Assert.Equal(initial + 2, await audits.CountAsync());
        row.Note = "Next";
        Assert.True(await client.UpsertTeacherAffiliationAsync(row, "next"));
        Assert.True(await Remove());
        Assert.Equal("Next", (await entries.SingleAsync()).Note);
    }

    [PostgreSql19Fact]
    public async Task TeacherAndCycleAffiliationRollBackWithOutcomeThenReplayOriginalId()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var client = new Pencil2HttpPilotClient(http);
        await SignInAsync(client, session.CurrentSchoolYear);
        const string name = "Synthetic replay teacher";
        var teacher = new Teacher { SchoolYear = session.CurrentSchoolYear, FullName = name };
        Task<TeacherAddResponse> AddTeacher() => client.AddTeacherAsync(teacher, FailedSaveOperationId);

        await using var baseline = session.CreateDbContext();
        int affiliations = await baseline.TeacherCycleAffiliations.CountAsync();
        await RejectOutcomeAsync(session, "teachers.add", AddTeacher);
        await using (var verify = session.CreateDbContext())
        {
            Assert.Empty(await verify.Teachers.Where(row => row.FullName == name).ToListAsync());
            Assert.Equal(affiliations, await verify.TeacherCycleAffiliations.CountAsync());
        }

        var saved = await AddTeacher();
        Assert.Equal(saved, await AddTeacher());
        await using var db = session.CreateDbContext();
        Assert.Equal(saved.Id, (await db.Teachers.SingleAsync(row => row.FullName == name)).Id);
        var affiliation = await db.TeacherCycleAffiliations.SingleAsync(row => row.TeacherId == saved.Id);
        Assert.Equal(CycleCodes.Collegial, affiliation.CycleCode);
        Assert.Equal(session.CurrentSchoolYear, affiliation.SchoolYear);
        Assert.True(affiliation.IsActive);
        await AssertOutcomeAsync(session, FailedSaveOperationId, "teachers.add", saved);
    }

    [PostgreSql19Fact]
    public async Task MinistrySummaryFromTwoHostsCreatesOneAuditEntryWithoutChangingLegacyClient()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        using var other = fixture.CreateSecondHost();
        using var second = other.CreateClient();
        var a = new Pencil2HttpPilotClient(http);
        var b = new Pencil2HttpPilotClient(second);
        string year = session.CurrentSchoolYear;
        await SignInAsync(a, year);
        await SignInAsync(b, year);
        int id = (await a.AddTeacherAsync(new Teacher { SchoolYear = year, FullName = "Synthetic ministry" }, "ministry")).Id;
        await using var db = session.CreateDbContext();
        var row = await db.TeacherCycleAffiliations.SingleAsync(x => x.TeacherId == id);
        row.Source = AffiliationSource.Ministry;
        await db.SaveChangesAsync();
        var request = new AffiliationAuditRequest("ministry_import", id, year, "ministry", [CycleCodes.Collegial]);
        await Task.WhenAll(a.AuditTeacherAffiliationAsync(request), b.AuditTeacherAffiliationAsync(request));
        Assert.True(await b.AuditTeacherAffiliationAsync(request));
        Assert.Equal(1, await db.AuditLog.CountAsync(x => x.EntityType == "TeacherCycleAffiliation" && x.Reason == "ministry_import"));
    }

    [PostgreSql19Fact]
    public async Task HandlerRegistrationRollsBackWithOutcomeThenReplaysOriginalId()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var login = await SignInAsync(new Pencil2HttpPilotClient(http), session.CurrentSchoolYear);
        var client = new StudentManagementClient(http);
        var scope = new StudentManagementCallScope(login.SessionToken, CycleCodes.Collegial, session.CurrentSchoolYear, "0.2.0");
        const string code = "STU-REPLAY";
        var request = new StudentRegisterSaveRequest(session.CurrentSchoolYear, null, new Dictionary<string, string?>
        {
            ["code"] = code,
            ["full_name"] = "Synthetic replay student",
            ["family_name"] = "Replay",
            ["birth_date"] = "2012-05-14",
            ["birth_place"] = "Synthetic",
            ["gender"] = "F",
            ["section"] = Pencil2ServerTestFactory.CollegialSection,
            ["school_name"] = "Synthetic",
            ["status"] = StudentStatusCodes.Active,
            ["registration_type"] = "new",
        });
        Task<StudentRegisterSaveResponse> SaveStudent() => client.SaveStudentAsync(request, FailedSaveOperationId, scope);

        await RejectOutcomeAsync(session, "students.register.save", SaveStudent);
        await using (var verify = session.CreateDbContext())
        {
            Assert.False(await verify.Students.AnyAsync(row => row.Code == code));
        }

        var saved = await SaveStudent();
        Assert.Equal(saved, await SaveStudent());
        await using var db = session.CreateDbContext();
        Assert.Equal(saved.StudentId, (await db.Students.SingleAsync(row => row.Code == code)).Id);
        await AssertOutcomeAsync(session, FailedSaveOperationId, "students.register.save", saved);
    }

    [PostgreSql19Fact]
    public async Task LegacyPostCommitOutcomeFailureStaysBlockedAfterHostReplacement()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var client = new Pencil2HttpPilotClient(http);
        await SignInAsync(client, session.CurrentSchoolYear);
        var teacher = new Teacher { SchoolYear = session.CurrentSchoolYear, FullName = "Synthetic prior name" };
        teacher.Id = (await client.AddTeacherAsync(teacher, Guid.NewGuid().ToString("N"))).Id;
        await using var db = session.CreateDbContext();
        var stored = await db.Teachers.AsNoTracking().SingleAsync(row => row.Id == teacher.Id);
        stored.FullName = "Synthetic first update";
        const string operation = "teachers.update";
        using var listener = new MeterListener();
        var observations = new ConcurrentQueue<KeyValuePair<string, object?>[]>();
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Meter.Name == "Pencil2.Server.Idempotency" && instrument.Name == "pencil2.idempotency.lookups")
            {
                owner.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) => observations.Enqueue(tags.ToArray()));
        listener.Start();
        var request = new TeacherUpdateRequest(stored, stored.UpdatedAt);
        await RejectOutcomeAsync(session, operation, () => client.UpdateTeacherAsync(request, FailedSaveOperationId));
        Assert.Equal(teacher.FullName, (await db.Teachers.AsNoTracking().SingleAsync(row => row.Id == teacher.Id)).FullName);
        Assert.True(await client.UpdateTeacherAsync(request, FailedSaveOperationId));
        Assert.True(await client.UpdateTeacherAsync(request, FailedSaveOperationId));
        var mismatch = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.UpdateTeacherAsync(request with { ExpectedUpdatedAt = null }, FailedSaveOperationId));
        Assert.Equal("OPERATION_ID_PAYLOAD_MISMATCH", mismatch.ErrorCode);

        // Simulate a reservation left by an older server after the business write.
        await using (var operational = session.CreateOperationalDbContext())
        {
            var claim = await operational.IdempotencyOutcomes.SingleAsync(row =>
                row.OperationId == FailedSaveOperationId && row.RouteKey == operation);
            Assert.Equal(OperationDigest.Compute(operation, CycleCodes.Collegial, session.CurrentSchoolYear,
                JsonSerializer.Serialize(request, JsonSerializerOptions.Web)), claim.RequestHash);
            claim.IsInFlight = true;
            claim.StatusCode = 0;
            claim.ResponseBodyJson = string.Empty;
            claim.RecordedAtUtc = "2000-01-01T00:00:00.0000000+00:00";
            await operational.SaveChangesAsync();
        }

        await using var freshHost = fixture.CreateSecondHost();
        using var freshHttp = freshHost.CreateClient();
        var freshClient = new Pencil2HttpPilotClient(freshHttp);
        await SignInAsync(freshClient, session.CurrentSchoolYear);
        var newer = await db.Teachers.AsNoTracking().SingleAsync(row => row.Id == teacher.Id);
        newer.FullName = "Synthetic newer update";
        Assert.True(await freshClient.UpdateTeacherAsync(new TeacherUpdateRequest(newer, newer.UpdatedAt), Guid.NewGuid().ToString("N")));
        await AssertUnconfirmedAsync(() => freshClient.UpdateTeacherAsync(request, FailedSaveOperationId));
        var results = observations.Where(tags => tags.Any(t => t.Key == "operation" && Equals(t.Value, operation)))
            .Select(tags =>
            {
                Assert.Equal(2, tags.Length);
                return Assert.IsType<string>(tags.Single(t => t.Key == "result").Value);
            }).ToHashSet();
        Assert.True(results.SetEquals(["NotFound", "Hit", "PayloadMismatch", "InFlight"]));
        await using var verify = session.CreateDbContext();
        Assert.Equal(newer.FullName, (await verify.Teachers.SingleAsync(row => row.Id == teacher.Id)).FullName);
    }

    private static async Task AssertUnconfirmedAsync(Func<Task> send)
    {
        var error = await Assert.ThrowsAsync<Pencil2ApiException>(send);
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.Equal("OPERATION_IN_FLIGHT", error.ErrorCode);
    }

    private static async Task<LoginResponse> SignInAsync(Pencil2HttpPilotClient client, string year)
    {
        var login = await client.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, year);
        return login;
    }
}
