using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class StudentFileCorrectionIntegrationTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "qualifiant";

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now;

        public Clock(DateTimeOffset? initial = null)
        {
            _now = initial ?? new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        }

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);

        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Admin });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, Year);
    }

    private sealed class ClosedCalendar : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => schoolYear == Year;
    }

    private sealed class Harness
    {
        public Harness(ImportBatchTestDatabase database, bool closed = false, Clock? clock = null)
        {
            Clock = clock ?? new Clock();
            ISchoolYearCalendarSnapshot calendar = closed
                ? new ClosedCalendar()
                : PermissiveSchoolYearCalendarSnapshot.Instance;
            Factory = new Pencil2DbContextFactory(
                database.DbPath,
                () => (byte[])database.Key.Clone(),
                true,
                Clock,
                new TestCurrentUser(),
                snapshotAccessor: () => calendar);
            Scope = new AmbientDbScope(Factory);
            Unit = new EfUnitOfWork(Scope);
            Store = new EfStudentFileCorrectionStore(Scope, Unit);
            Repo = new EfStudentRepository(Factory, ambient: Scope);
            Guard = new AcademicWriteGuard(Actor, calendar, Clock);
        }

        public Clock Clock { get; }
        public Session Actor { get; } = new();
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public EfStudentFileCorrectionStore Store { get; }
        public EfStudentRepository Repo { get; }
        public AcademicWriteGuard Guard { get; }
        public CorrectionExecution Execution => new(Actor, Clock);

        public async Task<StudentFileCorrectionRequest> CaptureAsync(
            string studentCode, string docKey, bool proposedIsPresent, string reason = "Verified administrative correction")
        {
            StudentFileCorrectionSnapshot snapshot = (await Store.ReadSnapshotAsync(
                studentCode, Year, Cycle, docKey))!;
            return new StudentFileCorrectionRequest(
                snapshot.StudentId,
                snapshot.StudentCode,
                snapshot.SchoolYear,
                snapshot.CycleCode,
                snapshot.DocKey,
                proposedIsPresent,
                snapshot.UpdatedAt,
                snapshot.StateHash,
                reason);
        }

        public async Task CorrectAsync(StudentFileCorrectionRequest request)
        {
            using PendingCorrection pending = Execution.Prepare(StudentFileCorrection.For(request, Cycle));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            await confirmed.ExecuteAsync(ct => Store.CorrectAsync(request, ct));
        }
    }

    private static async Task<(int studentId, int fileId)> SeedAsync(
        ImportBatchTestDatabase database, string docKey = "bac_cert", bool isPresent = false)
    {
        await using Pencil2DbContext seed = database.Open();
        var student = new Student
        {
            Code = "S123",
            FullName = "Fatima Zahra",
            SchoolYear = Year,
            CycleCode = Cycle,
            Section = "3APIC-1",
        };
        seed.Students.Add(student);
        await seed.SaveChangesAsync();

        var file = new StudentFile
        {
            StudentId = student.Id,
            DocKey = docKey,
            IsPresent = isPresent,
            SchoolYear = Year,
            CycleCode = Cycle,
            CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
        };
        seed.StudentFiles.Add(file);
        await seed.SaveChangesAsync();

        return (student.Id, file.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingCellCorrectionPersistsExactRowAndAutomaticAudit(bool closedYear)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database, closed: closedYear);

        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);
        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.True(row.IsPresent);
        Assert.Equal(new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc), row.CreatedAt);
        Assert.Equal(new DateTime(2026, 11, 5, 12, 0, 0, DateTimeKind.Utc), row.UpdatedAt);

        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == $"تصحيح تاريخي {Year} (student_file.update): {request.Reason}").ToListAsync());
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(nameof(StudentFile), audit.EntityType);
        Assert.Equal(fileId.ToString(CultureInfo.InvariantCulture), audit.EntityId);
        Assert.Equal(AuditAction.Updated, audit.Action);
        Assert.Equal(new DateTime(2026, 11, 5, 12, 0, 0, DateTimeKind.Utc), audit.UtcAt);

        Assert.NotNull(audit.BeforeJson);
        Assert.NotNull(audit.AfterJson);
        using JsonDocument beforeDoc = JsonDocument.Parse(audit.BeforeJson);
        using JsonDocument afterDoc = JsonDocument.Parse(audit.AfterJson);
        Assert.False(beforeDoc.RootElement.GetProperty(nameof(StudentFile.IsPresent)).GetBoolean());
        Assert.True(afterDoc.RootElement.GetProperty(nameof(StudentFile.IsPresent)).GetBoolean());
    }

    [Fact]
    public async Task MissingLiveCellAdditionPersistsExactRowWithGeneratedKeyAndAutoAudit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);

        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "birth_cert", proposedIsPresent: true);
        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile newFile = await check.StudentFiles.SingleAsync(f => f.StudentId == studentId && f.DocKey == "birth_cert");
        Assert.True(newFile.Id > 0);
        Assert.True(newFile.IsPresent);
        Assert.Equal(new DateTime(2026, 11, 5, 12, 0, 0, DateTimeKind.Utc), newFile.CreatedAt);
        Assert.Equal(new DateTime(2026, 11, 5, 12, 0, 0, DateTimeKind.Utc), newFile.UpdatedAt);

        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == $"تصحيح تاريخي {Year} (student_file.update): {request.Reason}").ToListAsync());
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(nameof(StudentFile), audit.EntityType);
        Assert.Equal(newFile.Id.ToString(CultureInfo.InvariantCulture), audit.EntityId);
        Assert.Equal(AuditAction.Created, audit.Action);
        Assert.Null(audit.BeforeJson);
        Assert.NotNull(audit.AfterJson);
    }

    [Fact]
    public async Task OrdinarySaveWithoutCorrectionRefusedOnHistoricalYear()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database, closed: true);

        await Assert.ThrowsAnyAsync<BusinessRuleException>(async () =>
        {
            await harness.Repo.SetDocumentStatusAsync("S123", Year, Cycle, "bac_cert", true);
        });
    }

    [Fact]
    public async Task UnconfirmedOrReplayedCorrectionRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);

        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Store.CorrectAsync(request));

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await confirmed.ExecuteAsync(ct => harness.Store.CorrectAsync(request, ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(ct => harness.Store.CorrectAsync(request, ct)));
    }

    [Fact]
    public async Task StaleStateHashAndForgedOriginalsRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);

        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        StudentFileCorrectionRequest forgedRequest = request with { ExpectedStateHash = "FORGED_HASH" };
        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(forgedRequest, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(forgedRequest.Reason);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(ct => harness.Store.CorrectAsync(forgedRequest, ct)));
    }

    [Fact]
    public async Task WrongActorOrCapabilityOrCycleRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);

        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        // Teacher role has StudentFilesWrite but lacks YearReopen
        harness.Actor.Current = new ActorContext(7, Cycle, new HashSet<string> { Roles.Teacher });
        Assert.Throws<AuthorizationException>(() => harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle)));

        // Cycle mismatch
        harness.Actor.Current = new ActorContext(7, "collegial", new HashSet<string> { Roles.Admin });
        harness.Actor.CorrectionStamp = new CorrectionSessionStamp(1, 1, Year);
        Assert.Throws<InvalidOperationException>(() => harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle)));
    }

    [Fact]
    public async Task SavepointRollbackPreservesCallerWorkAndAllowsRetry()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);

        StudentFileCorrectionRequest requestValid = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);
        StudentFileCorrectionRequest requestInvalid = requestValid with { ExpectedStateHash = "STALE_HASH" };

        using PendingCorrection pendingRetry = harness.Execution.Prepare(StudentFileCorrection.For(requestValid, Cycle));
        using ConfirmedCorrection confirmedRetry = pendingRetry.Confirm(requestValid.Reason);

        await confirmedRetry.ExecuteAsync(async ct =>
        {
            await harness.Unit.ExecuteAsync(async token =>
            {
                // 1. Caller pre-existing work inside the outer unit
                await using (DbContextLease lease = harness.Scope.Lease())
                {
                    lease.Context.Students.Add(new Student
                    {
                        Code = "S999",
                        FullName = "Pre-existing Caller Student",
                        SchoolYear = Year,
                        CycleCode = Cycle,
                        Section = "3APIC-1",
                    });
                    await lease.Context.SaveChangesAsync(token);
                }

                // 2. Failed attempt inside savepoint
                using (PendingCorrection pendingFail = harness.Execution.Prepare(StudentFileCorrection.For(requestInvalid, Cycle)))
                {
                    using ConfirmedCorrection confirmedFail = pendingFail.Confirm(requestInvalid.Reason);
                    await Assert.ThrowsAsync<InvalidOperationException>(
                        () => confirmedFail.ExecuteAsync(t => harness.Store.CorrectAsync(requestInvalid, t)));
                }

                // 3. Retry with valid request succeeds inside outer unit
                await harness.Store.CorrectAsync(requestValid, token);
            }, ct);
        });

        await using Pencil2DbContext verify = harness.Factory.CreateDbContext();
        Student callerStudent = await verify.Students.SingleAsync(s => s.Code == "S999");
        Assert.NotNull(callerStudent);

        StudentFile correctedFile = await verify.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.True(correctedFile.IsPresent);
    }

    [Fact]
    public async Task ExtraAuditOrExtraEntityRejectedAndRolledBack()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);

        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        bool hostileReached = false;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);

                    // Parameterized SQL injection of extra audit row
                    await using DbContextLease lease = harness.Scope.Lease();
                    string fileIdParam = fileId.ToString(CultureInfo.InvariantCulture);
                    await lease.Context.Database.ExecuteSqlRawAsync(
                        "INSERT INTO audit_log (utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, reason) " +
                        "VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6})",
                        new object[] { "2026-11-05 12:00:00", 7, 2, "StudentFile", fileIdParam, Cycle, "Hostile extra audit" },
                        token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext verify = harness.Factory.CreateDbContext();
        StudentFile file = await verify.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(file.IsPresent);
        Assert.Empty(await verify.AuditLog.ToListAsync());
    }

    [Fact]
    public async Task MovingClockAndGeneratedIdTest()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);

        harness.Clock.Advance(TimeSpan.FromHours(3));
        DateTime expectedWriteTime = harness.Clock.GetUtcNow().UtcDateTime;

        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "doc_new", proposedIsPresent: true);
        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile createdFile = await check.StudentFiles.SingleAsync(f => f.DocKey == "doc_new");
        Assert.True(createdFile.Id > 0);
        Assert.Equal(expectedWriteTime, createdFile.CreatedAt);
        Assert.Equal(expectedWriteTime, createdFile.UpdatedAt);

        AuditLogEntry audit = await check.AuditLog.SingleAsync(a => a.EntityId == createdFile.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(expectedWriteTime, audit.UtcAt);
        Assert.Equal(createdFile.Id.ToString(CultureInfo.InvariantCulture), audit.EntityId);
    }

    [Fact]
    public async Task HostileSqlTamperingDetectedBeforeCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);

        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        bool hostileReached = false;
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);

                    // Parameterized hostile SQL tampering with is_present before final commit
                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlRawAsync(
                        "UPDATE student_files SET is_present = {0} WHERE id = {1}",
                        new object[] { false, fileId },
                        token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile file = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(file.IsPresent);
    }
}
