using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.StageRules;

public sealed class HistoricalRulePackageTests
{
    private const string CurrentYear = "2026/2027";
    private const string HistoryYear = "2025/2026";
    private const string Cycle = CycleCodes.Qualifiant;

    [Fact]
    public async Task HistoricalPublishCreatesSuccessorAndPreservesHistory()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        Assert.NotNull(review.Token);
        Assert.NotNull(review.CorrectionRequest);
        Assert.Equal(HistoryYear, review.CorrectionRequest!.SchoolYear);
        int successorId = await fixture.PublishHistoricalAsync(review, "Historical correction");
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        RuleSet source = await db.RuleSets.SingleAsync(row => row.Id == review.CorrectionRequest.ExpectedRuleSetId);
        RuleSet active = await db.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear && row.Status == RuleSetStatuses.Active);
        Assert.Equal(successorId, active.Id);
        Assert.Equal(RuleSetStatuses.Closed, source.Status);
        Assert.Equal(7, await CoefficientAsync(db, successorId));
        Assert.Equal(review.Preview!.ContentHash, AuditAssert.ParseContentHash(
            (await db.AuditLog.SingleAsync(row => row.EntityType == "RulePackage")).AfterJson!));
        Assert.All(await db.CycleProfileAssignments.Where(row => row.SchoolYear == HistoryYear).ToListAsync(),
            row => Assert.Equal(successorId, row.RuleSetId));
        RuleSetPayload? payload = await new EfStageRuleSetStore(fixture.Factory).GetForCalculationAsync(
            HistoryYear, Cycle, new DateOnly(2025, 11, 4));
        Assert.NotNull(payload);
        Assert.Equal(successorId, payload.RuleSet!.Id);
        Assert.Equal(0, await db.RuleChangeLogs.Where(row => row.RuleSetId == successorId).CountAsync());
    }

    [Fact]
    public async Task HistoricalRestorePublishesAsNewRevision()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview first = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        int firstId = await fixture.PublishHistoricalAsync(first, "First correction");
        RulePackageExport exported = await fixture.Service.ExportAsync(HistoryYear, Cycle, firstId);
        Assert.False(exported.LegacyPolicyUnavailable);
        Assert.NotNull(exported.CanonicalJson);
        RulePackageReview second = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 9));
        int secondId = await fixture.PublishHistoricalAsync(second, "Second correction");
        RulePackageReview restore = await fixture.Service.PreviewAsync(HistoryYear, Cycle, exported.CanonicalJson!);
        int restoredId = await fixture.PublishHistoricalAsync(restore, "Restore earlier values");
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.NotEqual(firstId, restoredId);
        Assert.NotEqual(secondId, restoredId);
        Assert.Equal(7, await CoefficientAsync(db, restoredId));
        RulePackageExport restoredExport = await fixture.Service.ExportAsync(HistoryYear, Cycle, restoredId);
        Assert.Equal(exported.CanonicalJson, restoredExport.CanonicalJson);
        Assert.Equal(3, await db.AuditLog.CountAsync(row => row.EntityType == "RulePackage"));
    }

    [Fact]
    public async Task ClosedHistoricalYearPublishSucceedsWithConfirmation()
    {
        await using Database fixture = await Database.CreateAsync(closed: true);
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        int successorId = await fixture.PublishHistoricalAsync(review, "Corrected closed year");
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(RuleSetStatuses.Closed, (await db.RuleSets.SingleAsync(row => row.Id == review.CorrectionRequest!.ExpectedRuleSetId)).Status);
        Assert.Equal(successorId, (await db.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear && row.Status == RuleSetStatuses.Active)).Id);
        Assert.Equal(7, await CoefficientAsync(db, successorId));
    }

    [Fact]
    public async Task ClosedOnlyPublishedHistoryPublishesWithoutSeedingOrReopening()
    {
        await using Database fixture = await Database.CreateAsync();
        long sourceChanges = 0;
        await using (Pencil2DbContext seed = fixture.Factory.CreateDbContext())
        {
            RuleSet source = await seed.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear);
            sourceChanges = source.UpdatedAt.Ticks;
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stage_rule_sets SET status = 'closed' WHERE id = {source.Id} AND school_year = {HistoryYear}
                """);
        }

        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        Assert.NotNull(review.Token);
        Assert.Equal(RuleSetStatuses.Closed, review.CorrectionRequest!.ExpectedStatus);
        int successorId = await fixture.PublishHistoricalAsync(review, "Corrected all-closed history");
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        RuleSet preserved = await db.RuleSets.IgnoreQueryFilters().SingleAsync(row => row.Id == review.CorrectionRequest.ExpectedRuleSetId);
        Assert.Equal(RuleSetStatuses.Closed, preserved.Status);
        Assert.Equal(sourceChanges, preserved.UpdatedAt.Ticks);
        Assert.Equal(successorId, (await db.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear && row.Status == RuleSetStatuses.Active)).Id);
        Assert.Equal(2, await db.RuleSets.Where(row => row.SchoolYear == HistoryYear).CountAsync());
        Assert.Equal(7, await CoefficientAsync(db, successorId));
        Assert.All(await db.CycleProfileAssignments.Where(row => row.SchoolYear == HistoryYear).ToListAsync(),
            row => Assert.Equal(successorId, row.RuleSetId));
        Assert.Single(await db.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
    }

    [Fact]
    public async Task PublishHistoricalRefusesWhenPublishedSourceChangesAfterReview()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        Assert.NotNull(review.Token);
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stage_rule_sets
                SET status = 'closed'
                WHERE id = {review.CorrectionRequest!.ExpectedRuleSetId}
                  AND school_year = {HistoryYear}
                """);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.PublishHistoricalAsync(review, "Stale after close"));
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
    }

    [Fact]
    public async Task StaleRevisionAndReplayAreRefused()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview stale = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        RulePackageReview other = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 9));
        await fixture.PublishHistoricalAsync(other, "Other review");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.PublishHistoricalAsync(stale, "Stale"));
        RulePackageReview replay = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 8));
        int publishedId = await fixture.PublishHistoricalAsync(replay, "Publish once");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.PublishHistoricalAsync(replay, "Replay"));
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(3, await db.RuleSets.Where(row => row.SchoolYear == HistoryYear).CountAsync());
        Assert.Equal(publishedId, (await db.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear && row.Status == RuleSetStatuses.Active)).Id);
    }

    [Fact]
    public async Task StaleCatalogAndContentAreRefused()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview catalogStale = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            EducationSubject subject = await db.EducationSubjects.SingleAsync(row => row.SubjectCode == "MATH");
            subject.IsActive = false;
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.PublishHistoricalAsync(catalogStale, "Stale catalog"));
        await using Database fresh = await Database.CreateAsync();
        RulePackageReview contentReview = await fresh.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        RulePackageCorrectionRequest forged = contentReview.CorrectionRequest! with { ContentHash = "FORGED", Reason = "Forged content" };
        using PendingCorrection pending = fresh.Execution.Prepare(RulePackageCorrection.For(forged));
        using ConfirmedCorrection confirmed = pending.Confirm("Forged content");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => fresh.Service.PublishHistoricalAsync(contentReview.Token!.Value, forged, token)));
        await using Pencil2DbContext check = fresh.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
    }

    [Theory]
    [InlineData("actor")]
    [InlineData("year")]
    [InlineData("cycle")]
    [InlineData("role")]
    [InlineData("session")]
    public async Task WrongActorYearCycleRoleOrSessionIsRefused(string changed)
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        if (changed == "actor")
        {
            fixture.Actor.Current = fixture.Actor.Current with { UserId = 99 };
        }
        else if (changed == "year")
        {
            RulePackageCorrectionRequest tampered = review.CorrectionRequest! with { SchoolYear = "2024/2025" };
            using PendingCorrection pending = fixture.Execution.Prepare(RulePackageCorrection.For(review.CorrectionRequest!));
            using ConfirmedCorrection confirmed = pending.Confirm("Changed year");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                confirmed.ExecuteAsync(token => fixture.Service.PublishHistoricalAsync(review.Token!.Value, tampered with { Reason = "Changed year" }, token)));
            await using Pencil2DbContext checkYear = fixture.Factory.CreateDbContext();
            Assert.Single(await checkYear.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
            return;
        }
        else if (changed == "cycle")
        {
            RulePackageCorrectionRequest tampered = review.CorrectionRequest! with { CycleCode = CycleCodes.Collegial };
            using PendingCorrection pending = fixture.Execution.Prepare(RulePackageCorrection.For(review.CorrectionRequest!));
            using ConfirmedCorrection confirmed = pending.Confirm("Changed cycle");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                confirmed.ExecuteAsync(token => fixture.Service.PublishHistoricalAsync(review.Token!.Value, tampered with { Reason = "Changed cycle" }, token)));
            await using Pencil2DbContext checkCycle = fixture.Factory.CreateDbContext();
            Assert.Single(await checkCycle.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
            return;
        }
        else if (changed == "role")
        {
            fixture.Actor.Current = fixture.Actor.Current with { Roles = new HashSet<string>() };
        }
        else
        {
            fixture.Actor.CorrectionStamp = fixture.Actor.CorrectionStamp with { ContextGeneration = 2 };
        }

        if (changed == "role")
        {
            await Assert.ThrowsAsync<AuthorizationException>(() =>
                fixture.PublishHistoricalAsync(review, "Stale role"));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                fixture.PublishHistoricalAsync(review, "Stale context"));
        }

        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
    }

    [Fact]
    public async Task FutureAndMalformedYearsAreRefusedWithoutWrites()
    {
        await using Database fixture = await Database.CreateAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.PreviewAsync("2027/2028", Cycle, Package("2027/2028", 7)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fixture.Service.PreviewAsync("2026/2029", Cycle, Package("2026/2029", 7)));
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Empty(await db.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
        Assert.Single(await db.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
    }

    [Fact]
    public async Task NoConfirmationAndNoPlanWritesAreRefused()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.PublishHistoricalAsync(review.Token!.Value, review.CorrectionRequest! with { Reason = "No confirmation" }));
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stage_rule_sets (school_year, revision, status, reason, created_at, updated_at)
                VALUES ({HistoryYear}, {99}, {"draft"}, {"Draft"}, {"2026-01-01T00:00:00.000Z"}, {"2026-01-01T00:00:00.000Z"})
                """);
            RuleSet draft = await db.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear && row.Revision == 99);
            db.Set<RuleCyclePolicy>().Add(new RuleCyclePolicy
            {
                RuleSetId = draft.Id,
                CycleCode = Cycle,
                Algorithm = "pencil2.stage-rules/current-v1",
                EffectiveFrom = "2025-08-01",
                EffectiveTo = "2026-07-31",
                SourceKind = "custom",
                MemoRef = "test",
                GradingJson = "{}",
            });
            await Assert.ThrowsAsync<BusinessRuleException>(() => db.SaveChangesAsync());
        }

        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == HistoryYear && row.Status != "draft").ToListAsync());
        Assert.Empty(await check.Set<RuleCyclePolicy>().Where(row => row.RuleSetId == 99).ToListAsync());
    }

    [Fact]
    public async Task AuditFailureAndMissingAuditRollBackAndRetrySucceeds()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview abort = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER reject_package_audit BEFORE INSERT ON audit_log WHEN NEW.entity_type = 'RulePackage' BEGIN SELECT RAISE(ABORT, 'reject package audit'); END");
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.PublishHistoricalAsync(abort, "Failure test"));
        await using (Pencil2DbContext check = fixture.Factory.CreateDbContext())
        {
            Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
            Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
            await check.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_package_audit");
        }

        RulePackageReview retry = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        Assert.True(await fixture.PublishHistoricalAsync(retry, "Retry") > 0);
        await using Database missingFixture = await Database.CreateAsync();
        RulePackageReview missing = await missingFixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        await using (Pencil2DbContext db = missingFixture.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER remove_package_audit AFTER INSERT ON audit_log WHEN NEW.entity_type = 'RulePackage' BEGIN DELETE FROM audit_log WHERE id=NEW.id; END");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => missingFixture.PublishHistoricalAsync(missing, "Missing audit"));
        await using Pencil2DbContext checkMissing = missingFixture.Factory.CreateDbContext();
        Assert.Single(await checkMissing.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
    }

    [Fact]
    public async Task ExtraAuditRowSameTypeRollsBackPublication()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER duplicate_package_audit AFTER INSERT ON audit_log WHEN NEW.entity_type = 'RulePackage' BEGIN INSERT INTO audit_log (utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, before_json, after_json, reason) VALUES (NEW.utc_at, NEW.actor_user_id, NEW.action, NEW.entity_type, NEW.entity_id, NEW.cycle_code, NEW.before_json, NEW.after_json, NEW.reason); END");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.PublishHistoricalAsync(review, "Extra audit"));
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        Assert.Equal(RuleSetStatuses.Active, (await check.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear)).Status);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
    }

    [Fact]
    public async Task TamperedPersistedCoefficientRollsBackEveryEffect()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        int originalCoefficient;
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            originalCoefficient = await CoefficientAsync(db, (int)review.CorrectionRequest!.ExpectedRuleSetId);
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER tamper_successor_coefficient AFTER INSERT ON subject_coefficients WHEN NEW.reason = 'TamperGuard' BEGIN UPDATE subject_coefficients SET coefficient = coefficient + 1 WHERE id = NEW.id; END");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.PublishHistoricalAsync(review, "TamperGuard"));
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        Assert.Equal(RuleSetStatuses.Active, (await check.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear)).Status);
        Assert.Equal(originalCoefficient, await CoefficientAsync(check, (await check.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear)).Id));
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
        Assert.All(await check.CycleProfileAssignments.Where(row => row.SchoolYear == HistoryYear).ToListAsync(),
            row => Assert.Equal((int)review.CorrectionRequest!.ExpectedRuleSetId, row.RuleSetId));
    }

    [Fact]
    public async Task TamperedPersistedPolicyRollsBackEveryEffect()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER tamper_successor_policy AFTER INSERT ON rule_cycle_policies WHEN NEW.memo_ref = 'local-memo' BEGIN UPDATE rule_cycle_policies SET memo_ref = 'tampered-memo' WHERE id = NEW.id; END");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.PublishHistoricalAsync(review, "PolicyTamper"));
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        Assert.Equal(RuleSetStatuses.Active, (await check.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear)).Status);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
        Assert.Equal("historical-memo", (await check.Set<RuleCyclePolicy>()
            .SingleAsync(row => row.CycleCode == Cycle)).MemoRef);
    }

    [Fact]
    public async Task TamperedReboundAssignmentRollsBackEveryEffect()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        int sourceId = review.CorrectionRequest!.ExpectedRuleSetId;
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TRIGGER revert_package_assignment AFTER UPDATE OF rule_set_id ON cycle_profile_assignments
                WHEN NEW.profile_version = 'v1' AND OLD.school_year = '2025/2026'
                BEGIN UPDATE cycle_profile_assignments SET rule_set_id = OLD.rule_set_id WHERE id = NEW.id; END
                """);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.PublishHistoricalAsync(review, "AssignmentTamper"));
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        Assert.All(await check.CycleProfileAssignments.Where(row => row.SchoolYear == HistoryYear).ToListAsync(),
            row => Assert.Equal(sourceId, row.RuleSetId));
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
    }

    [Fact]
    public async Task TamperedPersistedHeaderRollsBackEveryEffect()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TRIGGER revert_source_close AFTER UPDATE OF status ON stage_rule_sets
                WHEN NEW.status = 'closed' AND OLD.status = 'active' AND NEW.school_year = '2025/2026'
                BEGIN UPDATE stage_rule_sets SET status = 'active' WHERE id = OLD.id; END
                """);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.PublishHistoricalAsync(review, "HeaderTamper"));
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        RuleSet source = await check.RuleSets.IgnoreQueryFilters()
            .SingleAsync(row => row.SchoolYear == HistoryYear);
        Assert.Equal(RuleSetStatuses.Active, source.Status);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
    }

    [Fact]
    public async Task SessionChangeDuringPublicationRollsBackAllEffects()
    {
        await using Database fixture = await Database.CreateAsync();
        var clock = new FixedClock();
        var factory = new SwitchingFactory(fixture.DatabasePath, fixture.Actor);
        var service = new EfRulePackageService(factory, fixture.Actor,
            new AcademicWriteGuard(fixture.Actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock), clock);
        RulePackageReview review = await service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        RulePackageCorrectionRequest request = review.CorrectionRequest! with { Reason = "Session changed" };
        using PendingCorrection pending = fixture.Execution.Prepare(RulePackageCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm("Session changed");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => service.PublishHistoricalAsync(review.Token!.Value, request, token)));
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Single(await db.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        Assert.Empty(await db.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
    }

    [Fact]
    public async Task DirectPolicyWriteToHistoricalYearCannotBypassCorrection()
    {
        await using Database fixture = await Database.CreateAsync();
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stage_rule_sets (school_year, revision, status, reason, created_at, updated_at)
            VALUES ({HistoryYear}, {50}, {"draft"}, {"Fixture"}, {"2026-01-01T00:00:00.000Z"}, {"2026-01-01T00:00:00.000Z"})
            """);
        RuleSet draft = await db.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear && row.Revision == 50);
        db.Set<RuleCyclePolicy>().Add(new RuleCyclePolicy
        {
            RuleSetId = draft.Id,
            CycleCode = Cycle,
            Algorithm = "pencil2.stage-rules/current-v1",
            EffectiveFrom = "2025-08-01",
            EffectiveTo = "2026-07-31",
            SourceKind = "custom",
            MemoRef = "test",
            GradingJson = "{}",
        });
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Empty(await db.Set<RuleCyclePolicy>().Where(row => row.RuleSetId == draft.Id).ToListAsync());
    }

    [Fact]
    public async Task CurrentYearPublicationStillUsesTokenOnlyRoute()
    {
        await using Database fixture = await Database.CreateAsync();
        fixture.Actor.CorrectionStamp = new CorrectionSessionStamp(1, 1, CurrentYear);
        RulePackageReview review = await fixture.Service.PreviewAsync(CurrentYear, Cycle, Package(CurrentYear, 7));
        Assert.False(review.CorrectionRequest!.SchoolYear == HistoryYear);
        int id = await fixture.Service.PublishAsync(review.Token!.Value, "Current publish");
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(7, await CoefficientAsync(db, id));
        Assert.Equal(RuleSetStatuses.Active, (await db.RuleSets.SingleAsync(row => row.Id == id)).Status);
        fixture.Actor.CorrectionStamp = fixture.Actor.CorrectionStamp with { SelectedYear = HistoryYear };
        RulePackageReview invalid = await fixture.Service.PreviewAsync(HistoryYear, Cycle,
            Package(HistoryYear, 7).Replace("\"passMark\":10", "\"passMark\":99", StringComparison.Ordinal));
        Assert.Null(invalid.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.PublishHistoricalAsync(Guid.NewGuid(), review.CorrectionRequest with { SchoolYear = HistoryYear, Reason = "wrong route" }));
    }

    [Fact]
    public async Task MissingHistoricalRevisionIsRefusedWithoutAutoSeed()
    {
        string missingYear = "2024/2025";
        await using Database fixture = await Database.CreateAsync();
        fixture.Actor.CorrectionStamp = fixture.Actor.CorrectionStamp with { SelectedYear = missingYear };
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            fixture.Service.PreviewAsync(missingYear, Cycle, Package(missingYear, 7)));
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.False(await db.RuleSets.AnyAsync(row => row.SchoolYear == missingYear));
    }

    [Fact]
    public async Task ConfirmationReplacementDoesNotBindThePackagePlan()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        RulePackageCorrectionRequest request = review.CorrectionRequest! with { Reason = "Replacement test" };
        await using Pencil2DbContext context = fixture.Factory.CreateDbContext();
        RuleSet source = await context.RuleSets.AsNoTracking()
            .SingleAsync(row => row.Id == request.ExpectedRuleSetId);
        RulePackage package = RulePackageCodec.Parse(request.CanonicalJson,
            await fixture.CatalogAsync(HistoryYear, Cycle)).Package!;
        CorrectionOperation operation = RulePackageCorrection.For(request);
        using PendingCorrection pendingA = fixture.Execution.Prepare(operation);
        using ConfirmedCorrection a = pendingA.Confirm(request.Reason);
        using PendingCorrection pendingB = fixture.Execution.Prepare(operation);
        using ConfirmedCorrection b = pendingB.Confirm(request.Reason);

        // Same descriptor, two distinct instances: only the captured one may authorize the plan.
        Assert.True(b.Matches(operation));
        Assert.False(ReferenceEquals(a, b));

        await a.ExecuteAsync(async token =>
        {
            RulePackageCorrectionPlan plan = await RulePackageCorrectionPlan.CreateAsync(
                context, request, source, "principal", 7, package, token);
            using (plan.Enter())
            {
                context.RuleSets.Attach(source);
                EntityEntry entry = context.ChangeTracker.Entries<RuleSet>().Single();
                Assert.False(RulePackageCorrectionPlan.IsConfirmed(context, entry, b),
                    "A different confirmation instance can never authorize the package plan.");
                // While the exact operation is ambient, no other confirmation may run either.
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => b.ExecuteAsync(_ => Task.FromResult(0)));
            }

            return 0;
        });
    }

    [Fact]
    public async Task ForgedCloneFailsInsideSharedTransactionAndOuterWorkSurvives()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        RulePackageCorrectionRequest request = review.CorrectionRequest! with { Reason = "Forged plan test" };
        RulePackage package = RulePackageCodec.Parse(request.CanonicalJson,
            await fixture.CatalogAsync(HistoryYear, Cycle)).Package!;
        using PendingCorrection pending = fixture.Execution.Prepare(RulePackageCorrection.For(request));
        using ConfirmedCorrection confirmedCorrection = pending.Confirm(request.Reason);
        await using Pencil2DbContext context = fixture.Factory.CreateDbContext();
        await context.Database.BeginTransactionAsync();
        context.AuditLog.Add(new AuditLogEntry
        {
            UtcAt = context.UtcNow,
            ActorUserId = 7,
            Action = AuditAction.Imported,
            EntityType = "Marker",
            EntityId = "marker-1",
            CycleCode = Cycle,
            BeforeJson = "before",
            AfterJson = "after",
            Reason = "outer marker",
        });
        await context.SaveChangesAsync();

        bool hostileReached = false;
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            confirmedCorrection.ExecuteAsync(_ => RuleRevisionPublisher.InTransactionAsync(context, async () =>
            {
                RuleSet source = await context.RuleSets.AsNoTracking()
                    .SingleAsync(row => row.Id == request.ExpectedRuleSetId);
                RulePackageCorrectionPlan plan = await RulePackageCorrectionPlan.CreateAsync(
                    context, request, source, "principal", 7, package, CancellationToken.None);
                using (plan.Enter())
                {
                    RuleSet draft = await RuleRevisionPublisher.CloneDraftAsync(
                        context, source, "principal", request.Reason, CancellationToken.None);
                    Assert.NotEqual(0, draft.Id);
                    Assert.True(await context.RuleSets.AnyAsync(row => row.Id == draft.Id));

                    CoefficientRule forged = await context.CoefficientRules.AsNoTracking()
                        .FirstAsync(row => row.RuleSetId == source.Id && row.CycleCode == Cycle);
                    forged.Id = 0;
                    forged.RuleSetId = draft.Id;
                    forged.Coefficient++;
                    context.RuleCloneRows.Add(forged);
                    context.CoefficientRules.Add(forged);
                    hostileReached = true;
                    await context.SaveChangesAsync(CancellationToken.None);
                }

                return 0;
            }, CancellationToken.None)));

        Assert.True(hostileReached);
        Assert.True(await context.AuditLog.AnyAsync(row => row.EntityId == "marker-1"));
        Assert.Single(await context.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        Assert.Equal(RuleSetStatuses.Active, (await context.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear)).Status);
        await context.Database.CurrentTransaction!.RollbackAsync();
    }

    [Fact]
    public async Task MutatedPreviouslyValidatedEffectRollsBackSharedTransaction()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        RulePackageCorrectionRequest request = review.CorrectionRequest! with { Reason = "Mutation plan test" };
        RulePackage package = RulePackageCodec.Parse(request.CanonicalJson,
            await fixture.CatalogAsync(HistoryYear, Cycle)).Package!;
        using PendingCorrection pending = fixture.Execution.Prepare(RulePackageCorrection.For(request));
        using ConfirmedCorrection confirmedCorrection = pending.Confirm(request.Reason);
        await using Pencil2DbContext context = fixture.Factory.CreateDbContext();
        await context.Database.BeginTransactionAsync();

        bool hostileReached = false;
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            confirmedCorrection.ExecuteAsync(_ => RuleRevisionPublisher.InTransactionAsync(context, async () =>
            {
                RuleSet source = await context.RuleSets.AsNoTracking()
                    .SingleAsync(row => row.Id == request.ExpectedRuleSetId);
                RulePackageCorrectionPlan plan = await RulePackageCorrectionPlan.CreateAsync(
                    context, request, source, "principal", 7, package, CancellationToken.None);
                using (plan.Enter())
                {
                    RuleSet draft = await RuleRevisionPublisher.CloneDraftAsync(
                        context, source, "principal", request.Reason, CancellationToken.None);
                    Assert.NotEqual(0, draft.Id);
                    // Only the tombstoned clones are exercised here: the hostile change occurs
                    // exclusively on an already validated effect at the intended hostile step.
                    await TombstoneCycleAsync(context, draft.Id, Cycle, CancellationToken.None);

                    EntityEntry tombstoned = context.ChangeTracker.Entries<CoefficientRule>()
                        .First(entry => entry.State == EntityState.Unchanged
                            && entry.Property("RuleSetId").CurrentValue is int id && id == draft.Id
                            && entry.Property(nameof(AuditableEntity.DeletedAt)).CurrentValue is not null);
                    ((CoefficientRule)tombstoned.Entity).Coefficient += 1000;
                    hostileReached = true;
                    await context.SaveChangesAsync(CancellationToken.None);
                }

                return 0;
            }, CancellationToken.None)));

        Assert.True(hostileReached);
        Assert.Single(await context.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        Assert.Equal(RuleSetStatuses.Active, (await context.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear)).Status);
        await context.Database.CurrentTransaction!.RollbackAsync();
    }

    [Fact]
    public async Task HistoricalEmptyCategoryPackagePublishesAndPreservesOtherCycles()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7, empty: true));
        Assert.NotNull(review.Token);
        int successorId = await fixture.PublishHistoricalAsync(review, "Empty categories publication");
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        RuleSet active = await db.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear && row.Status == RuleSetStatuses.Active);
        Assert.Equal(successorId, active.Id);
        Assert.Empty(await db.CoefficientRules.Where(row => row.RuleSetId == successorId && row.CycleCode == Cycle && row.DeletedAt == null).ToListAsync());
        Assert.NotEmpty(await db.CoefficientRules.Where(row => row.RuleSetId == successorId && row.CycleCode == CycleCodes.Collegial && row.DeletedAt == null).ToListAsync());
        Assert.Single(await db.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
    }

    [Fact]
    public async Task MixedCycleHistoricalPublicationPreservesOtherCycleRulesAndPolicy()
    {
        await using Database fixture = await Database.CreateAsync();
        int sourceId;
        await using (Pencil2DbContext setup = fixture.Factory.CreateDbContext())
        {
            sourceId = (await setup.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear)).Id;
        }

        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        int successorId = await fixture.PublishHistoricalAsync(review, "Mixed cycle check");
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();

        Assert.Equal(7, await CoefficientAsync(db, successorId));

        List<CoefficientRule> sourceCollegialCoeffs = await db.CoefficientRules.AsNoTracking()
            .Where(row => row.RuleSetId == sourceId && row.CycleCode == CycleCodes.Collegial).ToListAsync();
        List<CoefficientRule> successorCollegialCoeffs = await db.CoefficientRules.AsNoTracking()
            .Where(row => row.RuleSetId == successorId && row.CycleCode == CycleCodes.Collegial && row.DeletedAt == null).ToListAsync();
        Assert.NotEmpty(sourceCollegialCoeffs);
        Assert.Equal(sourceCollegialCoeffs.Count, successorCollegialCoeffs.Count);

        RuleCyclePolicy sourceCollegialPolicy = await db.Set<RuleCyclePolicy>().AsNoTracking()
            .SingleAsync(row => row.RuleSetId == sourceId && row.CycleCode == CycleCodes.Collegial);
        RuleCyclePolicy successorCollegialPolicy = await db.Set<RuleCyclePolicy>().AsNoTracking()
            .SingleAsync(row => row.RuleSetId == successorId && row.CycleCode == CycleCodes.Collegial && row.DeletedAt == null);
        Assert.Equal(sourceCollegialPolicy.MemoRef, successorCollegialPolicy.MemoRef);
        Assert.Equal(sourceCollegialPolicy.Algorithm, successorCollegialPolicy.Algorithm);
    }

    [Fact]
    public async Task RepeatedPersistedVerificationIsIndependentAndDoesNotMutateExpectations()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        RulePackageCorrectionRequest request = review.CorrectionRequest! with { Reason = "Repeated verification" };
        RulePackage package = RulePackageCodec.Parse(request.CanonicalJson,
            await fixture.CatalogAsync(HistoryYear, Cycle)).Package!;
        using PendingCorrection pending = fixture.Execution.Prepare(RulePackageCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await using Pencil2DbContext context = fixture.Factory.CreateDbContext();
        await context.Database.BeginTransactionAsync();

        await confirmed.ExecuteAsync(_ => RuleRevisionPublisher.InTransactionAsync(context, async () =>
        {
            RuleSet source = await context.RuleSets.AsNoTracking()
                .SingleAsync(row => row.Id == request.ExpectedRuleSetId);
            RulePackageCorrectionPlan plan = await RulePackageCorrectionPlan.CreateAsync(
                context, request, source, "principal", 7, package, CancellationToken.None);
            using (plan.Enter())
            {
                RuleSet draft = await RuleRevisionPublisher.CloneDraftAsync(
                    context, source, "principal", request.Reason, CancellationToken.None);
                await TombstoneCycleAsync(context, draft.Id, Cycle, CancellationToken.None);

                string actor = "principal";
                context.CoefficientRules.AddRange(package.Coefficients.Select(row => new CoefficientRule
                {
                    RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode,
                    StreamCode = row.StreamCode, SubjectCode = row.SubjectCode, Coefficient = row.Coefficient,
                    Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                }));
                context.ExamCountRules.AddRange(package.ExamCounts.Select(row => new ExamCountRule
                {
                    RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode,
                    SubjectCode = row.SubjectCode, ExamCount = row.ExamCount,
                    Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                }));
                context.SubjectWeightRules.AddRange(package.Weights.Select(row => new SubjectWeightRule
                {
                    RuleSetId = draft.Id, CycleCode = package.CycleCode, SubjectCode = row.SubjectCode,
                    ExamWeightBps = row.ExamWeightBps, ActivityWeightBps = row.ActivityWeightBps,
                    Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                }));
                context.Set<RuleCyclePolicy>().Add(new RuleCyclePolicy
                {
                    RuleSetId = draft.Id, CycleCode = package.CycleCode, Algorithm = package.Algorithm,
                    EffectiveFrom = package.Applicability.EffectiveFrom.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    EffectiveTo = package.Applicability.EffectiveTo.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    SourceKind = package.Source.Kind, MemoRef = package.Source.MemoRef, SourceNote = package.Source.Note,
                    GradingJson = JsonSerializer.Serialize(package.Grading),
                });

                var audit = new AuditLogEntry
                {
                    UtcAt = context.UtcNow,
                    ActorUserId = 7,
                    Action = AuditAction.Imported,
                    EntityType = "RulePackage",
                    EntityId = draft.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    CycleCode = Cycle,
                    BeforeJson = RulePackageCorrectionPlan.AuditBeforeJson(request),
                    AfterJson = RulePackageCorrectionPlan.AuditAfterJson(request.ContentHash, package.Source.MemoRef),
                    Reason = request.Reason.Trim(),
                };
                context.AuditLog.Add(audit);
                plan.BindAudit(audit);
                await RuleRevisionPublisher.PublishAsync(context, draft, source, CancellationToken.None);

                // First verification pass
                await plan.RequireCompletedAsync(true, CancellationToken.None);
                // Repeated verification pass: must succeed without mutating immutable expected multisets
                await plan.RequireCompletedAsync(true, CancellationToken.None);
                // Third verification pass: remains completely independent
                await plan.RequireCompletedAsync(true, CancellationToken.None);
            }

            return 0;
        }, CancellationToken.None));

        await context.Database.CurrentTransaction!.RollbackAsync();
    }

    [Fact]
    public async Task MissingPersistedRowFailsGuardedVerificationAndRollsBack()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        RulePackageCorrectionRequest request = review.CorrectionRequest! with { Reason = "Missing row test" };
        RulePackage package = RulePackageCodec.Parse(request.CanonicalJson,
            await fixture.CatalogAsync(HistoryYear, Cycle)).Package!;
        using PendingCorrection pending = fixture.Execution.Prepare(RulePackageCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await using Pencil2DbContext context = fixture.Factory.CreateDbContext();
        await context.Database.BeginTransactionAsync();

        bool hostileReached = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(_ => RuleRevisionPublisher.InTransactionAsync(context, async () =>
            {
                RuleSet source = await context.RuleSets.AsNoTracking()
                    .SingleAsync(row => row.Id == request.ExpectedRuleSetId);
                RulePackageCorrectionPlan plan = await RulePackageCorrectionPlan.CreateAsync(
                    context, request, source, "principal", 7, package, CancellationToken.None);
                using (plan.Enter())
                {
                    RuleSet draft = await RuleRevisionPublisher.CloneDraftAsync(
                        context, source, "principal", request.Reason, CancellationToken.None);
                    await TombstoneCycleAsync(context, draft.Id, Cycle, CancellationToken.None);

                    string actor = "principal";
                    context.CoefficientRules.AddRange(package.Coefficients.Select(row => new CoefficientRule
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode,
                        StreamCode = row.StreamCode, SubjectCode = row.SubjectCode, Coefficient = row.Coefficient,
                        Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                    }));
                    context.ExamCountRules.AddRange(package.ExamCounts.Select(row => new ExamCountRule
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode,
                        SubjectCode = row.SubjectCode, ExamCount = row.ExamCount,
                        Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                    }));
                    context.SubjectWeightRules.AddRange(package.Weights.Select(row => new SubjectWeightRule
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, SubjectCode = row.SubjectCode,
                        ExamWeightBps = row.ExamWeightBps, ActivityWeightBps = row.ActivityWeightBps,
                        Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                    }));
                    context.Set<RuleCyclePolicy>().Add(new RuleCyclePolicy
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, Algorithm = package.Algorithm,
                        EffectiveFrom = package.Applicability.EffectiveFrom.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        EffectiveTo = package.Applicability.EffectiveTo.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        SourceKind = package.Source.Kind, MemoRef = package.Source.MemoRef, SourceNote = package.Source.Note,
                        GradingJson = JsonSerializer.Serialize(package.Grading),
                    });

                    var audit = new AuditLogEntry
                    {
                        UtcAt = context.UtcNow,
                        ActorUserId = 7,
                        Action = AuditAction.Imported,
                        EntityType = "RulePackage",
                        EntityId = draft.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        CycleCode = Cycle,
                        BeforeJson = RulePackageCorrectionPlan.AuditBeforeJson(request),
                        AfterJson = RulePackageCorrectionPlan.AuditAfterJson(request.ContentHash, package.Source.MemoRef),
                        Reason = request.Reason.Trim(),
                    };
                    context.AuditLog.Add(audit);
                    plan.BindAudit(audit);
                    await RuleRevisionPublisher.PublishAsync(context, draft, source, CancellationToken.None);

                    // Hostile step: delete one of the newly persisted coefficient rows directly from the DB
                    int deleted = await context.Database.ExecuteSqlInterpolatedAsync(
                        $"DELETE FROM subject_coefficients WHERE rule_set_id = {draft.Id} AND cycle_code = {Cycle} AND source = {"custom"} AND deleted_at IS NULL AND coefficient = 6");
                    Assert.Equal(1, deleted);
                    hostileReached = true;

                    // Verification must detect the missing reviewed row and reject
                    await plan.RequireCompletedAsync(true, CancellationToken.None);
                }

                return 0;
            }, CancellationToken.None)));

        Assert.True(hostileReached);
        Assert.Single(await context.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        await context.Database.CurrentTransaction!.RollbackAsync();
    }

    [Fact]
    public async Task DuplicatePersistedRowFailsGuardedVerificationAndRollsBack()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        RulePackageCorrectionRequest request = review.CorrectionRequest! with { Reason = "Duplicate row test" };
        RulePackage package = RulePackageCodec.Parse(request.CanonicalJson,
            await fixture.CatalogAsync(HistoryYear, Cycle)).Package!;
        using PendingCorrection pending = fixture.Execution.Prepare(RulePackageCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await using Pencil2DbContext context = fixture.Factory.CreateDbContext();
        await context.Database.BeginTransactionAsync();

        bool hostileReached = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(_ => RuleRevisionPublisher.InTransactionAsync(context, async () =>
            {
                RuleSet source = await context.RuleSets.AsNoTracking()
                    .SingleAsync(row => row.Id == request.ExpectedRuleSetId);
                RulePackageCorrectionPlan plan = await RulePackageCorrectionPlan.CreateAsync(
                    context, request, source, "principal", 7, package, CancellationToken.None);
                using (plan.Enter())
                {
                    RuleSet draft = await RuleRevisionPublisher.CloneDraftAsync(
                        context, source, "principal", request.Reason, CancellationToken.None);
                    await TombstoneCycleAsync(context, draft.Id, Cycle, CancellationToken.None);

                    string actor = "principal";
                    context.CoefficientRules.AddRange(package.Coefficients.Select(row => new CoefficientRule
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode,
                        StreamCode = row.StreamCode, SubjectCode = row.SubjectCode, Coefficient = row.Coefficient,
                        Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                    }));
                    context.ExamCountRules.AddRange(package.ExamCounts.Select(row => new ExamCountRule
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode,
                        SubjectCode = row.SubjectCode, ExamCount = row.ExamCount,
                        Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                    }));
                    context.SubjectWeightRules.AddRange(package.Weights.Select(row => new SubjectWeightRule
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, SubjectCode = row.SubjectCode,
                        ExamWeightBps = row.ExamWeightBps, ActivityWeightBps = row.ActivityWeightBps,
                        Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                    }));
                    context.Set<RuleCyclePolicy>().Add(new RuleCyclePolicy
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, Algorithm = package.Algorithm,
                        EffectiveFrom = package.Applicability.EffectiveFrom.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        EffectiveTo = package.Applicability.EffectiveTo.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        SourceKind = package.Source.Kind, MemoRef = package.Source.MemoRef, SourceNote = package.Source.Note,
                        GradingJson = JsonSerializer.Serialize(package.Grading),
                    });

                    var audit = new AuditLogEntry
                    {
                        UtcAt = context.UtcNow,
                        ActorUserId = 7,
                        Action = AuditAction.Imported,
                        EntityType = "RulePackage",
                        EntityId = draft.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        CycleCode = Cycle,
                        BeforeJson = RulePackageCorrectionPlan.AuditBeforeJson(request),
                        AfterJson = RulePackageCorrectionPlan.AuditAfterJson(request.ContentHash, package.Source.MemoRef),
                        Reason = request.Reason.Trim(),
                    };
                    context.AuditLog.Add(audit);
                    plan.BindAudit(audit);
                    await RuleRevisionPublisher.PublishAsync(context, draft, source, CancellationToken.None);

                    // Simulate a corrupted/restored database in this isolated rollback-only transaction;
                    // the persisted verifier must detect duplicates independently of the unique index.
                    await context.Database.ExecuteSqlRawAsync(
                        "DROP INDEX IX_subject_coefficients_rule_set_id_cycle_code_level_code_stream_code_subject_code_source");
                    // Hostile step: insert a duplicate coefficient row directly via SQL with matching stamps
                    CoefficientRule sample = await context.CoefficientRules.SingleAsync(row => row.RuleSetId == draft.Id
                        && row.CycleCode == Cycle && row.Source == RuleSource.Official
                        && row.DeletedAt == null && row.Coefficient == 7);
                    string createdIso = sample.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
                    int inserted = await context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO subject_coefficients (rule_set_id, cycle_code, level_code, stream_code, subject_code, coefficient, source, updated_by, reason, created_at, updated_at)
                        VALUES ({draft.Id}, {Cycle}, {sample.LevelCode}, {sample.StreamCode}, {sample.SubjectCode}, {sample.Coefficient}, {(sample.Source == RuleSource.Custom ? "custom" : "official")}, {actor}, {request.Reason}, {createdIso}, {createdIso})
                        """);
                    Assert.True(inserted > 0);
                    hostileReached = true;

                    // Verification must detect the extra duplicate row exceeding expected multiplicity
                    await plan.RequireCompletedAsync(true, CancellationToken.None);
                }

                return 0;
            }, CancellationToken.None)));

        Assert.True(hostileReached);
        Assert.Single(await context.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        await context.Database.CurrentTransaction!.RollbackAsync();
    }

    [Fact]
    public async Task AlteredPersistedRowFailsGuardedVerificationAndRollsBack()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(HistoryYear, Cycle, Package(HistoryYear, 7));
        RulePackageCorrectionRequest request = review.CorrectionRequest! with { Reason = "Altered row test" };
        RulePackage package = RulePackageCodec.Parse(request.CanonicalJson,
            await fixture.CatalogAsync(HistoryYear, Cycle)).Package!;
        using PendingCorrection pending = fixture.Execution.Prepare(RulePackageCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await using Pencil2DbContext context = fixture.Factory.CreateDbContext();
        await context.Database.BeginTransactionAsync();

        bool hostileReached = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(_ => RuleRevisionPublisher.InTransactionAsync(context, async () =>
            {
                RuleSet source = await context.RuleSets.AsNoTracking()
                    .SingleAsync(row => row.Id == request.ExpectedRuleSetId);
                RulePackageCorrectionPlan plan = await RulePackageCorrectionPlan.CreateAsync(
                    context, request, source, "principal", 7, package, CancellationToken.None);
                using (plan.Enter())
                {
                    RuleSet draft = await RuleRevisionPublisher.CloneDraftAsync(
                        context, source, "principal", request.Reason, CancellationToken.None);
                    await TombstoneCycleAsync(context, draft.Id, Cycle, CancellationToken.None);

                    string actor = "principal";
                    context.CoefficientRules.AddRange(package.Coefficients.Select(row => new CoefficientRule
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode,
                        StreamCode = row.StreamCode, SubjectCode = row.SubjectCode, Coefficient = row.Coefficient,
                        Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                    }));
                    context.ExamCountRules.AddRange(package.ExamCounts.Select(row => new ExamCountRule
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode,
                        SubjectCode = row.SubjectCode, ExamCount = row.ExamCount,
                        Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                    }));
                    context.SubjectWeightRules.AddRange(package.Weights.Select(row => new SubjectWeightRule
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, SubjectCode = row.SubjectCode,
                        ExamWeightBps = row.ExamWeightBps, ActivityWeightBps = row.ActivityWeightBps,
                        Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = request.Reason,
                    }));
                    context.Set<RuleCyclePolicy>().Add(new RuleCyclePolicy
                    {
                        RuleSetId = draft.Id, CycleCode = package.CycleCode, Algorithm = package.Algorithm,
                        EffectiveFrom = package.Applicability.EffectiveFrom.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        EffectiveTo = package.Applicability.EffectiveTo.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        SourceKind = package.Source.Kind, MemoRef = package.Source.MemoRef, SourceNote = package.Source.Note,
                        GradingJson = JsonSerializer.Serialize(package.Grading),
                    });

                    var audit = new AuditLogEntry
                    {
                        UtcAt = context.UtcNow,
                        ActorUserId = 7,
                        Action = AuditAction.Imported,
                        EntityType = "RulePackage",
                        EntityId = draft.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        CycleCode = Cycle,
                        BeforeJson = RulePackageCorrectionPlan.AuditBeforeJson(request),
                        AfterJson = RulePackageCorrectionPlan.AuditAfterJson(request.ContentHash, package.Source.MemoRef),
                        Reason = request.Reason.Trim(),
                    };
                    context.AuditLog.Add(audit);
                    plan.BindAudit(audit);
                    await RuleRevisionPublisher.PublishAsync(context, draft, source, CancellationToken.None);

                    // Hostile step: alter an existing persisted row's coefficient to an unreviewed value
                    int altered = await context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE subject_coefficients SET coefficient = 19 WHERE rule_set_id = {draft.Id} AND cycle_code = {Cycle} AND source = {"official"} AND deleted_at IS NULL AND coefficient = 7");
                    Assert.Equal(1, altered);
                    hostileReached = true;

                    // Verification must detect that the altered row does not match expectations
                    await plan.RequireCompletedAsync(true, CancellationToken.None);
                }

                return 0;
            }, CancellationToken.None)));

        Assert.True(hostileReached);
        Assert.Single(await context.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
        await context.Database.CurrentTransaction!.RollbackAsync();
    }

    private static async Task<int> CoefficientAsync(Pencil2DbContext db, int id) =>
        await db.CoefficientRules.Where(row => row.RuleSetId == id && row.CycleCode == Cycle
            && row.LevelCode == "TC" && row.StreamCode == "TCS"
            && row.SubjectCode == "MATH" && row.Source == RuleSource.Official && row.DeletedAt == null)
            .Select(row => row.Coefficient).SingleAsync();

    private static string Package(string year, int coefficient, bool empty = false)
    {
        string coefficients = empty ? "[]" : $$"""[{"levelCode":"TC","streamCode":"TCS","subjectCode":"MATH","coefficient":{{coefficient}},"source":"official"},{"levelCode":"TC","streamCode":"TCS","subjectCode":"MATH","coefficient":6,"source":"custom"}]""";
        string counts = empty ? "[]" : """[{"levelCode":"*","subjectCode":"MATH","examCount":4,"source":"official"}]""";
        string weights = empty ? "[]" : """[{"subjectCode":"MATH","examWeightBps":7500,"activityWeightBps":2500,"source":"official"}]""";
        string applicability = year == HistoryYear ? "\"effectiveFrom\":\"2025-08-01\",\"effectiveTo\":\"2026-07-31\""
            : "\"effectiveFrom\":\"2026-08-01\",\"effectiveTo\":\"2027-07-31\"";
        return "{\"schemaVersion\":1,\"algorithm\":\"pencil2.stage-rules/current-v1\",\"schoolYear\":\"" + year
            + "\",\"cycleCode\":\"" + Cycle + "\",\"applicability\":{" + applicability
            + "},\"source\":{\"kind\":\"custom\",\"memoRef\":\"local-memo\"},\"grading\":{\"passMark\":10,\"scaleMax\":20,"
            + "\"mentionBands\":[{\"key\":\"all\",\"label\":\"All\",\"min\":0,\"max\":20}],"
            + "\"commentBands\":[{\"key\":\"all\",\"label\":\"All\",\"min\":0,\"max\":20}]},"
            + "\"coefficients\":" + coefficients + ",\"examCounts\":" + counts + ",\"weights\":" + weights + "}";
    }

    private static async Task TombstoneCycleAsync(Pencil2DbContext db, int id, string cycle, CancellationToken ct)
    {
        DateTime now = db.UtcNow;
        RulePackageCorrectionPlan.Current?.BindTombstoneTime(db, now);
        (await db.CoefficientRules.Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct))
            .ForEach(row => row.DeletedAt = now);
        (await db.ExamCountRules.Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct))
            .ForEach(row => row.DeletedAt = now);
        (await db.SubjectWeightRules.Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct))
            .ForEach(row => row.DeletedAt = now);
        (await db.Set<RuleCyclePolicy>().Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct))
            .ForEach(row => row.DeletedAt = now);
        await db.SaveChangesAsync(ct);
    }

    private sealed class Database : IAsyncDisposable
    {
        private readonly string _path;

        public string DatabasePath => _path;
        public Pencil2DbContextFactory Factory { get; }
        public Actor Actor { get; } = new();
        public EfRulePackageService Service { get; }
        public CorrectionExecution Execution { get; }

        private Database(string path, bool closed)
        {
            _path = path;
            var clock = new FixedClock();
            ISchoolYearCalendarSnapshot calendar = closed ? new ClosedCalendar() : PermissiveSchoolYearCalendarSnapshot.Instance;
            Factory = new Pencil2DbContextFactory(path, () => null, false, clock, new User(), snapshotAccessor: () => calendar);
            var guard = new AcademicWriteGuard(Actor, calendar, clock);
            Service = new EfRulePackageService(Factory, Actor, guard, clock);
            Execution = new CorrectionExecution(Actor, clock);
        }

        public static async Task<Database> CreateAsync(bool closed = false)
        {
            string path = Path.Combine(Path.GetTempPath(), $"pencil2-hist-package-{Guid.NewGuid():N}.db");
            var seedFactory = new Pencil2DbContextFactory(path, () => null, false, new FixedClock());
            await using (Pencil2DbContext seed = seedFactory.CreateDbContext())
            {
                await seed.Database.MigrateAsync();
                await LookupSeeder.SeedAsync(seed);
                await RuleProvisioner.EnsureYearAsync(seed, CurrentYear);
                RuleProvisionResult provision = await RuleProvisioner.EnsureYearAsync(seed, HistoryYear);
                seed.CycleProfiles.AddRange(
                    new Pencil2.Domain.Lookups.CycleProfile { CycleCode = Cycle, ProfileVersion = "v1" },
                    new Pencil2.Domain.Lookups.CycleProfile { CycleCode = CycleCodes.Collegial, ProfileVersion = "v1" });
                seed.CycleProfileAssignments.AddRange(
                    new Pencil2.Domain.Lookups.CycleProfileAssignment { SchoolYear = HistoryYear, CycleCode = Cycle, ProfileVersion = "v1", RuleSetId = provision.RuleSetId },
                    new Pencil2.Domain.Lookups.CycleProfileAssignment { SchoolYear = HistoryYear, CycleCode = CycleCodes.Collegial, ProfileVersion = "v1", RuleSetId = provision.RuleSetId });
                string grading = JsonSerializer.Serialize(new RulePackageGrading(10, 20,
                    [new RulePackageBand("all", "All", 0, 20)], [new RulePackageBand("all", "All", 0, 20)]));
                await seed.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO rule_cycle_policies
                    (rule_set_id, cycle_code, algorithm, effective_from, effective_to, source_kind, memo_ref, grading_json, created_at, updated_at)
                    VALUES ({provision.RuleSetId}, {Cycle}, {"pencil2.stage-rules/current-v1"}, {"2025-08-01"},
                        {"2026-07-31"}, {"custom"}, {"historical-memo"}, {grading}, {"2026-01-01T00:00:00.000Z"}, {"2026-01-01T00:00:00.000Z"})
                    """);
                await seed.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO rule_cycle_policies
                    (rule_set_id, cycle_code, algorithm, effective_from, effective_to, source_kind, memo_ref, grading_json, created_at, updated_at)
                    VALUES ({provision.RuleSetId}, {CycleCodes.Collegial}, {"pencil2.stage-rules/current-v1"}, {"2025-08-01"},
                        {"2026-07-31"}, {"custom"}, {"other-cycle-memo"}, {grading}, {"2026-01-01T00:00:00.000Z"}, {"2026-01-01T00:00:00.000Z"})
                    """);
                await seed.SaveChangesAsync();
            }

            return new Database(path, closed);
        }

        public async Task<int> PublishHistoricalAsync(RulePackageReview review, string reason)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);
            RulePackageCorrectionRequest request = review.CorrectionRequest! with { Reason = reason.Trim() };
            using PendingCorrection pending = Execution.Prepare(RulePackageCorrection.For(request));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            return await confirmed.ExecuteAsync(token => Service.PublishHistoricalAsync(review.Token!.Value, request, token));
        }

        public async Task<RulePackageValidationContext> CatalogAsync(string year, string cycle)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            List<string> levels = await db.EducationLevels.AsNoTracking()
                .Where(row => row.CycleCode == cycle && row.IsActive && !row.IsWildcard)
                .Select(row => row.LevelCode).ToListAsync();
            List<string> streams = await db.StreamMasters.AsNoTracking()
                .Where(row => row.CycleCode == cycle && row.IsActive && !row.IsWildcard)
                .Select(row => row.StreamCode).ToListAsync();
            List<string> subjects = await db.EducationSubjects.AsNoTracking()
                .Where(row => row.IsActive).Select(row => row.SubjectCode).ToListAsync();
            List<(string LevelCode, string StreamCode)> contexts = await EfReferenceDataService.BuildRuleContextsAsync(db, cycle, CancellationToken.None);
            List<RulePackageLevelStreamAssociation> pairs = contexts
                .Where(pair => pair.StreamCode != RulePackageFormat.Wildcard)
                .Select(pair => new RulePackageLevelStreamAssociation(pair.LevelCode, pair.StreamCode)).ToList();
            return new RulePackageValidationContext(year, cycle, levels, streams, subjects, pairs);
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(_path);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = _path + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return ValueTask.CompletedTask;
        }
    }

    private static class AuditAssert
    {
        public static string ParseContentHash(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.GetProperty("ContentHash").GetString()!;
        }
    }

    private sealed class Actor : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Principal }, "principal");
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, HistoryYear);
    }

    private sealed class User : ICurrentUser
    {
        public long? UserId => 7;
        public string? UserName => "principal";
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ClosedCalendar : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => schoolYear == HistoryYear;
    }

    private sealed class SwitchingFactory(string path, Actor actor) : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext()
        {
            var clock = new FixedClock();
            var user = new User();
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(path))
                .AddInterceptors(new SqlitePragmaInterceptor(() => null, false),
                    new SwitchSessionOnPolicyInsert(actor), new AuditSaveChangesInterceptor(clock, user))
                .Options;
            return new Pencil2DbContext(options, clock, user, () => PermissiveSchoolYearCalendarSnapshot.Instance);
        }
    }

    private sealed class SwitchSessionOnPolicyInsert(Actor actor) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<RuleCyclePolicy>()
                .Any(entry => entry.State == EntityState.Added))
            {
                actor.CorrectionStamp = actor.CorrectionStamp with { ContextGeneration = 2 };
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}

