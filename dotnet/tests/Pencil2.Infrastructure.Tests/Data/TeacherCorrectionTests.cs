using System.IO;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class TeacherCorrectionTests
{
    private const string HistoricalYear = "2025/2026";
    private const string CurrentYear = "2026/2027";
    private const string Cycle = "C";

    [Fact]
    public async Task ChangingTeacherFunctionUpdatesItsTitleAndScope()
    {
        await using Database db = await Database.CreateAsync();
        Teacher teacher = db.Repository.Find(db.CurrentId)!;
        teacher.FunctionCode = "E003";
        teacher.FunctionTitle = "إدارة";
        teacher.ScopeType = "institution_wide";
        db.Repository.Update(teacher);

        Assert.Null(await db.Service.UpdateAsync(db.CurrentId, Fields(CurrentYear)));

        Teacher saved = db.Repository.Find(db.CurrentId)!;
        Assert.Equal("E001", saved.FunctionCode);
        Assert.Equal("مدرس", saved.FunctionTitle);
        Assert.Equal("teaching_assignment", saved.ScopeType);
    }

    [Fact]
    public async Task NewSurplusTeacherUsesTheCatalogTitle()
    {
        await using Database db = await Database.CreateAsync();
        Teacher existing = db.Repository.Find(db.CurrentId)!;
        existing.FunctionCode = "E002";
        existing.FunctionTitle = "مدرس";
        db.Repository.Update(existing);

        Assert.Null(await db.Service.AddAsync(Fields(CurrentYear) with
        {
            FullName = "Surplus teacher",
            Ppr = "٢٣٤",
            FunctionCode = "E002"
        }));

        TeacherListItem saved = Assert.Single(db.Service.List(CurrentYear, new TeacherQuery(SurplusOnly: true)));
        Assert.Equal("مدرس (فائض)", saved.FunctionTitle);
        Assert.Equal("234", saved.Ppr);
    }

    [Fact]
    public async Task CustomFunctionUsesOldestTitledRosterEntryAndKeepsMetadataOnUnrelatedEdit()
    {
        await using Database db = await Database.CreateAsync();
        Teacher existing = db.Repository.Find(db.CurrentId)!;
        existing.FunctionCode = "C010";
        existing.FunctionTitle = "Retained title";
        existing.ScopeType = "institution_wide";
        db.Repository.Update(existing);
        db.Repository.Add(new Teacher
        {
            FullName = "Alphabetically first",
            SchoolYear = CurrentYear,
            FunctionCode = "c010",
            FunctionTitle = "Other title"
        });
        TeacherUpsert customFunction = Fields(CurrentYear) with { FunctionCode = " c010 " };

        Assert.Null(await db.Service.AddAsync(customFunction with { FullName = "New custom teacher", Ppr = null }));
        Teacher added = Assert.Single(db.Repository.List(CurrentYear), row => row.FullName == "New custom teacher");
        Assert.Equal("Retained title", added.FunctionTitle);

        Assert.Null(await db.Service.UpdateAsync(db.CurrentId, customFunction));
        Teacher updated = db.Repository.Find(db.CurrentId)!;
        Assert.Equal("Retained title", updated.FunctionTitle);
        Assert.Equal("institution_wide", updated.ScopeType);

        Assert.Null(await db.Service.UpdateAsync(db.CurrentId, customFunction with { FunctionCode = null }));
        Teacher cleared = db.Repository.Find(db.CurrentId)!;
        Assert.Null(cleared.FunctionTitle);
        Assert.Equal("teaching_assignment", cleared.ScopeType);
    }

    [Theory]
    [InlineData("PPR-1")]
    [InlineData(" ppr-١ ")]
    public async Task OrdinaryTeacherWritesRejectEquivalentPprInSameSchoolYear(string duplicatePpr)
    {
        await using Database db = await Database.CreateAsync();
        TeacherUpsert fields = Fields(CurrentYear) with { FullName = "Additional teacher", Ppr = duplicatePpr };

        TeacherFailure? addFailure = await db.Service.AddAsync(fields);
        Assert.Equal("DUPLICATE_PPR", addFailure?.Code);

        int secondTeacherId = db.Repository.Add(new Teacher { SchoolYear = CurrentYear, FullName = "Second teacher" });
        TeacherFailure? updateFailure = await db.Service.UpdateAsync(secondTeacherId, fields);
        Assert.Equal("DUPLICATE_PPR", updateFailure?.Code);
        Assert.Equal("Second teacher", db.Repository.Find(secondTeacherId)!.FullName);
    }

    [Fact]
    public async Task RepositoryTranslatesTeacherPprUniqueIndexViolation()
    {
        await using Database db = await Database.CreateAsync();
        var duplicate = new Teacher { SchoolYear = CurrentYear, FullName = "Duplicate teacher", Ppr = "PPR-1" };

        BusinessRuleException addError = Assert.Throws<BusinessRuleException>(() => db.Repository.Add(duplicate));
        Assert.Equal("DUPLICATE_PPR", addError.Code);

        int otherTeacherId = db.Repository.Add(new Teacher { SchoolYear = CurrentYear, FullName = "Second teacher" });
        Teacher otherTeacher = db.Repository.Find(otherTeacherId)!;
        otherTeacher.Ppr = duplicate.Ppr;
        BusinessRuleException updateError = Assert.Throws<BusinessRuleException>(() => db.Repository.Update(otherTeacher));
        Assert.Equal("DUPLICATE_PPR", updateError.Code);
        Assert.Null(db.Repository.Find(otherTeacherId)!.Ppr);
    }

    [Theory]
    [InlineData("PPR-2")]
    [InlineData("ppr-٢")]
    public async Task HistoricalCorrectionRejectsDuplicatePprBeforeConfirmation(string duplicatePpr)
    {
        await using Database db = await Database.CreateAsync();
        TeacherUpsert fields = Fields(HistoricalYear) with { Ppr = duplicatePpr };

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() => db.CaptureAsync(fields));
        Assert.Equal("DUPLICATE_PPR", error.Code);
        await db.AssertHistoricalUnchangedAsync();
    }

    [Fact]
    public async Task HistoricalCorrectionRechecksPprAfterConfirmationIsPrepared()
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync(Fields(HistoricalYear) with { Ppr = "PPR-3" });
        await using (Pencil2DbContext seed = db.SeedFactory.CreateDbContext())
        {
            Teacher rosterTeacher = (await seed.Teachers.FindAsync(db.ForeignId))!;
            rosterTeacher.Ppr = "ppr-٣";
            await seed.SaveChangesAsync();
        }

        List<AuditState> auditStateBefore = await db.ReadAuditStateAsync();
        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() => db.CorrectAsync(request));
        Assert.Equal("DUPLICATE_PPR", error.Code);
        await db.AssertHistoricalUnchangedAsync();
        Assert.Equal(auditStateBefore, await db.ReadAuditStateAsync());
    }

    [Fact]
    public async Task ConfirmedTeacherEditChangesOnlyAnnualRowAndAuditsOldNewAndScope()
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        int auditCountBefore = (await db.ReadAuditStateAsync()).Count;
        await db.CorrectAsync(request);

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Teacher historical = await check.Teachers.SingleAsync(row => row.Id == db.TeacherId);
        Teacher current = await check.Teachers.SingleAsync(row => row.Id == db.CurrentId);
        Assert.Equal("Corrected", historical.FullName);
        Assert.Equal("PPR-1", historical.Ppr);
        Assert.Equal("Retained", historical.FullNameFr);
        Assert.Equal(HistoricalYear, historical.SchoolYear);
        Assert.Equal("مدرس", historical.FunctionTitle);
        Assert.Equal("teaching_assignment", historical.ScopeType);
        Assert.Equal("Current", current.FullName);
        TeacherAlias alias = await check.TeacherAliases.SingleAsync();
        Assert.Equal(db.TeacherId, alias.TeacherId);
        Assert.Equal("Source spelling", alias.AliasName);
        Assert.Equal(2, await check.TeacherCycleAffiliations.CountAsync(row => row.TeacherId == db.TeacherId));
        AuditLogEntry audit = Assert.Single(await check.AuditLog.Where(row =>
            row.EntityType == nameof(Teacher) && row.Action == AuditAction.Updated).ToListAsync());
        Assert.Equal(auditCountBefore + 1, await check.AuditLog.CountAsync());
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(
            $"تصحيح تاريخي {HistoricalYear} ({TeacherCorrection.Operation}): Verified reason",
            audit.Reason);
        Assert.Contains("Historical", audit.BeforeJson);
        Assert.Contains("Corrected", audit.AfterJson);
        Assert.Contains("\"FunctionTitle\":", audit.AfterJson);
        Assert.Contains("\"ScopeType\":\"teaching_assignment\"", audit.AfterJson);
    }

    [Theory]
    [InlineData("added")]
    [InlineData("modified")]
    [InlineData("deleted")]
    public async Task RogueAuditWriteInSameSaveIsRejectedAndRollsBackTeacherAndAudits(string auditWrite)
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        List<AuditState> auditStateBefore = await db.ReadAuditStateAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner =>
            {
                await using DbContextLease lease = db.Scope.Lease();
                Teacher teacher = await lease.Context.Teachers.SingleAsync(
                    row => row.Id == db.TeacherId, inner);
                Assert.Equal(request.ExpectedUpdatedAt, teacher.UpdatedAt);
                ApplyAuthorizedCorrection(teacher, request);
                await StageRogueAuditWriteAsync(
                    lease.Context, db.TeacherId, auditWrite, AuditAction.Created, inner);
                await lease.Context.SaveChangesAsync(inner);
                return true;
            }, token)));

        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        await db.AssertHistoricalUnchangedAsync();
        Assert.Equal(auditStateBefore, await db.ReadAuditStateAsync());
    }

    [Theory]
    [InlineData("added", false)]
    [InlineData("modified", false)]
    [InlineData("deleted", false)]
    [InlineData("added", true)]
    public async Task RogueAuditWriteInSecondSaveRollsBackTeacherAndFirstSaveAudit(
        string auditWrite, bool saveSynchronously)
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        List<AuditState> auditStateBefore = await db.ReadAuditStateAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner =>
            {
                await using DbContextLease lease = db.Scope.Lease();
                Teacher teacher = await lease.Context.Teachers.SingleAsync(
                    row => row.Id == db.TeacherId, inner);
                ApplyAuthorizedCorrection(teacher, request);
                if (saveSynchronously)
                {
                    lease.Context.SaveChanges();
                }
                else
                {
                    await lease.Context.SaveChangesAsync(inner);
                }

                string teacherEntityId = db.TeacherId
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
                AuditLogEntry normalAudit = await lease.Context.AuditLog.SingleAsync(row =>
                    row.EntityType == nameof(Teacher)
                    && row.EntityId == teacherEntityId
                    && row.Action == AuditAction.Updated, inner);
                Assert.Equal(
                    $"تصحيح تاريخي {HistoricalYear} ({TeacherCorrection.Operation}): Verified reason",
                    normalAudit.Reason);

                await StageRogueAuditWriteAsync(
                    lease.Context, db.TeacherId, auditWrite, AuditAction.Updated, inner);
                await lease.Context.SaveChangesAsync(inner);
                return true;
            }, token)));

        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        await db.AssertHistoricalUnchangedAsync();
        Assert.Equal(auditStateBefore, await db.ReadAuditStateAsync());
    }

    [Theory]
    [InlineData("added", false)]
    [InlineData("modified", false)]
    [InlineData("deleted", false)]
    [InlineData("added", true)]
    public async Task ServiceSave1FollowedByRogueAuditWriteInSecondSaveRollsBackAll(
        string auditWrite, bool matchHistoricalReasonFormat)
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest captured = await db.CaptureAsync();
        TeacherCorrectionRequest request = captured with { Reason = "Verified reason" };
        List<AuditState> auditStateBefore = await db.ReadAuditStateAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner =>
            {
                await db.Service.CorrectHistoricalTeacherAsync(request, inner);

                await using DbContextLease lease = db.Scope.Lease();
                await StageRogueAuditWriteAsync(
                    lease.Context,
                    db.TeacherId,
                    auditWrite,
                    AuditAction.Updated,
                    inner,
                    matchHistoricalReasonFormat
                        ? $"تصحيح تاريخي {HistoricalYear} ({TeacherCorrection.Operation}): {request.Reason}"
                        : "Forged");
                await lease.Context.SaveChangesAsync(inner);
                return true;
            }, token)));

        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        await db.AssertHistoricalUnchangedAsync();
        Assert.Equal(auditStateBefore, await db.ReadAuditStateAsync());
    }

    [Fact]
    public async Task ConfirmedHistoricalTeacherEditSucceedsWhenClockAdvancesWithinSameSave()
    {
        var clock = new SteppingClock(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));
        await using Database db = await Database.CreateAsync(clock);
        TeacherCorrectionRequest request = await db.CaptureAsync();
        DateTime seededUpdatedAt = request.ExpectedUpdatedAt;

        await db.CorrectAsync(request);

        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Teacher saved = await check.Teachers.SingleAsync(row => row.Id == db.TeacherId);
        Assert.Equal("Corrected", saved.FullName);
        Assert.True(saved.UpdatedAt > seededUpdatedAt);
        string entityId = db.TeacherId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Single(await check.AuditLog.Where(row =>
            row.EntityType == nameof(Teacher) && row.EntityId == entityId && row.Action == AuditAction.Updated).ToListAsync());
    }

    [Fact]
    public async Task CallerMutatedUpdatedAtOnOuterSaveIsRejected()
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner =>
            {
                await using DbContextLease lease = db.Scope.Lease();
                Teacher teacher = await lease.Context.Teachers.SingleAsync(row => row.Id == db.TeacherId, inner);
                ApplyAuthorizedCorrection(teacher, request);
                teacher.UpdatedAt = teacher.UpdatedAt.AddMinutes(5);
                await lease.Context.SaveChangesAsync(inner);
                return true;
            }, token)));

        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        await db.AssertHistoricalUnchangedAsync();
    }

    [Fact]
    public async Task OrdinaryHistoricalEditIsRefusedButCurrentYearEditRemainsAvailable()
    {
        await using Database db = await Database.CreateAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            db.Service.UpdateAsync(db.TeacherId, Fields(HistoricalYear)));
        Assert.Null(await db.Service.UpdateAsync(db.CurrentId, Fields(CurrentYear)));
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Assert.Equal("Historical", (await check.Teachers.FindAsync(db.TeacherId))!.FullName);
        Assert.Equal("Corrected", (await check.Teachers.FindAsync(db.CurrentId))!.FullName);
    }

    [Fact]
    public async Task ChangedInputOrReusedConfirmationCannotWrite()
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        Assert.Throws<InvalidOperationException>(() => pending.Confirm("Verified reason"));
        TeacherCorrectionRequest changed = request with { Fields = request.Fields with { Phone = "999999" }, Reason = "Verified reason" };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectHistoricalTeacherAsync(changed, token)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => db.Service.CorrectHistoricalTeacherAsync(request, token)));
        await db.AssertHistoricalUnchangedAsync();
    }

    [Theory]
    [InlineData("login")]
    [InlineData("destination")]
    [InlineData("actor")]
    [InlineData("cycle")]
    [InlineData("role")]
    public async Task ChangedSessionInvalidatesConfirmedTeacherEdit(string change)
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        switch (change)
        {
            case "login": db.Actor.CorrectionStamp = db.Actor.CorrectionStamp with { LoginGeneration = 2 }; break;
            case "destination": db.Actor.CorrectionStamp = db.Actor.CorrectionStamp with { ContextGeneration = 2 }; break;
            case "actor": db.Actor.Current = db.Actor.Current with { UserId = 8 }; break;
            case "cycle": db.Actor.Current = db.Actor.Current with { CycleCode = "OTHER" }; break;
            case "role": db.Actor.Current = db.Actor.Current with { Roles = new HashSet<string> { Roles.Specialiste } }; break;
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(
            token => db.Service.CorrectHistoricalTeacherAsync(request with { Reason = "Verified reason" }, token)));
        await db.AssertHistoricalUnchangedAsync();
    }

    [Fact]
    public async Task ForeignYearCycleAndStaleVersionAreRejected()
    {
        await using Database db = await Database.CreateAsync();
        Teacher teacher = db.Repository.Find(db.TeacherId)!;
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            db.Service.CaptureCorrectionAsync(db.ForeignId, Fields(HistoricalYear), teacher.UpdatedAt));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            db.Service.CaptureCorrectionAsync(db.TeacherId, Fields("2024/2025"), teacher.UpdatedAt));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            db.Service.CaptureCorrectionAsync(db.TeacherId, Fields(HistoricalYear), DateTime.UnixEpoch));
        await db.AssertHistoricalUnchangedAsync();
    }

    [Theory]
    [InlineData("target")]
    [InlineData("operation")]
    [InlineData("capability")]
    public async Task ConfirmationCannotAuthorizeDifferentTeacherOperation(string mismatch)
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        CorrectionOperation operation = TeacherCorrection.For(request, Cycle);
        operation = mismatch switch
        {
            "target" => operation with { Target = operation.Target with { EntityId = db.ForeignId.ToString(System.Globalization.CultureInfo.InvariantCulture) } },
            "operation" => operation with { Name = "teacher.delete" },
            "capability" => operation with { Capability = Capability.GradesWrite },
            _ => throw new ArgumentOutOfRangeException(nameof(mismatch)),
        };
        using PendingCorrection pending = db.Execution.Prepare(operation);
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(
            token => db.Service.CorrectHistoricalTeacherAsync(request with { Reason = "Verified reason" }, token)));
        await db.AssertHistoricalUnchangedAsync();
    }

    [Fact]
    public async Task TeacherChangedAfterReviewIsRejectedBeforeSave()
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        await using (Pencil2DbContext seed = db.SeedFactory.CreateDbContext())
        {
            string later = "2026-11-04T12:01:00.000Z";
            await seed.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE teachers SET updated_at = {later} WHERE id = {db.TeacherId}");
        }

        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(
            token => db.Service.CorrectHistoricalTeacherAsync(request with { Reason = "Verified reason" }, token)));
        await db.AssertHistoricalUnchangedAsync();
    }

    [Fact]
    public async Task ActorWithoutReopenPermissionCannotPrepareTeacherCorrection()
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        db.Actor.Current = db.Actor.Current with { Roles = new HashSet<string> { Roles.Censeur } };
        Assert.Throws<AuthorizationException>(() => db.Execution.Prepare(TeacherCorrection.For(request, Cycle)));
        await db.AssertHistoricalUnchangedAsync();
    }

    [Fact]
    public async Task CancellationAndInvalidReasonNeverWrite()
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        Assert.Throws<ArgumentException>(() => pending.Confirm(" "));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => confirmed.ExecuteAsync(
            token => db.Service.CorrectHistoricalTeacherAsync(request with { Reason = "Verified reason" }, token),
            cancellation.Token));
        await db.AssertHistoricalUnchangedAsync();
    }

    [Theory]
    [InlineData(Cycle)]
    [InlineData("OTHER")]
    public async Task ScopeChangeAfterReviewRejectsTheCorrection(string removedCycle)
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        await using (Pencil2DbContext seed = db.SeedFactory.CreateDbContext())
        {
            TeacherCycleAffiliation affiliation = await seed.TeacherCycleAffiliations
                .SingleAsync(row => row.TeacherId == db.TeacherId && row.CycleCode == removedCycle);
            seed.TeacherCycleAffiliations.Remove(affiliation);
            await seed.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(
            token => db.Service.CorrectHistoricalTeacherAsync(request with { Reason = "Verified reason" }, token)));
        await db.AssertHistoricalUnchangedAsync();
    }

    [Fact]
    public async Task ExtraAliasEffectIsRejectedAndRollsBackTeacherAndAudit()
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(token =>
            db.Unit.ExecuteAsync(async inner =>
            {
                await db.Service.CorrectHistoricalTeacherAsync(request with { Reason = "Verified reason" }, inner);
                await using DbContextLease lease = db.Scope.Lease();
                TeacherAlias alias = await lease.Context.TeacherAliases.SingleAsync(inner);
                alias.AliasName = "Unauthorized";
                await lease.Context.SaveChangesAsync(inner);
                return true;
            }, token)));
        await db.AssertHistoricalUnchangedAsync();
    }

    [Theory]
    [InlineData("non-editor-field")]
    [InlineData("timestamp")]
    public async Task ExtraTeacherEffectIsRejectedAndRollsBackTeacherAndAudit(string effect)
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(token =>
            db.Unit.ExecuteAsync(async inner =>
            {
                await db.Service.CorrectHistoricalTeacherAsync(request with { Reason = "Verified reason" }, inner);
                await using DbContextLease lease = db.Scope.Lease();
                Teacher teacher = await lease.Context.Teachers.SingleAsync(row => row.Id == db.TeacherId, inner);
                if (effect == "timestamp")
                {
                    teacher.UpdatedAt = teacher.UpdatedAt.AddMinutes(1);
                }
                else
                {
                    teacher.FullNameFr = "Unauthorized";
                }
                await lease.Context.SaveChangesAsync(inner);
                return true;
            }, token)));
        await db.AssertHistoricalUnchangedAsync();
        await using Pencil2DbContext check = db.Factory.CreateDbContext();
        Teacher historical = await check.Teachers.SingleAsync(row => row.Id == db.TeacherId);
        Assert.Equal("Retained", historical.FullNameFr);
        Assert.Equal(request.ExpectedUpdatedAt, historical.UpdatedAt);
    }

    [Theory]
    [InlineData("Different title", "teaching_assignment")]
    [InlineData("مدرس", "institution_wide")]
    public async Task DifferentFunctionMetadataThanConfirmedRollsBackTeacherAndAudit(string title, string scope)
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        List<AuditState> auditStateBefore = await db.ReadAuditStateAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            confirmed.ExecuteAsync(token => db.Unit.ExecuteAsync(async inner =>
            {
                await using DbContextLease lease = db.Scope.Lease();
                Teacher teacher = await lease.Context.Teachers.SingleAsync(row => row.Id == db.TeacherId, inner);
                ApplyAuthorizedCorrection(teacher, request);
                teacher.FunctionTitle = title;
                teacher.ScopeType = scope;
                await lease.Context.SaveChangesAsync(inner);
                return true;
            }, token)));

        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        await db.AssertHistoricalUnchangedAsync();
        Assert.Equal(auditStateBefore, await db.ReadAuditStateAsync());
    }

    [Fact]
    public async Task SessionChangeAfterSaveRollsBackTeacherAndAudit()
    {
        await using Database db = await Database.CreateAsync();
        TeacherCorrectionRequest request = await db.CaptureAsync();
        using PendingCorrection pending = db.Execution.Prepare(TeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(token =>
            db.Unit.ExecuteAsync(async inner =>
            {
                await db.Service.CorrectHistoricalTeacherAsync(request with { Reason = "Verified reason" }, inner);
                db.Actor.CorrectionStamp = db.Actor.CorrectionStamp with { ContextGeneration = 2 };
                return true;
            }, token)));
        await db.AssertHistoricalUnchangedAsync();
    }

    private static void ApplyAuthorizedCorrection(Teacher teacher, TeacherCorrectionRequest request)
    {
        TeacherUpsert fields = request.Fields;
        teacher.FullName = fields.FullName;
        teacher.Ppr = fields.Ppr;
        teacher.Subject = fields.Subject;
        teacher.FunctionCode = fields.FunctionCode;
        if (request.FunctionMetadata is { } function)
        {
            teacher.FunctionTitle = function.FunctionTitle;
            teacher.ScopeType = function.ScopeType;
        }
        teacher.Phone = fields.Phone;
        teacher.Email = fields.Email;
    }

    private static async Task StageRogueAuditWriteAsync(
        Pencil2DbContext context,
        int teacherId,
        string auditWrite,
        AuditAction existingAction,
        CancellationToken cancellationToken,
        string addedReason = "Forged")
    {
        string entityId = teacherId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (auditWrite == "added")
        {
            context.AuditLog.Add(new AuditLogEntry
            {
                UtcAt = new DateTime(2026, 11, 4, 12, 1, 0, DateTimeKind.Utc),
                ActorUserId = 7,
                Action = AuditAction.Updated,
                EntityType = nameof(Teacher),
                EntityId = entityId,
                CycleCode = Cycle,
                BeforeJson = "{\"FullName\":\"Historical\"}",
                AfterJson = "{\"FullName\":\"Forged\"}",
                Reason = addedReason,
            });
            return;
        }

        AuditLogEntry existing = await context.AuditLog.SingleAsync(row =>
            row.EntityType == nameof(Teacher)
            && row.EntityId == entityId
            && row.Action == existingAction, cancellationToken);
        if (auditWrite == "modified")
        {
            existing.Reason = "Forged";
            return;
        }

        if (auditWrite != "deleted")
        {
            throw new ArgumentOutOfRangeException(nameof(auditWrite), auditWrite, null);
        }

        context.AuditLog.Remove(existing);
    }

    private static TeacherUpsert Fields(string year) => new("Corrected", year, "PPR-1", "Math", "E001", null, null);

    private sealed record AuditState(
        int Id,
        DateTime UtcAt,
        long? ActorUserId,
        AuditAction Action,
        string EntityType,
        string EntityId,
        string? CycleCode,
        string? BeforeJson,
        string? AfterJson,
        string? Reason);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class SteppingClock(DateTimeOffset start) : TimeProvider
    {
        private long _ticks = start.UtcTicks;

        public override DateTimeOffset GetUtcNow()
        {
            long next = Interlocked.Add(ref _ticks, TimeSpan.FromMilliseconds(5).Ticks);
            return new DateTimeOffset(next, TimeSpan.Zero);
        }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Actor : ICorrectionSession, ICurrentUser
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Directeur });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, HistoricalYear);
        public long? UserId => Current.UserId;
        public string? UserName => Current.Username;
    }

    private sealed class Database : IAsyncDisposable
    {
        private readonly string _path;
        public Pencil2DbContextFactory SeedFactory { get; }
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public EfTeacherRepository Repository { get; }
        public TeacherService Service { get; }
        public Actor Actor { get; }
        public CorrectionExecution Execution { get; }
        public int TeacherId { get; private set; }
        public int CurrentId { get; private set; }
        public int ForeignId { get; private set; }

        private Database(string path, TimeProvider? clock = null)
        {
            _path = path;
            clock ??= new FixedClock();
            Actor = new Actor();
            SeedFactory = new Pencil2DbContextFactory(path, () => null, false, clock, Actor);
            Factory = new Pencil2DbContextFactory(path, () => null, false, clock, Actor,
                snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);
            Scope = new AmbientDbScope(Factory);
            Unit = new EfUnitOfWork(Scope);
            Repository = new EfTeacherRepository(Factory, Scope);
            Service = new TeacherService(Repository, Actor, clock, Unit,
                new AcademicWriteGuard(Actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock),
                new EfTeacherCorrectionStore(Scope));
            Execution = new CorrectionExecution(Actor, clock);
        }

        public Task<TeacherCorrectionRequest> CaptureAsync(TeacherUpsert? fields = null) => Service.CaptureCorrectionAsync(
            TeacherId, fields ?? Fields(HistoricalYear), Repository.Find(TeacherId)!.UpdatedAt);

        public async Task CorrectAsync(TeacherCorrectionRequest request)
        {
            using PendingCorrection pending = Execution.Prepare(TeacherCorrection.For(request, Cycle));
            using ConfirmedCorrection confirmed = pending.Confirm("Verified reason");
            await confirmed.ExecuteAsync(token =>
                Service.CorrectHistoricalTeacherAsync(request with { Reason = "Verified reason" }, token));
        }

        public async Task AssertHistoricalUnchangedAsync()
        {
            await using Pencil2DbContext check = Factory.CreateDbContext();
            Teacher historical = (await check.Teachers.FindAsync(TeacherId))!;
            Assert.Equal("Historical", historical.FullName);
            Assert.Equal("PPR-1", historical.Ppr);
            Assert.Null(historical.Subject);
            Assert.Null(historical.FunctionCode);
            Assert.Null(historical.Phone);
            Assert.Null(historical.Email);
            Assert.Equal("Source spelling", (await check.TeacherAliases.SingleAsync()).AliasName);
            string teacherEntityId = TeacherId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.Empty(await check.AuditLog.Where(row =>
                row.EntityType == nameof(Teacher) && row.EntityId == teacherEntityId
                && row.Action == AuditAction.Updated).ToListAsync());
        }

        public async Task<List<AuditState>> ReadAuditStateAsync()
        {
            await using Pencil2DbContext check = Factory.CreateDbContext();
            List<AuditLogEntry> rows = await check.AuditLog.AsNoTracking()
                .OrderBy(row => row.Id)
                .ToListAsync();
            return rows.Select(row => new AuditState(
                row.Id,
                row.UtcAt,
                row.ActorUserId,
                row.Action,
                row.EntityType,
                row.EntityId,
                row.CycleCode,
                row.BeforeJson,
                row.AfterJson,
                row.Reason)).ToList();
        }

        public static Task<Database> CreateAsync() => CreateAsync(clock: null);

        public static async Task<Database> CreateAsync(TimeProvider? clock)
        {
            var db = new Database(Path.Combine(Path.GetTempPath(), $"pencil2-teacher-correction-{Guid.NewGuid():N}.db"), clock);
            await using Pencil2DbContext seed = db.SeedFactory.CreateDbContext();
            await seed.Database.MigrateAsync();
            seed.Cycles.AddRange(new Cycle { Code = Cycle, LabelAr = "C" }, new Cycle { Code = "OTHER", LabelAr = "Other" });
            await seed.SaveChangesAsync();
            var historical = new Teacher { SchoolYear = HistoricalYear, FullName = "Historical", Ppr = "PPR-1", FullNameFr = "Retained" };
            var current = new Teacher { SchoolYear = CurrentYear, FullName = "Current", Ppr = "PPR-1" };
            var foreign = new Teacher { SchoolYear = HistoricalYear, FullName = "Foreign", Ppr = "PPR-2" };
            seed.Teachers.AddRange(historical, current, foreign);
            await seed.SaveChangesAsync();
            db.TeacherId = historical.Id;
            db.CurrentId = current.Id;
            db.ForeignId = foreign.Id;
            seed.TeacherCycleAffiliations.AddRange(
                new TeacherCycleAffiliation { TeacherId = historical.Id, SchoolYear = HistoricalYear, CycleCode = Cycle },
                new TeacherCycleAffiliation { TeacherId = historical.Id, SchoolYear = HistoricalYear, CycleCode = "OTHER", IsActive = false },
                new TeacherCycleAffiliation { TeacherId = foreign.Id, SchoolYear = HistoricalYear, CycleCode = "OTHER" });
            seed.TeacherAliases.Add(new TeacherAlias { TeacherId = historical.Id, SchoolYear = HistoricalYear,
                AliasName = "Source spelling", AliasNormalized = "source spelling" });
            await seed.SaveChangesAsync();
            return db;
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
}
