using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.StageRules;

public sealed class RulePackagePublicationTests
{
    private const string Year = "2026/2027";
    private const string Cycle = CycleCodes.Qualifiant;

    [Fact]
    public async Task PublishedPoliciesDriveCalculationsAndEffectiveRevisionSelection()
    {
        await using Database fixture = await Database.CreateAsync();
        string changed = Package(7)
            .Replace("\"passMark\":10", "\"passMark\":13", StringComparison.Ordinal)
            .Replace("\"label\":\"All\"", "\"label\":\"Changed\"", StringComparison.Ordinal);
        RulePackageReview first = await fixture.Service.PreviewAsync(Year, Cycle, changed);
        int firstId = await fixture.Service.PublishAsync(first.Token!.Value, "Changed grading");
        string later = Package(9).Replace("2026-08-01", "2027-01-01", StringComparison.Ordinal);
        RulePackageReview second = await fixture.Service.PreviewAsync(Year, Cycle, later);
        int secondId = await fixture.Service.PublishAsync(second.Token!.Value, "Later policy");
        var store = new EfStageRuleSetStore(fixture.Factory);

        RuleSetPayload selected = (await store.GetForCalculationAsync(Year, Cycle, new DateOnly(2026, 11, 4)))!;
        Assert.Equal(firstId, selected.RuleSet!.Id);
        Assert.Equal(RuleSetStatuses.Closed, selected.RuleSet.Status);
        Assert.Equal(secondId, (await store.GetActiveAsync(Year, Cycle))!.RuleSet!.Id);
        var context = new GradingContextInput { SchoolYear = Year, CycleCode = Cycle, StreamCode = "TCS", RuleSet = selected };
        StudentAveragesResult averages = StudentAverages.ComputeStudentAverages(
            [new GradeRecord { Subject = "الرياضيات", Semester = "1", Grade = 12 }], "TCS", context);
        Assert.Equal(12, averages.General);
        Assert.False(averages.Metadata.Policy!.IsPassing(averages.General!.Value));
        Assert.Equal("Changed", averages.Metadata.Policy.Mention(averages.General.Value).Label);
        Assert.Equal("Changed", averages.Metadata.Policy.Comment(averages.General.Value).Label);
        Assert.Equal(firstId, averages.Metadata.Policy.RuleSetId);
        Assert.Equal(new DateOnly(2026, 11, 4), averages.Metadata.Policy.ReferenceDate);
        Assert.Equal(secondId, (await store.GetForCalculationAsync(Year, Cycle, new DateOnly(2027, 1, 1)))!.RuleSet!.Id);
        Assert.Null(await store.GetForCalculationAsync(Year, Cycle, new DateOnly(2027, 8, 1)));
    }

    [Theory]
    [InlineData("algorithm")]
    [InlineData("grading")]
    [InlineData("period")]
    public async Task CorruptExplicitPolicyDoesNotFallBackToOlderRevision(string corruption)
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(Year, Cycle, Package(7));
        int id = await fixture.Service.PublishAsync(review.Token!.Value, "Publish");
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            if (corruption == "algorithm")
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE rule_cycle_policies SET algorithm = {"unsupported"} WHERE rule_set_id = {id} AND cycle_code = {Cycle}");
            }
            else if (corruption == "grading")
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE rule_cycle_policies SET grading_json = {"{}"} WHERE rule_set_id = {id} AND cycle_code = {Cycle}");
            }
            else
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE rule_cycle_policies SET effective_from = {"invalid"} WHERE rule_set_id = {id} AND cycle_code = {Cycle}");
            }
        }

        var store = new EfStageRuleSetStore(fixture.Factory);
        Assert.Null(await store.GetForCalculationAsync(Year, Cycle, new DateOnly(2026, 11, 4)));
        Assert.Equal(id, (await store.GetActiveAsync(Year, Cycle))!.RuleSet!.Id);
    }

    [Fact]
    public async Task MigrationPreservesExistingRulesAndDoesNotInventPolicy()
    {
        await using Database fixture = await Database.CreateAsync(captureMigrationSnapshot: true);
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.True(await db.CoefficientRules.AnyAsync());
        Assert.Equal(fixture.BeforeMigration, await RuleSnapshotAsync(db));
        Assert.All(await db.SubjectWeightRules.AsNoTracking().ToListAsync(), row => Assert.Equal("*", row.LevelCode));
        Assert.Contains("20261105101510_0022_RuleCyclePolicies", await db.Database.GetAppliedMigrationsAsync());
        Assert.Contains("20261207230130_0035_SubjectWeightLevelScope", await db.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await db.Set<RuleCyclePolicy>().ToListAsync());
        RulePackageExport legacy = await fixture.Service.ExportAsync(Year, Cycle, null);
        Assert.True(legacy.LegacyPolicyUnavailable);
        Assert.Null(legacy.CanonicalJson);
    }

    [Fact]
    public async Task PublishedPackagePreservesOtherCyclesAndCanRestoreAsNewRevision()
    {
        await using Database fixture = await Database.CreateAsync();
        int originalId = await fixture.SeedOtherCyclePolicyAsync();
        RulePackageReview first = await fixture.Service.PreviewAsync(Year, Cycle, Package(7));
        Assert.True(first.LegacyPolicyUnavailable);
        Assert.NotEmpty(first.Preview!.Changes);
        int firstId = await fixture.Service.PublishAsync(first.Token!.Value, "Initial import");
        RulePackageExport exported = await fixture.Service.ExportAsync(Year, Cycle, firstId);
        Assert.False(exported.LegacyPolicyUnavailable);
        RulePackageReview second = await fixture.Service.PreviewAsync(Year, Cycle, Package(9));
        int secondId = await fixture.Service.PublishAsync(second.Token!.Value, "Updated import");
        RulePackageReview restore = await fixture.Service.PreviewAsync(Year, Cycle, exported.CanonicalJson!);
        Assert.NotEmpty(restore.Preview!.Changes);
        int restoredId = await fixture.Service.PublishAsync(restore.Token!.Value, "Restore earlier values");
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.NotEqual(firstId, restoredId);
        Assert.NotEqual(secondId, restoredId);
        Assert.Equal(RuleSetStatuses.Closed, (await db.RuleSets.SingleAsync(row => row.Id == firstId)).Status);
        Assert.Equal(7, await CoefficientAsync(db, firstId));
        Assert.Equal(9, await CoefficientAsync(db, secondId));
        Assert.Equal(7, await CoefficientAsync(db, restoredId));
        Assert.Equal(await OtherRowsAsync(db, originalId), await OtherRowsAsync(db, firstId));
        Assert.Equal(await OtherRowsAsync(db, firstId), await OtherRowsAsync(db, restoredId));
        Assert.Equal("other-cycle-memo", (await db.Set<RuleCyclePolicy>()
            .SingleAsync(row => row.RuleSetId == restoredId && row.CycleCode == CycleCodes.Collegial)).MemoRef);
        Assert.All(await db.CycleProfileAssignments.ToListAsync(), row => Assert.Equal(restoredId, row.RuleSetId));
        Assert.Equal(3, await db.AuditLog.CountAsync(row => row.EntityType == "RulePackage"));
        AuditLogEntry audit = await db.AuditLog.SingleAsync(row =>
            row.EntityType == "RulePackage"
                && row.EntityId == firstId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal("Initial import", audit.Reason);
        using JsonDocument after = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal(first.Preview!.ContentHash, after.RootElement.GetProperty("ContentHash").GetString());
        Assert.Equal("local-memo", after.RootElement.GetProperty("MemoRef").GetString());
        Assert.Equal(7, await db.Set<RuleCyclePolicy>().CountAsync());
    }

    [Fact]
    public async Task ReviewsAreSingleUseAndCanBeCancelled()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview cancelled = await fixture.Service.PreviewAsync(Year, Cycle, Package(7));
        fixture.Service.Cancel(cancelled.Token!.Value);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.PublishAsync(cancelled.Token.Value, "Cancelled"));
        RulePackageReview review = await fixture.Service.PreviewAsync(Year, Cycle, Package(7));
        await fixture.Service.PublishAsync(review.Token!.Value, "Publish");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.PublishAsync(review.Token.Value, "Replay"));
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(2, await db.RuleSets.CountAsync());
    }

    [Fact]
    public async Task EmptyPackageReplacesEveryActiveRuleInItsCycle()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(Year, Cycle, Package(7, empty: true));
        int id = await fixture.Service.PublishAsync(review.Token!.Value, "Empty replacement");
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Empty(await db.CoefficientRules.Where(row => row.RuleSetId == id && row.CycleCode == Cycle).ToListAsync());
        Assert.Empty(await db.ExamCountRules.Where(row => row.RuleSetId == id && row.CycleCode == Cycle).ToListAsync());
        Assert.Empty(await db.SubjectWeightRules.Where(row => row.RuleSetId == id && row.CycleCode == Cycle).ToListAsync());
        Assert.True(await db.CoefficientRules.IgnoreQueryFilters()
            .AnyAsync(row => row.RuleSetId == id && row.CycleCode == Cycle && row.DeletedAt != null));
    }

    [Fact]
    public async Task AuditFailureRollsBackWholePublicationAndNewReviewCanRetry()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(Year, Cycle, Package(7));
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER reject_package_audit BEFORE INSERT ON audit_log WHEN NEW.entity_type = 'RulePackage' BEGIN SELECT RAISE(ABORT, 'reject package audit'); END");
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.Service.PublishAsync(review.Token!.Value, "Failure test"));
        await using (Pencil2DbContext check = fixture.Factory.CreateDbContext())
        {
            Assert.Single(await check.RuleSets.ToListAsync());
            Assert.Empty(await check.Set<RuleCyclePolicy>().ToListAsync());
            Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
            await check.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_package_audit");
        }

        RulePackageReview retry = await fixture.Service.PreviewAsync(Year, Cycle, Package(7));
        Assert.True(await fixture.Service.PublishAsync(retry.Token!.Value, "Retry") > 0);
    }

    [Fact]
    public async Task SessionChangeDuringPublicationRollsBackAllEffects()
    {
        await using Database fixture = await Database.CreateAsync();
        var clock = new FixedClock();
        var factory = new SwitchingFactory(fixture.DatabasePath, fixture.Actor);
        var service = new EfRulePackageService(factory, fixture.Actor,
            new AcademicWriteGuard(fixture.Actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock), clock);
        RulePackageReview review = await service.PreviewAsync(Year, Cycle, Package(7));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PublishAsync(review.Token!.Value, "Session changed"));
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Single(await db.RuleSets.ToListAsync());
        Assert.Empty(await db.Set<RuleCyclePolicy>().ToListAsync());
        Assert.Empty(await db.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("session")]
    [InlineData("catalog")]
    [InlineData("role")]
    public async Task ChangedReviewContextRefusesPublication(string changed)
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(Year, Cycle, Package(7));
        if (changed == "revision")
        {
            RulePackageReview other = await fixture.Service.PreviewAsync(Year, Cycle, Package(9));
            await fixture.Service.PublishAsync(other.Token!.Value, "Other review");
        }
        else if (changed == "session")
        {
            fixture.Actor.CorrectionStamp = fixture.Actor.CorrectionStamp with { ContextGeneration = 2 };
        }
        else if (changed == "role")
        {
            fixture.Actor.Current = fixture.Actor.Current with { Roles = new HashSet<string>() };
        }
        else
        {
            await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
            EducationSubject subject = await db.EducationSubjects.SingleAsync(row => row.SubjectCode == "MATH");
            subject.IsActive = false;
            await db.SaveChangesAsync();
        }

        if (changed == "role")
        {
            await Assert.ThrowsAsync<AuthorizationException>(() => fixture.Service.PublishAsync(review.Token!.Value, "Stale"));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.PublishAsync(review.Token!.Value, "Stale"));
        }
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Equal(changed == "revision" ? 2 : 1, await check.RuleSets.CountAsync());
    }

    [Theory]
    [InlineData("malformed")]
    [InlineData("algorithm")]
    [InlineData("wrong-year")]
    [InlineData("wrong-cycle")]
    [InlineData("risk")]
    [InlineData("unknown-pair")]
    public async Task InvalidPackagesHaveNoPublicationTokenOrWrites(string invalid)
    {
        await using Database fixture = await Database.CreateAsync();
        string json = invalid switch
        {
            "malformed" => "{",
            "algorithm" => Package(7).Replace("current-v1", "unknown", StringComparison.Ordinal),
            "wrong-year" => Package(7).Replace(Year, "2025/2026", StringComparison.Ordinal),
            "wrong-cycle" => Package(7).Replace(Cycle, CycleCodes.Collegial, StringComparison.Ordinal),
            "risk" => Package(7).Replace("\"weights\":", "\"absenceRisk\":{\"riskHours\":8,\"criticalHours\":24,\"saturationHours\":24,\"rateGain\":5,\"absenceWeight\":0.6,\"disciplineWeight\":0.4,\"disciplineGain\":20},\"weights\":", StringComparison.Ordinal),
            _ => Package(7).Replace("\"levelCode\":\"TC\"", "\"levelCode\":\"1BAC\"", StringComparison.Ordinal),
        };
        RulePackageReview review = await fixture.Service.PreviewAsync(Year, Cycle, json);
        Assert.Null(review.Token);
        Assert.NotEmpty(review.Diagnostics);
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Single(await db.RuleSets.ToListAsync());
        Assert.Empty(await db.Set<RuleCyclePolicy>().ToListAsync());
    }

    [Theory]
    [InlineData("2027/2028")]
    public async Task FuturePackageWriteIsRefusedEvenWhenSessionSelectsIt(string year)
    {
        await using Database fixture = await Database.CreateAsync();
        fixture.Actor.CorrectionStamp = fixture.Actor.CorrectionStamp with { SelectedYear = year };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.PreviewAsync(year, Cycle, Package(7)));
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Single(await db.RuleSets.ToListAsync());
    }

    [Theory]
    [InlineData("2025/2026", false)]
    [InlineData("2027/2028", false)]
    [InlineData("2025/2026", true)]
    public async Task DirectPolicyWriteToNonCurrentDraftIsRefused(string year, bool changeHeaderYear)
    {
        await using Database fixture = await Database.CreateAsync();
        var factory = new Pencil2DbContextFactory(fixture.DatabasePath, () => null, false, new FixedClock());
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stage_rule_sets (school_year, revision, status, reason, created_at, updated_at)
            VALUES ({year}, {1}, {"draft"}, {"Fixture"}, {"2026-01-01T00:00:00.000Z"}, {"2026-01-01T00:00:00.000Z"})
            """);
        RuleSet draft = await db.RuleSets.SingleAsync(row => row.SchoolYear == year);
        if (changeHeaderYear)
        {
            draft.SchoolYear = Year;
        }
        db.Set<RuleCyclePolicy>().Add(new RuleCyclePolicy
        {
            RuleSetId = draft.Id, CycleCode = Cycle, Algorithm = "pencil2.stage-rules/current-v1",
            EffectiveFrom = "2026-08-01", EffectiveTo = "2027-07-31",
            SourceKind = "custom", MemoRef = "test", GradingJson = "{}",
        });
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Empty(await db.Set<RuleCyclePolicy>().ToListAsync());
    }

    [Fact]
    public async Task PublishedPolicyIsImmutableAndEditorClonesItUnchanged()
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(Year, Cycle, Package(7));
        int sourceId = await fixture.Service.PublishAsync(review.Token!.Value, "Import");
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            RuleCyclePolicy policy = await db.Set<RuleCyclePolicy>().SingleAsync(row => row.RuleSetId == sourceId);
            policy.MemoRef = "tampered";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        RuleEditResult edit = await fixture.Editor.UpsertCustomCoefficientAsync(Year,
            new CoefficientEdit { CycleCode = Cycle, LevelCode = "TC", StreamCode = "TCS",
                SubjectCode = "MATH", Coefficient = 8 }, "Edit", "memo");
        Assert.True(edit.Ok);
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        RuleSet active = await check.RuleSets.SingleAsync(row => row.Status == RuleSetStatuses.Active);
        RuleCyclePolicy old = await check.Set<RuleCyclePolicy>().SingleAsync(row => row.RuleSetId == sourceId);
        RuleCyclePolicy clone = await check.Set<RuleCyclePolicy>().SingleAsync(row => row.RuleSetId == active.Id);
        Assert.Equal(old.GradingJson, clone.GradingJson);
        Assert.Equal(old.MemoRef, clone.MemoRef);
        Assert.Equal(old.EffectiveFrom, clone.EffectiveFrom);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublishedPolicyRejectsAppendingOrDeleting(bool append)
    {
        await using Database fixture = await Database.CreateAsync();
        RulePackageReview review = await fixture.Service.PreviewAsync(Year, Cycle, Package(7));
        int id = await fixture.Service.PublishAsync(review.Token!.Value, "Import");
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        RuleCyclePolicy policy = await db.Set<RuleCyclePolicy>().AsNoTracking()
            .SingleAsync(row => row.RuleSetId == id);
        if (append)
        {
            policy.Id = 0;
            policy.CycleCode = CycleCodes.Collegial;
            db.Set<RuleCyclePolicy>().Add(policy);
        }
        else
        {
            db.Set<RuleCyclePolicy>().Remove(policy);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task HistoricalCorrectionClonesPolicyAndHistoricalExportDoesNotWrite()
    {
        await using Database fixture = await Database.CreateAsync();
        int sourceId = await fixture.SeedHistoricalPolicyAsync();
        fixture.Actor.CorrectionStamp = fixture.Actor.CorrectionStamp with { SelectedYear = "2025/2026" };
        RulePackageExport before = await fixture.Service.ExportAsync("2025/2026", Cycle, sourceId);
        Assert.NotNull(before.CanonicalJson);
        Assert.False(before.LegacyPolicyUnavailable);
        await using (Pencil2DbContext check = fixture.Factory.CreateDbContext())
        {
            Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == "2025/2026").ToListAsync());
        }

        var change = new RuleCorrectionChange(RuleCorrectionKind.Coefficient, false, "2025/2026", Cycle,
            "TC", "TCS", "MATH", 8, 0, "Historical correction", "memo");
        var request = new RuleCorrectionRequest(change, sourceId, 1);
        var execution = new CorrectionExecution(fixture.Actor, new FixedClock());
        using PendingCorrection pending = execution.Prepare(RuleCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm(change.Reason);
        Assert.True((await confirmed.ExecuteAsync(token => fixture.Editor.CorrectAsync(request, token))).Ok);
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        RuleSet active = await db.RuleSets.SingleAsync(row => row.SchoolYear == "2025/2026"
            && row.Status == RuleSetStatuses.Active);
        RuleCyclePolicy old = await db.Set<RuleCyclePolicy>().SingleAsync(row => row.RuleSetId == sourceId);
        RuleCyclePolicy clone = await db.Set<RuleCyclePolicy>().SingleAsync(row => row.RuleSetId == active.Id);
        Assert.Equal(old.GradingJson, clone.GradingJson);
        Assert.Equal(old.MemoRef, clone.MemoRef);
        Assert.Equal(old.CreatedAt, clone.CreatedAt);
    }

    [Fact]
    public async Task HistoricalCorrectionRejectsAlteredPolicyClone()
    {
        await using Database fixture = await Database.CreateAsync();
        int sourceId = await fixture.SeedHistoricalPolicyAsync();
        fixture.Actor.CorrectionStamp = fixture.Actor.CorrectionStamp with { SelectedYear = "2025/2026" };
        var change = new RuleCorrectionChange(RuleCorrectionKind.Coefficient, false, "2025/2026", Cycle,
            "TC", "TCS", "MATH", 8, 0, "Historical correction", "memo");
        var request = new RuleCorrectionRequest(change, sourceId, 1);
        var execution = new CorrectionExecution(fixture.Actor, new FixedClock());
        using PendingCorrection pending = execution.Prepare(RuleCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm(change.Reason);
        var scope = new AmbientDbScope(fixture.Factory);
        var unit = new EfUnitOfWork(scope);
        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(token =>
            unit.ExecuteAsync(async inner =>
            {
                await using DbContextLease lease = scope.Lease();
                Pencil2DbContext db = lease.Context;
                RuleSet source = await db.RuleSets.AsNoTracking().SingleAsync(row => row.Id == sourceId, inner);
                RuleCorrectionPlan plan = await RuleCorrectionPlan.CreateAsync(db, request, source, "principal", inner);
                using (plan.Enter())
                {
                    RuleSet draft = await RuleRevisionPublisher.CreateDraftAsync(db, new RuleSet
                    {
                        SchoolYear = source.SchoolYear, CreatedBy = "principal", Reason = change.Reason,
                        SeedVersion = source.SeedVersion,
                    }, inner);
                    RuleCyclePolicy policy = await db.Set<RuleCyclePolicy>().AsNoTracking()
                        .SingleAsync(row => row.RuleSetId == sourceId, inner);
                    policy.Id = 0;
                    policy.RuleSetId = draft.Id;
                    policy.MemoRef = "unreviewed";
                    db.RuleCloneRows.Add(policy);
                    db.Set<RuleCyclePolicy>().Add(policy);
                    await db.SaveChangesAsync(inner);
                }
                return true;
            }, token)));
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.Where(row => row.SchoolYear == "2025/2026").ToListAsync());
    }

    [Fact]
    public async Task SectionTrackEducationLevelRowsDoNotBreakQualifiantPackageValidation()
    {
        await using Database fixture = await Database.CreateAsync();
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            db.EducationLevels.AddRange(
                new Pencil2.Domain.Lookups.EducationLevel
                {
                    LevelCode = "1BACSH", CycleCode = Cycle, LabelAr = "الأولى باك آداب وعلوم إنسانية",
                    SortOrder = 99, IsActive = true, Source = RuleSource.Custom,
                },
                new Pencil2.Domain.Lookups.EducationLevel
                {
                    LevelCode = "TCSF", CycleCode = Cycle, LabelAr = "جذع مشترك علمي فرنسية",
                    SortOrder = 99, IsActive = true, Source = RuleSource.Custom,
                });
            await db.SaveChangesAsync();
        }

        string valid1BacSh = Package(4)
            .Replace("\"levelCode\":\"TC\",\"streamCode\":\"TCS\"", "\"levelCode\":\"1BAC\",\"streamCode\":\"1BACSH\"", StringComparison.Ordinal);
        RulePackageReview accepted = await fixture.Service.PreviewAsync(Year, Cycle, valid1BacSh);
        Assert.NotNull(accepted.Token);
        Assert.Empty(accepted.Diagnostics);
        fixture.Service.Cancel(accepted.Token.Value);

        string invalidTrackLevel = Package(4)
            .Replace("\"levelCode\":\"TC\",\"streamCode\":\"TCS\"", "\"levelCode\":\"TCSF\",\"streamCode\":\"*\"", StringComparison.Ordinal);
        RulePackageReview rejected = await fixture.Service.PreviewAsync(Year, Cycle, invalidTrackLevel);
        Assert.Null(rejected.Token);
        Assert.NotEmpty(rejected.Diagnostics);
    }

    private static async Task<int> CoefficientAsync(Pencil2DbContext db, int id) =>
        await db.CoefficientRules.Where(row => row.RuleSetId == id && row.CycleCode == Cycle
            && row.SubjectCode == "MATH" && row.Source == RuleSource.Official)
            .Select(row => row.Coefficient).SingleAsync();

    private static async Task<string> OtherRowsAsync(Pencil2DbContext db, int id) =>
        JsonSerializer.Serialize(await db.CoefficientRules.IgnoreQueryFilters()
            .Where(row => row.RuleSetId == id && row.CycleCode != Cycle)
            .OrderBy(row => row.Id)
            .Select(row => new { row.CycleCode, row.LevelCode, row.StreamCode, row.SubjectCode,
                row.Source, row.Coefficient, row.DeletedAt, row.CreatedAt, row.UpdatedAt }).ToListAsync());

    private static async Task<string> RuleSnapshotAsync(Pencil2DbContext db) =>
        JsonSerializer.Serialize(new
        {
            Sets = await db.RuleSets.IgnoreQueryFilters().AsNoTracking().OrderBy(row => row.Id)
                .Select(row => new { row.Id, row.SchoolYear, row.Revision, row.Status, row.SeedVersion })
                .ToListAsync(),
            Coefficients = await db.CoefficientRules.IgnoreQueryFilters().AsNoTracking().OrderBy(row => row.Id)
                .Select(row => new { row.Id, row.RuleSetId, row.CycleCode, row.LevelCode, row.StreamCode, row.SubjectCode, row.Coefficient, row.Source })
                .ToListAsync(),
            Counts = await db.ExamCountRules.IgnoreQueryFilters().AsNoTracking().OrderBy(row => row.Id)
                .Select(row => new { row.Id, row.RuleSetId, row.CycleCode, row.LevelCode, row.SubjectCode, row.ExamCount, row.Source })
                .ToListAsync(),
            Weights = await db.SubjectWeightRules.IgnoreQueryFilters().AsNoTracking().OrderBy(row => row.Id)
                .Select(row => new { row.Id, row.RuleSetId, row.CycleCode, row.SubjectCode, row.ExamWeightBps, row.ActivityWeightBps, row.Source })
                .ToListAsync(),
            Assignments = await db.CycleProfileAssignments.IgnoreQueryFilters().AsNoTracking().OrderBy(row => row.Id)
                .Select(row => new { row.Id, row.SchoolYear, row.CycleCode, row.ProfileVersion, row.RuleSetId })
                .ToListAsync(),
        });

    private static string Package(int coefficient, bool empty = false)
    {
        string coefficients = empty ? "[]" : $$"""[{"levelCode":"TC","streamCode":"TCS","subjectCode":"MATH","coefficient":{{coefficient}},"source":"official"},{"levelCode":"TC","streamCode":"TCS","subjectCode":"MATH","coefficient":6,"source":"custom"}]""";
        string counts = empty ? "[]" : """[{"levelCode":"*","subjectCode":"MATH","examCount":4,"source":"official"}]""";
        string weights = empty ? "[]" : """[{"levelCode":"*","subjectCode":"MATH","examWeightBps":7500,"activityWeightBps":2500,"source":"official"}]""";
        return $$"""
        {"schemaVersion":1,"algorithm":"pencil2.stage-rules/current-v1","schoolYear":"{{Year}}","cycleCode":"{{Cycle}}",
        "applicability":{"effectiveFrom":"2026-08-01","effectiveTo":"2027-07-31"},
        "source":{"kind":"custom","memoRef":"local-memo"},"grading":{"passMark":10,"scaleMax":20,
        "mentionBands":[{"key":"all","label":"All","min":0,"max":20}],
        "commentBands":[{"key":"all","label":"All","min":0,"max":20}]},
        "coefficients":{{coefficients}},"examCounts":{{counts}},"weights":{{weights}}}
        """;
    }

    private sealed class Database : IAsyncDisposable
    {
        private readonly string _path;
        public string DatabasePath => _path;
        public string? BeforeMigration { get; }
        public Pencil2DbContextFactory Factory { get; }
        public Actor Actor { get; } = new();
        public EfRulePackageService Service { get; }
        public EfReferenceDataService Editor { get; }

        private Database(string path, string? beforeMigration)
        {
            _path = path;
            BeforeMigration = beforeMigration;
            var clock = new FixedClock();
            Factory = new Pencil2DbContextFactory(path, () => null, false, clock, new User(),
                snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);
            var guard = new AcademicWriteGuard(Actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
            Service = new EfRulePackageService(Factory, Actor, guard, clock);
            Editor = new EfReferenceDataService(Factory, Actor, new User(), guard: guard);
        }

        public static async Task<Database> CreateAsync(bool captureMigrationSnapshot = false)
        {
            string path = Path.Combine(Path.GetTempPath(), $"pencil2-package-{Guid.NewGuid():N}.db");
            var factory = new Pencil2DbContextFactory(path, () => null, false, new FixedClock());
            string? beforeMigration = null;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                if (captureMigrationSnapshot)
                {
                    await db.Database.GetService<IMigrator>().MigrateAsync("20261104120000_0021_FetSectionMappings");
                    await LookupSeeder.SeedAsync(db);
                    string now = "2026-11-04T12:00:00.000Z";
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO stage_rule_sets (school_year, revision, status, seed_version, reason, created_at, updated_at)
                        VALUES ({Year}, {1}, {"active"}, {LookupSeedData.SeedVersion}, {"legacy"}, {now}, {now})
                        """);
                    int ruleSetId = await db.RuleSets.Select(row => row.Id).SingleAsync();
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO subject_coefficients (rule_set_id, cycle_code, level_code, stream_code, subject_code, coefficient, source, created_at, updated_at)
                        VALUES ({ruleSetId}, {Cycle}, {"TC"}, {"TCS"}, {"MATH"}, {5}, {"official"}, {now}, {now})
                        """);
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO exam_count_rules (rule_set_id, cycle_code, level_code, subject_code, exam_count, source, created_at, updated_at)
                        VALUES ({ruleSetId}, {Cycle}, {"*"}, {"MATH"}, {4}, {"official"}, {now}, {now})
                        """);
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO subject_weight_rules (rule_set_id, cycle_code, subject_code, exam_weight_bps, activity_weight_bps, source, created_at, updated_at)
                        VALUES ({ruleSetId}, {Cycle}, {"MATH"}, {7500}, {2500}, {"official"}, {now}, {now})
                        """);
                    db.CycleProfiles.AddRange(
                        new Pencil2.Domain.Lookups.CycleProfile { CycleCode = Cycle, ProfileVersion = "v1" },
                        new Pencil2.Domain.Lookups.CycleProfile { CycleCode = CycleCodes.Collegial, ProfileVersion = "v1" });
                    db.CycleProfileAssignments.AddRange(
                        new Pencil2.Domain.Lookups.CycleProfileAssignment { SchoolYear = Year, CycleCode = Cycle, ProfileVersion = "v1", RuleSetId = ruleSetId },
                        new Pencil2.Domain.Lookups.CycleProfileAssignment { SchoolYear = Year, CycleCode = CycleCodes.Collegial, ProfileVersion = "v1", RuleSetId = ruleSetId });
                    await db.SaveChangesAsync();
                    beforeMigration = await RuleSnapshotAsync(db);
                    await db.Database.MigrateAsync();
                }
                else
                {
                    await db.Database.MigrateAsync();
                    await LookupSeeder.SeedAsync(db);
                    await RuleProvisioner.EnsureYearAsync(db, Year);
                    RuleSet source = await db.RuleSets.SingleAsync();
                    db.CycleProfiles.AddRange(
                        new Pencil2.Domain.Lookups.CycleProfile { CycleCode = Cycle, ProfileVersion = "v1" },
                        new Pencil2.Domain.Lookups.CycleProfile { CycleCode = CycleCodes.Collegial, ProfileVersion = "v1" });
                    db.CycleProfileAssignments.AddRange(
                        new Pencil2.Domain.Lookups.CycleProfileAssignment { SchoolYear = Year, CycleCode = Cycle, ProfileVersion = "v1", RuleSetId = source.Id },
                        new Pencil2.Domain.Lookups.CycleProfileAssignment { SchoolYear = Year, CycleCode = CycleCodes.Collegial, ProfileVersion = "v1", RuleSetId = source.Id });
                    await db.SaveChangesAsync();
                }
            }

            return new Database(path, beforeMigration);
        }

        public async Task<int> SeedHistoricalPolicyAsync()
        {
            var seedFactory = new Pencil2DbContextFactory(_path, () => null, false, new FixedClock());
            await using Pencil2DbContext db = seedFactory.CreateDbContext();
            RuleProvisionResult provision = await RuleProvisioner.EnsureYearAsync(db, "2025/2026");
            string grading = JsonSerializer.Serialize(new RulePackageGrading(10, 20,
                [new RulePackageBand("all", "All", 0, 20)], [new RulePackageBand("all", "All", 0, 20)]));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO rule_cycle_policies
                (rule_set_id, cycle_code, algorithm, effective_from, effective_to, source_kind, memo_ref, grading_json, created_at, updated_at)
                VALUES ({provision.RuleSetId}, {Cycle}, {"pencil2.stage-rules/current-v1"}, {"2025-08-01"},
                    {"2026-07-31"}, {"custom"}, {"historical-memo"}, {grading}, {"2026-01-01T00:00:00.000Z"}, {"2026-01-01T00:00:00.000Z"})
                """);
            return provision.RuleSetId;
        }

        public async Task<int> SeedOtherCyclePolicyAsync()
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            int id = await db.RuleSets.Select(row => row.Id).SingleAsync();
            string grading = JsonSerializer.Serialize(new RulePackageGrading(10, 20,
                [new RulePackageBand("all", "All", 0, 20)], [new RulePackageBand("all", "All", 0, 20)]));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO rule_cycle_policies
                (rule_set_id, cycle_code, algorithm, effective_from, effective_to, source_kind, memo_ref, grading_json, created_at, updated_at)
                VALUES ({id}, {CycleCodes.Collegial}, {"pencil2.stage-rules/current-v1"}, {"2026-08-01"},
                    {"2027-07-31"}, {"custom"}, {"other-cycle-memo"}, {grading}, {"2026-01-01T00:00:00.000Z"}, {"2026-01-01T00:00:00.000Z"})
                """);
            return id;
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(_path);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = _path + suffix;
                if (File.Exists(path)) { File.Delete(path); }
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Actor : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Directeur }, "principal");
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, Year);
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
