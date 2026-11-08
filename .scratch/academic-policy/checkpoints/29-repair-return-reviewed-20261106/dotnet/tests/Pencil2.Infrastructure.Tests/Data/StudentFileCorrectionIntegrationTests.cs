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
    private const string Year = "2024/2025";
    private const string Cycle = "qualifiant";
    private static readonly string[] ExpectedDocumentKeys = ["Cert", "Photo", "cert", "photo"];

    private sealed class TickingClock : TimeProvider
    {
        private DateTimeOffset _now;
        private readonly TimeSpan _step;

        public TickingClock(DateTimeOffset? initial = null, TimeSpan? step = null)
        {
            _now = initial ?? new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
            _step = step ?? TimeSpan.FromSeconds(1);
        }

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);

        public override DateTimeOffset GetUtcNow()
        {
            DateTimeOffset current = _now;
            _now = _now.Add(_step);
            return current;
        }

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
        public Harness(ImportBatchTestDatabase database, bool closed = false, TimeProvider? clock = null)
        {
            Clock = clock ?? new TickingClock();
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
            Store = new EfStudentFileCorrectionStore(Scope, Unit, Clock);
            Repo = new EfStudentRepository(Factory, ambient: Scope);
            Guard = new AcademicWriteGuard(Actor, () => calendar, Clock);
            Commands = new StudentCommandService(
                Repo,
                Actor,
                Unit,
                Guard,
                Clock,
                Store);
        }

        public TimeProvider Clock { get; }
        public Session Actor { get; } = new();
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public EfStudentFileCorrectionStore Store { get; }
        public EfStudentRepository Repo { get; }
        public AcademicWriteGuard Guard { get; }
        public StudentCommandService Commands { get; }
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
            await confirmed.ExecuteAsync(ct => Commands.CorrectHistoricalStudentFileAsync(request, ct));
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
            Status = StudentStatus.Active,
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
            CreatedAt = new DateTime(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc),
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
        Assert.Equal(new DateTime(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc), row.CreatedAt);
        Assert.NotEqual(default, row.UpdatedAt);

        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == $"تصحيح تاريخي {Year} (student_file.update): {request.Reason}").ToListAsync());
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(nameof(StudentFile), audit.EntityType);
        Assert.Equal(fileId.ToString(CultureInfo.InvariantCulture), audit.EntityId);
        Assert.Equal(AuditAction.Updated, audit.Action);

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
        Assert.NotEqual(default, newFile.CreatedAt);
        Assert.NotEqual(default, newFile.UpdatedAt);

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
    public async Task MovingClockAdvancingOnEveryGetUtcNowTestBothCreateAndUpdate()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int existingFileId) = await SeedAsync(database, "doc_existing", isPresent: false);

        var tickingClock = new TickingClock(new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero), TimeSpan.FromSeconds(2));
        var harness = new Harness(database, clock: tickingClock);

        // 1. Update existing cell with ticking clock
        StudentFileCorrectionRequest updateReq = await harness.CaptureAsync("S123", "doc_existing", proposedIsPresent: true, reason: "Ticking clock update");
        await harness.CorrectAsync(updateReq);

        await using Pencil2DbContext check1 = harness.Factory.CreateDbContext();
        StudentFile updatedRow = await check1.StudentFiles.SingleAsync(f => f.Id == existingFileId);
        Assert.True(updatedRow.IsPresent);

        AuditLogEntry updateAudit = await check1.AuditLog.SingleAsync(a => a.EntityId == existingFileId.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(AuditAction.Updated, updateAudit.Action);
        Assert.NotNull(updateAudit.BeforeJson);
        Assert.NotNull(updateAudit.AfterJson);

        // 2. Add missing cell with ticking clock
        StudentFileCorrectionRequest createReq = await harness.CaptureAsync("S123", "doc_created", proposedIsPresent: true, reason: "Ticking clock create");
        await harness.CorrectAsync(createReq);

        await using Pencil2DbContext check2 = harness.Factory.CreateDbContext();
        StudentFile createdRow = await check2.StudentFiles.SingleAsync(f => f.DocKey == "doc_created");
        Assert.True(createdRow.Id > 0);
        Assert.True(createdRow.IsPresent);

        AuditLogEntry createAudit = await check2.AuditLog.SingleAsync(a => a.EntityId == createdRow.Id.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(AuditAction.Created, createAudit.Action);
        Assert.Null(createAudit.BeforeJson);
        Assert.NotNull(createAudit.AfterJson);
    }

    [Fact]
    public async Task ListPersistedDocKeysAsyncExecutesQueryAndSortsOrdinalInMemory()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await using (Pencil2DbContext seed = database.Open())
        {
            var s1 = new Student { Code = "S1", FullName = "Student 1", SchoolYear = Year, CycleCode = Cycle };
            var s2 = new Student { Code = "S2", FullName = "Student 2", SchoolYear = Year, CycleCode = Cycle };
            seed.Students.AddRange(s1, s2);
            await seed.SaveChangesAsync();

            seed.StudentFiles.AddRange(
                new StudentFile { StudentId = s1.Id, DocKey = "photo", SchoolYear = Year, CycleCode = Cycle },
                new StudentFile { StudentId = s2.Id, DocKey = "photo", SchoolYear = Year, CycleCode = Cycle },
                new StudentFile { StudentId = s1.Id, DocKey = "Photo", SchoolYear = Year, CycleCode = Cycle },
                new StudentFile { StudentId = s1.Id, DocKey = "cert", SchoolYear = Year, CycleCode = Cycle },
                new StudentFile { StudentId = s2.Id, DocKey = "Cert", SchoolYear = Year, CycleCode = Cycle },
                new StudentFile { StudentId = s1.Id, DocKey = "other_cycle_doc", SchoolYear = Year, CycleCode = "collegial" });
            await seed.SaveChangesAsync();
        }

        var harness = new Harness(database);
        IReadOnlyList<string> keys = await harness.Store.ListPersistedDocKeysAsync(Year, Cycle);

        Assert.Equal(4, keys.Count);
        Assert.Equal(ExpectedDocumentKeys, keys);
    }

    [Fact]
    public async Task StaleTrackerOrForgedOriginalsRejectedBeforeMutation()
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
                    await using DbContextLease lease = harness.Scope.Lease();
                    // Pre-attach the student file with forged original value
                    StudentFile trackedFile = await lease.Context.StudentFiles.SingleAsync(f => f.Id == fileId, token);
                    lease.Context.Entry(trackedFile).OriginalValues[nameof(StudentFile.IsPresent)] = true;

                    hostileReached = true;
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);
                }, ct);
            });
        });

        Assert.True(hostileReached);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile file = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(file.IsPresent);
    }

    [Fact]
    public async Task UnrelatedPendingChangesInTrackerRefusedWithoutDetaching()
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
                    await using DbContextLease lease = harness.Scope.Lease();
                    // Add unrelated pending entity
                    lease.Context.Students.Add(new Student
                    {
                        Code = "UNRELATED_PENDING",
                        FullName = "Unrelated",
                        SchoolYear = Year,
                        CycleCode = Cycle,
                    });

                    hostileReached = true;
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("pending", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PreExistingDeletedRowPreservedAndDoesNotBlockNewCellOrCorrection()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int studentId;
        int deletedFileId;
        await using (Pencil2DbContext seed = database.Open())
        {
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
            studentId = student.Id;

            var deletedFile = new StudentFile
            {
                StudentId = student.Id,
                DocKey = "medical_record",
                IsPresent = false,
                SchoolYear = Year,
                CycleCode = Cycle,
                CreatedAt = new DateTime(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2024, 9, 2, 8, 0, 0, DateTimeKind.Utc),
                DeletedAt = new DateTime(2024, 9, 3, 8, 0, 0, DateTimeKind.Utc),
            };
            seed.StudentFiles.Add(deletedFile);
            await seed.SaveChangesAsync();
            deletedFileId = deletedFile.Id;
        }

        var harness = new Harness(database);

        // Snapshot of absent live cell for medical_record
        StudentFileCorrectionSnapshot? snapshot = await harness.Store.ReadSnapshotAsync("S123", Year, Cycle, "medical_record");
        Assert.NotNull(snapshot);
        Assert.False(snapshot.Exists);

        StudentFileCorrectionRequest request = new(
            snapshot.StudentId,
            snapshot.StudentCode,
            snapshot.SchoolYear,
            snapshot.CycleCode,
            snapshot.DocKey,
            ProposedIsPresent: true,
            ExpectedUpdatedAt: null,
            snapshot.StateHash,
            "Re-add cell preserving historical soft deleted row");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        // 1. Soft-deleted row is preserved
        StudentFile softDeleted = await check.StudentFiles.IgnoreQueryFilters().SingleAsync(f => f.Id == deletedFileId);
        Assert.NotNull(softDeleted.DeletedAt);
        Assert.Equal(new DateTime(2024, 9, 3, 8, 0, 0, DateTimeKind.Utc), softDeleted.DeletedAt);

        // 2. New live cell exists
        StudentFile liveCell = await check.StudentFiles.SingleAsync(f => f.StudentId == studentId && f.DocKey == "medical_record");
        Assert.NotEqual(deletedFileId, liveCell.Id);
        Assert.True(liveCell.IsPresent);
        Assert.Null(liveCell.DeletedAt);
    }

    [Fact]
    public async Task SqlPlusReloadTamperCannotRedefineExpectations()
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
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);

                    // Parameterized raw SQL tampering and Reload to simulate out-of-band mutation
                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlRawAsync(
                        "UPDATE students SET section = {0} WHERE id = {1}",
                        new object[] { "TAMPERED_SECTION", studentId },
                        token);
                    await lease.Context.Entry(await lease.Context.Students.SingleAsync(s => s.Id == studentId, token)).ReloadAsync(token);

                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Student s = await check.Students.SingleAsync(s => s.Id == studentId);
        Assert.Equal("3APIC-1", s.Section);
    }

    [Fact]
    public async Task ExtraCellOrExtraAuditAfterCompletionRejectedAtFinalCommit()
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
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);

                    // Insert extra audit row for target entity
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
    public async Task SameCountPriorAuditReplacementRejectedAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);

        // Pre-seed an initial audit for fileId
        await using (Pencil2DbContext seed = database.Open())
        {
            seed.AuditLog.Add(new AuditLogEntry
            {
                UtcAt = new DateTime(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                ActorUserId = 1,
                Action = AuditAction.Created,
                EntityType = "StudentFile",
                EntityId = fileId.ToString(CultureInfo.InvariantCulture),
                CycleCode = Cycle,
                Reason = "Initial creation",
            });
            await seed.SaveChangesAsync();
        }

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
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);

                    // Replace the prior audit with another one (keeping same count)
                    await using DbContextLease lease = harness.Scope.Lease();
                    string fileIdParam = fileId.ToString(CultureInfo.InvariantCulture);
                    await lease.Context.Database.ExecuteSqlRawAsync(
                        "UPDATE audit_log SET reason = {0} WHERE entity_id = {1} AND action = 1",
                        new object[] { "TAMPERED_PRIOR_REASON", fileIdParam },
                        token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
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
                        () => confirmedFail.ExecuteAsync(t => harness.Commands.CorrectHistoricalStudentFileAsync(requestInvalid, t)));
                }

                // 3. Retry with valid request succeeds inside outer unit
                await harness.Commands.CorrectHistoricalStudentFileAsync(requestValid, token);
            }, ct);
        });

        await using Pencil2DbContext verify = harness.Factory.CreateDbContext();
        Student callerStudent = await verify.Students.SingleAsync(s => s.Code == "S999");
        Assert.NotNull(callerStudent);

        StudentFile correctedFile = await verify.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.True(correctedFile.IsPresent);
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

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Commands.CorrectHistoricalStudentFileAsync(request));

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await confirmed.ExecuteAsync(ct => harness.Commands.CorrectHistoricalStudentFileAsync(request, ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(ct => harness.Commands.CorrectHistoricalStudentFileAsync(request, ct)));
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
}
