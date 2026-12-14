using System.Net;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Importing;
using Pencil2.Infrastructure.Data;
using Pencil2.TestSupport;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class OfficeWriteRacePostgreSqlTests : IAsyncLifetime, IDisposable
{
    private readonly Phase2PostgreSqlAcceptanceFixture _fixture = new();
    private static readonly string[] RosterHeaders = ["code", "familyName", "firstName", "section", "level"];

    public Task InitializeAsync() => _fixture.InitializeAsync();

    public Task DisposeAsync() => _fixture.DisposeAsync();

    public void Dispose() => _fixture.Dispose();

    [PostgreSql19Fact]
    public async Task RegistrationOfTheSameIdentityInTwoCyclesPersistsOnlyTheWinner()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(_fixture.Session);
        await using var secondHost = _fixture.CreateSecondHost();
        using var firstHttp = session.CreateHttpClient(null);
        using var secondHttp = secondHost.CreateClient();
        string year = session.CurrentSchoolYear;
        var first = await SignInAsync(firstHttp, year, CycleCodes.Collegial);
        var second = await SignInAsync(secondHttp, year, CycleCodes.Qualifiant);
        string code = "STU-RACE-" + Guid.NewGuid().ToString("N");
        string firstOperation = Guid.NewGuid().ToString("N");
        string secondOperation = Guid.NewGuid().ToString("N");
        StudentRegisterSaveRequest firstRequest = Register(year, code, "Synthetic Collegial");
        StudentRegisterSaveRequest secondRequest = Register(year, code, "Synthetic Qualifiant");

        await using var blocker = session.CreateDbContext();
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        // Both existence checks can read, both INSERTs wait on the table before
        // PostgreSQL arbitrates the global (code, year) uniqueness constraint.
        await blocker.Database.ExecuteSqlRawAsync("LOCK TABLE students IN SHARE MODE");
        var outcomes = await ConcurrentOfficeWrites.ReleaseTogetherAsync(blocker,
            new[]
            {
                AttemptAsync(() => new StudentManagementClient(firstHttp).SaveStudentAsync(firstRequest, firstOperation, first)),
                AttemptAsync(() => new StudentManagementClient(secondHttp).SaveStudentAsync(secondRequest, secondOperation, second)),
            });

        int winner = Array.FindIndex(outcomes, result => result.Body is not null);
        var saved = Assert.Single(outcomes, result => result.Body is not null).Body!;
        Assert.True(saved.Success);
        var conflict = Assert.Single(outcomes, result => result.Error is not null).Error!;
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("DB_DUPLICATE", conflict.ErrorCode);
        StudentRegisterSaveResponse replay = winner == 0
            ? await new StudentManagementClient(firstHttp).SaveStudentAsync(firstRequest, firstOperation, first)
            : await new StudentManagementClient(secondHttp).SaveStudentAsync(secondRequest, secondOperation, second);
        Assert.Equal(saved, replay);

        await using var verify = session.CreateDbContext();
        var persisted = Assert.Single(await verify.Students.IgnoreQueryFilters()
            .Where(student => student.Code == code && student.SchoolYear == year).ToListAsync());
        Assert.Equal(saved.StudentId, persisted.Id);
        Assert.Equal(winner == 0 ? CycleCodes.Collegial : CycleCodes.Qualifiant, persisted.CycleCode);
        Assert.Equal(winner == 0 ? "Synthetic Collegial" : "Synthetic Qualifiant", persisted.FullName);
    }

    [PostgreSql19Fact]
    public async Task AnInFlightRosterImportBlocksDuplicateExecutionAcrossHostsAndReplaysAfterCommit()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(_fixture.Session);
        await using var secondHost = _fixture.CreateSecondHost();
        using var firstHttp = session.CreateHttpClient(null);
        using var secondHttp = secondHost.CreateClient();
        string year = session.CurrentSchoolYear;
        var caller = await SignInAsync(firstHttp, year, CycleCodes.Collegial);
        const string institution = "Synthetic School";
        const string code = "STU-IM-001";
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("roster");
        sheet.Cell(1, 1).Value = "السنة الدراسية";
        sheet.Cell(1, 2).Value = year;
        sheet.Cell(2, 1).Value = "المؤسسة";
        sheet.Cell(2, 2).Value = institution;
        sheet.Cell(3, 1).InsertData(new[] { RosterHeaders,
            new[] { code, "Synthetic", "Student", Pencil2ServerTestFactory.CollegialSection, "1AC" } });
        using var content = new MemoryStream();
        workbook.SaveAs(content);
        content.Position = 0;
        var previewScope = new PilotMassarRosterPreviewScope(caller.SessionToken!, CycleCodes.Collegial, year, caller.AppVersion!)
        {
            InstitutionName = institution,
        };
        var scope = new PilotImportCallScope(caller.SessionToken!, CycleCodes.Collegial, year, caller.AppVersion!)
        {
            InstitutionName = institution,
        };
        var preview = await new PilotMassarRosterPreviewClient(firstHttp).PreviewAsync(content, "office-race.xlsx", previewScope);
        Assert.Equal(MassarRosterStagedPreviewResponse.PreviewOutcome, preview.Outcome);
        var commit = new MassarRosterStagedCommitRequest(preview.StageToken, preview.UploadId, ChangesConfirmed: true);
        string operation = Guid.NewGuid().ToString("N");
        var first = new ImportCenterPilotClient(firstHttp);
        var second = new ImportCenterPilotClient(secondHttp);

        await using var blocker = session.CreateDbContext();
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlRawAsync("LOCK TABLE students IN SHARE MODE");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var results = await ConcurrentOfficeWrites.ReleaseTogetherAsync(blocker,
            new[] { first.TryCommitMassarRosterAsync(commit, operation, scope, timeout.Token) }, async () =>
            {
                var duplicate = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
                    second.TryCommitMassarRosterAsync(commit, operation, scope, timeout.Token));
                Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
                Assert.Equal("OPERATION_IN_FLIGHT", duplicate.ErrorCode);
            });
        var saved = Assert.IsType<ImportCenterCommitResponse>(Assert.Single(results).Commit);
        Assert.Equal(1, saved.Result.CommittedRows);
        var replay = await second.TryCommitMassarRosterAsync(commit, operation, scope, timeout.Token);
        Assert.Null(replay.Failure);
        Assert.Equal(saved.Result.CommittedRows, replay.Commit?.Result.CommittedRows);
        Assert.Equal(saved.Result.ImportBatchId, replay.Commit?.Result.ImportBatchId);

        await using var verify = session.CreateDbContext();
        var imported = Assert.Single(await verify.Students.IgnoreQueryFilters()
            .Where(student => student.Code == code && student.SchoolYear == year).ToListAsync());
        Assert.Equal(CycleCodes.Collegial, imported.CycleCode);
        var attempt = Assert.Single(await verify.Set<ImportBatch>()
            .Where(row => row.SchoolYear == year).ToListAsync());
        Assert.Equal(saved.Result.ImportBatchId, attempt.Id);
        Assert.Equal(ImportBatchStatus.Succeeded, attempt.Status);
        Assert.Equal(1, attempt.CommittedCount);
    }

    [PostgreSql19Fact]
    public async Task RegistrationQueuedBehindAClosingOfficeCannotWriteAfterTheCloseCommits()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(_fixture.Session);
        await using var registrarHost = _fixture.CreateSecondHost();
        using var closeHttp = session.CreateHttpClient(null);
        using var registerHttp = registrarHost.CreateClient();
        string year = session.CurrentSchoolYear;
        var closer = await SignInAsync(closeHttp, year, CycleCodes.Collegial);
        var registrar = await SignInAsync(registerHttp, year, CycleCodes.Collegial);
        string code = "STU-LATE-" + Guid.NewGuid().ToString("N");
        var closeScope = new PilotImportCallScope(closer.SessionToken!, CycleCodes.Collegial, year, closer.AppVersion!);

        await using var blocker = session.CreateDbContext();
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await PostgresAdvisoryLocks.AcquireSharedYearLockAsync(blocker, year);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        Task<CalendarYearTransitionResponse> close = new ImportCenterPilotClient(closeHttp).TransitionSchoolYearAsync(
            year, new CalendarYearTransitionRequest("closed"), Guid.NewGuid().ToString("N"), closeScope, timeout.Token);
        Task<(StudentRegisterSaveResponse? Body, Pencil2ApiException? Error)>? registration = null;
        try
        {
            await WaitForYearWaitersAsync(blocker, "ExclusiveLock", 1, close, timeout.Token);
            registration = AttemptAsync(() => new StudentManagementClient(registerHttp)
                .SaveStudentAsync(Register(year, code, "Synthetic Late"), Guid.NewGuid().ToString("N"), registrar, timeout.Token));
            await WaitForYearWaitersAsync(blocker, "ShareLock", 1, registration, timeout.Token);
        }
        finally
        {
            await transaction.RollbackAsync();
            await (registration is null ? close : Task.WhenAll(close, registration));
        }

        Assert.Equal("closed", (await close).CurrentState);
        var late = await registration!;
        Assert.Null(late.Body);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, late.Error?.ErrorCode);
        await using var verify = session.CreateDbContext();
        Assert.Equal(SchoolYearState.Closed, (await verify.SchoolYears.SingleAsync(row => row.SchoolYear == year)).State);
        Assert.False(await verify.Students.IgnoreQueryFilters().AnyAsync(student => student.Code == code));
    }

    private static async Task WaitForYearWaitersAsync(
        Pencil2DbContext blocker, string mode, int count, Task request, CancellationToken ct)
    {
        // The registrar is blocked by the queued exclusive request, rather than
        // by our shared lock, so use PostgreSQL's waiter table for this queue.
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (!request.IsCompleted)
        {
            int waiting = await blocker.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value"
                FROM pg_locks
                WHERE locktype = 'advisory' AND NOT granted AND mode = {mode}
                  AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """).SingleAsync(ct);
            if (waiting == count)
            {
                return;
            }

            await poll.WaitForNextTickAsync(ct);
        }

        await request;
        Assert.Fail($"The request completed before PostgreSQL reported its {mode} wait.");
    }

    private static StudentRegisterSaveRequest Register(string year, string code, string name) =>
        new(year, null, new Dictionary<string, string?> { ["code"] = code, ["full_name"] = name });

    private static async Task<StudentManagementCallScope> SignInAsync(HttpClient http, string year, string cycle)
    {
        var client = new Pencil2HttpPilotClient(http);
        var login = await client.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        return new(login.SessionToken, cycle, year, client.AppVersion);
    }

    private static async Task<(T? Body, Pencil2ApiException? Error)> AttemptAsync<T>(Func<Task<T>> request)
        where T : class
    {
        try
        {
            return (await request(), null);
        }
        catch (Pencil2ApiException ex)
        {
            return (null, ex);
        }
    }
}
