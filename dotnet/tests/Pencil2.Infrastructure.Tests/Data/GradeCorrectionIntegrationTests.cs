using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class GradeCorrectionIntegrationTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "qualifiant";
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
    private sealed class Session : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Directeur });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, Year);
    }
    private sealed class ClosedCalendar : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => schoolYear == Year;
    }
    private sealed class Harness
    {
        public Harness(ImportBatchTestDatabase database, bool closed = false)
        {
            ISchoolYearCalendarSnapshot calendar = closed ? new ClosedCalendar()
                : PermissiveSchoolYearCalendarSnapshot.Instance;
            Factory = new Pencil2DbContextFactory(database.DbPath, () => (byte[])database.Key.Clone(), true,
                new Clock(), new TestCurrentUser(), snapshotAccessor: () => calendar);
            Scope = new AmbientDbScope(Factory);
            Unit = new EfUnitOfWork(Scope);
            var correctionStore = new EfGradeCorrectionStore(Scope, Unit);
            Service = new GradeService(new EfGradeStore(Factory, Scope), Actor,
                new AcademicWriteGuard(Actor, calendar, new Clock()), correctionStore, new Clock());
        }
        public Session Actor { get; } = new();
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public GradeService Service { get; }
        public CorrectionExecution Execution => new(Actor, new Clock());

        public async Task<GradeCorrectionRequest> CaptureAsync(int id, double? proposed = 16, string? absence = null)
        {
            GradeCorrectionSnapshot snapshot = (await Service.GetCorrectionSnapshotAsync(id))!;
            return new(id, Year, Cycle, snapshot.StudentCode, snapshot.Subject, snapshot.SubjectCode,
                snapshot.Assessment, snapshot.Semester, snapshot.Section, snapshot.Grade, snapshot.Absence,
                snapshot.UpdatedAt, proposed, absence, "Verified correction", snapshot.StateHash);
        }
        public async Task CorrectAsync(GradeCorrectionRequest request)
        {
            using PendingCorrection pending = Execution.Prepare(GradeCorrection.For(request, Cycle));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            await confirmed.ExecuteAsync(ct => Service.CorrectHistoricalGradeAsync(request, ct));
        }
    }

    private static async Task<int> SeedAsync(ImportBatchTestDatabase database)
    {
        await using Pencil2DbContext seed = database.Open();
        seed.EducationSubjects.AddRange(
            new Pencil2.Domain.Lookups.EducationSubject { SubjectCode = "Math EXAM1", LabelAr = "Math", IsActive = true },
            new Pencil2.Domain.Lookups.EducationSubject { SubjectCode = "MATH", LabelAr = "Math", IsActive = true });
        GradeRecord grade = new()
        {
            SchoolYear = Year, CycleCode = Cycle, StudentCode = "S1", Subject = "Math EXAM1", Section = "A",
            SubjectCode = "MATH", Assessment = "EXAM_1", Semester = "1", Grade = 10,
            TeacherName = "Original Teacher", SourceFileName = "original.xlsx", SourceSha256 = "original-hash",
            CreatedAt = new DateTime(2025, 11, 5, 12, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2025, 11, 5, 12, 0, 0, DateTimeKind.Utc),
        };
        seed.Grades.Add(grade);
        await seed.SaveChangesAsync();
        return grade.Id;
    }

    private static async Task AssertUnchangedAsync(Harness harness, int id, int audits)
    {
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord grade = await check.Grades.SingleAsync(g => g.Id == id);
        Assert.Equal(10, grade.Grade);
        Assert.Equal("Original Teacher", grade.TeacherName);
        Assert.Equal(audits, await check.AuditLog.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GuardedCorrectionPersistsOnlyCellAndExactAtomicAudit(bool justified)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int id = await SeedAsync(database);
        var harness = new Harness(database, closed: justified);
        GradeCorrectionRequest request = await harness.CaptureAsync(id, justified ? null : 16,
            justified ? GradeValues.JustifiedAbsence : null);
        await harness.CorrectAsync(request);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        GradeRecord grade = await check.Grades.SingleAsync(g => g.Id == id);
        Assert.Equal(request.ProposedGrade, grade.Grade);
        Assert.Equal(request.ProposedAbsence, grade.Absence);
        Assert.Equal("Original Teacher", grade.TeacherName);
        Assert.Equal("original.xlsx", grade.SourceFileName);
        Assert.Equal("original-hash", grade.SourceSha256);
        Assert.Equal("MATH", grade.SubjectCode);
        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        using JsonDocument before = JsonDocument.Parse(audit.BeforeJson!);
        using JsonDocument after = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal(10, before.RootElement.GetProperty("Grade").GetDouble());
        Assert.Equal(Year, after.RootElement.GetProperty("SchoolYear").GetString());
        Assert.Equal(GradeCorrection.Operation, after.RootElement.GetProperty("operation").GetString());
        Assert.DoesNotContain("original.xlsx", audit.AfterJson, StringComparison.Ordinal);
        if (justified)
        {
            Assert.Equal("justified", after.RootElement.GetProperty("Absence").GetString());
        }
        else
        {
            Assert.Equal(16, after.RootElement.GetProperty("Grade").GetDouble());
        }
    }

    [Theory]
    [InlineData("abort")]
    [InlineData("remove")]
    public async Task AuditFailureOrMissingPersistedEvidenceRollsBackCell(string fault)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int id = await SeedAsync(database);
        var harness = new Harness(database);
        GradeCorrectionRequest request = await harness.CaptureAsync(id);
        int audits;
        await using (Pencil2DbContext seed = database.Open())
        {
            audits = await seed.AuditLog.CountAsync();
            string trigger = fault == "abort"
                ? "CREATE TRIGGER fail_grade_audit BEFORE INSERT ON audit_log WHEN NEW.entity_type='GradeRecord' BEGIN SELECT RAISE(ABORT, 'audit-failed'); END;"
                : "CREATE TRIGGER remove_grade_audit AFTER INSERT ON audit_log WHEN NEW.entity_type='GradeRecord' BEGIN DELETE FROM audit_log WHERE id=NEW.id; END;";
            await seed.Database.ExecuteSqlRawAsync(trigger);
        }
        Exception? failure = await Record.ExceptionAsync(() => harness.CorrectAsync(request));
        if (fault == "abort")
        {
            Assert.IsType<DbUpdateException>(failure);
        }
        else
        {
            Assert.IsType<InvalidOperationException>(failure);
        }
        await AssertUnchangedAsync(harness, id, audits);
    }

    [Theory]
    [InlineData("forged-original")]
    [InlineData("extra-audit")]
    [InlineData("session-at-commit")]
    public async Task UnconfirmedEffectsAndFinalSessionChangesRollBackEverything(string attack)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int id = await SeedAsync(database);
        var harness = new Harness(database);
        GradeCorrectionRequest request = await harness.CaptureAsync(id);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        int audits = await check.AuditLog.CountAsync();
        using PendingCorrection pending = harness.Execution.Prepare(GradeCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        Exception? failure = await Record.ExceptionAsync(() => confirmed.ExecuteAsync(ct => harness.Unit.ExecuteAsync(async token =>
        {
            if (attack == "forged-original")
            {
                await using DbContextLease lease = harness.Scope.Lease();
                GradeRecord row = await lease.Context.Grades.SingleAsync(g => g.Id == id, token);
                row.TeacherName = "Forged";
                lease.Context.Entry(row).Property(g => g.TeacherName).OriginalValue = "Forged";
            }
            if (attack == "extra-audit")
            {
                await using DbContextLease lease = harness.Scope.Lease();
                lease.Context.AuditLog.Add(new Pencil2.Infrastructure.Audit.AuditLogEntry
                { EntityType = "GradeRecord", EntityId = id.ToString(System.Globalization.CultureInfo.InvariantCulture), Reason = "Extra" });
            }
            await harness.Service.CorrectHistoricalGradeAsync(request, token);
            if (attack == "session-at-commit")
            {
                harness.Actor.CorrectionStamp = new(1, 2, Year);
            }
        }, ct)));
        if (attack == "session-at-commit")
        {
            Assert.IsType<InvalidOperationException>(failure);
        }
        else
        {
            Assert.IsType<BusinessRuleException>(failure);
        }
        await AssertUnchangedAsync(harness, id, audits);
    }

    [Fact]
    public async Task StaleSnapshotAndConfirmationReplayAreRejected()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int id = await SeedAsync(database);
        var harness = new Harness(database);
        GradeCorrectionRequest request = await harness.CaptureAsync(id);
        await using (Pencil2DbContext seed = database.Open())
        {
            await seed.Grades.Where(g => g.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.SourceFileName, "changed.xlsx"));
        }
        await Assert.ThrowsAsync<BusinessRuleException>(() => harness.CorrectAsync(request));
        GradeCorrectionRequest fresh = await harness.CaptureAsync(id);
        using PendingCorrection pending = harness.Execution.Prepare(GradeCorrection.For(fresh, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(fresh.Reason);
        await confirmed.ExecuteAsync(ct => harness.Service.CorrectHistoricalGradeAsync(fresh, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(ct => harness.Service.CorrectHistoricalGradeAsync(fresh, ct)));
    }

    [Fact]
    public async Task OrdinaryHistoricalSaveAndNoPlanWriteRemainDenied()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int id = await SeedAsync(database);
        var harness = new Harness(database);
        GradeCorrectionRequest request = await harness.CaptureAsync(id);
        await Assert.ThrowsAsync<BusinessRuleException>(() => harness.Service.SaveAsync(new GradeRecord
        { Id = id, SchoolYear = Year, CycleCode = Cycle, StudentCode = "S1", Subject = "Math EXAM1", Grade = 16 }));
        using PendingCorrection pending = harness.Execution.Prepare(GradeCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(async ct =>
        {
            await using Pencil2DbContext context = harness.Factory.CreateDbContext();
            (await context.Grades.SingleAsync(g => g.Id == id, ct)).Grade = 19;
            await context.SaveChangesAsync(ct);
        }));
    }

    [Fact]
    public async Task CaughtNestedFailureRollsBackItsSavepointAndAllowsUnrelatedOuterCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int id = await SeedAsync(database);
        var harness = new Harness(database);
        GradeCorrectionRequest request = await harness.CaptureAsync(id);
        await using (Pencil2DbContext seed = database.Open())
        {
            await seed.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER remove_grade_audit AFTER INSERT ON audit_log WHEN NEW.entity_type='GradeRecord' BEGIN DELETE FROM audit_log WHERE id=NEW.id; END;");
        }
        await harness.Unit.ExecuteAsync(async ct =>
        {
            using PendingCorrection pending = harness.Execution.Prepare(GradeCorrection.For(request, Cycle));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(
                token => harness.Service.CorrectHistoricalGradeAsync(request, token), ct));
            await using DbContextLease lease = harness.Scope.Lease();
            lease.Context.Cycles.Add(new Pencil2.Domain.Lookups.Cycle { Code = "outer", LabelAr = "Outer" });
            await lease.Context.SaveChangesAsync(ct);
        });
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Assert.Equal(10, (await check.Grades.SingleAsync(g => g.Id == id)).Grade);
        Assert.True(await check.Cycles.AnyAsync(c => c.Code == "outer"));
        Assert.False(await check.AuditLog.AnyAsync(a => a.Reason == request.Reason));
    }

    [Theory]
    [InlineData("payload")]        // proposed value differs from the confirmed payload
    [InlineData("target")]         // different grade record targeted
    [InlineData("reason")]         // different stated reason
    [InlineData("year")]           // different historical data school year
    [InlineData("session-switch")] // confirmation invalidated after prepare (context generation)
    [InlineData("actor")]          // a different actor after confirmation
    [InlineData("cycle")]          // request names another cycle than the session
    public async Task MismatchedConfirmationIsRefusedAndLeavesTheRecordIntact(string mutation)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int id = await SeedAsync(database);
        var harness = new Harness(database);

        GradeCorrectionRequest request = await harness.CaptureAsync(id);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        int audits = await check.AuditLog.CountAsync();

        using PendingCorrection pending = harness.Execution.Prepare(GradeCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        GradeCorrectionRequest attempted = mutation switch
        {
            "payload" => request with { ProposedGrade = 17.5 },
            "target" => request with { GradeId = id + 1000 },
            "reason" => request with { Reason = "tampered reason" },
            "year" => request with { SchoolYear = "2024/2025" },
            "cycle" => request with { CycleCode = "collegial" },
            _ => request,
        };
        if (mutation == "session-switch")
        {
            harness.Actor.CorrectionStamp = new(1, 2, Year);
        }
        else if (mutation == "actor")
        {
            harness.Actor.Current = new(99, Cycle, new HashSet<string> { Roles.Directeur });
        }

        Exception? failure = await Record.ExceptionAsync(
            () => confirmed.ExecuteAsync(ct => harness.Service.CorrectHistoricalGradeAsync(attempted, ct)));
        if (mutation == "cycle")
        {
            Assert.IsType<BusinessRuleException>(failure);
        }
        else
        {
            Assert.IsType<InvalidOperationException>(failure);
        }
        await AssertUnchangedAsync(harness, id, audits);
    }

    [Fact]
    public async Task DirectAdapterCallWithAbsentOrInvalidConfirmationIsRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int id = await SeedAsync(database);
        var harness = new Harness(database);

        GradeCorrectionRequest request = await harness.CaptureAsync(id);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        int audits = await check.AuditLog.CountAsync();

        var store = new EfGradeCorrectionStore(harness.Scope, harness.Unit);

        // Absent confirmation: the adapter must fail closed on its own.
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CorrectAsync(request));

        // Invalid confirmation: confirmed for a different payload than the adapter call.
        using PendingCorrection pending =
            harness.Execution.Prepare(GradeCorrection.For(request with { ProposedGrade = 18 }, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => confirmed.ExecuteAsync(ct => store.CorrectAsync(request, ct)));

        await AssertUnchangedAsync(harness, id, audits);
    }
}
