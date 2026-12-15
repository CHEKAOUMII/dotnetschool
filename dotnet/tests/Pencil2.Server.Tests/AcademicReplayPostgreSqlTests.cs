using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Profile;
using Pencil2.Application.StageRules;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Profile;
using Pencil2.Infrastructure.Data.Lookups;
using Xunit;
using static Pencil2.Server.Tests.CorrespondenceReplayPostgreSqlTests;

namespace Pencil2.Server.Tests;

public sealed class AcademicReplayPostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task ReplayingAnApprovalDoesNotReverseTheLaterReopening()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        string year = session.CurrentSchoolYear;
        const string code = Pencil2ServerTestFactory.CollegialStudent1Code;
        using var http = session.CreateHttpClient(null);
        var pilot = new Pencil2HttpPilotClient(http);
        var login = await pilot.LoginAsync(new(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        var scope = new OrientationCallScope(login.SessionToken, CycleCodes.Collegial, year, pilot.AppVersion);
        var client = new OrientationScreenHttpClient(http);
        Task<OrientationOperationOutcome> Save() => client.SaveChoicesAsync(
            new(code, year, null, [new(1, "TC", "Synthetic")]), scope, FailedSaveOperationId);
        Task<OrientationOperationOutcome> Approve() => client.ApproveDecisionAsync(
            new(code, year, "TC", "Synthetic"), scope, FailedSaveOperationId);
        Task<OrientationOperationOutcome> Reopen() => client.ReopenDecisionAsync(
            new(code, year, "Synthetic review"), scope, FailedSaveOperationId);
        await using var db = session.CreateDbContext();
        var rows = db.Set<StudentOrientation>().AsNoTracking().Where(x => x.StudentCode == code);
        await RejectOutcomeAsync(session, "orientation.choices", Save);
        Assert.False(await rows.AnyAsync());
        Assert.True((await Save()).Ok);
        await RejectOutcomeAsync(session, "orientation.approve", Approve);
        Assert.Equal(OrientationDecisionStatus.UnderReview, (await rows.SingleAsync()).DecisionStatus);
        Assert.True((await Approve()).Ok);
        await RejectOutcomeAsync(session, "orientation.reopen", Reopen);
        Assert.Equal(OrientationDecisionStatus.Approved, (await rows.SingleAsync()).DecisionStatus);
        Assert.True((await Reopen()).Ok);
        var latest = await rows.SingleAsync();
        Assert.Equal(OrientationDecisionStatus.UnderReview, latest.DecisionStatus);
        Assert.True((await Save()).Ok);
        Assert.True((await Approve()).Ok);
        Assert.True((await Reopen()).Ok);
        Assert.Equal(latest.UpdatedAt, (await rows.SingleAsync()).UpdatedAt);
    }

    [PostgreSql19Fact]
    public async Task RuleChangesCommitOneHistoryEntryAndVersionPerIntent()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        string year = session.CurrentSchoolYear;
        const string cycle = CycleCodes.Qualifiant;
        await using var db = session.CreateDbContext();
        await LookupSeeder.SeedAsync(db);
        var set = new RuleSet { SchoolYear = year, Revision = 1, Status = "draft", Reason = "Synthetic",
            SeedVersion = LookupSeedData.SeedVersion };
        db.RuleSets.Add(set);
        await db.SaveChangesAsync();
        set.Status = "active";
        await db.SaveChangesAsync();
        using var http = session.CreateHttpClient(null);
        var client = new Pencil2HttpPilotClient(http);
        await client.LoginAsync(new(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(cycle, year);
        const string op = FailedSaveOperationId;
        const string reason = "Synthetic review";
        var coeff = new CoefficientEdit { CycleCode = cycle, LevelCode = "TC", StreamCode = "TCS", SubjectCode = "MATH", Coefficient = 6 };
        var count = new ExamCountEdit { CycleCode = cycle, LevelCode = "TC", SubjectCode = "MATH", ExamCount = 3 };
        var weight = new SubjectWeightEdit { CycleCode = cycle, LevelCode = "TC", SubjectCode = "MATH", ExamWeightBps = 6000, ActivityWeightBps = 4000 };
        const string table = ReferenceDataTables.Levels;
        (string Key, Func<Task<RuleEditResult>> Send)[] edits =
        [
            ("label.update", () => client.UpdateLabelRuleAsync(new(year, table, "TC", cycle, "Synthetic", reason, null), op)),
            ("label.reset", () => client.ResetLabelRuleAsync(new(year, table, "TC", cycle, reason, null), op)),
            ("coeff.upsert", () => client.UpsertCoefficientRuleAsync(new(year, coeff, reason, null), op)),
            ("coeff.reset", () => client.ResetCoefficientRuleAsync(new(year, cycle, "TC", "TCS", "MATH", reason, null), op)),
            ("exam-count.upsert", () => client.UpsertExamCountRuleAsync(new(year, count, reason, null), op)),
            ("exam-count.reset", () => client.ResetExamCountRuleAsync(new(year, cycle, "TC", "MATH", reason, null), op)),
            ("weight.upsert", () => client.UpsertWeightRuleAsync(new(year, weight, reason, null), op)),
            ("weight.reset", () => client.ResetWeightRuleAsync(new(year, cycle, "TC", "MATH", reason, null), op)),
        ];
        foreach (var edit in edits)
        {
            long version = (await client.GetSettingsBootstrapAsync()).ConfigVersion;
            int logs = await db.RuleChangeLogs.CountAsync();
            await RejectOutcomeAsync(session, "stage-rules." + edit.Key, edit.Send);
            Assert.Equal(logs, await db.RuleChangeLogs.CountAsync());
            Assert.Equal(version, (await client.GetSettingsBootstrapAsync()).ConfigVersion);
            var result = await edit.Send();
            Assert.True(result.Ok, edit.Key + " " + result.ErrorCode);
            Assert.Equal(result, await edit.Send());
            Assert.Equal(logs + 1, await db.RuleChangeLogs.CountAsync());
            Assert.Equal(version + 1, (await client.GetSettingsBootstrapAsync()).ConfigVersion);
        }
    }
}
