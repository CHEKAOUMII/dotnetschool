using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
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
    private static readonly DateTime SeedTimestamp = new(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTimeOffset ClockStart = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] ExpectedDocumentKeys = ["Cert", "Photo", "cert", "photo"];

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class TickingClock : TimeProvider
    {
        private readonly TimeSpan _step;
        private readonly List<DateTimeOffset> _reads = new();
        private DateTimeOffset _now;

        public TickingClock(DateTimeOffset initial, TimeSpan step)
        {
            _now = initial;
            _step = step;
        }

        public List<DateTimeOffset> Reads => _reads;

        public override DateTimeOffset GetUtcNow()
        {
            DateTimeOffset current = _now;
            _reads.Add(current);
            _now = _now.Add(_step);
            return current;
        }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class HookClock : TimeProvider
    {
        private readonly TimeProvider _inner;

        public HookClock(TimeProvider inner) => _inner = inner;

        public Action? OnRead { get; set; }

        public override DateTimeOffset GetUtcNow()
        {
            OnRead?.Invoke();
            return _inner.GetUtcNow();
        }

        public override TimeZoneInfo LocalTimeZone => _inner.LocalTimeZone;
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
        public Harness(ImportBatchTestDatabase database, bool closed = false, TimeProvider? clock = null)
        {
            Clock = clock ?? new FixedClock(ClockStart);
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
            StudentFileCorrectionSnapshot? snapshot = await Store.ReadSnapshotAsync(
                studentCode, Year, Cycle, docKey);
            Assert.NotNull(snapshot);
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

    private static Pencil2DbContextFactory CreateSeedFactory(ImportBatchTestDatabase database) =>
        new(
            database.DbPath,
            () => (byte[])database.Key.Clone(),
            true,
            new FixedClock(new DateTimeOffset(2024, 9, 1, 8, 0, 0, TimeSpan.Zero)),
            new TestCurrentUser());

    private static async Task<(int StudentId, int FileId)> SeedAsync(
        ImportBatchTestDatabase database, string docKey = "bac_cert", bool isPresent = false)
    {
        await using Pencil2DbContext seed = CreateSeedFactory(database).CreateDbContext();
        AddSectionCatalog(seed);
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
            CreatedAt = SeedTimestamp,
            UpdatedAt = SeedTimestamp,
        };
        seed.StudentFiles.Add(file);
        await seed.SaveChangesAsync();

        Assert.Equal(SeedTimestamp, file.CreatedAt);
        Assert.Equal(SeedTimestamp, file.UpdatedAt);
        return (student.Id, file.Id);
    }

    private static void AddSectionCatalog(Pencil2DbContext seed)
    {
        seed.EducationLevels.Add(new Pencil2.Domain.Lookups.EducationLevel
        {
            LevelCode = "3APIC",
            CycleCode = Cycle,
            LabelAr = "Third level",
        });
        seed.Sections.Add(new Pencil2.Domain.Lookups.Section
        {
            SectionCode = "3APIC-1",
            CycleCode = Cycle,
            SchoolYear = Year,
            LevelCode = "3APIC",
        });
    }

    private static async Task<int> SeedPriorAuditAsync(
        ImportBatchTestDatabase database, int fileId, string reason)
    {
        await using Pencil2DbContext seed = CreateSeedFactory(database).CreateDbContext();
        var prior = new AuditLogEntry
        {
            UtcAt = SeedTimestamp.AddDays(-1),
            ActorUserId = 1,
            Action = AuditAction.Created,
            EntityType = nameof(StudentFile),
            EntityId = fileId.ToString(CultureInfo.InvariantCulture),
            CycleCode = Cycle,
            Reason = reason,
            AfterJson = "{\"seeded\":true}",
        };
        seed.AuditLog.Add(prior);
        await seed.SaveChangesAsync();
        return prior.Id;
    }

    private static string CorrectionReason(StudentFileCorrectionRequest request) =>
        $"تصحيح تاريخي {request.SchoolYear} (student_file.update): {request.Reason.Trim()}";

    private static string CreatedSnapshot(
        int id, int studentId, string docKey, bool isPresent, DateTime createdAt, DateTime updatedAt)
    {
        var values = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["CreatedAt"] = createdAt,
            ["CycleCode"] = Cycle,
            ["DeletedAt"] = (DateTime?)null,
            ["DocKey"] = docKey,
            ["Id"] = id,
            ["IsPresent"] = isPresent,
            ["SchoolYear"] = Year,
            ["StudentId"] = studentId,
            ["UpdatedAt"] = updatedAt,
        };
        return JsonSerializer.Serialize(values);
    }

    private static (string Before, string After) UpdatedSnapshot(
        int id, bool beforePresent, bool afterPresent, DateTime beforeUpdated, DateTime afterUpdated)
    {
        var before = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["Id"] = id,
            ["IsPresent"] = beforePresent,
        };
        var after = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["Id"] = id,
            ["IsPresent"] = afterPresent,
        };

        if (afterUpdated != beforeUpdated)
        {
            before["UpdatedAt"] = beforeUpdated;
            after["UpdatedAt"] = afterUpdated;
        }

        return (JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingCellCorrectionPersistsExactRowAndAutomaticAudit(bool closedYear)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int fileId) = await SeedAsync(database);
        var harness = new Harness(database, closed: closedYear);

        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);
        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.Equal(studentId, row.StudentId);
        Assert.Equal("bac_cert", row.DocKey);
        Assert.True(row.IsPresent);
        Assert.Equal(Year, row.SchoolYear);
        Assert.Equal(Cycle, row.CycleCode);
        Assert.Equal(SeedTimestamp, row.CreatedAt);
        Assert.Equal(ClockStart.UtcDateTime, row.UpdatedAt);
        Assert.Null(row.DeletedAt);

        List<AuditLogEntry> audits = await check.AuditLog
            .Where(a => a.EntityType == nameof(StudentFile)
                && a.EntityId == fileId.ToString(CultureInfo.InvariantCulture))
            .OrderBy(a => a.Id)
            .ToListAsync();
        Assert.Equal(2, audits.Count);
        AuditLogEntry audit = Assert.Single(audits, candidate => candidate.Reason == CorrectionReason(request));
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(nameof(StudentFile), audit.EntityType);
        Assert.Equal(fileId.ToString(CultureInfo.InvariantCulture), audit.EntityId);
        Assert.Equal(AuditAction.Updated, audit.Action);
        Assert.Equal(row.UpdatedAt, audit.UtcAt);

        (string expectedBefore, string expectedAfter) = UpdatedSnapshot(
            fileId, beforePresent: false, afterPresent: true,
            beforeUpdated: SeedTimestamp, afterUpdated: row.UpdatedAt);
        Assert.Equal(expectedBefore, audit.BeforeJson);
        Assert.Equal(expectedAfter, audit.AfterJson);

        using JsonDocument beforeDoc = JsonDocument.Parse(audit.BeforeJson!);
        using JsonDocument afterDoc = JsonDocument.Parse(audit.AfterJson!);
        Assert.False(beforeDoc.RootElement.GetProperty(nameof(StudentFile.IsPresent)).GetBoolean());
        Assert.True(afterDoc.RootElement.GetProperty(nameof(StudentFile.IsPresent)).GetBoolean());
    }

    [Fact]
    public async Task MissingLiveCellAdditionPersistsExactGeneratedIdAndAutomaticAudit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);

        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "birth_cert", proposedIsPresent: true);
        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(
            f => f.StudentId == studentId && f.DocKey == "birth_cert");
        Assert.True(row.Id > 0);
        Assert.True(row.IsPresent);
        Assert.Equal(ClockStart.UtcDateTime, row.CreatedAt);
        Assert.Equal(ClockStart.UtcDateTime, row.UpdatedAt);
        Assert.Null(row.DeletedAt);

        AuditLogEntry audit = Assert.Single(
            await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(nameof(StudentFile), audit.EntityType);
        Assert.Equal(row.Id.ToString(CultureInfo.InvariantCulture), audit.EntityId);
        Assert.Equal(AuditAction.Created, audit.Action);
        Assert.Null(audit.BeforeJson);
        Assert.Equal(row.CreatedAt, audit.UtcAt);
        Assert.Equal(
            CreatedSnapshot(row.Id, studentId, "birth_cert", true, row.CreatedAt, row.UpdatedAt),
            audit.AfterJson);

        using JsonDocument afterDoc = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal(row.Id, afterDoc.RootElement.GetProperty(nameof(StudentFile.Id)).GetInt32());
        Assert.Equal(studentId, afterDoc.RootElement.GetProperty(nameof(StudentFile.StudentId)).GetInt32());
        Assert.Equal("birth_cert", afterDoc.RootElement.GetProperty(nameof(StudentFile.DocKey)).GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TickingClockOnEveryReadKeepsExactRowAndAutomaticAuditForUpdateAndCreate(bool create)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int existingFileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var clock = new TickingClock(ClockStart, TimeSpan.FromSeconds(2));
        var harness = new Harness(database, clock: clock);

        StudentFile row;
        AuditLogEntry audit;
        StudentFileCorrectionRequest request;
        if (create)
        {
            request = await harness.CaptureAsync("S123", "birth_cert", proposedIsPresent: true, reason: "Ticking clock create");
            await harness.CorrectAsync(request);

            await using Pencil2DbContext check = harness.Factory.CreateDbContext();
            row = await check.StudentFiles.SingleAsync(
                f => f.StudentId == studentId && f.DocKey == "birth_cert");
            audit = Assert.Single(
                await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
            Assert.True(row.Id > 0);
            Assert.Equal(audit.UtcAt, row.CreatedAt);
            Assert.Equal(audit.UtcAt, row.UpdatedAt);
            Assert.Null(audit.BeforeJson);
            Assert.Equal(CreatedSnapshot(row.Id, studentId, "birth_cert", true, row.CreatedAt, row.UpdatedAt), audit.AfterJson);
        }
        else
        {
            request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true, reason: "Ticking clock update");
            await harness.CorrectAsync(request);

            await using Pencil2DbContext check = harness.Factory.CreateDbContext();
            row = await check.StudentFiles.SingleAsync(f => f.Id == existingFileId);
            audit = Assert.Single(
                await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
            Assert.Equal(existingFileId, row.Id);
            Assert.Equal(SeedTimestamp, row.CreatedAt);
            Assert.Equal(audit.UtcAt, row.UpdatedAt);
            (string expectedBefore, string expectedAfter) = UpdatedSnapshot(
                existingFileId, beforePresent: false, afterPresent: true,
                beforeUpdated: SeedTimestamp, afterUpdated: row.UpdatedAt);
            Assert.Equal(expectedBefore, audit.BeforeJson);
            Assert.Equal(expectedAfter, audit.AfterJson);
        }

        Assert.True(clock.Reads.Count > 1);
        Assert.Contains(clock.Reads, read => read.UtcDateTime == audit.UtcAt);
        Assert.True(audit.UtcAt > clock.Reads[0].UtcDateTime);
    }

    [Fact]
    public async Task SecondLegitimateCorrectionUnderConstantIdenticalClockUsesExactChangedShape()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database, clock: new FixedClock(ClockStart));

        StudentFileCorrectionRequest first = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);
        await harness.CorrectAsync(first);
        StudentFileCorrectionRequest second = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: false);
        await harness.CorrectAsync(second);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.Equal(studentId, row.StudentId);
        Assert.False(row.IsPresent);
        Assert.Equal(SeedTimestamp, row.CreatedAt);
        Assert.Equal(ClockStart.UtcDateTime, row.UpdatedAt);

        List<AuditLogEntry> audits = await check.AuditLog
            .Where(a => a.EntityType == nameof(StudentFile)
                && a.EntityId == fileId.ToString(CultureInfo.InvariantCulture))
            .OrderBy(a => a.Id)
            .ToListAsync();
        Assert.Equal(3, audits.Count);
        List<AuditLogEntry> corrections = audits
            .Where(candidate => candidate.Reason == CorrectionReason(first))
            .ToList();
        Assert.Equal(2, corrections.Count);

        (string firstBefore, string firstAfter) = UpdatedSnapshot(
            fileId, beforePresent: false, afterPresent: true,
            beforeUpdated: SeedTimestamp, afterUpdated: ClockStart.UtcDateTime);
        Assert.Equal(firstBefore, corrections[0].BeforeJson);
        Assert.Equal(firstAfter, corrections[0].AfterJson);

        (string secondBefore, string secondAfter) = UpdatedSnapshot(
            fileId, beforePresent: true, afterPresent: false,
            beforeUpdated: ClockStart.UtcDateTime, afterUpdated: ClockStart.UtcDateTime);
        Assert.Equal(secondBefore, corrections[1].BeforeJson);
        Assert.Equal(secondAfter, corrections[1].AfterJson);
        Assert.DoesNotContain("UpdatedAt", corrections[1].AfterJson!, StringComparison.Ordinal);
        Assert.Equal(ClockStart.UtcDateTime, corrections[0].UtcAt);
        Assert.Equal(ClockStart.UtcDateTime, corrections[1].UtcAt);
    }

    [Fact]
    public async Task HostileSqlAndReloadBeforeCompletionCannotRedefineExpectations()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var hookClock = new HookClock(new FixedClock(ClockStart));
        var harness = new Harness(database, clock: hookClock);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        bool hostileReached = false;
        hookClock.OnRead = () =>
        {
            if (hostileReached || !harness.Scope.HasActiveUnit)
            {
                return;
            }

            using DbContextLease lease = harness.Scope.Lease();
            Pencil2DbContext context = lease.Context;
            EntityEntry<StudentFile>? entry = context.ChangeTracker.Entries<StudentFile>()
                .SingleOrDefault(candidate => candidate.Entity.Id == fileId);
            bool auditPending = context.ChangeTracker.Entries<AuditLogEntry>()
                .Any(candidate => candidate.State == EntityState.Added);
            if (entry is null || !auditPending)
            {
                return;
            }

            context.Database.ExecuteSqlRaw(
                "UPDATE student_files SET is_present = 0, updated_at = {0} WHERE id = {1}",
                new object[] { UtcTextValueConverter.ToText(ClockStart.UtcDateTime.AddMinutes(-5)), fileId });
            entry.Reload();
            hostileReached = true;
        };

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.CorrectAsync(request));

        Assert.True(hostileReached, "The hostile SQL+Reload phase must be reached before completion.");
        Assert.Contains("persisted student file", exception.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(row.IsPresent);
        Assert.Equal(SeedTimestamp, row.CreatedAt);
        Assert.Equal(SeedTimestamp, row.UpdatedAt);
        Assert.Null(row.DeletedAt);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
    }

    [Fact]
    public async Task PostCompletionAuditPayloadTamperRollsBackCorrection()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);

                    await using DbContextLease lease = harness.Scope.Lease();
                    int changed = await lease.Context.Database.ExecuteSqlRawAsync(
                        "UPDATE audit_log SET after_json = {0} WHERE entity_type = {1} AND entity_id = {2} AND reason = {3}",
                        new object[]
                        {
                            "{\"forged\":true}",
                            nameof(StudentFile),
                            fileId.ToString(CultureInfo.InvariantCulture),
                            CorrectionReason(request),
                        },
                        token);
                    Assert.Equal(1, changed);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("persisted audit entry changed", exception.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(row.IsPresent);
        Assert.Equal(SeedTimestamp, row.UpdatedAt);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
    }

    [Fact]
    public async Task PostCompletionAuditTimestampTamperRollsBackCorrection()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);

                    await using DbContextLease lease = harness.Scope.Lease();
                    int changed = await lease.Context.Database.ExecuteSqlRawAsync(
                        "UPDATE audit_log SET utc_at = {0} WHERE entity_type = {1} AND entity_id = {2} AND reason = {3}",
                        new object[]
                        {
                            UtcTextValueConverter.ToText(ClockStart.UtcDateTime.AddMinutes(-5)),
                            nameof(StudentFile),
                            fileId.ToString(CultureInfo.InvariantCulture),
                            CorrectionReason(request),
                        },
                        token);
                    Assert.Equal(1, changed);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("persisted audit entry changed", exception.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(row.IsPresent);
        Assert.Equal(SeedTimestamp, row.UpdatedAt);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
    }

    [Fact]
    public async Task PostCompletionExtraAuditRowRollsBackCorrection()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);

                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlRawAsync(
                        "INSERT INTO audit_log (utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, before_json, after_json, reason) " +
                        "VALUES ({0}, {1}, {2}, {3}, {4}, {5}, null, {6}, {7})",
                        new object[]
                        {
                            UtcTextValueConverter.ToText(ClockStart.UtcDateTime.AddMinutes(-5)),
                            7L,
                            AuditAction.Updated.ToString(),
                            nameof(StudentFile),
                            fileId.ToString(CultureInfo.InvariantCulture),
                            Cycle,
                            "{\"forged\":true}",
                            "Hostile extra audit",
                        },
                        token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("extra or missing audit", exception.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(row.IsPresent);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == "Hostile extra audit").ToListAsync());
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
    }

    [Fact]
    public async Task PostCompletionExtraFileRowRollsBackCorrection()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);

                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlRawAsync(
                        "INSERT INTO student_files (student_id, doc_key, is_present, school_year, cycle_code, created_at, updated_at, deleted_at) " +
                        "VALUES ({0}, {1}, 1, {2}, {3}, {4}, {5}, null)",
                        new object[]
                        {
                            studentId,
                            "hostile_extra",
                            Year,
                            Cycle,
                            UtcTextValueConverter.ToText(ClockStart.UtcDateTime),
                            UtcTextValueConverter.ToText(ClockStart.UtcDateTime),
                        },
                        token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("unpermitted student file", exception.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(row.IsPresent);
        Assert.Empty(await check.StudentFiles.Where(f => f.DocKey == "hostile_extra").ToListAsync());
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
    }

    [Fact]
    public async Task PostCompletionPriorAuditReplacementWithSameCountRollsBackCorrection()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        int priorAuditId = await SeedPriorAuditAsync(database, fileId, "Prior original audit");
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);

                    await using DbContextLease lease = harness.Scope.Lease();
                    int deleted = await lease.Context.Database.ExecuteSqlRawAsync(
                        "DELETE FROM audit_log WHERE id = {0}",
                        new object[] { priorAuditId },
                        token);
                    Assert.Equal(1, deleted);
                    await lease.Context.Database.ExecuteSqlRawAsync(
                        "INSERT INTO audit_log (utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, before_json, after_json, reason) " +
                        "VALUES ({0}, {1}, {2}, {3}, {4}, {5}, null, {6}, {7})",
                        new object[]
                        {
                            UtcTextValueConverter.ToText(SeedTimestamp.AddDays(-1)),
                            999L,
                            AuditAction.Created.ToString(),
                            nameof(StudentFile),
                            fileId.ToString(CultureInfo.InvariantCulture),
                            Cycle,
                            "{\"forged\":true}",
                            "Replacement prior audit",
                        },
                        token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("prior audit log entry", exception.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(row.IsPresent);
        AuditLogEntry prior = await check.AuditLog.SingleAsync(a => a.Id == priorAuditId);
        Assert.Equal("Prior original audit", prior.Reason);
        Assert.Equal("{\"seeded\":true}", prior.AfterJson);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == "Replacement prior audit").ToListAsync());
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
    }

    [Fact]
    public async Task NestedSavepointPreservesCallerWorkAndAllowsRetryThroughOuterCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);
        StudentFileCorrectionRequest stale = request with { ExpectedStateHash = "STALE_STATE_HASH" };

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        await confirmed.ExecuteAsync(async ct =>
        {
            await harness.Unit.ExecuteAsync(async token =>
            {
                await using (DbContextLease lease = harness.Scope.Lease())
                {
                    await lease.Context.Database.ExecuteSqlRawAsync(
                        "INSERT INTO audit_log (utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, reason) " +
                        "VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6})",
                        new object[]
                        {
                            UtcTextValueConverter.ToText(ClockStart.UtcDateTime.AddYears(-1)),
                            99L,
                            AuditAction.Updated.ToString(),
                            "CallerWork",
                            "caller",
                            Cycle,
                            "Pre-existing caller work",
                        },
                        token);
                }

                BusinessRuleException staleEx = await Assert.ThrowsAsync<BusinessRuleException>(
                    () => harness.Store.CorrectAsync(stale, token));
                Assert.Equal("CONCURRENT_CHANGE", staleEx.Code);

                await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);
            }, ct);
        });

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.True(row.IsPresent);
        AuditLogEntry caller = Assert.Single(
            await check.AuditLog.Where(a => a.EntityType == "CallerWork").ToListAsync());
        Assert.Equal("Pre-existing caller work", caller.Reason);
        Assert.Single(await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
    }

    [Fact]
    public async Task ForgedOriginalValuesOnTrackedTargetRefusedBeforeMutation()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await using DbContextLease lease = harness.Scope.Lease();
                    StudentFile tracked = await lease.Context.StudentFiles.SingleAsync(f => f.Id == fileId, token);
                    lease.Context.Entry(tracked).OriginalValues[nameof(StudentFile.IsPresent)] = true;
                    hostileReached = true;
                    await harness.Commands.CorrectHistoricalStudentFileAsync(request, token);
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("pending changes", exception.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(row.IsPresent);
        Assert.Equal(SeedTimestamp, row.UpdatedAt);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
    }

    [Fact]
    public async Task UnrelatedPendingChangesRefusedWithoutDetachingCallerWork()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await using DbContextLease lease = harness.Scope.Lease();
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
        Assert.Contains("pending changes", exception.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(row.IsPresent);
        Assert.Null(await check.Students.SingleOrDefaultAsync(s => s.Code == "UNRELATED_PENDING"));
    }

    [Theory]
    [InlineData(false, AcademicWriteGuardErrorCodes.NonCurrentYear)]
    [InlineData(true, AcademicWriteGuardErrorCodes.YearClosed)]
    public async Task OrdinarySaveWithoutCorrectionRefusedOnHistoricalYear(bool closedYear, string expectedCode)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database, closed: closedYear);

        BusinessRuleException exception = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.Repo.SetDocumentStatusAsync("S123", Year, Cycle, "bac_cert", true));

        Assert.Equal(expectedCode, exception.Code);
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(row.IsPresent);
        Assert.Empty(await check.AuditLog.Where(a => a.Action == AuditAction.Updated).ToListAsync());
    }

    [Fact]
    public async Task CurrentFutureAndMalformedYearsRefusedByDirectStore()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        BusinessRuleException current = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.Store.CorrectAsync(request with { SchoolYear = "2026/2027" }));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, current.Code);

        BusinessRuleException future = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.Store.CorrectAsync(request with { SchoolYear = "2027/2028" }));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, future.Code);

        await Assert.ThrowsAsync<ArgumentException>(
            () => harness.Store.CorrectAsync(request with { SchoolYear = "2024-2025" }));
    }

    [Fact]
    public async Task WrongActorYearCycleRolesReplayAndNoConfirmationRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Commands.CorrectHistoricalStudentFileAsync(request));

        harness.Actor.Current = new ActorContext(7, Cycle, new HashSet<string> { Roles.Specialiste });
        Assert.Throws<AuthorizationException>(
            () => harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle)));
        harness.Actor.Current = new ActorContext(7, Cycle, new HashSet<string> { Roles.Directeur });

        harness.Actor.CorrectionStamp = new CorrectionSessionStamp(1, 1, "2023/2024");
        Assert.Throws<InvalidOperationException>(
            () => harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle)));
        harness.Actor.CorrectionStamp = new CorrectionSessionStamp(1, 1, Year);

        harness.Actor.Current = new ActorContext(7, "collegial", new HashSet<string> { Roles.Directeur });
        Assert.Throws<InvalidOperationException>(
            () => harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle)));
        harness.Actor.Current = new ActorContext(7, Cycle, new HashSet<string> { Roles.Directeur });

        using (PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle)))
        {
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            harness.Actor.Current = new ActorContext(8, Cycle, new HashSet<string> { Roles.Directeur });
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => confirmed.ExecuteAsync(ct => harness.Commands.CorrectHistoricalStudentFileAsync(request, ct)));
            harness.Actor.Current = new ActorContext(7, Cycle, new HashSet<string> { Roles.Directeur });
        }

        using PendingCorrection replayPending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection replayConfirmed = replayPending.Confirm(request.Reason);
        await replayConfirmed.ExecuteAsync(
            ct => harness.Commands.CorrectHistoricalStudentFileAsync(request, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => replayConfirmed.ExecuteAsync(ct => harness.Commands.CorrectHistoricalStudentFileAsync(request, ct)));

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile row = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.True(row.IsPresent);
        Assert.Single(await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
    }

    [Fact]
    public async Task DirectStudentFileWriteUnderConfirmationWithoutPlanRefused()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int fileId) = await SeedAsync(database, "bac_cert", isPresent: false);
        var harness = new Harness(database);
        StudentFileCorrectionRequest request = await harness.CaptureAsync("S123", "bac_cert", proposedIsPresent: true);

        using PendingCorrection pending = harness.Execution.Prepare(StudentFileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        BusinessRuleException exception = await Assert.ThrowsAsync<BusinessRuleException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await using DbContextLease lease = harness.Scope.Lease();
                StudentFile row = await lease.Context.StudentFiles.SingleAsync(f => f.Id == fileId, ct);
                row.IsPresent = true;
                hostileReached = true;
                await lease.Context.SaveChangesAsync(ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, exception.Code);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentFile saved = await check.StudentFiles.SingleAsync(f => f.Id == fileId);
        Assert.False(saved.IsPresent);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
    }

    [Fact]
    public async Task SoftDeletedCellKeysAreIgnoredAsAbsentAndPreservedOnCreate()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int studentId;
        int deletedFileId;

        await using (Pencil2DbContext seed = CreateSeedFactory(database).CreateDbContext())
        {
            AddSectionCatalog(seed);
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
            studentId = student.Id;

            var deleted = new StudentFile
            {
                StudentId = student.Id,
                DocKey = "medical_record",
                IsPresent = false,
                SchoolYear = Year,
                CycleCode = Cycle,
                CreatedAt = SeedTimestamp,
                UpdatedAt = SeedTimestamp,
                DeletedAt = SeedTimestamp.AddDays(2),
            };
            seed.StudentFiles.AddRange(
                deleted,
                new StudentFile
                {
                    StudentId = student.Id,
                    DocKey = "photo",
                    IsPresent = true,
                    SchoolYear = Year,
                    CycleCode = Cycle,
                    CreatedAt = SeedTimestamp,
                    UpdatedAt = SeedTimestamp,
                },
                new StudentFile
                {
                    StudentId = student.Id,
                    DocKey = "Photo",
                    IsPresent = true,
                    SchoolYear = Year,
                    CycleCode = Cycle,
                    CreatedAt = SeedTimestamp,
                    UpdatedAt = SeedTimestamp,
                },
                new StudentFile
                {
                    StudentId = student.Id,
                    DocKey = "cert",
                    IsPresent = true,
                    SchoolYear = Year,
                    CycleCode = Cycle,
                    CreatedAt = SeedTimestamp,
                    UpdatedAt = SeedTimestamp,
                },
                new StudentFile
                {
                    StudentId = student.Id,
                    DocKey = "Cert",
                    IsPresent = true,
                    SchoolYear = Year,
                    CycleCode = Cycle,
                    CreatedAt = SeedTimestamp,
                    UpdatedAt = SeedTimestamp,
                });
            await seed.SaveChangesAsync();
            deletedFileId = deleted.Id;
        }

        var harness = new Harness(database);
        IReadOnlyList<string> initialKeys = await harness.Store.ListPersistedDocKeysAsync(Year, Cycle);
        Assert.Equal(ExpectedDocumentKeys, initialKeys);

        StudentFileCorrectionSnapshot? snapshot = await harness.Store.ReadSnapshotAsync(
            "S123", Year, Cycle, "medical_record");
        Assert.NotNull(snapshot);
        Assert.False(snapshot.Exists);
        Assert.Null(snapshot.Id);
        Assert.Null(snapshot.IsPresent);
        Assert.Null(snapshot.UpdatedAt);

        var request = new StudentFileCorrectionRequest(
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
        StudentFile deletedRow = await check.StudentFiles.IgnoreQueryFilters()
            .SingleAsync(f => f.Id == deletedFileId);
        Assert.Equal(SeedTimestamp, deletedRow.CreatedAt);
        Assert.Equal(SeedTimestamp, deletedRow.UpdatedAt);
        Assert.Equal(SeedTimestamp.AddDays(2), deletedRow.DeletedAt);
        Assert.False(deletedRow.IsPresent);

        StudentFile liveRow = await check.StudentFiles
            .SingleAsync(f => f.StudentId == studentId && f.DocKey == "medical_record");
        Assert.NotEqual(deletedFileId, liveRow.Id);
        Assert.True(liveRow.IsPresent);
        Assert.Null(liveRow.DeletedAt);
        Assert.Equal(ClockStart.UtcDateTime, liveRow.CreatedAt);
        Assert.Equal(ClockStart.UtcDateTime, liveRow.UpdatedAt);

        AuditLogEntry audit = Assert.Single(
            await check.AuditLog.Where(a => a.Reason == CorrectionReason(request)).ToListAsync());
        Assert.Equal(liveRow.Id.ToString(CultureInfo.InvariantCulture), audit.EntityId);
        Assert.Equal(AuditAction.Created, audit.Action);
        Assert.Equal(
            CreatedSnapshot(liveRow.Id, studentId, "medical_record", true, liveRow.CreatedAt, liveRow.UpdatedAt),
            audit.AfterJson);

        IReadOnlyList<string> keysAfter = await harness.Store.ListPersistedDocKeysAsync(Year, Cycle);
        Assert.Equal(5, keysAfter.Count);
        Assert.Contains("medical_record", keysAfter, StringComparer.Ordinal);
    }
}
