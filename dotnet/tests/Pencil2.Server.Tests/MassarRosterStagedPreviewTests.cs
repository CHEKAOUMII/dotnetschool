using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests;

[Collection("MassarRosterPreviewWorkspace")]
public sealed class MassarRosterStagedPreviewTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private const string InstitutionName = "Test School";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task DesktopClientReturnsServerPreviewWithoutAddingTheStudent()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http, Pencil2ServerTestFactory.PrincipalUserName);
        using MemoryStream workbook = new(CreateRosterWorkbook(_factory.CurrentSchoolYear));
        PilotMassarRosterPreviewClient client = new(http);
        PilotMassarRosterPreviewScope scope = new(
            login.SessionToken, CycleCodes.Collegial, _factory.CurrentSchoolYear, "0.1.0")
        {
            InstitutionName = InstitutionName,
        };

        MassarRosterStagedPreviewResponse preview = await client.PreviewAsync(workbook, "لائحة تجريبية.xlsx", scope);

        Assert.Equal(MassarRosterStagedPreviewResponse.PreviewOutcome, preview.Outcome);
        Assert.Equal("لائحة تجريبية.xlsx", preview.FileName);
        Assert.Equal(2, preview.AcceptedRows);
        Assert.Equal(2, preview.RejectedRows);
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        Assert.False(await db.Students.AnyAsync(student => student.Code == "NEW-1AC-009"));
    }

    [Fact]
    public async Task ImportPreviewStagesMassarRosterForAuthorizedUserTokenCycleAndYear()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http, Pencil2ServerTestFactory.PrincipalUserName);
        byte[] workbook = CreateRosterWorkbook(_factory.CurrentSchoolYear);
        ImportStagedUploadResponse staged = await StageAsync(
            http,
            login,
            workbook,
            "massar-roster.xlsx",
            _factory.CurrentSchoolYear,
            MassarRosterStagedPreviewService.TargetKind);

        await using ServiceProvider provider = CreatePreviewServices();
        MassarRosterStagedPreviewService service = provider.GetRequiredService<MassarRosterStagedPreviewService>();
        OpaqueSessionRecord session = await RequireSessionAsync(login);
        MassarRosterPreviewCaller caller = CallerFor(session, CycleCodes.Collegial, _factory.CurrentSchoolYear);
        using (BeginScope(session, CycleCodes.Collegial, _factory.CurrentSchoolYear))
        {
            MassarRosterPreviewWork first = await service.PreviewAsync(
                caller,
                new MassarRosterStagedPreviewRequest(
                    staged.UploadId,
                    InstitutionName: InstitutionName,
                    SchoolYear: _factory.CurrentSchoolYear,
                    CycleCode: CycleCodes.Collegial));
            MassarRosterPreviewWork second = await service.PreviewAsync(
                caller,
                new MassarRosterStagedPreviewRequest(staged.UploadId, InstitutionName: InstitutionName));

            Assert.Null(first.Refusal);
            Assert.Null(second.Refusal);
            MassarRosterStagedPreviewResponse preview = AssertPreview(first);
            MassarRosterStagedPreviewResponse again = AssertPreview(second);
            Assert.NotEqual(preview.StageToken, again.StageToken);
            Assert.Equal(staged.UploadId, preview.UploadId);
            Assert.Equal(staged.ContentSha256, preview.SourceSha256);
            Assert.Equal(MassarRosterStagedPreviewResponse.PreviewOutcome, preview.Outcome);
            Assert.Equal(MassarRosterStagedPreviewService.TargetKind, preview.TargetKind);
            Assert.Equal(CycleCodes.Collegial, preview.CycleCode);
            Assert.Equal(_factory.CurrentSchoolYear, preview.SchoolYear);
            Assert.Equal("massar-roster.xlsx", preview.FileName);
            Assert.Equal(5, preview.TotalRows);
            Assert.Equal(2, preview.AcceptedRows);
            Assert.Equal(2, preview.RejectedRows);
            Assert.Equal(0, preview.WarningCount);
            Assert.False(preview.RejectsTruncated);
            Assert.Contains(preview.Rejects, issue => issue.Code == "STUDENT_NAME_MISSING");
            Assert.Contains(preview.Rejects, issue => issue.Code == ImportErrorCodes.CycleMismatch);
            Assert.Equal(5, preview.Scope.FileCodeCount);
            Assert.Equal([ImportNormalizer.NormalizeKey("1AC-1")], preview.Scope.CoveredSections);
            MassarRosterExcludedCycle excluded = Assert.Single(preview.Scope.ExcludedCycles);
            Assert.Equal(CycleCodes.Qualifiant, excluded.CycleCode);
            Assert.Equal(1, excluded.RowCount);
            Assert.Equal(2, provider.GetRequiredService<ImportStageStore>().GetUsage().LiveStages);
        }

        AssertPreviewWorkspaceCleared();
    }

    [Fact]
    public async Task ImportPreviewRefusesMismatchedUserTokenCycleYearAndUnreadableWorkbook()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse principal = await LoginAsync(http, Pencil2ServerTestFactory.PrincipalUserName);
        LoginResponse supervisor = await LoginAsync(http, Pencil2ServerTestFactory.SupervisorUserName);
        ImportStagedUploadResponse staged = await StageAsync(
            http,
            principal,
            CreateRosterWorkbook(_factory.CurrentSchoolYear),
            "massar-roster.xlsx",
            _factory.CurrentSchoolYear,
            MassarRosterStagedPreviewService.TargetKind);
        ImportStagedUploadResponse otherKind = await StageAsync(
            http,
            principal,
            CreateRosterWorkbook(_factory.CurrentSchoolYear),
            "timetable.xlsx",
            _factory.CurrentSchoolYear,
            "fet-timetable");

        await using ServiceProvider provider = CreatePreviewServices();
        MassarRosterStagedPreviewService service = provider.GetRequiredService<MassarRosterStagedPreviewService>();
        ImportStageStore stages = provider.GetRequiredService<ImportStageStore>();
        OpaqueSessionRecord principalSession = await RequireSessionAsync(principal);
        MassarRosterPreviewCaller principalCaller = CallerFor(
            principalSession,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);

        using (BeginScope(principalSession, CycleCodes.Collegial, _factory.CurrentSchoolYear))
        {
            MassarRosterPreviewWork mismatch = await service.PreviewAsync(
                principalCaller,
                new MassarRosterStagedPreviewRequest(staged.UploadId, SchoolYear: _factory.HistoricalSchoolYear));
            Assert.NotNull(mismatch.Refusal);
            Assert.Equal(StatusCodes.Status400BadRequest, mismatch.Refusal.StatusCode);
            Assert.Equal("SCHOOL_YEAR_MISMATCH", mismatch.Refusal.ErrorCode);
            Assert.Null(mismatch.Preview);

            await Assert.ThrowsAsync<StagedUploadAccessException>(() => service.PreviewAsync(
                principalCaller with { SessionTokenHash = new string('a', 64) },
                new MassarRosterStagedPreviewRequest(staged.UploadId)));
            await Assert.ThrowsAsync<StagedUploadAccessException>(() => service.PreviewAsync(
                principalCaller,
                new MassarRosterStagedPreviewRequest(otherKind.UploadId)));
        }

        MassarRosterPreviewCaller qualifiantCaller = CallerFor(
            principalSession,
            CycleCodes.Qualifiant,
            _factory.CurrentSchoolYear);
        using (BeginScope(principalSession, CycleCodes.Qualifiant, _factory.CurrentSchoolYear))
        {
            await Assert.ThrowsAsync<StagedUploadAccessException>(() => service.PreviewAsync(
                qualifiantCaller,
                new MassarRosterStagedPreviewRequest(staged.UploadId)));
        }

        OpaqueSessionRecord supervisorSession = await RequireSessionAsync(supervisor);
        MassarRosterPreviewCaller supervisorCaller = CallerFor(
            supervisorSession,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using (BeginScope(supervisorSession, CycleCodes.Collegial, _factory.CurrentSchoolYear))
        {
            await Assert.ThrowsAsync<StagedUploadAccessException>(() => service.PreviewAsync(
                supervisorCaller,
                new MassarRosterStagedPreviewRequest(staged.UploadId)));
        }

        MassarRosterPreviewCaller wrongUser = CallerFor(
            principalSession,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using (BeginScope(principalSession, CycleCodes.Collegial, _factory.CurrentSchoolYear))
        {
            await Assert.ThrowsAsync<AuthorizationException>(() => service.PreviewAsync(
                wrongUser with { ActorUserId = _factory.SupervisorUserId },
                new MassarRosterStagedPreviewRequest(staged.UploadId)));
        }

        Assert.Equal(0, stages.GetUsage().LiveStages);

        ImportStagedUploadResponse garbage = await StageAsync(
            http,
            principal,
            Encoding.UTF8.GetBytes("this is not a workbook"),
            "broken.xlsx",
            _factory.CurrentSchoolYear,
            MassarRosterStagedPreviewService.TargetKind);
        MassarRosterPreviewCaller reader = CallerFor(
            principalSession,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using (BeginScope(principalSession, CycleCodes.Collegial, _factory.CurrentSchoolYear))
        {
            MassarRosterPreviewWork unreadable = await service.PreviewAsync(
                reader,
                new MassarRosterStagedPreviewRequest(garbage.UploadId, InstitutionName: InstitutionName));
            Assert.Null(unreadable.Preview);
            Assert.NotNull(unreadable.Refusal);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, unreadable.Refusal.StatusCode);
            Assert.Equal(ImportErrorCodes.FileReadError, unreadable.Refusal.ErrorCode);
        }

        Assert.Equal(0, stages.GetUsage().LiveStages);
        AssertPreviewWorkspaceCleared();
    }

    [Fact]
    public async Task ImportPreviewRefusesClosedSchoolYearWithoutStagingAReview()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http, Pencil2ServerTestFactory.PrincipalUserName);
        ImportStagedUploadResponse staged = await StageAsync(
            http,
            login,
            CreateRosterWorkbook(_factory.HistoricalSchoolYear),
            "closed-year.xlsx",
            _factory.HistoricalSchoolYear,
            MassarRosterStagedPreviewService.TargetKind);

        await using ServiceProvider provider = CreatePreviewServices();
        OpaqueSessionRecord session = await RequireSessionAsync(login);
        MassarRosterPreviewCaller caller = CallerFor(session, CycleCodes.Collegial, _factory.HistoricalSchoolYear);
        using (BeginScope(session, CycleCodes.Collegial, _factory.HistoricalSchoolYear))
        {
            MassarRosterPreviewWork work = await provider.GetRequiredService<MassarRosterStagedPreviewService>()
                .PreviewAsync(caller, new MassarRosterStagedPreviewRequest(staged.UploadId, InstitutionName: InstitutionName));
            Assert.Null(work.Preview);
            Assert.NotNull(work.Refusal);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, work.Refusal.StatusCode);
            Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, work.Refusal.ErrorCode);
            Assert.Equal(0, provider.GetRequiredService<ImportStageStore>().GetUsage().LiveStages);
        }
    }

    [Fact]
    public void ImportPreviewRejectsAPipelineThatCanCommit()
    {
        IServerStagedUploadStore uploads = _factory.Services.GetRequiredService<IServerStagedUploadStore>();
        ImportPipeline pipeline = new(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            [new BlockingCommitter()],
            new StubActor());

        ArgumentException error = Assert.Throws<ArgumentException>(() =>
            new MassarRosterStagedPreviewService(uploads, pipeline, new StubActor()));
        Assert.Equal("pipeline", error.ParamName);
    }

    [Fact]
    public async Task ImportPreviewEndpointReturnsPreviewAndRefusesMissingOrForbiddenSessions()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse principal = await LoginAsync(http, Pencil2ServerTestFactory.PrincipalUserName);
        ImportStagedUploadResponse staged = await StageAsync(
            http,
            principal,
            CreateRosterWorkbook(_factory.CurrentSchoolYear),
            "massar-roster.xlsx",
            _factory.CurrentSchoolYear,
            MassarRosterStagedPreviewService.TargetKind);
        string viewerName = await SeedViewerAsync();
        LoginResponse viewer = await LoginAsync(http, viewerName);

        using HttpRequestMessage anonymous = new(HttpMethod.Post, "/api/v1/imports/massar-roster/preview")
        {
            Content = JsonContent.Create(new MassarRosterStagedPreviewRequest(staged.UploadId)),
        };
        using HttpResponseMessage anonymousResponse = await http.SendAsync(anonymous);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        using HttpRequestMessage forbidden = CreatePreviewRequest(viewer.SessionToken, staged.UploadId, _factory.CurrentSchoolYear);
        using HttpResponseMessage forbiddenResponse = await http.SendAsync(forbidden);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResponse.StatusCode);

        using HttpRequestMessage accepted = CreatePreviewRequest(principal.SessionToken, staged.UploadId, _factory.CurrentSchoolYear);
        using HttpResponseMessage acceptedResponse = await http.SendAsync(accepted);
        string json = await acceptedResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, acceptedResponse.StatusCode);
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.TryGetProperty("canCommit", out _));
        Assert.Equal(MassarRosterStagedPreviewResponse.PreviewOutcome, document.RootElement.GetProperty("outcome").GetString());
        MassarRosterStagedPreviewResponse? preview = JsonSerializer.Deserialize<MassarRosterStagedPreviewResponse>(
            json,
            JsonOptions);
        Assert.NotNull(preview);
        Assert.Equal(2, preview.AcceptedRows);
        Assert.Equal(2, preview.RejectedRows);
        Assert.False(string.IsNullOrWhiteSpace(preview.StageToken));

        AssertPreviewWorkspaceCleared();
    }

    private ServiceProvider CreatePreviewServices()
    {
        ServiceCollection services = new();
        services.AddSingleton(_factory.Services.GetRequiredService<IServerStagedUploadStore>());
        services.AddSingleton(_factory.Services.GetRequiredService<IStudentRepository>());
        services.AddSingleton(_factory.Services.GetRequiredService<IActorProvider>());
        services.AddSingleton(_factory.Services.GetRequiredService<IAcademicWriteGuard>());
        services.AddMassarRosterStagedPreview();
        return services.BuildServiceProvider();
    }

    private async Task<OpaqueSessionRecord> RequireSessionAsync(LoginResponse login)
    {
        IOpaqueSessionStore sessions = _factory.Services.GetRequiredService<IOpaqueSessionStore>();
        OpaqueSessionRecord? session = await sessions.ValidateAndTouchAsync(login.SessionToken);
        Assert.NotNull(session);
        return session;
    }

    private static MassarRosterPreviewCaller CallerFor(
        OpaqueSessionRecord session,
        string cycleCode,
        string schoolYear) =>
        new(session.UserId, session.TokenHash, cycleCode, schoolYear);

    private IDisposable BeginScope(OpaqueSessionRecord session, string cycleCode, string schoolYear)
    {
        ServerRequestContextAccessor accessor = _factory.Services.GetRequiredService<ServerRequestContextAccessor>();
        return accessor.BeginScope(new ServerRequestContext(session, cycleCode, schoolYear, null));
    }

    private static async Task<ImportStagedUploadResponse> StageAsync(
        HttpClient http,
        LoginResponse login,
        byte[] payload,
        string fileName,
        string schoolYear,
        string targetKind)
    {
        using MultipartFormDataContent form = new();
        form.Add(new ByteArrayContent(payload), "file", fileName);
        form.Add(new StringContent(schoolYear), "schoolYear");
        form.Add(new StringContent(targetKind), "targetKind");
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/imports/stage")
        {
            Content = form,
        };
        request.Headers.Add(Pencil2HttpHeaders.SessionToken, login.SessionToken);
        request.Headers.Add(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        request.Headers.Add(Pencil2HttpHeaders.SchoolYear, schoolYear);
        using HttpResponseMessage response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        ImportStagedUploadResponse? staged = await response.Content.ReadFromJsonAsync<ImportStagedUploadResponse>();
        Assert.NotNull(staged);
        return staged;
    }

    private async Task<string> SeedViewerAsync()
    {
        string userName = $"viewer-{Guid.NewGuid():N}";
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        UserAccount viewer = new()
        {
            Name = userName,
            Email = $"{userName}@pencil2.test",
            PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
            Role = Roles.Viewer,
            Disabled = false,
            MustChangePassword = false,
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(viewer);
        await db.SaveChangesAsync();
        db.UserCycleAccess.Add(new UserCycleAccessRow
        {
            UserId = viewer.Id,
            CycleCode = CycleCodes.Collegial,
        });
        await db.SaveChangesAsync();
        return userName;
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient http, string userName)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(userName, Pencil2ServerTestFactory.TestPassword)),
        };
        using HttpResponseMessage response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        LoginResponse? login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(login);
        return login;
    }

    private static HttpRequestMessage CreatePreviewRequest(string sessionToken, string uploadId, string schoolYear)
    {
        HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/imports/massar-roster/preview")
        {
            Content = JsonContent.Create(new MassarRosterStagedPreviewRequest(
                uploadId,
                InstitutionName: InstitutionName,
                SchoolYear: schoolYear,
                CycleCode: CycleCodes.Collegial)),
        };
        request.Headers.Add(Pencil2HttpHeaders.SessionToken, sessionToken);
        request.Headers.Add(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        request.Headers.Add(Pencil2HttpHeaders.SchoolYear, schoolYear);
        return request;
    }

    private static byte[] CreateRosterWorkbook(string schoolYear)
    {
        using XLWorkbook workbook = new();
        IXLWorksheet sheet = workbook.AddWorksheet("roster");
        sheet.Cell(1, 1).Value = "السنة الدراسية";
        sheet.Cell(1, 2).Value = schoolYear;
        sheet.Cell(2, 1).Value = "المؤسسة";
        sheet.Cell(2, 2).Value = InstitutionName;
        string[] headers = ["code", "familyName", "firstName", "section", "level"];
        for (int column = 0; column < headers.Length; column++)
        {
            sheet.Cell(3, column + 1).Value = headers[column];
        }

        WriteRow(sheet, 4, Pencil2ServerTestFactory.CollegialStudent1Code, "Alami", "Amine", "1AC-1", "1AC");
        WriteRow(sheet, 5, "NEW-1AC-009", "Bennani", "Sara", "1AC-1", "1AC");
        WriteRow(sheet, 6, Pencil2ServerTestFactory.QualifiantStudent1Code, "Qualifiant", "Student", "1AC-1", "1AC");
        WriteRow(sheet, 7, "NONAME1", string.Empty, string.Empty, "1AC-1", "1AC");
        WriteRow(sheet, 8, "FOR-2BAC-01", "Foreign", "Student", "2BAC-1", "2BAC");

        using MemoryStream stream = new();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void WriteRow(
        IXLWorksheet sheet,
        int row,
        string code,
        string familyName,
        string firstName,
        string section,
        string level)
    {
        sheet.Cell(row, 1).Value = code;
        sheet.Cell(row, 2).Value = familyName;
        sheet.Cell(row, 3).Value = firstName;
        sheet.Cell(row, 4).Value = section;
        sheet.Cell(row, 5).Value = level;
    }

    private static MassarRosterStagedPreviewResponse AssertPreview(MassarRosterPreviewWork work)
    {
        Assert.Null(work.Refusal);
        Assert.NotNull(work.Preview);
        return work.Preview;
    }

    private static void AssertPreviewWorkspaceCleared()
    {
        if (Directory.Exists(MassarRosterStagedPreviewService.PreviewRootDirectory))
        {
            Assert.Empty(Directory.EnumerateFileSystemEntries(MassarRosterStagedPreviewService.PreviewRootDirectory));
        }
    }

    private sealed class StubActor : IActorProvider
    {
        public ActorContext Current { get; } = new(
            1,
            CycleCodes.Collegial,
            new HashSet<string>(StringComparer.Ordinal) { Roles.Principal },
            "stub");
    }

    private sealed class BlockingCommitter : IImportCommitter
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
