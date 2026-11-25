using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.App.Tests.StageRules;

public sealed class RuleYearActivationTests
{
    [Fact]
    public async Task SelectingNonCurrentYearsDoesNotCreateOrSynchronizeRules()
    {
        using TestHost host = new(clock: new FixedClock());
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, "Ed1t-passw0rd!");
        Assert.True((await host.Services.GetRequiredService<LoginService>()
            .LoginAsync("admin", "Ed1t-passw0rd!")).Succeeded);
        AppSession session = host.Services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        StartupCoordinator startup = host.Services.GetRequiredService<StartupCoordinator>();
        await startup.SeedLookupsAsync();

        IStageRuleSetStore rules = host.Services.GetRequiredService<IStageRuleSetStore>();
        Assert.NotNull(await rules.GetActiveAsync("2026/2027", session.ActiveCycle!));
        IDbContextFactory<Pencil2DbContext> factory = host.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        int setsBefore;
        int logsBefore;
        await using (Pencil2DbContext db = await factory.CreateDbContextAsync())
        {
            setsBefore = await db.RuleSets.CountAsync();
            logsBefore = await db.RuleChangeLogs.CountAsync();
        }

        foreach (string year in new[] { "2025/2026", "2027/2028" })
        {
            await session.SetActiveSchoolYearAsync(year);
            await startup.EnsureYearRulesAsync();
            Assert.Null(await rules.GetActiveAsync(year, session.ActiveCycle!));
        }

        await using Pencil2DbContext check = await factory.CreateDbContextAsync();
        Assert.Equal(setsBefore, await check.RuleSets.CountAsync());
        Assert.Equal(logsBefore, await check.RuleChangeLogs.CountAsync());
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
