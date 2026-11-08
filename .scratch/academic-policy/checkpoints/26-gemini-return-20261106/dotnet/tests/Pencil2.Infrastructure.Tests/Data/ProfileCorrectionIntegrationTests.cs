using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Profile;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ProfileCorrectionIntegrationTests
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
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Admin });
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
            ISchoolYearCalendarSnapshot calendar = closed
                ? new ClosedCalendar()
                : PermissiveSchoolYearCalendarSnapshot.Instance;
            Factory = new Pencil2DbContextFactory(
                database.DbPath,
                () => (byte[])database.Key.Clone(),
                true,
                new Clock(),
                new TestCurrentUser(),
                snapshotAccessor: () => calendar);
            Scope = new AmbientDbScope(Factory);
            Unit = new EfUnitOfWork(Scope);
            Store = new EfProfileCorrectionStore(Scope, Unit);
            Repo = new EfProfileRepository(Factory, Scope);
            Guard = new AcademicWriteGuard(Actor, calendar, new Clock());
            Service = new ProfileTabService(Repo, Actor, Guard, Store, Unit, new Clock());
        }

        public Session Actor { get; } = new();
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }
        public EfProfileCorrectionStore Store { get; }
        public EfProfileRepository Repo { get; }
        public AcademicWriteGuard Guard { get; }
        public ProfileTabService Service { get; }
        public CorrectionExecution Execution => new(Actor, new Clock());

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
        Assert.Equal(new DateTime(2026, 11, 5, 12, 0, 0, DateTimeKind.Utc), row.UpdatedAt);

        var audit = Assert.Single(await check.AuditLog.Where(a => a.Reason == request.Reason).ToListAsync());
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal("StudentProfileData", audit.EntityType);
        Assert.Equal($"{studentId}:economic", audit.EntityId);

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
    }

    [Fact]
    public async Task DeliberateCreationOfMissedTabSucceedsAtomically()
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
        Assert.Equal(AuditAction.Created, (await check.AuditLog.SingleAsync(a => a.Reason == request.Reason)).Action);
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

        // Propose exact existing value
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
    public async Task UnrelatedPendingWriteInTrackerRefusesSave()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (int studentId, _) = await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":8}");

        // Attempt correction inside unit of work while adding an unpermitted risk snapshot
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await harness.Unit.ExecuteAsync(async ct =>
            {
                await using DbContextLease lease = harness.Scope.Lease();
                // Inject unpermitted second pending entity
                lease.Context.StudentRiskSnapshots.Add(new StudentRiskSnapshot
                {
                    StudentId = studentId,
                    StudentCode = "S123",
                    SchoolYear = Year,
                    RiskScore = 90,
                });

                using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
                using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
                await confirmed.ExecuteAsync(token => harness.Store.CorrectAsync(request, token));
            });
        });
    }

    [Fact]
    public async Task FinalCommitReReadsAndRejectsDatabaseTamper()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        (_, int profileId) = await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest request = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":7}");

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await harness.Unit.ExecuteAsync(async ct =>
            {
                using PendingCorrection pending = harness.Execution.Prepare(ProfileCorrection.For(request, Cycle));
                using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
                await confirmed.ExecuteAsync(token => harness.Store.CorrectAsync(request, token));

                // Direct SQL tamper after save before outer commit
                await using (Pencil2DbContext tamper = database.Open())
                {
                    await tamper.Database.ExecuteSqlRawAsync(
                        $"UPDATE student_profile_data SET data_json = '{{\"tampered\":true}}' WHERE id = {profileId}");
                }
            });
        });
    }

    [Fact]
    public async Task NestedSavepointRollbackRestoresStateAndAllowsRetry()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedAsync(database);
        var harness = new Harness(database);

        ProfileCorrectionRequest requestValid = await harness.CaptureAsync(
            "S123", "economic", "{\"family_size\":6}");
        var requestInvalid = requestValid with { ExpectedStateHash = "INVALID_HASH" };

        await harness.Unit.ExecuteAsync(async ct =>
        {
            // First attempt fails and rolls back to savepoint
            using (PendingCorrection pendingFail = harness.Execution.Prepare(ProfileCorrection.For(requestInvalid, Cycle)))
            {
                using ConfirmedCorrection confirmedFail = pendingFail.Confirm(requestInvalid.Reason);
                await Assert.ThrowsAsync<BusinessRuleException>(
                    () => confirmedFail.ExecuteAsync(token => harness.Store.CorrectAsync(requestInvalid, token)));
            }

            // Retry with valid request inside the same outer unit succeeds
            using (PendingCorrection pendingRetry = harness.Execution.Prepare(ProfileCorrection.For(requestValid, Cycle)))
            {
                using ConfirmedCorrection confirmedRetry = pendingRetry.Confirm(requestValid.Reason);
                await confirmedRetry.ExecuteAsync(token => harness.Store.CorrectAsync(requestValid, token));
            }
        });

        await using Pencil2DbContext verify = harness.Factory.CreateDbContext();
        StudentProfileData row = await verify.StudentProfileData.SingleAsync(r => r.StudentCode == "S123" && r.TabKey == "economic");
        Assert.Equal(requestValid.ProposedDataJson, row.DataJson);
    }
}
