using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Xunit;

namespace Pencil2.Infrastructure.Tests.StageRules;

public sealed class HistoricalRuleCorrectionTests
{
    private const string Year = "2025/2026";
    private const string Cycle = CycleCodes.Qualifiant;

    [Theory]
    [InlineData(RuleCorrectionKind.Coefficient, false)]
    [InlineData(RuleCorrectionKind.ExamCount, false)]
    [InlineData(RuleCorrectionKind.Weight, false)]
    [InlineData(RuleCorrectionKind.Coefficient, true)]
    [InlineData(RuleCorrectionKind.ExamCount, true)]
    [InlineData(RuleCorrectionKind.Weight, true)]
    public async Task ConfirmedPublicationPreservesSourceAndRecordsChange(RuleCorrectionKind kind, bool reset)
    {
        await using Database db = await Database.CreateAsync();
        if (reset)
        {
            Assert.True((await db.CorrectAsync(await db.RequestAsync(kind, false))).Ok);
        }

        RuleCorrectionRequest request = await db.RequestAsync(kind, reset);
        string before = await db.RowsAsync(request.ExpectedRuleSetId);
        (int Value, int? Activity) oldValue = await db.EffectiveValueAsync(request.ExpectedRuleSetId, kind);
        Assert.True((await db.CorrectAsync(request)).Ok);
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        RuleSet source = await check.RuleSets.SingleAsync(row => row.Id == request.ExpectedRuleSetId);
        RuleSet active = await check.RuleSets.SingleAsync(row => row.Status == RuleSetStatuses.Active);
        Assert.Equal(RuleSetStatuses.Closed, source.Status);
        Assert.NotEqual(source.Id, active.Id);
        Assert.Equal(before, await db.RowsAsync(source.Id));
        Assert.Equal(await db.OtherCycleRowsAsync(source.Id), await db.OtherCycleRowsAsync(active.Id));
        Assert.All(await check.CycleProfileAssignments.ToListAsync(),
            assignment => Assert.Equal(active.Id, assignment.RuleSetId));
        RuleChangeLog log = await check.RuleChangeLogs.OrderByDescending(row => row.Id).FirstAsync();
        Assert.Equal(active.Id, log.RuleSetId);
        Assert.Equal(reset ? RuleChangeActions.ResetOfficial : RuleChangeActions.UpsertCustom, log.Action);
        Assert.Equal("Verified reason", log.Reason);
        Assert.Equal("memo-42", log.MemoRef);
        Pencil2.Infrastructure.Audit.AuditLogEntry audit = await check.AuditLog.SingleAsync(entry =>
            entry.EntityType == nameof(RuleChangeLog)
            && entry.EntityId == log.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(7, audit.ActorUserId);
        Assert.Contains("Verified reason", audit.Reason);
        Assert.Contains("memo-42", audit.AfterJson);
        (int Value, int? Activity) newValue = await db.EffectiveValueAsync(active.Id, kind);
        using JsonDocument oldJson = JsonDocument.Parse(Assert.IsType<string>(log.OldValue));
        using JsonDocument newJson = JsonDocument.Parse(Assert.IsType<string>(log.NewValue));
        string valueKey = kind switch
        {
            RuleCorrectionKind.Coefficient => "coefficient",
            RuleCorrectionKind.ExamCount => "exam_count",
            _ => "exam_weight_bps",
        };
        Assert.Equal(oldValue.Value, oldJson.RootElement.GetProperty(valueKey).GetInt32());
        Assert.Equal(newValue.Value, newJson.RootElement.GetProperty(valueKey).GetInt32());
        Assert.Equal(reset ? "custom" : "official", oldJson.RootElement.GetProperty("source").GetString());
        Assert.Equal(reset ? "official" : "custom", newJson.RootElement.GetProperty("source").GetString());
        if (kind == RuleCorrectionKind.Weight)
        {
            Assert.Equal(oldValue.Activity, oldJson.RootElement.GetProperty("activity_weight_bps").GetInt32());
            Assert.Equal(newValue.Activity, newJson.RootElement.GetProperty("activity_weight_bps").GetInt32());
        }
    }

    [Fact]
    public async Task OrdinaryHistoricalWriteAndChangedConfirmationAreRefused()
    {
        await using Database db = await Database.CreateAsync();
        RuleCorrectionRequest request = await db.RequestAsync(RuleCorrectionKind.Coefficient, false);
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.Service.UpsertCustomCoefficientAsync(Year,
            new CoefficientEdit { CycleCode = Cycle, LevelCode = "TC", StreamCode = "TCS",
                SubjectCode = "MATH", Coefficient = 8 }, "Reason", null));
        using PendingCorrection pending = db.Execution.Prepare(RuleCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        RuleCorrectionRequest changed = request with { Change = request.Change with { Value = 9 } };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectAsync(changed, token)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectAsync(request, token)));
        await db.AssertNoLogAsync();
    }

    [Theory]
    [InlineData("reason")]
    [InlineData("memo")]
    [InlineData("cycle")]
    [InlineData("year")]
    [InlineData("rule-set")]
    [InlineData("revision")]
    public async Task ConfirmedRequestRejectsEveryChangedContextField(string field)
    {
        await using Database db = await Database.CreateAsync();
        RuleCorrectionRequest request = await db.RequestAsync(RuleCorrectionKind.Coefficient, false);
        RuleCorrectionRequest changed = field switch
        {
            "reason" => request with { Change = request.Change with { Reason = "Different reason" } },
            "memo" => request with { Change = request.Change with { MemoRef = "Different memo" } },
            "cycle" => request with { Change = request.Change with { CycleCode = CycleCodes.Collegial } },
            "year" => request with { Change = request.Change with { SchoolYear = "2024/2025" } },
            "rule-set" => request with { ExpectedRuleSetId = request.ExpectedRuleSetId + 1 },
            "revision" => request with { ExpectedRevision = request.ExpectedRevision + 1 },
            _ => throw new InvalidOperationException("Unknown test field."),
        };
        using PendingCorrection pending = db.Execution.Prepare(RuleCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectAsync(changed, token)));
        await db.AssertNoLogAsync();
    }

    [Fact]
    public async Task CorrectionPlanScopeCannotBeReentered()
    {
        await using Database db = await Database.CreateAsync();
        RuleCorrectionRequest request = await db.RequestAsync(RuleCorrectionKind.Coefficient, false);
        await using Pencil2DbContext context = db.Factory.CreateDbContext();
        RuleSet source = await context.RuleSets.AsNoTracking().SingleAsync();
        RuleCorrectionPlan plan = await RuleCorrectionPlan.CreateAsync(context, request, source, "principal", CancellationToken.None);
        using (plan.Enter()) { }
        Assert.Throws<InvalidOperationException>(() => plan.Enter());
    }

    [Fact]
    public async Task StalePreDialogRevisionAndChangedSessionRejectPublication()
    {
        await using Database db = await Database.CreateAsync();
        RuleCorrectionRequest stale = await db.RequestAsync(RuleCorrectionKind.Coefficient, false);
        Assert.True((await db.CorrectAsync(await db.RequestAsync(RuleCorrectionKind.ExamCount, false))).Ok);
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(stale));
        RuleCorrectionRequest request = await db.RequestAsync(RuleCorrectionKind.Weight, false);
        using PendingCorrection pending = db.Execution.Prepare(RuleCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        db.Actor.CorrectionStamp = db.Actor.CorrectionStamp with { ContextGeneration = 2 };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectAsync(request, token)));
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal(1, await check.RuleChangeLogs.CountAsync(row => row.Action != RuleChangeActions.SeedUpdate));
    }

    [Fact]
    public async Task ExtraEffectRollsBackPublicationAndAudit()
    {
        await using Database db = await Database.CreateAsync();
        RuleCorrectionRequest request = await db.RequestAsync(RuleCorrectionKind.Coefficient, false);
        using PendingCorrection pending = db.Execution.Prepare(RuleCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(token =>
            db.Unit.ExecuteAsync(async inner =>
            {
                await db.Service.CorrectAsync(request, inner);
                await using DbContextLease lease = db.Scope.Lease();
                RuleSet source = await lease.Context.RuleSets.SingleAsync(row => row.Id == request.ExpectedRuleSetId, inner);
                source.Reason = "Unauthorized";
                await lease.Context.SaveChangesAsync(inner);
                return true;
            }, token)));
        await db.AssertNoLogAsync();
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal(1, await check.RuleSets.CountAsync());
        Assert.Equal(RuleSetStatuses.Active, (await check.RuleSets.SingleAsync()).Status);
        Assert.Empty(await check.AuditLog.Where(entry => entry.EntityType == nameof(RuleChangeLog)).ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedSessionOrCancellationDuringPublicationRollsBack(bool cancel)
    {
        await using Database db = await Database.CreateAsync();
        RuleCorrectionRequest request = await db.RequestAsync(RuleCorrectionKind.Coefficient, false);
        using PendingCorrection pending = db.Execution.Prepare(RuleCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        using var cancellation = new CancellationTokenSource();
        Task work = confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner =>
        {
            await using DbContextLease lease = db.Scope.Lease();
            Pencil2DbContext context = lease.Context;
            RuleSet source = await context.RuleSets.AsNoTracking().SingleAsync(row => row.Id == request.ExpectedRuleSetId, inner);
            RuleCorrectionPlan plan = await RuleCorrectionPlan.CreateAsync(context, request, source, "principal", inner);
            using (plan.Enter())
            {
                RuleSet draft = await RuleRevisionPublisher.CreateDraftAsync(context, new RuleSet
                {
                    SchoolYear = Year, CreatedBy = "principal", Reason = "Verified reason", SeedVersion = source.SeedVersion,
                }, inner);
                if (cancel)
                {
                    cancellation.Cancel();
                }
                else
                {
                    db.Actor.CorrectionStamp = db.Actor.CorrectionStamp with { ContextGeneration = 2 };
                }

                draft.Status = RuleSetStatuses.Active;
                await context.SaveChangesAsync(CancellationToken.None);
            }

            return true;
        }, token), cancellation.Token);
        if (cancel)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => work);
        }
        await db.AssertNoLogAsync();
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.ToListAsync());
    }

    [Fact]
    public async Task FailedNestedPublicationRestoresTrackerAndAllowsRetryWithinConfirmation()
    {
        await using Database db = await Database.CreateAsync();
        RuleCorrectionRequest request = await db.RequestAsync(RuleCorrectionKind.Coefficient, false);
        using PendingCorrection pending = db.Execution.Prepare(RuleCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Change.Reason);
        await confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner =>
        {
            await using DbContextLease lease = db.Scope.Lease();
            var unexpected = new Cycle { Code = "UNEXPECTED", LabelAr = "Unexpected" };
            lease.Context.Cycles.Add(unexpected);
            await Assert.ThrowsAsync<BusinessRuleException>(() => db.Service.CorrectAsync(request, inner));
            Assert.Equal(EntityState.Added, lease.Context.Entry(unexpected).State);
            Assert.DoesNotContain(lease.Context.ChangeTracker.Entries<RuleSet>(),
                entry => entry.Entity.Status == "draft");
            lease.Context.Entry(unexpected).State = EntityState.Detached;
            Assert.True((await db.Service.CorrectAsync(request, inner)).Ok);
            return true;
        }, token));
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal(2, await check.RuleSets.CountAsync());
        Assert.Single(await check.RuleChangeLogs.Where(log => log.Action == RuleChangeActions.UpsertCustom).ToListAsync());
        Assert.False(await check.Cycles.AnyAsync(cycle => cycle.Code == "UNEXPECTED"));
    }

    [Fact]
    public async Task OuterCommitRejectsCorrectionWhoseConfirmationAlreadyEnded()
    {
        await using Database db = await Database.CreateAsync();
        RuleCorrectionRequest request = await db.RequestAsync(RuleCorrectionKind.Coefficient, false);
        string before = await db.RowsAsync(request.ExpectedRuleSetId);

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Unit.ExecuteAsync(async token =>
        {
            Assert.True((await db.CorrectAsync(request)).Ok);
            Assert.Null(ConfirmedCorrection.Current);
            return true;
        }));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.ToListAsync());
        Assert.Equal(RuleSetStatuses.Active, (await check.RuleSets.SingleAsync()).Status);
        Assert.Equal(before, await db.RowsAsync(request.ExpectedRuleSetId));
        await db.AssertNoLogAsync();
        Assert.Empty(await check.AuditLog.Where(entry => entry.EntityType == nameof(RuleChangeLog)).ToListAsync());
    }

    [Theory]
    [InlineData("wrong-clone")]
    [InlineData("unrelated-entity")]
    [InlineData("source-row-move")]
    [InlineData("draft-status")]
    [InlineData("unrelated-audit")]
    public async Task PublicationScopeRejectsEffectsOutsideItsCapturedPlan(string effect)
    {
        await using Database db = await Database.CreateAsync();
        RuleCorrectionRequest request = await db.RequestAsync(RuleCorrectionKind.Coefficient, false);
        using PendingCorrection pending = db.Execution.Prepare(RuleCorrection.For(request));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(token =>
            db.Unit.ExecuteAsync(async inner =>
            {
                await using DbContextLease lease = db.Scope.Lease();
                Pencil2DbContext context = lease.Context;
                RuleSet source = await context.RuleSets.AsNoTracking().SingleAsync(row => row.Id == request.ExpectedRuleSetId, inner);
                RuleCorrectionPlan plan = await RuleCorrectionPlan.CreateAsync(context, request, source, "principal", inner);
                using (plan.Enter())
                {
                    if (effect == "draft-status")
                    {
                        var badDraft = new RuleSet
                        {
                            SchoolYear = Year, Revision = source.Revision + 1, Status = "draft",
                            CreatedBy = "principal", Reason = "Verified reason", SeedVersion = source.SeedVersion,
                        };
                        plan.BindDraft(context, badDraft);
                        badDraft.Status = RuleSetStatuses.Active;
                        context.RuleSets.Add(badDraft);
                        await context.SaveChangesAsync(inner);
                        return true;
                    }

                    RuleSet draft = await RuleRevisionPublisher.CreateDraftAsync(context, new RuleSet
                    {
                        SchoolYear = Year, CreatedBy = "principal", Reason = "Verified reason", SeedVersion = source.SeedVersion,
                    }, inner);
                    CoefficientRule row = await context.CoefficientRules.AsNoTracking()
                        .FirstAsync(rule => rule.RuleSetId == source.Id && rule.CycleCode != Cycle, inner);
                    if (effect == "unrelated-audit")
                    {
                        context.AuditLog.Add(new Pencil2.Infrastructure.Audit.AuditLogEntry
                        {
                            EntityType = "Unexpected", EntityId = "1",
                        });
                    }
                    else if (effect == "unrelated-entity")
                    {
                        context.Cycles.Add(new Cycle { Code = "UNEXPECTED", LabelAr = "Unexpected" });
                    }
                    else if (effect == "wrong-clone")
                    {
                        row.Id = 0;
                        row.RuleSetId = draft.Id;
                        row.Coefficient++;
                        context.RuleCloneRows.Add(row);
                        context.CoefficientRules.Add(row);
                    }
                    else
                    {
                        context.CoefficientRules.Attach(row);
                        row.RuleSetId = draft.Id;
                    }

                    await context.SaveChangesAsync(inner);
                }

                return true;
            }, token)));
        await db.AssertNoLogAsync();
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Single(await check.RuleSets.ToListAsync());
    }

    private sealed class Database : IAsyncDisposable
    {
        private readonly string _path;
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public Actor Actor { get; }
        public EfReferenceDataService Service { get; }
        public CorrectionExecution Execution { get; }

        private Database(string path)
        {
            _path = path;
            var clock = new FixedClock();
            Actor = new Actor();
            Factory = new Pencil2DbContextFactory(path, () => null, false, clock, new User(),
                snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);
            Scope = new AmbientDbScope(Factory);
            Unit = new EfUnitOfWork(Scope);
            Service = new EfReferenceDataService(Factory, Actor, new User(), Scope,
                new AcademicWriteGuard(Actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock));
            Execution = new CorrectionExecution(Actor, clock);
        }

        public static async Task<Database> CreateAsync()
        {
            string path = Path.Combine(Path.GetTempPath(), $"pencil2-rule-correction-{Guid.NewGuid():N}.db");
            var seedFactory = new Pencil2DbContextFactory(path, () => null, false, new FixedClock());
            await using (Pencil2DbContext seed = seedFactory.CreateDbContext())
            {
                await seed.Database.MigrateAsync();
                await LookupSeeder.SeedAsync(seed);
                await RuleProvisioner.EnsureYearAsync(seed, Year);
                RuleSet source = await seed.RuleSets.SingleAsync(row => row.SchoolYear == Year);
                seed.CycleProfiles.AddRange(
                    new Pencil2.Domain.Lookups.CycleProfile { CycleCode = Cycle, ProfileVersion = "v1" },
                    new Pencil2.Domain.Lookups.CycleProfile { CycleCode = CycleCodes.Collegial, ProfileVersion = "v1" });
                seed.CycleProfileAssignments.AddRange(
                    new Pencil2.Domain.Lookups.CycleProfileAssignment
                        { SchoolYear = Year, CycleCode = Cycle, ProfileVersion = "v1", RuleSetId = source.Id },
                    new Pencil2.Domain.Lookups.CycleProfileAssignment
                        { SchoolYear = Year, CycleCode = CycleCodes.Collegial, ProfileVersion = "v1", RuleSetId = source.Id });
                await seed.SaveChangesAsync();
            }

            return new Database(path);
        }

        public async Task<RuleCorrectionRequest> RequestAsync(RuleCorrectionKind kind, bool reset)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            RuleSet active = await db.RuleSets.SingleAsync(row => row.Status == RuleSetStatuses.Active);
            return new RuleCorrectionRequest(new RuleCorrectionChange(kind, reset, Year, Cycle,
                kind == RuleCorrectionKind.ExamCount ? "*" : "TC", "TCS", "MATH",
                kind == RuleCorrectionKind.Weight ? 7000 : kind == RuleCorrectionKind.ExamCount ? 7 : 8,
                kind == RuleCorrectionKind.Weight ? 3000 : 0, "Verified reason", "memo-42"), active.Id, active.Revision);
        }

        public async Task<RuleEditResult> CorrectAsync(RuleCorrectionRequest request)
        {
            using PendingCorrection pending = Execution.Prepare(RuleCorrection.For(request));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Change.Reason);
            return await confirmed.ExecuteAsync(token => Service.CorrectAsync(request, token));
        }

        public async Task<string> RowsAsync(int id)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            return JsonSerializer.Serialize(new
            {
                Coefficients = await db.CoefficientRules.IgnoreQueryFilters().AsNoTracking()
                    .Where(row => row.RuleSetId == id).OrderBy(row => row.Id).ToListAsync(),
                Counts = await db.ExamCountRules.IgnoreQueryFilters().AsNoTracking()
                    .Where(row => row.RuleSetId == id).OrderBy(row => row.Id).ToListAsync(),
                Weights = await db.SubjectWeightRules.IgnoreQueryFilters().AsNoTracking()
                    .Where(row => row.RuleSetId == id).OrderBy(row => row.Id).ToListAsync(),
            });
        }

        public async Task AssertNoLogAsync()
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            Assert.Empty(await db.RuleChangeLogs.Where(row => row.Action != RuleChangeActions.SeedUpdate).ToListAsync());
        }

        public async Task<(int Value, int? Activity)> EffectiveValueAsync(int id, RuleCorrectionKind kind)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            if (kind == RuleCorrectionKind.Coefficient)
            {
                CoefficientRule row = await db.CoefficientRules.Where(row => row.RuleSetId == id
                    && row.CycleCode == Cycle && row.LevelCode == "TC" && row.StreamCode == "TCS"
                    && row.SubjectCode == "MATH").OrderByDescending(row => row.Source == RuleSource.Custom).FirstAsync();
                return (row.Coefficient, null);
            }
            if (kind == RuleCorrectionKind.ExamCount)
            {
                ExamCountRule row = await db.ExamCountRules.Where(row => row.RuleSetId == id
                    && row.CycleCode == Cycle && row.LevelCode == "*" && row.SubjectCode == "MATH")
                    .OrderByDescending(row => row.Source == RuleSource.Custom).FirstAsync();
                return (row.ExamCount, null);
            }
            SubjectWeightRule weight = await db.SubjectWeightRules.Where(row => row.RuleSetId == id
                && row.CycleCode == Cycle && row.SubjectCode == "MATH")
                .OrderByDescending(row => row.Source == RuleSource.Custom).FirstAsync();
            return (weight.ExamWeightBps, weight.ActivityWeightBps);
        }

        public async Task<string> OtherCycleRowsAsync(int id)
        {
            await using Pencil2DbContext db = Factory.CreateDbContext();
            return JsonSerializer.Serialize(new
            {
                Coefficients = await db.CoefficientRules.IgnoreQueryFilters().AsNoTracking()
                    .Where(row => row.RuleSetId == id && row.CycleCode != Cycle).OrderBy(row => row.Id)
                    .Select(row => new { row.CycleCode, row.LevelCode, row.StreamCode, row.SubjectCode,
                        row.Coefficient, row.Source, row.Reason, row.UpdatedBy, row.DeletedAt, row.CreatedAt, row.UpdatedAt })
                    .ToListAsync(),
                Counts = await db.ExamCountRules.IgnoreQueryFilters().AsNoTracking()
                    .Where(row => row.RuleSetId == id && row.CycleCode != Cycle).OrderBy(row => row.Id)
                    .Select(row => new { row.CycleCode, row.LevelCode, row.SubjectCode, row.ExamCount,
                        row.Source, row.Reason, row.UpdatedBy, row.DeletedAt, row.CreatedAt, row.UpdatedAt }).ToListAsync(),
                Weights = await db.SubjectWeightRules.IgnoreQueryFilters().AsNoTracking()
                    .Where(row => row.RuleSetId == id && row.CycleCode != Cycle).OrderBy(row => row.Id)
                    .Select(row => new { row.CycleCode, row.SubjectCode, row.ExamWeightBps, row.ActivityWeightBps,
                        row.Source, row.Reason, row.UpdatedBy, row.DeletedAt, row.CreatedAt, row.UpdatedAt }).ToListAsync(),
            });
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
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Principal });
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
}
