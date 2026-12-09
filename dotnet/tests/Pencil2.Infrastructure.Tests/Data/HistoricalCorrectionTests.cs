using System.Globalization;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class HistoricalCorrectionTests
{
    private const string HistoricalYear = "2025/2026";
    private const string CurrentYear = "2026/2027";
    private const string Cycle = "C";
    private const string SeededAuditReason = "Seeded prior audit";
    private const string ForgedAuditReason = "Forged audit";
    private const string SeededAuditJson = "{\"seeded\":true}";
    private const string VerifiedReason = "Verified record";

    [Fact]
    public async Task ConfirmedStudentCorrectionChangesOnlyItsAnnualRowAndAuditsReason()
    {
        await using Database db = await Database.CreateAsync();
        var fields = new Dictionary<string, object?> { ["full_name"] = "Corrected" };
        StudentCorrectionRequest request = new(db.HistoricalId, HistoricalYear, fields, null, VerifiedReason);
        int priorAuditCount;
        await using (Pencil2DbContext before = db.Factory.CreateDbContext())
        {
            priorAuditCount = await before.AuditLog.CountAsync();
        }

        var outcome = await db.CorrectAsync(request);
        Assert.True(outcome.Success);
        Assert.Equal(1, outcome.Updated);

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        List<Student> students = await check.Students.AsNoTracking().OrderBy(row => row.SchoolYear).ToListAsync();
        Assert.Equal("Corrected", students[0].FullName);
        Assert.Equal("EXISTING-1", students[0].Section);
        Assert.Equal("Current", students[1].FullName);
        Assert.Equal(priorAuditCount + 1, await check.AuditLog.CountAsync());
        AuditLogEntry audit = await check.AuditLog.AsNoTracking()
            .Where(row => row.EntityType == nameof(Student) && row.Action == AuditAction.Updated)
            .SingleAsync();
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(db.HistoricalId.ToString(CultureInfo.InvariantCulture), audit.EntityId);
        Assert.Equal(HistoricalStudentReason(VerifiedReason), audit.Reason);
        Assert.DoesNotContain("Historical", audit.BeforeJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Corrected", audit.AfterJson, StringComparison.Ordinal);
        Assert.Contains("\"FullName\":\"***\"", audit.BeforeJson, StringComparison.Ordinal);
        Assert.Contains("\"FullName\":\"***\"", audit.AfterJson, StringComparison.Ordinal);

        BusinessRuleException refused = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            db.Service.UpdateAsync(db.HistoricalId, fields));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, refused.Code);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("change")]
    [InlineData("delete")]
    public async Task RogueAuditWriteInSameSaveDuringStudentCorrectionIsRejectedAndRollsBack(string auditWrite)
    {
        await using Database db = await Database.CreateAsync();
        AuditRollbackBaseline baseline = await SeedRollbackBaselineAsync(db);
        var request = new StudentCorrectionRequest(
            db.HistoricalId,
            HistoricalYear,
            new Dictionary<string, object?> { ["full_name"] = "Corrected" },
            null,
            VerifiedReason);
        var execution = new CorrectionExecution(db.Actor, new FixedClock());
        using PendingCorrection pending = execution.Prepare(StudentCommandService.CorrectionFor(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner =>
            {
                await using DbContextLease lease = db.Scope.Lease();
                await StageRogueAuditWriteAsync(
                    lease.Context, auditWrite, baseline.AuditId, db.HistoricalId, inner);
                await db.Service.CorrectHistoricalStudentAsync(request, inner);
            }, token)));

        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        await AssertRollbackPersistedAsync(db, baseline);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("change")]
    [InlineData("delete")]
    public async Task RogueAuditWriteInSecondSaveDuringStudentCorrectionRollsBackStudentAndValidAudit(string auditWrite)
    {
        await using Database db = await Database.CreateAsync();
        AuditRollbackBaseline baseline = await SeedRollbackBaselineAsync(db);
        var request = new StudentCorrectionRequest(
            db.HistoricalId,
            HistoricalYear,
            new Dictionary<string, object?> { ["full_name"] = "Corrected" },
            null,
            VerifiedReason);
        var execution = new CorrectionExecution(db.Actor, new FixedClock());
        using PendingCorrection pending = execution.Prepare(StudentCommandService.CorrectionFor(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner =>
            {
                var outcome = await db.Service.CorrectHistoricalStudentAsync(request, inner);
                Assert.True(outcome.Success);
                Assert.Equal(1, outcome.Updated);

                await using DbContextLease lease = db.Scope.Lease();
                await StageRogueAuditWriteAsync(
                    lease.Context, auditWrite, baseline.AuditId, db.HistoricalId, inner);
                await lease.Context.SaveChangesAsync(inner);
            }, token)));

        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        await AssertRollbackPersistedAsync(db, baseline);
    }

    [Fact]
    public async Task OrdinaryCurrentYearStudentWriteRemainsAvailable()
    {
        await using Database db = await Database.CreateAsync();
        int id;
        await using (Pencil2DbContext query = db.Factory.CreateDbContext())
        {
            id = (await query.Students.SingleAsync(row => row.SchoolYear == CurrentYear)).Id;
        }

        var outcome = await db.Service.UpdateAsync(id, new Dictionary<string, object?> { ["full_name"] = "Current edit" });
        Assert.True(outcome.Success);
        Assert.Equal(1, outcome.Updated);
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Current edit", (await check.Students.FindAsync(id))!.FullName);
        Assert.Equal("Historical", (await check.Students.FindAsync(db.HistoricalId))!.FullName);
    }

    [Fact]
    public async Task FailedAndCancelledCorrectionsLeaveStudentAndAuditUnchanged()
    {
        await using Database db = await Database.CreateAsync();
        var fields = new Dictionary<string, object?> { ["full_name"] = "Not saved" };
        StudentCorrectionRequest stale = new(db.HistoricalId, HistoricalYear, fields, DateTime.UnixEpoch, "Reason");
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(stale));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            db.CorrectAsync(stale with { ExpectedUpdatedAt = null }, cancellation.Token));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Historical", (await check.Students.FindAsync(db.HistoricalId))!.FullName);
        Assert.Empty(await check.AuditLog.Where(row =>
            row.EntityType == nameof(Student) && row.Action == AuditAction.Updated).ToListAsync());
    }

    [Fact]
    public async Task WrongActorCycleYearAndBlankReasonCannotCorrect()
    {
        await using Database db = await Database.CreateAsync();
        var fields = new Dictionary<string, object?> { ["full_name"] = "Not saved" };
        StudentCorrectionRequest request = new(db.HistoricalId, HistoricalYear, fields, null, "Reason");

        db.Actor.Current = new ActorContext(8, Cycle, new HashSet<string> { Roles.Supervisor });
        await Assert.ThrowsAsync<AuthorizationException>(() => db.CorrectAsync(request));
        db.Actor.Current = new ActorContext(7, "OTHER", new HashSet<string> { Roles.Principal });
        await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(request));
        db.Actor.Current = new ActorContext(7, Cycle, new HashSet<string> { Roles.Principal });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.CorrectAsync(request with { SchoolYear = "2024/2025" }));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            db.CorrectAsync(request with { Reason = " " }));

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Historical", (await check.Students.FindAsync(db.HistoricalId))!.FullName);
        Assert.Empty(await check.AuditLog.Where(row =>
            row.EntityType == nameof(Student) && row.Action == AuditAction.Updated).ToListAsync());
    }

    [Fact]
    public async Task ConfirmationIsOneShotAndCannotBeRetargetedOrReused()
    {
        await using Database db = await Database.CreateAsync();
        var fields = new Dictionary<string, object?> { ["full_name"] = "Confirmed" };
        StudentCorrectionRequest request = new(db.HistoricalId, HistoricalYear, fields, null, "Reason");
        var execution = new CorrectionExecution(db.Actor, new FixedClock());
        using PendingCorrection pending = execution.Prepare(StudentCommandService.CorrectionFor(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        Assert.Throws<InvalidOperationException>(() => pending.Confirm(request.Reason));

        fields["full_name"] = "Changed after confirmation";
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectHistoricalStudentAsync(request, token)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectHistoricalStudentAsync(request, token)));
        Assert.Null(ConfirmedCorrection.Current);

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Historical", (await check.Students.FindAsync(db.HistoricalId))!.FullName);
    }

    [Theory]
    [InlineData("operation")]
    [InlineData("capability")]
    [InlineData("target-id")]
    [InlineData("target-type")]
    public async Task WrongConfirmedOperationCannotRunStudentCorrection(string mismatch)
    {
        await using Database db = await Database.CreateAsync();
        var request = new StudentCorrectionRequest(db.HistoricalId, HistoricalYear,
            new Dictionary<string, object?> { ["full_name"] = "Not saved" }, null, "Reason");
        CorrectionOperation correct = StudentCommandService.CorrectionFor(request, Cycle);
        CorrectionOperation wrong = mismatch switch
        {
            "operation" => correct with { Name = "student.delete" },
            "capability" => correct with { Capability = Capability.GradesWrite },
            "target-id" => correct with { Target = correct.Target with { EntityId = "999" } },
            "target-type" => correct with { Target = correct.Target with { EntityType = "Other" } },
            _ => throw new ArgumentOutOfRangeException(nameof(mismatch)),
        };
        var execution = new CorrectionExecution(db.Actor, new FixedClock());
        using PendingCorrection pending = execution.Prepare(wrong);
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectHistoricalStudentAsync(request, token)));
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Historical", (await check.Students.FindAsync(db.HistoricalId))!.FullName);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == nameof(Student) && row.Action == AuditAction.Updated).ToListAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoginOrDestinationGenerationChangeInvalidatesConfirmation(bool loginChanged)
    {
        await using Database db = await Database.CreateAsync();
        var request = new StudentCorrectionRequest(db.HistoricalId, HistoricalYear,
            new Dictionary<string, object?> { ["full_name"] = "Not saved" }, null, "Reason");
        var execution = new CorrectionExecution(db.Actor, new FixedClock());
        using PendingCorrection pending = execution.Prepare(StudentCommandService.CorrectionFor(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        CorrectionSessionStamp stamp = db.Actor.CorrectionStamp;
        db.Actor.CorrectionStamp = loginChanged
            ? stamp with { LoginGeneration = stamp.LoginGeneration + 2 }
            : stamp with { ContextGeneration = stamp.ContextGeneration + 2 };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectHistoricalStudentAsync(request, token)));
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Historical", (await check.Students.FindAsync(db.HistoricalId))!.FullName);
    }

    [Fact]
    public async Task ContextChangeDuringExecutionPreventsPersistence()
    {
        await using Database db = await Database.CreateAsync();
        var request = new StudentCorrectionRequest(db.HistoricalId, HistoricalYear,
            new Dictionary<string, object?> { ["full_name"] = "Not saved" }, null, "Reason");
        var execution = new CorrectionExecution(db.Actor, new FixedClock());
        using PendingCorrection pending = execution.Prepare(StudentCommandService.CorrectionFor(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(token =>
        {
            db.Actor.CorrectionStamp = db.Actor.CorrectionStamp with { ContextGeneration = 2 };
            return db.Service.CorrectHistoricalStudentAsync(request, token);
        }));
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Historical", (await check.Students.FindAsync(db.HistoricalId))!.FullName);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == nameof(Student) && row.Action == AuditAction.Updated).ToListAsync());
    }

    [Fact]
    public async Task ContextChangeAfterSaveRollsBackOuterUnitOfWork()
    {
        await using Database db = await Database.CreateAsync();
        var request = new StudentCorrectionRequest(db.HistoricalId, HistoricalYear,
            new Dictionary<string, object?> { ["full_name"] = "Not saved" }, null, "Reason");
        var execution = new CorrectionExecution(db.Actor, new FixedClock());
        using PendingCorrection pending = execution.Prepare(StudentCommandService.CorrectionFor(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(token =>
            db.Unit.ExecuteAsync(async inner =>
            {
                Assert.True((await db.Service.CorrectHistoricalStudentAsync(request, inner)).Success);
                db.Actor.CorrectionStamp = db.Actor.CorrectionStamp with { ContextGeneration = 2 };
                return true;
            }, token)));
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Historical", (await check.Students.FindAsync(db.HistoricalId))!.FullName);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == nameof(Student) && row.Action == AuditAction.Updated).ToListAsync());
    }

    [Fact]
    public async Task DisposedPendingOrConfirmedOperationCannotExecute()
    {
        await using Database db = await Database.CreateAsync();
        var request = new StudentCorrectionRequest(db.HistoricalId, HistoricalYear,
            new Dictionary<string, object?> { ["full_name"] = "Not saved" }, null, "Reason");
        var execution = new CorrectionExecution(db.Actor, new FixedClock());
        PendingCorrection pending = execution.Prepare(StudentCommandService.CorrectionFor(request, Cycle));
        pending.Dispose();
        Assert.Throws<InvalidOperationException>(() => pending.Confirm(request.Reason));
        using PendingCorrection second = execution.Prepare(StudentCommandService.CorrectionFor(request, Cycle));
        ConfirmedCorrection confirmed = second.Confirm(request.Reason);
        confirmed.Dispose();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectHistoricalStudentAsync(request, token)));
    }

    [Fact]
    public async Task StudentCorrectionCreatesOnlyTheRelatedSectionAndAuditsItsChanges()
    {
        await using Database db = await Database.CreateAsync();
        var request = new StudentCorrectionRequest(db.HistoricalId, HistoricalYear,
            new Dictionary<string, object?> { ["full_name"] = "Corrected", ["section"] = "ABC-1" }, null, "Reason");
        Assert.True((await db.CorrectAsync(request)).Success);

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("ABC-1", (await check.Students.FindAsync(db.HistoricalId))!.Section);
        Assert.Single(await check.Sections.Where(row => row.SchoolYear == HistoricalYear && row.SectionCode == "ABC-1").ToListAsync());
        Assert.Single(await check.EducationLevels.Where(row => row.LevelCode == "ABC" && row.CycleCode == Cycle).ToListAsync());
        Assert.Contains(await check.AuditLog.ToListAsync(), row => row.EntityType == nameof(EducationLevel)
            && row.ActorUserId == 7 && row.CycleCode == Cycle && row.Reason!.Contains("Reason"));
    }

    [Fact]
    public async Task AuditFailureRollsBackHistoricalStudentMutation()
    {
        await using Database db = await Database.CreateAsync();
        await using (Pencil2DbContext setup = db.Factory.CreateDbContext())
        {
            await setup.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER reject_correction_audit BEFORE INSERT ON audit_log BEGIN SELECT RAISE(ABORT, 'audit failure'); END");
        }

        var request = new StudentCorrectionRequest(db.HistoricalId, HistoricalYear,
            new Dictionary<string, object?> { ["full_name"] = "Not saved" }, null, "Reason");
        await Assert.ThrowsAsync<DbUpdateException>(() => db.CorrectAsync(request));
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Historical", (await check.Students.FindAsync(db.HistoricalId))!.FullName);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == nameof(Student) && row.Action == AuditAction.Updated).ToListAsync());
    }

    [Fact]
    public async Task BackstopRejectsUnrelatedEntityWithinConfirmedOperation()
    {
        await using Database db = await Database.CreateAsync();
        var request = new StudentCorrectionRequest(db.HistoricalId, HistoricalYear,
            new Dictionary<string, object?> { ["full_name"] = "Confirmed" }, null, "Reason");
        var execution = new CorrectionExecution(db.Actor, new FixedClock());
        using PendingCorrection pending = execution.Prepare(StudentCommandService.CorrectionFor(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(async token =>
        {
            await using Pencil2DbContext context = db.Factory.CreateDbContext();
            Student student = (await context.Students.FindAsync([db.HistoricalId], token))!;
            student.FullName = "Confirmed";
            context.Students.Add(new Student
            {
                Code = "unrelated", FullName = "Unrelated", SchoolYear = HistoricalYear, CycleCode = Cycle
            });
            await context.SaveChangesAsync(token);
            return true;
        }));
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Historical", (await check.Students.FindAsync(db.HistoricalId))!.FullName);
        Assert.False(await check.Students.AnyAsync(student => student.Code == "unrelated"));
    }

    [Fact]
    public async Task ReopenedHistoricalRuleOwnerIsStillBlockedBySaveBackstop()
    {
        await using Database db = await Database.CreateAsync();
        await using Pencil2DbContext context = db.Factory.CreateDbContext();
        context.CoefficientRules.Add(new CoefficientRule
        {
            RuleSetId = db.RuleSetId,
            CycleCode = Cycle,
            LevelCode = "*",
            StreamCode = "*",
            SubjectCode = "MATH",
            Coefficient = 2,
        });
        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() => context.SaveChangesAsync());
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, ex.Code);
    }

    [Theory]
    [InlineData("coefficient", true, true)]
    [InlineData("coefficient", true, false)]
    [InlineData("coefficient", false, true)]
    [InlineData("coefficient", false, false)]
    [InlineData("exam", true, true)]
    [InlineData("exam", true, false)]
    [InlineData("exam", false, true)]
    [InlineData("exam", false, false)]
    [InlineData("weight", true, true)]
    [InlineData("weight", true, false)]
    [InlineData("weight", false, true)]
    [InlineData("weight", false, false)]
    public async Task RuleMoveChecksBothOriginalAndCurrentOwners(string kind, bool fromHistorical, bool trackOwners)
    {
        await using Database db = await Database.CreateAsync();
        int currentRuleSetId;
        int rowId;
        await using (Pencil2DbContext seed = db.CreateSeedContext())
        {
            seed.EducationLevels.Add(new EducationLevel { LevelCode = "*", CycleCode = Cycle, IsWildcard = true });
            seed.Set<StreamMaster>().Add(new StreamMaster { StreamCode = "*", CycleCode = Cycle, IsWildcard = true });
            seed.Set<EducationSubject>().Add(new EducationSubject { SubjectCode = "MATH", LabelAr = "Math" });
            RuleSet current = new() { SchoolYear = CurrentYear, Revision = 1, Status = "draft" };
            seed.RuleSets.Add(current);
            await seed.SaveChangesAsync();
            currentRuleSetId = current.Id;
            int owner = fromHistorical ? db.RuleSetId : currentRuleSetId;
            AuditableEntity row = kind switch
            {
                "coefficient" => new CoefficientRule { RuleSetId = owner, CycleCode = Cycle, LevelCode = "*", StreamCode = "*", SubjectCode = "MATH", Coefficient = 2 },
                "exam" => new ExamCountRule { RuleSetId = owner, CycleCode = Cycle, LevelCode = "*", SubjectCode = "MATH", ExamCount = 2 },
                "weight" => new SubjectWeightRule { RuleSetId = owner, CycleCode = Cycle, SubjectCode = "MATH", ExamWeightBps = 8000, ActivityWeightBps = 2000 },
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
            seed.Add(row);
            await seed.SaveChangesAsync();
            rowId = row.Id;
        }

        await using (Pencil2DbContext context = db.Factory.CreateDbContext())
        {
            if (trackOwners)
            {
                await context.RuleSets.Where(row => row.Id == db.RuleSetId || row.Id == currentRuleSetId).LoadAsync();
            }

            AuditableEntity row = kind switch
            {
                "coefficient" => (await context.CoefficientRules.FindAsync(rowId))!,
                "exam" => (await context.ExamCountRules.FindAsync(rowId))!,
                "weight" => (await context.SubjectWeightRules.FindAsync(rowId))!,
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
            context.Entry(row).Property("RuleSetId").CurrentValue = fromHistorical ? currentRuleSetId : db.RuleSetId;
            BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() => context.SaveChangesAsync());
            Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        }

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        int persisted = kind switch
        {
            "coefficient" => (await check.CoefficientRules.FindAsync(rowId))!.RuleSetId,
            "exam" => (await check.ExamCountRules.FindAsync(rowId))!.RuleSetId,
            "weight" => (await check.SubjectWeightRules.FindAsync(rowId))!.RuleSetId,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        Assert.Equal(fromHistorical ? db.RuleSetId : currentRuleSetId, persisted);
    }

    private static async Task StageRogueAuditWriteAsync(
        Pencil2DbContext context,
        string auditWrite,
        int priorAuditId,
        int studentId,
        CancellationToken cancellationToken)
    {
        if (auditWrite == "add")
        {
            context.AuditLog.Add(new AuditLogEntry
            {
                UtcAt = new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc),
                ActorUserId = 7,
                Action = AuditAction.Updated,
                EntityType = nameof(Student),
                EntityId = studentId.ToString(CultureInfo.InvariantCulture),
                CycleCode = Cycle,
                Reason = ForgedAuditReason,
            });
            return;
        }

        AuditLogEntry prior = await context.AuditLog.SingleAsync(
            row => row.Id == priorAuditId, cancellationToken);
        if (auditWrite == "change")
        {
            prior.Reason = ForgedAuditReason;
            return;
        }

        if (auditWrite == "delete")
        {
            context.AuditLog.Remove(prior);
            return;
        }

        throw new ArgumentOutOfRangeException(nameof(auditWrite), auditWrite, "Unknown audit write.");
    }

    private static async Task<AuditRollbackBaseline> SeedRollbackBaselineAsync(Database db)
    {
        await using (Pencil2DbContext seed = db.CreateSeedContext())
        {
            seed.AuditLog.Add(new AuditLogEntry
            {
                UtcAt = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc),
                ActorUserId = 7,
                Action = AuditAction.Created,
                EntityType = nameof(Student),
                EntityId = db.HistoricalId.ToString(CultureInfo.InvariantCulture),
                CycleCode = Cycle,
                AfterJson = SeededAuditJson,
                Reason = SeededAuditReason,
            });
            await seed.SaveChangesAsync();
        }

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        AuditLogEntry seeded = await check.AuditLog.AsNoTracking()
            .SingleAsync(row => row.Reason == SeededAuditReason);
        Student student = await check.Students.AsNoTracking()
            .SingleAsync(row => row.Id == db.HistoricalId);
        return new AuditRollbackBaseline(
            seeded.Id,
            await check.AuditLog.CountAsync(),
            student.UpdatedAt);
    }

    private static async Task AssertRollbackPersistedAsync(
        Database db,
        AuditRollbackBaseline baseline)
    {
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Student student = await check.Students.AsNoTracking()
            .SingleAsync(row => row.Id == db.HistoricalId);
        Assert.Equal("Historical", student.FullName);
        Assert.Equal(baseline.StudentUpdatedAt, student.UpdatedAt);

        List<AuditLogEntry> audits = await check.AuditLog.AsNoTracking().ToListAsync();
        Assert.Equal(baseline.AuditCount, audits.Count);
        AuditLogEntry seeded = Assert.Single(audits, row => row.Id == baseline.AuditId);
        Assert.Equal(SeededAuditReason, seeded.Reason);
        Assert.Equal(SeededAuditJson, seeded.AfterJson);
        Assert.DoesNotContain(audits, row => row.Reason == ForgedAuditReason);
        Assert.DoesNotContain(audits, row => row.Reason == HistoricalStudentReason(VerifiedReason));
        Assert.DoesNotContain(audits, row =>
            row.EntityType == nameof(Student) && row.Action == AuditAction.Updated);
    }

    private static string HistoricalStudentReason(string reason) =>
        $"تصحيح تاريخي {HistoricalYear} ({StudentCommandService.CorrectStudentOperation}): {reason}";

    private sealed record AuditRollbackBaseline(int AuditId, int AuditCount, DateTime StudentUpdatedAt);

    private sealed class OpenSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => false;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Actor : ICorrectionSession, ICurrentUser
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Principal });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, HistoricalYear);
        public long? UserId => Current.UserId;
        public string? UserName => Current.Username;
    }

    private sealed class Database : IAsyncDisposable
    {
        private readonly string _path;
        private Database(
            string path,
            Pencil2DbContextFactory factory,
            StudentCommandService service,
            AmbientDbScope scope,
            EfUnitOfWork unit,
            Actor actor,
            int id,
            int ruleSetId)
        {
            _path = path;
            Factory = factory;
            Service = service;
            Scope = scope;
            Unit = unit;
            Actor = actor;
            HistoricalId = id;
            RuleSetId = ruleSetId;
        }

        public Pencil2DbContextFactory Factory { get; }
        public StudentCommandService Service { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public Actor Actor { get; }
        public int HistoricalId { get; }
        public int RuleSetId { get; }
        public Pencil2DbContext CreateSeedContext() =>
            new Pencil2DbContextFactory(_path, () => null, false, new FixedClock(), Actor).CreateDbContext();

        public Task<(bool Success, string? Error, int Updated)> CorrectAsync(
            StudentCorrectionRequest request, CancellationToken ct = default)
        {
            var execution = new CorrectionExecution(Actor, new FixedClock());
            using PendingCorrection pending = execution.Prepare(StudentCommandService.CorrectionFor(request, Actor.Current.CycleCode));
            ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            return ExecuteAndDisposeAsync(confirmed, request, ct);
        }

        private async Task<(bool Success, string? Error, int Updated)> ExecuteAndDisposeAsync(
            ConfirmedCorrection confirmed, StudentCorrectionRequest request, CancellationToken ct)
        {
            using (confirmed)
            {
                return await confirmed.ExecuteAsync(token => Service.CorrectHistoricalStudentAsync(request, token), ct);
            }
        }

        public static async Task<Database> CreateAsync()
        {
            string path = Path.Combine(Path.GetTempPath(), $"pencil2-correction-{Guid.NewGuid():N}.db");
            var clock = new FixedClock();
            var actor = new Actor();
            var seedFactory = new Pencil2DbContextFactory(path, () => null, false, clock, actor);
            int studentId;
            int ruleSetId;
            await using (Pencil2DbContext seed = seedFactory.CreateDbContext())
            {
                await seed.Database.MigrateAsync();
                seed.Set<Cycle>().Add(new Cycle { Code = Cycle, LabelAr = "Cycle" });
                seed.EducationLevels.Add(new EducationLevel { LevelCode = "EXISTING", CycleCode = Cycle });
                await seed.SaveChangesAsync();
                seed.Sections.Add(new Section
                {
                    SectionCode = "EXISTING-1", RawName = "EXISTING-1", NormalizedName = "EXISTING-1",
                    CycleCode = Cycle, LevelCode = "EXISTING", SchoolYear = HistoricalYear,
                });
                await seed.SaveChangesAsync();
                Student historical = new() { Code = "S1", FullName = "Historical", SchoolYear = HistoricalYear, CycleCode = Cycle, Section = "EXISTING-1" };
                seed.Students.Add(historical);
                seed.Students.Add(new Student { Code = "S1", FullName = "Current", SchoolYear = CurrentYear, CycleCode = Cycle });
                RuleSet rules = new() { SchoolYear = HistoricalYear, Revision = 1, Status = "draft" };
                seed.RuleSets.Add(rules);
                await seed.SaveChangesAsync();
                studentId = historical.Id;
                ruleSetId = rules.Id;
            }

            var snapshot = new OpenSnapshot();
            var factory = new Pencil2DbContextFactory(path, () => null, false, clock, actor, snapshotAccessor: () => snapshot);
            var ambient = new AmbientDbScope(factory);
            var repo = new EfStudentRepository(factory, ambient: ambient);
            var guard = new AcademicWriteGuard(actor, snapshot, clock);
            var unit = new EfUnitOfWork(ambient);
            var service = new StudentCommandService(repo, actor, unit, guard, clock);
            return new Database(path, factory, service, ambient, unit, actor, studentId, ruleSetId);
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
}
