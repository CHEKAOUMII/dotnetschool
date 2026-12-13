using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Profile;
using Xunit;
using static Pencil2.Server.Tests.CorrespondenceReplayPostgreSqlTests;

namespace Pencil2.Server.Tests;

public sealed class HandlerReplayPostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    private const string Op = FailedSaveOperationId;
    private const string Cycle = CycleCodes.Collegial;

    [PostgreSql19Fact]
    public async Task InvalidTabReturnsAStableValidationResultAndCorrectedWritesCommitOnce()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        string year = session.CurrentSchoolYear;
        var login = await LoginAsync(http);
        var scope = new StudentProfileFullCallScope(login.SessionToken, Cycle, year, "0.2.0");
        var client = new StudentProfileFullHttpClient(http);
        const string code = Pencil2ServerTestFactory.CollegialStudent1Code;
        string tab = ProfileTabs.Allowlist.Keys.First();
        var valid = new StudentProfileSaveTabRequest(code, year, tab, "{}", null);
        Task<StudentProfileSaveTabResponse> Invalid() => client.SaveTabAsync(valid with { RawDataJson = "{" }, scope, "invalid");
        var rejection = await Invalid();
        Assert.False(rejection.Ok);
        Assert.Equal(rejection, await Invalid());

        await using var db = session.CreateDbContext();
        Task<StudentProfileSaveTabResponse> Save() => client.SaveTabAsync(valid, scope, Op);
        await RejectOutcomeAsync(session, "student-profile.tabs.save", Save);
        Assert.False(await db.StudentProfileData.AnyAsync(x => x.StudentCode == code));
        var saved = await Save();
        Assert.True(saved.Ok);
        Assert.Equal(saved, await Save());
        Assert.Equal(1, await db.StudentProfileData.CountAsync(x => x.StudentCode == code));

        Task<bool> Risk() => client.SaveRiskSnapshotAsync(new(code, year, 33, "medium", null), scope, Op);
        await RejectOutcomeAsync(session, "student-profile.risk-snapshot", Risk);
        var scores = db.StudentRiskSnapshots.AsNoTracking().Where(x => x.StudentCode == code);
        Assert.False(await scores.AnyAsync());
        Assert.True(await Risk());
        Assert.Equal(33, (await scores.SingleAsync()).RiskScore);
        Assert.True(await client.SaveRiskSnapshotAsync(new(code, year, 21, "low", null), scope, "later"));
        Assert.True(await Risk());
        Assert.Equal(21, (await scores.SingleAsync()).RiskScore);
    }

    [PostgreSql19Fact]
    public async Task TimetableWritesAndNoContentResponsesShareTheTransaction()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        string year = session.CurrentSchoolYear;
        var login = await LoginAsync(http);
        var scope = new TimetableAndImportExtrasCallScope(login.SessionToken, Cycle, year, "0.2.0");
        using var client = new TimetableAndImportExtrasHttpClient(http);
        await using var db = session.CreateDbContext();
        string json = TimetableDocumentCodec.Encode(new TimetableDocument());
        var request = new TimetableDataUpsertRequest(year, Cycle, json, null);
        Task<TimetableDataDocumentDto> Save() => client.UpsertDocumentAsync(request, Op, scope);
        await RejectOutcomeAsync(session, "timetable.store.upsert", Save);
        Assert.False(await db.TimetableData.AnyAsync());
        var saved = await Save();
        Assert.Equal(saved, await Save());
        Assert.Equal(saved.GenerationId, (await db.TimetableData.AsNoTracking().SingleAsync()).GenerationId);

        Task Audit() => client.RecordAuditAsync(new(year, Cycle, null, saved.Revision, saved.GenerationId, null, json, true), Op, scope);
        var audits = db.AuditLog.Where(x => x.EntityType == "Timetable");
        int before = await audits.CountAsync();
        await RejectOutcomeAsync(session, "timetable.store.audit", Audit);
        Assert.Equal(before, await audits.CountAsync());
        await Audit();
        await Audit();
        Assert.Equal(before + 1, await audits.CountAsync());

        Task Delete() => client.DeleteDocumentAsync(year, Op, scope);
        await RejectOutcomeAsync(session, "timetable.store.delete", Delete);
        Assert.True(await db.TimetableData.AnyAsync());
        await Delete();
        Assert.False(await db.TimetableData.AnyAsync());
        var newer = await client.UpsertDocumentAsync(request, "replacement", scope);
        await Delete();
        Assert.Equal(newer.GenerationId, (await db.TimetableData.AsNoTracking().SingleAsync()).GenerationId);
    }

    [PostgreSql19Fact]
    public async Task BothImportMappingsRollBackWithTheirNoContentResponse()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        string year = session.CurrentSchoolYear;
        var login = await LoginAsync(http);
        var scope = new TimetableAndImportExtrasCallScope(login.SessionToken, Cycle, year, "0.2.0");
        using var client = new TimetableAndImportExtrasHttpClient(http);
        await using var db = session.CreateDbContext();
        const string code = "FETTEST";
        db.EducationSubjects.Add(new EducationSubject { SubjectCode = code, LabelAr = code, IsActive = true });
        await db.SaveChangesAsync();
        Task Subject() => client.UpsertSubjectAliasAsync(new("synthetic", code, Cycle), Op, scope);
        Task Section() => client.UpsertSectionMappingAsync(new(year, Cycle, "synthetic", Pencil2ServerTestFactory.CollegialSection), Op, scope);
        await RejectOutcomeAsync(session, "imports.fet-mappings.subject-alias.upsert", Subject);
        await RejectOutcomeAsync(session, "imports.fet-mappings.section-mapping.upsert", Section);
        Assert.DoesNotContain(await client.ListSubjectAliasesAsync(scope), x => x.SubjectCode == code);
        Assert.DoesNotContain(await client.ListSectionMappingsAsync(year, scope), x => x.SourceName == "synthetic");
        await Subject();
        await Section();
        await Subject();
        await Section();
        Assert.Single(await client.ListSubjectAliasesAsync(scope), x => x.SubjectCode == code);
        Assert.Single(await client.ListSectionMappingsAsync(year, scope), x => x.SourceName == "synthetic");
    }

    private static Task<LoginResponse> LoginAsync(HttpClient http) => new Pencil2HttpPilotClient(http).LoginAsync(
        new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
}
