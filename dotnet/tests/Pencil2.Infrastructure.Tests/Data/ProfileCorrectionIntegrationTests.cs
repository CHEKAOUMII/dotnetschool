using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Profile;
using Pencil2.Domain.Common;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ProfileCorrectionIntegrationTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "qualifiant";

    private sealed class FixedClock : TimeProvider
    {
        private DateTimeOffset _now;

        public FixedClock(DateTimeOffset? initial = null)
        {
            _now = initial ?? new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        }

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);

        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class AdvancingClock : TimeProvider
    {
        private DateTimeOffset _now;
        private readonly TimeSpan _step;

        public AdvancingClock(DateTimeOffset? initial = null, TimeSpan? step = null)
        {
            _now = initial ?? new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
            _step = step ?? TimeSpan.FromMilliseconds(15);
        }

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
            Clock = clock ?? new FixedClock();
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
            Store = new EfProfileCorrectionStore(Scope, Unit, Clock);
            Repo = new EfProfileRepository(Factory, Scope);
            Guard = new AcademicWriteGuard(Actor, calendar, Clock);
            Service = new ProfileTabService(Repo, Actor, Guard, Store, Unit, Clock);
        }

        public TimeProvider Clock { get; }
        public Session Actor { get; } = new();
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public EfProfileCorrectionStore Store { get; }
        public EfProfileRepository Repo { get; }
        public AcademicWriteGuard Guard { get; }
        public ProfileTabService Service { get; }
        public CorrectionExecution Execution => new(Actor, Clock);

        public async Task<ProfileCorrectionRequest> CaptureAsync(
            string studentCode, string tabKey, string proposedJson)
        {
            ProfileCorrectionSnapshot snapshot = (await Service.GetTabCorrectionSnapshotAsync(
                studentCode, Year, Cycle, tabKey))!;
            ProfileTabSanitizer.Sanitize(tabKey, proposedJson, out string sanitized);
            return new ProfileCorrectionRequest(
                snapshot.StudentId,
                snapshot.StudentCode,
                snapshot.SchoolYear,
                snapshot.CycleCode,
                snapshot.TabKey,
                snapshot.UpdatedAt,
                snapshot.StateHash,
                sanitized,
                "Verified administrative correction");
        }

        public async Task CorrectAsync(ProfileCorrectionRequest request)
        {
            using PendingCorrection pending = Execution.Prepare(ProfileCorrection.For(request, Cycle));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            await confirmed.ExecuteAsync(ct => Service.CorrectHistoricalTabAsync(request, ct));
        }
    }

    private static async Task<(int studentId, int profileId)> SeedAsync(
        ImportBatchTestDatabase database, string tabKey = "economic", string dataJson = "{\"family_size\":3}")
    {
        await using Pencil2DbContext seed = database.Open();
        AddSectionCatalog(seed);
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

        var profile = new StudentProfileData
        {
            StudentId = student.Id,
            StudentCode = student.Code,
            SchoolYear = Year,
            CycleCode = Cycle,
            TabKey = tabKey,
            DataJson = dataJson,
            UpdatedBy = "initial_seed",
            CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
        };
        seed.StudentProfileData.Add(profile);
        await seed.SaveChangesAsync();

        return (student.Id, profile.Id);
    }

    private static void AddSectionCatalog(Pencil2DbContext seed)
    {
        seed.EducationLevels.Add(new Pencil2.Domain.Lookups.EducationLevel
        {
            LevelCode = "3APIC", CycleCode = Cycle, LabelAr = "Third level",
        });
        seed.Sections.Add(new Pencil2.Domain.Lookups.Section
        {
            SectionCode = "3APIC-1", CycleCode = Cycle, SchoolYear = Year, LevelCode = "3APIC",
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenAndClosedYearCorrectionPersistsExactRowAndAudit(bool closedYear)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int profileId) = await SeedAsync(database);
        var harness = new Harness(database, closed: closedYear);

        string proposedJson = "{\"family_size\":5,\"notes\":\"Reviewed family situation\"}";
        ProfileCorrectionRequest request = await harness.CaptureAsync("S123", "economic", proposedJson);

        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentProfileData row = await check.StudentProfileData.SingleAsync(r => r.Id == profileId);
        Assert.Equal(request.ProposedDataJson, row.DataJson);
        Assert.Equal("7", row.UpdatedBy);

        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal("StudentProfileData", audit.EntityType);
        Assert.Equal($"{studentId}:economic", audit.EntityId);
        Assert.Equal(row.UpdatedAt, audit.UtcAt);

        // Privacy check: raw notes/payloads MUST NOT appear in audit JSON
        Assert.DoesNotContain("Reviewed family situation", audit.BeforeJson!, StringComparison.Ordinal);
        Assert.DoesNotContain("Reviewed family situation", audit.AfterJson!, StringComparison.Ordinal);
        Assert.DoesNotContain("family_size", audit.BeforeJson!, StringComparison.Ordinal);
        Assert.DoesNotContain("family_size", audit.AfterJson!, StringComparison.Ordinal);

        using JsonDocument beforeDoc = JsonDocument.Parse(audit.BeforeJson!);
        using JsonDocument afterDoc = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal("profile.tab.update", beforeDoc.RootElement.GetProperty("operation").GetString());
        Assert.Equal("profile.tab.update", afterDoc.RootElement.GetProperty("operation").GetString());
        Assert.NotNull(afterDoc.RootElement.GetProperty("sanitizedJsonHash").GetString());

        // Truthful hash check: after stateHash equals live fingerprint
        string expectedFingerprint = ProfileCorrection.Fingerprint(row);
        Assert.Equal(expectedFingerprint, afterDoc.RootElement.GetProperty("stateHash").GetString());
        Assert.Equal(row.UpdatedAt, afterDoc.RootElement.GetProperty("updatedAt").GetDateTime());
    }

    [Fact]
    public async Task DeliberateCreationOfMissedTabSucceedsAtomicallyWithTruthfulGeneratedIdentityHash()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database, "economic");
        var harness = new Harness(database);

        // "health" tab was not seeded - genuine missed tab
        ProfileCorrectionSnapshot? snapshot = await harness.Service.GetTabCorrectionSnapshotAsync(
            "S123", Year, Cycle, "health");
        Assert.NotNull(snapshot);
        Assert.False(snapshot.Exists);
        Assert.Null(snapshot.DataJson);

        string proposedHealth = "{\"health_gen\":\"good\"}";
        ProfileTabSanitizer.Sanitize("health", proposedHealth, out string sanitized);
        var request = new ProfileCorrectionRequest(
            snapshot.StudentId,
            snapshot.StudentCode,
            snapshot.SchoolYear,
            snapshot.CycleCode,
            snapshot.TabKey,
            snapshot.UpdatedAt,
            snapshot.StateHash,
            sanitized,
            "Creating missed health tab");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentProfileData created = await check.StudentProfileData.SingleAsync(
            r => r.StudentCode == "S123" && r.TabKey == "health");
        Assert.Equal(sanitized, created.DataJson);
        Assert.Equal(studentId, created.StudentId);
        Assert.True(created.Id > 0, "Generated identity must be positive.");
        Assert.Equal("7", created.UpdatedBy);
        Assert.True(created.CreatedAt <= created.UpdatedAt);

        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
        Assert.Equal(AuditAction.Created, audit.Action);
        Assert.Equal(created.UpdatedAt, audit.UtcAt);

        // Audit evidence MUST correspond to the ACTUAL generated identity and state hash
        using JsonDocument afterDoc = JsonDocument.Parse(audit.AfterJson!);
        string expectedFingerprint = ProfileCorrection.Fingerprint(created);
        Assert.Equal(expectedFingerprint, afterDoc.RootElement.GetProperty("stateHash").GetString());
        Assert.Equal(created.UpdatedAt, afterDoc.RootElement.GetProperty("updatedAt").GetDateTime());
    }

    [Fact]
    public async Task AdvancingClockPerCallAndInterSaveSucceedsWithTruthfulFingerprintForUpdate()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int profileId) = await SeedAsync(database, "economic");
        var advancingClock = new AdvancingClock(step: TimeSpan.FromMilliseconds(25));
        var harness = new Harness(database, clock: advancingClock);

        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":8}");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentProfileData row = await check.StudentProfileData.SingleAsync(r => r.Id == profileId);
        Assert.Equal(request.ProposedDataJson, row.DataJson);

        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
        using JsonDocument afterDoc = JsonDocument.Parse(audit.AfterJson!);
        string expectedFingerprint = ProfileCorrection.Fingerprint(row);

        Assert.Equal(expectedFingerprint, afterDoc.RootElement.GetProperty("stateHash").GetString());
        Assert.Equal(row.UpdatedAt, afterDoc.RootElement.GetProperty("updatedAt").GetDateTime());
    }

    [Fact]
    public async Task AdvancingClockPerCallAndInterSaveSucceedsWithTruthfulFingerprintForCreate()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database, "economic");
        var advancingClock = new AdvancingClock(step: TimeSpan.FromMilliseconds(25));
        var harness = new Harness(database, clock: advancingClock);

        ProfileCorrectionSnapshot snapshot = (await harness.Service.GetTabCorrectionSnapshotAsync(
            "S123", Year, Cycle, "social"))!;
        ProfileTabSanitizer.Sanitize("social", "{\"housing\":\"good\"}", out string sanitized);
        var request = new ProfileCorrectionRequest(
            snapshot.StudentId,
            snapshot.StudentCode,
            snapshot.SchoolYear,
            snapshot.CycleCode,
            snapshot.TabKey,
            snapshot.UpdatedAt,
            snapshot.StateHash,
            sanitized,
            "Advancing clock missed social tab create");

        await harness.CorrectAsync(request);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentProfileData created = await check.StudentProfileData.SingleAsync(
            r => r.StudentCode == "S123" && r.TabKey == "social");
        Assert.True(created.Id > 0);
        Assert.True(created.CreatedAt <= created.UpdatedAt);

        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
        using JsonDocument afterDoc = JsonDocument.Parse(audit.AfterJson!);
        string expectedFingerprint = ProfileCorrection.Fingerprint(created);

        Assert.Equal(expectedFingerprint, afterDoc.RootElement.GetProperty("stateHash").GetString());
        Assert.Equal(created.UpdatedAt, afterDoc.RootElement.GetProperty("updatedAt").GetDateTime());
    }

    [Fact]
    public async Task PreExistingDeletedTabPreservedConsistentlyWithoutFalseFailure()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int profileId) = await SeedAsync(database, "economic");

        // Seed a pre-existing soft-deleted tab for the same student
        await using (Pencil2DbContext seed = database.Open())
        {
            seed.StudentProfileData.Add(new StudentProfileData
            {
                StudentId = studentId,
                StudentCode = "S123",
                SchoolYear = Year,
                CycleCode = Cycle,
                TabKey = "social",
                DataJson = "{\"housing\":\"old_deleted\"}",
                UpdatedBy = "initial_seed",
                CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                DeletedAt = new DateTime(2025, 10, 1, 8, 0, 0, DateTimeKind.Utc),
            });
            await seed.SaveChangesAsync();
        }

        var harness = new Harness(database);
        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":6}");

        // Pre-existing deleted tab must be preserved and must NOT cause false scope failures
        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = harness.Factory.CreateDbContext();
        StudentProfileData updatedEconomic = await verify.StudentProfileData.SingleAsync(r => r.Id == profileId);
        Assert.Equal(request.ProposedDataJson, updatedEconomic.DataJson);

        StudentProfileData softDeletedSocial = await verify.StudentProfileData
            .IgnoreQueryFilters().SingleAsync(r => r.StudentCode == "S123" && r.TabKey == "social");
        Assert.NotNull(softDeletedSocial.DeletedAt);
        Assert.Equal(new DateTime(2025, 10, 1, 8, 0, 0, DateTimeKind.Utc), softDeletedSocial.DeletedAt);
    }

    [Fact]
    public async Task FinalCommitReReadsAndRejectsDatabaseTamper()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int profileId) = await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":7}");

        using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            // Confirmation remains active THROUGH the unit commit
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);

                    // Hostile SQL tamper within the active ambient connection/transaction
                    await using DbContextLease lease = harness.Scope.Lease();
                    const string hostilePayload = "{\"tampered\":true}";
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE student_profile_data SET data_json = {hostilePayload} WHERE id = {profileId}", token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached, "Hostile tamper must be reached before final commit verification.");
        Assert.Contains("persisted profile tab changed", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Independent post-rollback checks
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        StudentProfileData row = await check.StudentProfileData.SingleAsync(r => r.Id == profileId);
        Assert.Equal("{\"family_size\":3}", row.DataJson);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
    }

    [Theory]
    [InlineData("UPDATE students SET status = {0} WHERE id = {1}", "inactive")]
    [InlineData("UPDATE students SET deleted_at = {0} WHERE id = {1}", "2026-11-06T08:00:00.000Z")]
    public async Task EnrollmentMutationAfterProfileCorrectionRefusesFinalCommitAndRollsBack(string hostileSql, string changedValue)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int profileId) = await SeedAsync(database);
        var harness = new Harness(database);
        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":7}");
        using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool mutationReached = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(async ct =>
        {
            await harness.Unit.ExecuteAsync(async token =>
            {
                await harness.Service.CorrectHistoricalTabAsync(request, token);
                await using DbContextLease lease = harness.Scope.Lease();
                Student student = await lease.Context.Students.SingleAsync(s => s.Id == studentId, token);
                int affected = await lease.Context.Database.ExecuteSqlRawAsync(
                    hostileSql, [changedValue, studentId], token);
                Assert.Equal(1, affected);
                await lease.Context.Entry(student).ReloadAsync(token);
                Assert.Equal(EntityState.Unchanged, lease.Context.Entry(student).State);
                mutationReached = true;
            }, ct);
        }));

        Assert.True(mutationReached, "The correction must complete before testing the final enrollment gate.");
        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Student restored = await check.Students.IgnoreQueryFilters().SingleAsync(s => s.Id == studentId);
        Assert.Equal(StudentStatus.Active, restored.Status);
        Assert.Null(restored.DeletedAt);
        Assert.Equal("{\"family_size\":3}", (await check.StudentProfileData.SingleAsync(p => p.Id == profileId)).DataJson);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
    }

    [Fact]
    public async Task EnrollmentMutationBeforeCompletionRefusesWithoutProfileOrAuditEffects()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int profileId) = await SeedAsync(database);
        await using (Pencil2DbContext seed = database.Open())
        {
            // The profile Phase 1 update tampers with enrollment inside the
            // same transaction, before the completion gate re-reads the
            // linked annual Student baseline.
            await seed.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER tamper_student_status BEFORE UPDATE ON student_profile_data " +
                "BEGIN UPDATE students SET status = 'inactive' WHERE id = NEW.student_id; END;");
        }

        var harness = new Harness(database);
        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":7}");

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.CorrectAsync(request));
        Assert.Contains("student", ex.Message, StringComparison.OrdinalIgnoreCase);

        await using Pencil2DbContext check = harness.Factory.CreateDbContext();
        Student restored = await check.Students.IgnoreQueryFilters().SingleAsync(s => s.Id == studentId);
        Assert.Equal(StudentStatus.Active, restored.Status);
        Assert.Null(restored.DeletedAt);
        Assert.Equal("{\"family_size\":3}", (await check.StudentProfileData.SingleAsync(p => p.Id == profileId)).DataJson);
        Assert.Empty(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
    }

    [Fact]
    public async Task PersistedActorAndStampTamperRejectsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int profileId) = await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":9}");

        using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);

                    // Tamper with updated_by scalar to an unauthorized actor
                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE student_profile_data SET updated_by = {"9999"} WHERE id = {profileId}", token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("persisted profile tab changed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuditPayloadUpdatedAtTamperRejectsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int profileId) = await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":8}");

        using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);

                    // Tamper with audit_log after_json
                    await using DbContextLease lease = harness.Scope.Lease();
                    string targetEntityId = $"{studentId.ToString(CultureInfo.InvariantCulture)}:economic";
                    const string tamperedAfterJson = "{\"operation\":\"profile.tab.update\",\"forged\":true}";
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE audit_log SET after_json = {tamperedAfterJson} WHERE entity_type = {"StudentProfileData"} AND entity_id = {targetEntityId}", token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("persisted profile audit changed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OtherTabTamperOfScalarOwnerKeyOrDeletionRejectsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database, "economic");

        int socialId;
        await using (Pencil2DbContext seed = database.Open())
        {
            var social = new StudentProfileData
            {
                StudentId = studentId,
                StudentCode = "S123",
                SchoolYear = Year,
                CycleCode = Cycle,
                TabKey = "social",
                DataJson = "{\"housing\":\"standard\"}",
                UpdatedBy = "initial_seed",
                CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            };
            seed.StudentProfileData.Add(social);
            seed.Students.Add(new Student
            {
                Id = 9999, Code = "S9999", FullName = "Unreviewed student",
                SchoolYear = Year, CycleCode = Cycle, Section = "3APIC-1",
            });
            await seed.SaveChangesAsync();
            socialId = social.Id;
        }

        var harness = new Harness(database);
        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":7}");

        using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);

                    // Hostile tampering of other tab scalar: student_id altered
                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE student_profile_data SET student_id = {9999} WHERE id = {socialId}", token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("unpermitted profile tab changed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RiskSnapshotCreationOrTamperRejectsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":7}");

        using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);

                    // Hostile SQL creates an unauthorized risk snapshot during correction
                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO student_risk_snapshot (student_id, student_code, school_year, risk_score, risk_level, updated_by, created_at, updated_at)
                        VALUES ({studentId}, {"S123"}, {Year}, {85}, {"High"}, {"hostile"}, {"2026-11-05T12:00:00.000Z"}, {"2026-11-05T12:00:00.000Z"})
                        """, token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("risk snapshot was created", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PriorAuditReplacementWithSameCountRejectsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database);

        int priorAuditId;
        await using (Pencil2DbContext seed = database.Open())
        {
            var prior = new AuditLogEntry
            {
                UtcAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                ActorUserId = 1,
                Action = AuditAction.Created,
                EntityType = "StudentProfileData",
                EntityId = $"{studentId}:economic",
                CycleCode = Cycle,
                Reason = "Prior original audit",
                BeforeJson = null,
                AfterJson = "{\"operation\":\"profile.tab.create\"}",
            };
            seed.AuditLog.Add(prior);
            await seed.SaveChangesAsync();
            priorAuditId = prior.Id;
        }

        var harness = new Harness(database);
        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":6}");

        using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);

                    // Hostile tamper replaces prior audit entry while preserving exact count
                    await using DbContextLease lease = harness.Scope.Lease();
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync(
                        $"DELETE FROM audit_log WHERE id = {priorAuditId}", token);
                    await lease.Context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO audit_log (utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, before_json, after_json, reason)
                        VALUES ({"2025-09-01T08:00:00.000Z"}, {999}, {AuditAction.Created.ToString()}, {"StudentProfileData"}, {$"{studentId}:economic"}, {Cycle}, null, {"{\"forged\":true}"}, {"Replacement audit"})
                        """, token);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("prior audit log entry", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BackdatedExtraAuditRejectsAtFinalCommit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":8}");

        using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        bool hostileReached = false;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await harness.Store.CorrectAsync(request, token);

                    // Hostile SQL injects an extra backdated audit row for the exact same target entity
                    await using DbContextLease lease = harness.Scope.Lease();
                    string targetEntityId = $"{studentId.ToString(CultureInfo.InvariantCulture)}:economic";
                    int injected = await lease.Context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO audit_log (utc_at, actor_user_id, action, entity_type, entity_id, cycle_code, before_json, after_json, reason)
                        VALUES ({"2025-01-01T00:00:00.000Z"}, {7}, {AuditAction.Updated.ToString()}, {"StudentProfileData"}, {targetEntityId}, {Cycle}, null, {"{}"}, {"Hostile backdated extra audit"})
                        """, token);
                    Assert.Equal(1, injected);
                    hostileReached = true;
                }, ct);
            });
        });

        Assert.True(hostileReached);
        Assert.Contains("extra audit", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GenuineHistoricalScopeRefusesCurrentFutureAndMalformedYears()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest baseRequest = await harness.CaptureAsync("S123", "economic", "{\"family_size\":7}");

        // Current school year (when clock is Nov 2026, current year is 2026/2027)
        var currentYearRequest = baseRequest with { SchoolYear = "2026/2027" };
        BusinessRuleException currentEx = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.Service.CorrectHistoricalTabAsync(currentYearRequest));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, currentEx.Code);

        // Future school year
        var futureYearRequest = baseRequest with { SchoolYear = "2027/2028" };
        BusinessRuleException futureEx = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.Service.CorrectHistoricalTabAsync(futureYearRequest));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, futureEx.Code);

        // Malformed school year
        var malformedRequest = baseRequest with { SchoolYear = "2025-2026" };
        await Assert.ThrowsAsync<ArgumentException>(
            () => harness.Service.CorrectHistoricalTabAsync(malformedRequest));

        // Direct store access refusal
        BusinessRuleException storeCurrentEx = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.Store.ReadSnapshotAsync("S123", "2026/2027", Cycle, "economic"));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, storeCurrentEx.Code);

        BusinessRuleException storeCorrectCurrentEx = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.Store.CorrectAsync(currentYearRequest));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, storeCorrectCurrentEx.Code);

        await Assert.ThrowsAsync<ArgumentException>(
            () => harness.Store.ReadSnapshotAsync("S123", "invalid_year", Cycle, "economic"));
    }

    [Fact]
    public async Task NestedSavepointRollbackRestoresStateAndAllowsRetry()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest requestValid = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":6}");
        var requestInvalid = requestValid with { ExpectedStateHash = "INVALID_HASH" };

        await using Pencil2DbContext outer = harness.Factory.CreateDbContext();
        await using var transaction = await outer.Database.BeginTransactionAsync();
        await using (AmbientDbScope.UnitScope ambient = harness.Scope.Enter(outer, transaction))
        {
            // Caller work precedes the bounded correction scope.
            outer.Students.Add(new Student
            {
                Code = "S999", FullName = "Pre-existing Caller Student",
                SchoolYear = SchoolYearCalendar.FromTimeProvider(harness.Clock), CycleCode = Cycle,
            });
            await outer.SaveChangesAsync();

            using (PendingCorrection pendingFail = harness.Execution.Prepare(ProfileCorrection.For(requestInvalid, Cycle)))
            {
                using ConfirmedCorrection confirmedFail = pendingFail.Confirm(requestInvalid.Reason);
                await Assert.ThrowsAsync<BusinessRuleException>(
                    () => confirmedFail.ExecuteAsync(t => harness.Store.CorrectAsync(requestInvalid, t)));
            }

            using PendingCorrection pendingRetry = harness.Execution.Prepare(ProfileCorrection.For(requestValid, Cycle));
            using ConfirmedCorrection confirmedRetry = pendingRetry.Confirm(requestValid.Reason);
            await confirmedRetry.ExecuteAsync(async token =>
            {
                await harness.Store.CorrectAsync(requestValid, token);
                outer.RequireValidCorrections();
                await transaction.CommitAsync(token);
            });
        }

        // Verify pre-existing caller work and correction committed atomically
        await using Pencil2DbContext verify = harness.Factory.CreateDbContext();
        Student callerStudent = await verify.Students.SingleAsync(s => s.Code == "S999");
        Assert.Equal("Pre-existing Caller Student", callerStudent.FullName);

        StudentProfileData row = await verify.StudentProfileData.SingleAsync(r => r.StudentCode == "S123" && r.TabKey == "economic");
        Assert.Equal(requestValid.ProposedDataJson, row.DataJson);
        Assert.Single(await verify.AuditLog.Where(a => a.Reason == requestValid.Reason).ToListAsync());
    }

    [Fact]
    public async Task OrdinarySaveRefusesHistoricalYearWithoutCorrection()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(database);
        var harness = new Harness(database);

        var ordinaryRequest = new SaveTabRequest(
            "S123", Year, "economic", "{\"family_size\":10}", "ordinary_user");

        // Ordinary historical write fails with BusinessRuleException from AcademicWriteGuard
        await Assert.ThrowsAsync<BusinessRuleException>(() => harness.Service.SaveTabAsync(ordinaryRequest));
    }

    [Fact]
    public async Task NoChangesRefusesSave()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(database, "economic", "{\"family_size\":3}");
        var harness = new Harness(database);

        ProfileCorrectionRequest request = await harness.CaptureAsync("S123", "economic", "{\"family_size\":3}");

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.CorrectAsync(request));
        Assert.Equal("NO_CHANGES", ex.Code);
    }

    [Fact]
    public async Task StaleFingerprintRefusesSave()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":9}");
        var staleRequest = request with { ExpectedStateHash = "TAMPERED_STATE_HASH" };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.CorrectAsync(staleRequest));
        Assert.Equal("CONCURRENT_CHANGE", ex.Code);
    }

    [Fact]
    public async Task CorruptOldTabDataRefusesCorrectionWithoutPayloadLeak()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        const string secretCorruptPayload = "{\"sensitive_health_key\":\"top_secret_diagnosis\"--INVALID_JSON";
        await SeedAsync(database, "health", secretCorruptPayload);
        var harness = new Harness(database);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(
            () => harness.Service.GetTabCorrectionSnapshotAsync("S123", Year, Cycle, "health"));

        Assert.Equal("CORRUPT_TAB_DATA", ex.Code);
        Assert.DoesNotContain("top_secret_diagnosis", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sensitive_health_key", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnrelatedPendingWriteInTrackerRefusesSaveWithoutDetaching()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":8}");

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
            using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
            await confirmed.ExecuteAsync(async ct =>
            {
                await harness.Unit.ExecuteAsync(async token =>
                {
                    await using DbContextLease lease = harness.Scope.Lease();
                    // Inject unpermitted pending entity into change tracker
                    lease.Context.StudentRiskSnapshots.Add(new StudentRiskSnapshot
                    {
                        StudentId = studentId,
                        StudentCode = "S123",
                        SchoolYear = Year,
                        RiskScore = 90,
                    });

                    await harness.Store.CorrectAsync(request, token);
                }, ct);
            });
        });
    }

    [Fact]
    public async Task DuplicateKeyHistoryLiveAndDeletedOtherTabPreservedWithoutCrash()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int economicId) = await SeedAsync(database, "economic", "{\"family_size\":3}");

        int liveSocialId;
        int deletedSocialId;
        await using (Pencil2DbContext seed = database.Open())
        {
            var liveSocial = new StudentProfileData
            {
                StudentId = studentId,
                StudentCode = "S123",
                SchoolYear = Year,
                CycleCode = Cycle,
                TabKey = "social",
                DataJson = "{\"family_status\":\"stable\"}",
                UpdatedBy = "initial_seed",
                CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            };
            var deletedSocial = new StudentProfileData
            {
                StudentId = studentId,
                StudentCode = "S123",
                SchoolYear = Year,
                CycleCode = Cycle,
                TabKey = "social",
                DataJson = "{\"family_status\":\"old_deleted\"}",
                UpdatedBy = "initial_seed",
                CreatedAt = new DateTime(2025, 8, 15, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 8, 20, 8, 0, 0, DateTimeKind.Utc),
                DeletedAt = new DateTime(2025, 8, 20, 8, 0, 0, DateTimeKind.Utc),
            };
            seed.StudentProfileData.AddRange(liveSocial, deletedSocial);
            await seed.SaveChangesAsync();
            liveSocialId = liveSocial.Id;
            deletedSocialId = deletedSocial.Id;
        }

        var harness = new Harness(database);
        ProfileCorrectionRequest request = await harness.CaptureAsync("S123", "economic", "{\"family_size\":5}");
        await harness.CorrectAsync(request);

        // Verify both live and deleted social tabs were preserved exactly by surrogate ID
        await using Pencil2DbContext verify = database.Open();
        List<StudentProfileData> socialTabs = await verify.StudentProfileData
            .IgnoreQueryFilters()
            .Where(t => t.StudentId == studentId && t.TabKey == "social")
            .ToListAsync();
        Assert.Equal(2, socialTabs.Count);
        StudentProfileData liveSocialRow = Assert.Single(socialTabs, t => t.Id == liveSocialId);
        Assert.Null(liveSocialRow.DeletedAt);
        Assert.Equal("{\"family_status\":\"stable\"}", liveSocialRow.DataJson);

        StudentProfileData deletedSocialRow = Assert.Single(socialTabs, t => t.Id == deletedSocialId);
        Assert.NotNull(deletedSocialRow.DeletedAt);
        Assert.Equal("{\"family_status\":\"old_deleted\"}", deletedSocialRow.DataJson);
    }

    [Fact]
    public async Task DuplicateKeyHistoryDeletedSameTargetWithLiveUpdatePreservesDeletedVersion()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, int liveEconomicId) = await SeedAsync(database, "economic", "{\"family_size\":3}");

        int deletedEconomicId;
        await using (Pencil2DbContext seed = database.Open())
        {
            var deletedEconomic = new StudentProfileData
            {
                StudentId = studentId,
                StudentCode = "S123",
                SchoolYear = Year,
                CycleCode = Cycle,
                TabKey = "economic",
                DataJson = "{\"family_size\":1,\"legacy\":true}",
                UpdatedBy = "initial_seed",
                CreatedAt = new DateTime(2025, 8, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 8, 10, 8, 0, 0, DateTimeKind.Utc),
                DeletedAt = new DateTime(2025, 8, 10, 8, 0, 0, DateTimeKind.Utc),
            };
            seed.StudentProfileData.Add(deletedEconomic);
            await seed.SaveChangesAsync();
            deletedEconomicId = deletedEconomic.Id;
        }

        var harness = new Harness(database);
        ProfileCorrectionRequest request = await harness.CaptureAsync("S123", "economic", "{\"family_size\":6}");
        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        List<StudentProfileData> economicTabs = await verify.StudentProfileData
            .IgnoreQueryFilters()
            .Where(t => t.StudentId == studentId && t.TabKey == "economic")
            .ToListAsync();
        Assert.Equal(2, economicTabs.Count);

        StudentProfileData liveRow = Assert.Single(economicTabs, t => t.Id == liveEconomicId);
        Assert.Null(liveRow.DeletedAt);
        Assert.Equal("{\"family_size\":6}", liveRow.DataJson);

        StudentProfileData deletedRow = Assert.Single(economicTabs, t => t.Id == deletedEconomicId);
        Assert.NotNull(deletedRow.DeletedAt);
        Assert.Equal("{\"family_size\":1,\"legacy\":true}", deletedRow.DataJson);
    }

    [Fact]
    public async Task DuplicateKeyHistoryDeletedSameTargetWithMissingLiveCreatePreservesDeletedVersion()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        int studentId;
        int deletedHealthId;
        await using (Pencil2DbContext seed = database.Open())
        {
            AddSectionCatalog(seed);
            var student = new Student
            {
                Code = "S456",
                FullName = "Karim Idrissi",
                SchoolYear = Year,
                CycleCode = Cycle,
                Section = "3APIC-1",
            };
            seed.Students.Add(student);
            await seed.SaveChangesAsync();
            studentId = student.Id;

            var deletedHealth = new StudentProfileData
            {
                StudentId = student.Id,
                StudentCode = student.Code,
                SchoolYear = Year,
                CycleCode = Cycle,
                TabKey = "health",
                DataJson = "{\"health_gen\":\"good\"}",
                UpdatedBy = "initial_seed",
                CreatedAt = new DateTime(2025, 8, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 8, 15, 8, 0, 0, DateTimeKind.Utc),
                DeletedAt = new DateTime(2025, 8, 15, 8, 0, 0, DateTimeKind.Utc),
            };
            seed.StudentProfileData.Add(deletedHealth);
            await seed.SaveChangesAsync();
            deletedHealthId = deletedHealth.Id;
        }

        var harness = new Harness(database);
        ProfileCorrectionSnapshot? snapshot = await harness.Service.GetTabCorrectionSnapshotAsync("S456", Year, Cycle, "health");
        Assert.NotNull(snapshot);
        Assert.False(snapshot.Exists);

        var request = new ProfileCorrectionRequest(
            studentId, "S456", Year, Cycle, "health", null, snapshot.StateHash,
            "{\"health_gen\":\"excellent\"}", "Created new health tab");
        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        List<StudentProfileData> healthTabs = await verify.StudentProfileData
            .IgnoreQueryFilters()
            .Where(t => t.StudentId == studentId && t.TabKey == "health")
            .ToListAsync();
        Assert.Equal(2, healthTabs.Count);

        StudentProfileData deletedRow = Assert.Single(healthTabs, t => t.Id == deletedHealthId);
        Assert.NotNull(deletedRow.DeletedAt);

        StudentProfileData newLiveRow = Assert.Single(healthTabs, t => t.Id != deletedHealthId);
        Assert.Null(newLiveRow.DeletedAt);
        Assert.Equal("{\"health_gen\":\"excellent\"}", newLiveRow.DataJson);
    }

    [Fact]
    public async Task DuplicateKeyHistoryMultipleRiskSnapshotsPreservedAtAllGates()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database, "economic", "{\"family_size\":3}");

        int liveRiskId;
        int deletedRiskId;
        await using (Pencil2DbContext seed = database.Open())
        {
            var liveRisk = new StudentRiskSnapshot
            {
                StudentId = studentId,
                StudentCode = "S123",
                SchoolYear = Year,
                RiskScore = 45,
                RiskLevel = "Low",
                UpdatedBy = "initial_seed",
                CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            };
            var deletedRisk = new StudentRiskSnapshot
            {
                StudentId = studentId,
                StudentCode = "S123",
                SchoolYear = Year,
                RiskScore = 90,
                RiskLevel = "High",
                UpdatedBy = "initial_seed",
                CreatedAt = new DateTime(2025, 8, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 8, 15, 8, 0, 0, DateTimeKind.Utc),
                DeletedAt = new DateTime(2025, 8, 15, 8, 0, 0, DateTimeKind.Utc),
            };
            seed.StudentRiskSnapshots.AddRange(liveRisk, deletedRisk);
            await seed.SaveChangesAsync();
            liveRiskId = liveRisk.Id;
            deletedRiskId = deletedRisk.Id;
        }

        var harness = new Harness(database);
        ProfileCorrectionRequest request = await harness.CaptureAsync("S123", "economic", "{\"family_size\":4}");
        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        List<StudentRiskSnapshot> risks = await verify.StudentRiskSnapshots
            .IgnoreQueryFilters()
            .Where(r => r.StudentId == studentId && r.SchoolYear == Year)
            .ToListAsync();
        Assert.Equal(2, risks.Count);
        Assert.Contains(risks, r => r.Id == liveRiskId && r.DeletedAt == null);
        Assert.Contains(risks, r => r.Id == deletedRiskId && r.DeletedAt != null);
    }

    private sealed class CasablancaClock : TimeProvider
    {
        private readonly DateTimeOffset _localTime;
        private readonly TimeZoneInfo _casablancaTz;

        public CasablancaClock(DateTime localDateTime)
        {
            _casablancaTz = TimeZoneInfo.FindSystemTimeZoneById("Morocco Standard Time");
            TimeSpan offset = _casablancaTz.GetUtcOffset(localDateTime);
            _localTime = new DateTimeOffset(localDateTime, offset);
        }

        public override DateTimeOffset GetUtcNow() => _localTime.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => _casablancaTz;
    }

    [Fact]
    public async Task CasablancaBoundaryLocalAugust1UtcJuly31UsesConsistentLocalCalendarAuthority()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database, "economic", "{\"family_size\":3}");

        // In Casablanca (UTC+1 in standard/DST summer):
        // Local: 2026-08-01 00:30:00 (School year 2026/2027 is now the new current year)
        // UTC:   2026-07-31 23:30:00 (If UTC was incorrectly used, year would still be 2025/2026)
        var clock = new CasablancaClock(new DateTime(2026, 8, 1, 0, 30, 0));

        // SchoolYearCalendar using local clock determines 2026/2027 is current, making 2025/2026 historical
        DateOnly localDate = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        Assert.Equal(new DateOnly(2026, 8, 1), localDate);
        string currentSchoolYear = SchoolYearCalendar.FromTimeProvider(clock);
        Assert.Equal("2026/2027", currentSchoolYear);

        // 2025/2026 is strictly historical under this local authority
        Assert.True(string.CompareOrdinal(Year, currentSchoolYear) < 0);

        var harness = new Harness(database, clock: clock);
        ProfileCorrectionRequest request = await harness.CaptureAsync("S123", "economic", "{\"family_size\":4}");

        // Correction succeeds without year authority mismatch
        await harness.CorrectAsync(request);

        await using Pencil2DbContext verify = database.Open();
        StudentProfileData row = await verify.StudentProfileData.SingleAsync(r => r.StudentId == studentId && r.TabKey == "economic");
        Assert.Equal("{\"family_size\":4}", row.DataJson);
    }
}
