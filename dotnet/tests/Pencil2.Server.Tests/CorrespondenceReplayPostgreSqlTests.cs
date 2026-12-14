using System.Net;
using Microsoft.EntityFrameworkCore;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests;

public sealed class CorrespondenceReplayPostgreSqlTests(
    Phase2PostgreSqlAcceptanceFixture fixture, ITestOutputHelper output)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    internal const string FailedSaveOperationId = "synthetic-forced-outcome-failure";

    [PostgreSql19Fact]
    public async Task SaveRollsBackWhenOutcomeWriteFailsAndRetryCreatesOneLetter()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var scope = await SignInAsync(http, session.CurrentSchoolYear);
        var client = new CorrespondenceReadHttpClient(http);
        var letter = Letter(session.CurrentSchoolYear, new DateOnly(2026, 12, 1));
        const string operationId = FailedSaveOperationId;
        await using var operational = session.CreateOperationalDbContext();

        await SetOutcomeFailureAsync(session, enabled: true);
        CorrespondenceLetter[] afterFailure;
        try
        {
            var error = await Assert.ThrowsAsync<Pencil2ApiException>(
                () => client.SaveLetterAsync(letter, scope, operationId));
            Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
            afterFailure = await ReadLettersAsync(session, letter.LetterDate);
            Assert.False(await operational.IdempotencyOutcomes.AnyAsync(row =>
                row.OperationId == operationId && row.RouteKey == "correspondence.save"));
        }
        finally
        {
            await SetOutcomeFailureAsync(session, enabled: false);
        }

        var saved = await client.SaveLetterAsync(letter, scope, operationId);
        var replay = await client.SaveLetterAsync(letter, scope, operationId);
        CorrespondenceLetter[] committed = await ReadLettersAsync(session, letter.LetterDate);
        output.WriteLine($"HTTP 400 left letter IDs [{string.Join(", ", afterFailure.Select(row => row.Id))}]; "
            + $"retry returned {saved.Id}, replay returned {replay.Id}, committed IDs [{string.Join(", ", committed.Select(row => row.Id))}].");
        await AssertOutcomeAsync(session, operationId, "correspondence.save", saved);
        Assert.Equal(saved, replay);
        Assert.Empty(afterFailure);
        Assert.Equal(saved.Id, Assert.Single(committed).Id);
    }

    [PostgreSql19Fact]
    public async Task LostCommittedResponseReplaysOriginalLetterOnSecondHost()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        var transport = new DropResponse();
        using var http = session.CreateHttpClient(transport);
        var scope = await SignInAsync(http, session.CurrentSchoolYear);
        var client = new CorrespondenceReadHttpClient(http);
        var letter = Letter(session.CurrentSchoolYear, new DateOnly(2026, 12, 2));
        string operationId = Guid.NewGuid().ToString("N");

        transport.DropNext = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SaveLetterAsync(letter, scope, operationId));
        long originalId = Assert.Single(await ReadLettersAsync(session, letter.LetterDate)).Id;
        await AssertOutcomeAsync(session, operationId, "correspondence.save", new SaveCorrespondenceLetterResponse(originalId));

        await using var secondHost = fixture.CreateSecondHost();
        using var secondHttp = secondHost.CreateClient();
        var replay = await new CorrespondenceReadHttpClient(secondHttp).SaveLetterAsync(letter, scope, operationId);
        Assert.Equal(originalId, replay.Id);
        Assert.Equal(originalId, Assert.Single(await ReadLettersAsync(session, letter.LetterDate)).Id);
        output.WriteLine($"Lost HTTP 200; committed letter and replay both returned ID {originalId}; one row and one completed outcome.");
    }

    [PostgreSql19Fact]
    public async Task TerminatedTransactionLeavesNoReservationAndFreshHostCanRetry()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        await using var firstHost = fixture.CreateSecondHost();
        using var firstHttp = firstHost.CreateClient();
        var scope = await SignInAsync(firstHttp, session.CurrentSchoolYear);
        var client = new CorrespondenceReadHttpClient(firstHttp);
        var letter = Letter(session.CurrentSchoolYear, new DateOnly(2026, 12, 6));
        const string operationId = "synthetic-interrupted-correspondence";
        await using var control = session.CreateOperationalDbContext();
        await control.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION test_pause_outcome() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                IF NEW.operation_id = 'synthetic-interrupted-correspondence' AND NOT NEW.is_in_flight THEN
                    PERFORM pg_advisory_xact_lock(927061);
                END IF;
                RETURN NEW;
            END;
            $body$;
            CREATE TRIGGER test_pause_outcome BEFORE UPDATE ON server_idempotency_outcomes
            FOR EACH ROW EXECUTE FUNCTION test_pause_outcome();
            """);

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var gate = await control.Database.BeginTransactionAsync(timeout.Token);
            await control.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(927061)", timeout.Token);
            var pending = client.SaveLetterAsync(letter, scope, operationId, timeout.Token);
            await WaitForPendingOutcomeAsync(control, timeout.Token);
            Assert.Empty(await ReadLettersAsync(session, letter.LetterDate));
            await using (var verify = session.CreateOperationalDbContext())
            {
                Assert.False(await verify.IdempotencyOutcomes.AnyAsync(row => row.OperationId == operationId, timeout.Token));
            }

            Assert.True(await control.Database.SqlQueryRaw<bool>("""
                SELECT pg_terminate_backend(pid, 5000) AS "Value"
                FROM pg_locks WHERE locktype = 'advisory' AND classid = 0 AND objid = 927061 AND NOT granted
                AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """).SingleAsync(timeout.Token));
            await Assert.ThrowsAsync<Pencil2ApiException>(async () => await pending);
            await gate.RollbackAsync(timeout.Token);
        }
        finally
        {
            await control.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER test_pause_outcome ON server_idempotency_outcomes;
                DROP FUNCTION test_pause_outcome();
                """);
        }

        Assert.Empty(await ReadLettersAsync(session, letter.LetterDate));
        Assert.False(await control.IdempotencyOutcomes.AnyAsync(row => row.OperationId == operationId));
        await using var freshHost = fixture.CreateSecondHost();
        using var freshHttp = freshHost.CreateClient();
        var saved = await new CorrespondenceReadHttpClient(freshHttp).SaveLetterAsync(letter, scope, operationId);
        Assert.Equal(saved.Id, Assert.Single(await ReadLettersAsync(session, letter.LetterDate)).Id);
        await AssertOutcomeAsync(session, operationId, "correspondence.save", saved);
    }

    [PostgreSql19Fact]
    public async Task SimultaneousHostsShareOneResultAndDistinctOperationsKeepSeparateLetters()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        await using var secondHost = fixture.CreateSecondHost();
        using var firstHttp = session.CreateHttpClient(null);
        using var secondHttp = secondHost.CreateClient();
        var firstScope = await SignInAsync(firstHttp, session.CurrentSchoolYear);
        var secondScope = await SignInAsync(secondHttp, session.CurrentSchoolYear);
        var first = new CorrespondenceReadHttpClient(firstHttp);
        var second = new CorrespondenceReadHttpClient(secondHttp);
        var letter = Letter(session.CurrentSchoolYear, new DateOnly(2026, 12, 7));
        string operationId = Guid.NewGuid().ToString("N");

        await using var blocker = session.CreateDbContext();
        await using var gate = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlRawAsync("LOCK TABLE server_idempotency_outcomes IN SHARE MODE");
        var saved = await Pencil2.TestSupport.ConcurrentOfficeWrites.ReleaseTogetherAsync<SaveCorrespondenceLetterResponse>(
            blocker, [first.SaveLetterAsync(letter, firstScope, operationId), second.SaveLetterAsync(letter, secondScope, operationId)]);
        Assert.Equal(saved[0], saved[1]);
        Assert.Equal(saved[0].Id, Assert.Single(await ReadLettersAsync(session, letter.LetterDate)).Id);
        await AssertOutcomeAsync(session, operationId, "correspondence.save", saved[0]);

        var independent = await second.SaveLetterAsync(letter, secondScope, Guid.NewGuid().ToString("N"));
        Assert.NotEqual(saved[0].Id, independent.Id);
        Assert.Equal(new[] { saved[0].Id, independent.Id }, (await ReadLettersAsync(session, letter.LetterDate)).Select(row => row.Id));
    }

    [PostgreSql19Fact]
    public async Task BatchSaveRollsBackBothLettersAndReplaysBothOriginalIds()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var scope = await SignInAsync(http, session.CurrentSchoolYear);
        var client = new CorrespondenceReadHttpClient(http);
        DateOnly date = new(2026, 12, 3);
        CorrespondenceLetter[] letters =
        [
            Letter(session.CurrentSchoolYear, date),
            Letter(session.CurrentSchoolYear, date, Pencil2ServerTestFactory.CollegialStudent2Code),
        ];

        await RejectOutcomeAsync(session, "correspondence.save-batch",
            () => client.SaveBatchAsync(letters, scope, FailedSaveOperationId));
        Assert.Empty(await ReadLettersAsync(session, date));

        var saved = await client.SaveBatchAsync(letters, scope, FailedSaveOperationId);
        var replay = await client.SaveBatchAsync(letters, scope, FailedSaveOperationId);
        Assert.Equal(2, saved.Ids.Count);
        Assert.Equal(saved.Ids, replay.Ids);
        Assert.Equal(saved.Ids.Order(), (await ReadLettersAsync(session, date)).Select(row => row.Id));
        await AssertOutcomeAsync(session, FailedSaveOperationId, "correspondence.save-batch", saved);
    }

    [PostgreSql19Fact]
    public async Task SinglePrintStatusRollsBackAndReplaysAfterConfirmation()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var scope = await SignInAsync(http, session.CurrentSchoolYear);
        var client = new CorrespondenceReadHttpClient(http);
        var letter = Letter(session.CurrentSchoolYear, new DateOnly(2026, 12, 4));
        long id = (await client.SaveLetterAsync(letter, scope, Guid.NewGuid().ToString("N"))).Id;
        Task<bool> MarkPrinted() => client.MarkPrintedAsync(id, session.CurrentSchoolYear, scope, FailedSaveOperationId);

        await RejectOutcomeAsync(session, "correspondence.mark-printed", MarkPrinted);
        Assert.False(Assert.Single(await ReadLettersAsync(session, letter.LetterDate)).Printed);

        Assert.True(await MarkPrinted());
        Assert.True(await MarkPrinted());
        var row = Assert.Single(await ReadLettersAsync(session, letter.LetterDate));
        Assert.Equal(id, row.Id);
        Assert.True(row.Printed);
        await AssertOutcomeAsync(session, FailedSaveOperationId, "correspondence.mark-printed", true);
    }

    [PostgreSql19Fact]
    public async Task BatchPrintStatusRollsBackBothChangesAndReplaysAfterConfirmation()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var scope = await SignInAsync(http, session.CurrentSchoolYear);
        var client = new CorrespondenceReadHttpClient(http);
        DateOnly date = new(2026, 12, 5);
        var saved = await client.SaveBatchAsync(
            [Letter(session.CurrentSchoolYear, date), Letter(session.CurrentSchoolYear, date, Pencil2ServerTestFactory.CollegialStudent2Code)],
            scope, Guid.NewGuid().ToString("N"));
        var request = new MarkCorrespondencePrintedBatchRequest(session.CurrentSchoolYear, saved.Ids);
        Task<bool> MarkPrinted() => client.MarkPrintedBatchAsync(request, scope, FailedSaveOperationId);

        await RejectOutcomeAsync(session, "correspondence.mark-printed-batch", MarkPrinted);
        var rolledBack = await ReadLettersAsync(session, date);
        Assert.Equal(saved.Ids.Order(), rolledBack.Select(row => row.Id));
        Assert.All(rolledBack, row => Assert.False(row.Printed));

        Assert.True(await MarkPrinted());
        Assert.True(await MarkPrinted());
        var rows = await ReadLettersAsync(session, date);
        Assert.Equal(saved.Ids.Order(), rows.Select(row => row.Id));
        Assert.All(rows, row => Assert.True(row.Printed));
        await AssertOutcomeAsync(session, FailedSaveOperationId, "correspondence.mark-printed-batch", true);
    }

    private static async Task<CorrespondenceCallScope> SignInAsync(HttpClient http, string year)
    {
        var pilot = new Pencil2HttpPilotClient(http);
        var login = await pilot.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        return new CorrespondenceCallScope(login.SessionToken, CycleCodes.Collegial, year, pilot.AppVersion);
    }

    private static CorrespondenceLetter Letter(string year, DateOnly date,
        string studentCode = Pencil2ServerTestFactory.CollegialStudent1Code) => new()
    {
        StudentCode = studentCode,
        LetterType = "convocation",
        LetterDate = date,
        TotalHours = 6,
        SchoolYear = year,
        CycleCode = CycleCodes.Collegial,
    };

    private static async Task<CorrespondenceLetter[]> ReadLettersAsync(Phase2AcceptanceSession session, DateOnly? date)
    {
        await using var db = session.CreateDbContext();
        return await db.CorrespondenceLetters.AsNoTracking().Where(row => row.LetterDate == date)
            .OrderBy(row => row.Id).ToArrayAsync();
    }

    private static async Task WaitForPendingOutcomeAsync(
        Persistence.ServerOperationalDbContext control, CancellationToken ct)
    {
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
        while (!await control.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (
                SELECT FROM pg_locks WHERE locktype = 'advisory' AND classid = 0 AND objid = 927061 AND NOT granted
                AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
            ) AS "Value"
            """).SingleAsync(ct))
        {
            await poll.WaitForNextTickAsync(ct);
        }
    }

    internal static async Task SetOutcomeFailureAsync(Phase2AcceptanceSession session, bool enabled)
    {
        await using var db = session.CreateOperationalDbContext();
        if (enabled)
        {
            // Restrict the fault to this synthetic operation's completion UPDATE.
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE server_idempotency_outcomes ADD CONSTRAINT test_outcome_failure " +
                "CHECK (operation_id <> '" + FailedSaveOperationId + "' OR is_in_flight) NOT VALID");
        }
        else
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE server_idempotency_outcomes DROP CONSTRAINT test_outcome_failure");
        }
    }

    internal static async Task RejectOutcomeAsync(Phase2AcceptanceSession session, string operation, Func<Task> send)
    {
        await SetOutcomeFailureAsync(session, enabled: true);
        try
        {
            var error = await Assert.ThrowsAsync<Pencil2ApiException>(send);
            Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
            await using var db = session.CreateOperationalDbContext();
            Assert.False(await db.IdempotencyOutcomes.AnyAsync(row =>
                row.OperationId == FailedSaveOperationId && row.RouteKey == operation));
        }
        finally
        {
            await SetOutcomeFailureAsync(session, enabled: false);
        }
    }

    internal static async Task AssertOutcomeAsync<T>(
        Phase2AcceptanceSession session, string operationId, string operation, T result)
    {
        await using var db = session.CreateOperationalDbContext();
        var row = await db.IdempotencyOutcomes.SingleAsync(row => row.OperationId == operationId && row.RouteKey == operation);
        Assert.Equal(session.PrincipalUserId, row.UserId);
        Assert.Equal(operation, row.RouteKey);
        Assert.False(row.IsInFlight);
        Assert.Equal(200, row.StatusCode);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(result, System.Text.Json.JsonSerializerOptions.Web), row.ResponseBodyJson);
    }

    private sealed class DropResponse : DelegatingHandler
    {
        public bool DropNext { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
            if (!DropNext)
            {
                return response;
            }

            DropNext = false;
            using (response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                await response.Content.LoadIntoBufferAsync(cancellationToken);
                throw new HttpRequestException("Synthetic transport loss after server completion.");
            }
        }
    }
}
