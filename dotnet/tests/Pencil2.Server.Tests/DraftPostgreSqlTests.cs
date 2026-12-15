using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class DraftPostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task LostReportNoteResponseCanBeResolvedWithoutReplayingTheCreate()
    {
        using var source = fixture.CreateSecondHost();
        using var host = source.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("InputProtection:MasterKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            builder.UseSetting("InputProtection:DeploymentId", Guid.NewGuid().ToString());
            builder.UseSetting("InputProtection:InstitutionId", Guid.NewGuid().ToString());
            builder.UseSetting("InputProtection:Enabled:staff-daily-report", "true");
        });
        var login = new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword);
        var target = new DraftTarget("staff-daily-report", CycleCodes.Collegial, fixture.Session!.CurrentSchoolYear,
            "new", Pencil2ServerTestFactory.GetValidAbsenceDate());
        var request = new DailyReportNoteSaveHttpRequest(target.Year, target.Date!.Value, "meeting", "10:30",
            Guid.NewGuid().ToString("N"), "synthetic");
        using var writer = host.CreateDefaultClient(new LoseNoteResponse());
        var first = new Pencil2HttpPilotClient(writer);
        await first.LoginAsync(login);
        first.SetDestination(target.Cycle, target.Year);
        byte[] key = (await first.GetDraftAccessAsync(new(target))).Key;
        string id = DraftOperationIds.Create(DraftOperationIds.DeriveKey(key));
        var staff = new StaffOperationsClient(writer)
        {
            SessionToken = first.SessionToken, ActiveCycleCode = target.Cycle, SelectedSchoolYear = target.Year,
        };
        await Assert.ThrowsAsync<HttpRequestException>(() => staff.SaveDailyReportNoteAsync(request, id));

        using var reader = host.CreateClient();
        var next = new Pencil2HttpPilotClient(reader);
        await next.LoginAsync(login);
        next.SetDestination(target.Cycle, target.Year);
        var receipt = new DraftReceipt(id, OperationDigest.Compute("staff.daily-report.notes.create", target.Cycle,
            target.Year, JsonSerializer.Serialize(request, JsonSerializerOptions.Web)));
        Assert.Equal(DraftOutcome.Applied, (await next.GetDraftAccessAsync(new(target, receipt))).Outcome);
        var check = new StaffOperationsClient(reader)
        {
            SessionToken = next.SessionToken, ActiveCycleCode = target.Cycle, SelectedSchoolYear = target.Year,
        };
        var screen = await check.GetDailyReportAsync(target.Year, request.Date, isAdministrative: true);
        Assert.Single(screen.Report.Tags, row => row.Title == request.Title);
    }

    private sealed class LoseNoteResponse : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath == "/api/v1/staff/daily-report/notes"
                && response.IsSuccessStatusCode)
            {
                response.Dispose();
                throw new HttpRequestException("Simulated loss of the committed note response.");
            }
            return response;
        }
    }

    [PostgreSql19Fact]
    public async Task LostResponseCheckedFromNewLoginWithoutReplayingDailySave()
    {
        var session = fixture.Session!;
        using var host = fixture.CreateSecondHost();
        using var reader = host.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("InputProtection:MasterKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            builder.UseSetting("InputProtection:DeploymentId", Guid.NewGuid().ToString());
            builder.UseSetting("InputProtection:InstitutionId", Guid.NewGuid().ToString());
            builder.UseSetting("InputProtection:Enabled:absence-daily", "true");
        });
        var login = new LoginRequest(Pencil2ServerTestFactory.GuardianUserName, Pencil2ServerTestFactory.TestPassword);
        var target = new DraftTarget("absence-daily", CycleCodes.Collegial, session.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection, Pencil2ServerTestFactory.GetValidAbsenceDate(2));
        var body = new SaveDailyAbsencesRequest(target.Year, target.Section, target.Date!.Value,
            [new(Pencil2ServerTestFactory.CollegialStudent1Code, AbsenceTypeText.Unjustified, 1, false, "8-9")],
            [], [], CycleCode: target.Cycle);
        string id;
        using (HttpClient http = reader.CreateDefaultClient(new Phase2AcceptanceScenarios.LostDailySaveResponseHandler()))
        {
            var writer = new Pencil2HttpPilotClient(http);
            await writer.LoginAsync(login);
            writer.SetDestination(target.Cycle, target.Year);
            var access = await writer.GetDraftAccessAsync(new(target));
            id = DraftOperationIds.Create(DraftOperationIds.DeriveKey(access.Key));
            await Assert.ThrowsAsync<HttpRequestException>(() => writer.SaveDailyAbsencesAsync(body, id));
        }

        var next = new Pencil2HttpPilotClient(reader.CreateClient());
        await next.LoginAsync(login);
        next.SetDestination(target.Cycle, target.Year);
        var receipt = new DraftReceipt(id, OperationDigest.Compute("absences.daily-save", target.Cycle, target.Year,
            JsonSerializer.Serialize(body, JsonSerializerOptions.Web)));
        Assert.Equal(DraftOutcome.Applied, (await next.GetDraftAccessAsync(new(target, receipt))).Outcome);
        var screen = await next.GetDailyAbsencesScreenAsync(target.Year, target.Section, target.Date.Value);
        Assert.Single(screen.AbsenceDays);
    }

    [PostgreSql19Fact]
    public async Task SecondOfficeCannotOverwriteNewerGradeOrCommitTheRestOfAStaleBatch()
    {
        var session = fixture.Session!;
        await using var db = session.CreateDbContext();
        db.EducationSubjects.Add(new EducationSubject { SubjectCode = "MATH", LabelAr = "الرياضيات", IsActive = true });
        await db.SaveChangesAsync();
        using var other = fixture.CreateSecondHost();
        using var first = session.CreateHttpClient(null);
        using var second = other.CreateClient();
        GradeRecord Cell(string code, double grade, int id = 0, DateTime? revision = null) => new()
        {
            Id = id, SchoolYear = session.CurrentSchoolYear, CycleCode = CycleCodes.Collegial, StudentCode = code,
            Section = Pencil2ServerTestFactory.CollegialSection, Subject = "MATH", SubjectCode = "MATH",
            Assessment = "EXAM_1", Semester = "1", Grade = grade, ExpectedUpdatedAt = revision, ExpectAbsent = id == 0,
        };
        async Task<GradeStoreCallScope> LoginAsync(HttpClient http)
        {
            var client = new Pencil2HttpPilotClient(http);
            var login = await client.LoginAsync(new(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
            return new(login.SessionToken, CycleCodes.Collegial, session.CurrentSchoolYear, client.AppVersion);
        }
        var officeA = new GradeStoreHttpClient(first);
        var officeB = new GradeStoreHttpClient(second);
        var a = await LoginAsync(first);
        var b = await LoginAsync(second);
        const string code = Pencil2ServerTestFactory.CollegialStudent1Code;
        var initial = await officeA.SaveManyWithResultsAsync([Cell(code, 12)], Guid.NewGuid().ToString("N"), a, default);
        var opened = Assert.Single(initial.Results);
        Assert.NotNull(opened.UpdatedAt);
        await officeB.SaveManyWithResultsAsync([Cell(code, 14, opened.GradeId, opened.UpdatedAt)],
            Guid.NewGuid().ToString("N"), b, default);
        var stale = await Assert.ThrowsAsync<Pencil2ApiException>(() => officeA.SaveManyWithResultsAsync(
            [Cell(Pencil2ServerTestFactory.CollegialStudent2Code, 10), Cell(code, 18, opened.GradeId, opened.UpdatedAt)],
            Guid.NewGuid().ToString("N"), a, default));
        Assert.Equal("CONCURRENT_CHANGE", stale.ErrorCode);
        Assert.Equal(14, (await db.Grades.AsNoTracking().SingleAsync()).Grade);
    }

    [PostgreSql19Fact]
    public async Task MovementReceiptSurvivesLoginAndManualReplayCreatesOneRow()
    {
        var session = fixture.Session!;
        using var source = fixture.CreateSecondHost();
        using var host = source.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("InputProtection:MasterKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            builder.UseSetting("InputProtection:DeploymentId", Guid.NewGuid().ToString());
            builder.UseSetting("InputProtection:InstitutionId", Guid.NewGuid().ToString());
            builder.UseSetting("InputProtection:Enabled:students-movement", "true");
        });
        using var http = host.CreateClient();
        var auth = new Pencil2HttpPilotClient(http);
        var login = new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword);
        var initial = await auth.LoginAsync(login);
        var target = new DraftTarget("students-movement", CycleCodes.Qualifiant, session.CurrentSchoolYear, "new");
        auth.SetDestination(target.Cycle, target.Year);
        var access = await auth.GetDraftAccessAsync(new(target));
        string id = DraftOperationIds.Create(DraftOperationIds.DeriveKey(access.Key));
        var scope = new StudentManagementCallScope(initial.SessionToken, target.Cycle, target.Year, auth.AppVersion);
        var client = new StudentManagementClient(http);
        var body = new StudentMovementRecordRequest(target.Year, Pencil2ServerTestFactory.QualifiantStudent1Code,
            MovementTypeCodes.Departure, Pencil2ServerTestFactory.QualifiantSection, null,
            Pencil2ServerTestFactory.GetValidAbsenceDate().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), "synthetic");
        Assert.True((await client.RecordMovementAsync(body, id, scope)).Success);
        Assert.True((await client.RecordMovementAsync(body, id, scope)).Success);
        Assert.Single((await client.GetMovementsAsync(target.Year, scope)).Rows);
        using var anotherHttp = host.CreateClient();
        var next = new Pencil2HttpPilotClient(anotherHttp);
        await next.LoginAsync(login);
        next.SetDestination(target.Cycle, target.Year);
        var receipt = new DraftReceipt(id, OperationDigest.Compute("students.movements.record", target.Cycle, target.Year,
            JsonSerializer.Serialize(body, JsonSerializerOptions.Web)));
        Assert.Equal(DraftOutcome.Applied, (await next.GetDraftAccessAsync(new(target, receipt))).Outcome);
    }

    [PostgreSql19Fact]
    public async Task TechnicalMonitoringUsesTwoFactorsAndExcludesSchoolCredentialsAndStudentCodes()
    {
        using var source = fixture.CreateSecondHost();
        using var school = source.CreateClient();
        var login = await new Pencil2HttpPilotClient(school).LoginAsync(new(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        using var host = MonitoringAcceptanceTests.CreateTechnicalHost(source);
        using var denied = host.CreateClient();
        denied.BaseAddress = new Uri("https://localhost");
        denied.DefaultRequestHeaders.Add(Pencil2HttpHeaders.SessionToken, login.SessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await denied.GetAsync("/monitor/export")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await denied.GetAsync("/monitor/insights")).StatusCode);
        using var http = host.CreateClient();
        await MonitoringAcceptanceTests.LoginTechnicalAsync(http);
        string export = await http.GetStringAsync("/monitor/export");
        Assert.DoesNotContain(Pencil2ServerTestFactory.CollegialStudent1Code, export);
        Assert.DoesNotContain(Pencil2ServerTestFactory.PrincipalUserName, export);
        Assert.DoesNotContain(login.SessionToken, export);
        string insights = await http.GetStringAsync("/monitor/insights");
        Assert.DoesNotContain(Pencil2ServerTestFactory.CollegialStudent1Code, insights);
        Assert.DoesNotContain(Pencil2ServerTestFactory.PrincipalUserName, insights);
        Assert.DoesNotContain(login.SessionToken, insights);
        Assert.DoesNotContain("SELECT ", insights, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MONITOR_EXAMPLE", insights);
        using var document = JsonDocument.Parse(insights);
        var payload = document.RootElement;
        Assert.Equal(3, payload.GetProperty("plans").GetArrayLength());
        Assert.NotEmpty(payload.GetProperty("tables").EnumerateArray());
        Assert.Equal(JsonValueKind.Array, payload.GetProperty("locks").ValueKind);
        Assert.Equal(JsonValueKind.Array, payload.GetProperty("transactions").ValueKind);
        Assert.Equal(60, payload.GetProperty("apm").GetProperty("windowMinutes").GetInt32());
    }
}
