using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.App.Tests.StageRules;

public sealed class RuleYearActivationTests
{
    [Fact]
    public async Task SelectingEmptyNonCurrentYearsProvisionsDefaultRulesOnce()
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
        IReferenceDataService refData = host.Services.GetRequiredService<IReferenceDataService>();
        Assert.NotNull(await rules.GetActiveAsync("2026/2027", session.ActiveCycle!));

        foreach (string year in new[] { "2025/2026", "2027/2028" })
        {
            await session.SetActiveSchoolYearAsync(year);
            Assert.NotNull(await rules.GetActiveAsync(year, session.ActiveCycle!));
            Assert.NotEmpty(await refData.GetCoefficientsAsync(year, session.ActiveCycle!, null, null));
            Assert.NotEmpty(await refData.GetExamCountsAsync(year, session.ActiveCycle!));
            Assert.NotEmpty(await refData.GetWeightsAsync(year, session.ActiveCycle!));
        }

        IDbContextFactory<Pencil2DbContext> factory = host.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        int setsAfterFirst;
        int logsAfterFirst;
        await using (Pencil2DbContext db = await factory.CreateDbContextAsync())
        {
            setsAfterFirst = await db.RuleSets.CountAsync();
            logsAfterFirst = await db.RuleChangeLogs.CountAsync();
        }

        // Switching back to 2026/2027 and returning to 2025/2026 must be idempotent.
        await session.SetActiveSchoolYearAsync("2026/2027");
        await session.SetActiveSchoolYearAsync("2025/2026");
        Assert.NotNull(await rules.GetActiveAsync("2025/2026", session.ActiveCycle!));

        await using Pencil2DbContext check = await factory.CreateDbContextAsync();
        Assert.Equal(setsAfterFirst, await check.RuleSets.CountAsync());
        Assert.Equal(logsAfterFirst, await check.RuleChangeLogs.CountAsync());
    }

    [Fact]
    public async Task SelectingNonCurrentYearWithExistingRulesLeavesThemUntouched()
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

        IDbContextFactory<Pencil2DbContext> factory = host.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        int existingSetId;
        await using (Pencil2DbContext db = await factory.CreateDbContextAsync())
        {
            const string now = "2026-11-04T12:00:00.000Z";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stage_rule_sets (school_year, revision, status, seed_version, created_by, reason, created_at, updated_at)
                VALUES ({"2025/2026"}, {1}, {RuleSetStatuses.Active}, {2}, {"system"}, {"archived"}, {now}, {now})
                """);
            existingSetId = await db.RuleSets
                .Where(row => row.SchoolYear == "2025/2026" && row.Status == RuleSetStatuses.Active)
                .Select(row => row.Id)
                .SingleAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO subject_coefficients (rule_set_id, cycle_code, level_code, stream_code, subject_code, coefficient, source, updated_by, reason, created_at, updated_at)
                VALUES ({existingSetId}, {CycleCodes.Qualifiant}, {"TC"}, {"TCS"}, {"MATH"}, {9}, {"official"}, {"system"}, {"archived"}, {now}, {now})
                """);
        }

        int setsBefore;
        int logsBefore;
        await using (Pencil2DbContext db = await factory.CreateDbContextAsync())
        {
            setsBefore = await db.RuleSets.CountAsync();
            logsBefore = await db.RuleChangeLogs.CountAsync();
        }

        await session.SetActiveSchoolYearAsync("2025/2026");

        await using Pencil2DbContext verify = await factory.CreateDbContextAsync();
        RuleSet historicalSet = await verify.RuleSets.AsNoTracking()
            .SingleAsync(row => row.SchoolYear == "2025/2026" && row.Status == RuleSetStatuses.Active);
        Assert.Equal(existingSetId, historicalSet.Id);
        Assert.Equal(2, historicalSet.SeedVersion);
        CoefficientRule coeff = await verify.CoefficientRules.AsNoTracking()
            .SingleAsync(row => row.RuleSetId == existingSetId);
        Assert.Equal(9, coeff.Coefficient);
        Assert.Equal(setsBefore, await verify.RuleSets.CountAsync());
        Assert.Equal(logsBefore, await verify.RuleChangeLogs.CountAsync());
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
