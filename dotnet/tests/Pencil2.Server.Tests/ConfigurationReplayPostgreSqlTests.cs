using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Calendar;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class ConfigurationReplayPostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task OutcomeFailureRollsBackSettingAndVersionAndLateReplayCannotUndoANewerEdit()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var client = await SignInAsync(http, session.CurrentSchoolYear);
        const string key = AllowedSettingsKeys.SystemLogsRetentionDays;
        const string operation = "synthetic-setting";
        await using var db = session.CreateDbContext();
        var settings = db.Settings.AsNoTracking().Where(x => x.Key == key).Select(x => x.Value);
        string? initial = await settings.SingleOrDefaultAsync();
        long version = (await client.GetSettingsBootstrapAsync()).ConfigVersion;
        await RejectOutcomeAsync(session, () => client.SetSettingValueAsync(key, "401", operation));
        Assert.Equal(initial, await settings.SingleOrDefaultAsync());
        Assert.Equal(version, (await client.GetSettingsBootstrapAsync()).ConfigVersion);
        var result = await client.SetSettingValueAsync(key, "401", operation);
        await client.SetSettingValueAsync(key, "402", "synthetic-next-setting");
        Assert.Equal(result, await client.SetSettingValueAsync(key, "401", operation));
        Assert.Equal("402", await settings.SingleAsync());
        Assert.Equal(version + 2, (await client.GetSettingsBootstrapAsync()).ConfigVersion);
    }

    [PostgreSql19Fact]
    public async Task YearTransitionPublishesOnlyAfterCommitAndOldClosureCannotReverseReopening()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var host = fixture.CreateSecondHost();
        using var http = host.CreateClient();
        string year = session.CurrentSchoolYear;
        var client = await SignInAsync(http, year);
        var calendar = host.Services.GetRequiredService<ISchoolCalendar>();
        var scope = new PilotImportCallScope(client.SessionToken!, CycleCodes.Collegial, year, client.AppVersion);
        var changes = new ImportCenterPilotClient(http);
        Task<CalendarYearTransitionResponse> CloseAsync() =>
            changes.TransitionSchoolYearAsync(year, new("closed"), "synthetic-close", scope);
        await using var db = session.CreateDbContext();
        var years = db.SchoolYears.AsNoTracking().Where(x => x.SchoolYear == year).Select(x => x.State);
        long version = (await client.GetSettingsBootstrapAsync()).ConfigVersion;
        var before = calendar.Snapshot;
        var initial = await years.ToListAsync();
        await RejectOutcomeAsync(session, CloseAsync);
        Assert.Equal(initial, await years.ToListAsync());
        Assert.Same(before, calendar.Snapshot);
        Assert.Equal(version, (await client.GetSettingsBootstrapAsync()).ConfigVersion);
        var closed = await CloseAsync();
        Assert.Equal("closed", closed.CurrentState);
        Assert.Equal(version + 1, closed.ConfigVersion);
        Assert.Equal(SchoolYearState.Closed, await years.SingleAsync());
        Assert.Equal(SchoolYearState.Closed, calendar.Snapshot.GetState(year, DateTimeOffset.Now));
        var reopened = await changes.TransitionSchoolYearAsync(year, new("reopened", "Synthetic review"),
            "synthetic-reopen", scope);
        Assert.Equal("reopened", reopened.CurrentState);
        Assert.Equal(closed, await CloseAsync());
        Assert.Equal(SchoolYearState.Reopened, await years.SingleAsync());
        Assert.Equal(SchoolYearState.Reopened, calendar.Snapshot.GetState(year, DateTimeOffset.Now));
        Assert.Equal(version + 2, (await client.GetSettingsBootstrapAsync()).ConfigVersion);
    }

    private static async Task<Pencil2HttpPilotClient> SignInAsync(HttpClient http, string year)
    {
        var client = new Pencil2HttpPilotClient(http);
        await client.LoginAsync(new(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, year);
        return client;
    }

    private static async Task RejectOutcomeAsync(Phase2AcceptanceSession session, Func<Task> send)
    {
        await using var db = session.CreateOperationalDbContext();
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE server_idempotency_outcomes ADD CONSTRAINT reject_config_outcome
            CHECK (operation_id NOT IN ('synthetic-close', 'synthetic-setting') OR is_in_flight) NOT VALID
            """);
        try
        {
            var failure = await Assert.ThrowsAsync<Pencil2ApiException>(send);
            Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE server_idempotency_outcomes DROP CONSTRAINT reject_config_outcome");
        }
        Assert.False(await db.IdempotencyOutcomes.AnyAsync(x => x.IsInFlight));
    }
}
