using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Domain.Common;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Migrator.Schools.Director;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// First-Directeur provisioning (spec 3.2 step 6) against a migrated SQLite
/// school database. PostgreSQL-only paths (tenant identity table, advisory
/// lock contention) are covered by the coordinator's T30/O01 runs; the
/// transaction, emptiness guard, resume and reissue semantics run here.
/// Synthetic secrets only; nothing is printed.
/// </summary>
[SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "Test-only fixed SQL against a temporary synthetic database; no production input reaches it.")]
public sealed class SchoolDirectorProvisionerTests
{
    private static readonly Guid TenantId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherTenantId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ProvisionCreatesDirecteurWithTemporaryPasswordAndExpiry()
    {
        using var harness = await Harness.CreateAsync();
        var channel = new SyntheticSchoolDirectorDeliveryChannel(harness.Clock);
        SchoolDirectorProvisioner provisioner = harness.Provisioner(channel);

        SchoolDirectorProvisionResult result = await provisioner.ProvisionAsync(Request());

        Assert.Equal(SchoolDirectorProvisionOutcome.Created, result.Outcome);
        Assert.Equal(FixedNow.AddHours(72), result.TemporaryPasswordExpiresAtUtc);
        Assert.NotNull(result.Delivery);
        Assert.Equal(SchoolDirectorDeliveryStatus.Delivered, result.Delivery!.Status);
        Assert.True(result.DeliveryOutcomeRecorded);

        UserAccount user = await harness.SingleUserAsync();
        Assert.Equal("directeur", user.Name);
        Assert.Equal("directeur", user.FullName);
        Assert.Null(user.Email);
        Assert.Equal("directeur", user.Role);
        Assert.False(user.Disabled);
        Assert.True(user.MustChangePassword);
        Assert.Equal(0, user.Revision);
        Assert.StartsWith("pbkdf2$600000$", user.PasswordHash!, StringComparison.Ordinal);

        Assert.True(channel.TryGetCapturedSecret(TenantId, user.Id, "op-provision-1", out string? secret));
        Assert.NotNull(secret);
        Assert.Equal(32, secret!.Length);
        Assert.True(harness.Hasher.Verify(secret!, user.PasswordHash));
        Assert.DoesNotContain(secret, result.ToString(), StringComparison.Ordinal);

        Assert.Equal(
            FixedNow.AddHours(72),
            await provisioner.GetTemporaryPasswordExpiresAtUtcAsync(user.Id));

        IReadOnlyList<AuditLogEntry> deliveryRows = await harness.DeliveryAuditRowsAsync();
        AuditLogEntry row = Assert.Single(deliveryRows);
        Assert.Contains("op-provision-1", row.AfterJson!, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, row.AfterJson!, StringComparison.Ordinal);
        Assert.DoesNotContain(user.PasswordHash!, row.AfterJson!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProvisionResumeWithSameOperationDoesNotReissueOrRedeliver()
    {
        using var harness = await Harness.CreateAsync();
        var synthetic = new SyntheticSchoolDirectorDeliveryChannel(harness.Clock);
        var counting = new CountingChannel(synthetic);
        SchoolDirectorProvisioner provisioner = harness.Provisioner(counting);

        SchoolDirectorProvisionResult first = await provisioner.ProvisionAsync(Request());
        string? hashBefore = (await harness.SingleUserAsync()).PasswordHash;

        SchoolDirectorProvisionResult resumed = await provisioner.ProvisionAsync(Request());

        Assert.Equal(SchoolDirectorProvisionOutcome.AlreadyProvisioned, resumed.Outcome);
        Assert.Null(resumed.Delivery);
        Assert.True(resumed.DeliveryOutcomeRecorded);
        Assert.Equal(first.TemporaryPasswordExpiresAtUtc, resumed.TemporaryPasswordExpiresAtUtc);
        Assert.Equal(1, counting.Calls);
        Assert.Equal(hashBefore, (await harness.SingleUserAsync()).PasswordHash);
    }

    [Fact]
    public async Task ProvisionWithDifferentOperationThrowsAlreadyProvisioned()
    {
        using var harness = await Harness.CreateAsync();
        var channel = new SyntheticSchoolDirectorDeliveryChannel(harness.Clock);
        SchoolDirectorProvisioner provisioner = harness.Provisioner(channel);
        await provisioner.ProvisionAsync(Request());
        string? hashBefore = (await harness.SingleUserAsync()).PasswordHash;

        SchoolDirectorProvisioningException ex = await Assert.ThrowsAsync<SchoolDirectorProvisioningException>(
            () => provisioner.ProvisionAsync(Request(operationId: "op-other")));

        Assert.Equal(SchoolDirectorProvisioningException.AlreadyProvisionedCode, ex.Code);
        Assert.Equal(hashBefore, (await harness.SingleUserAsync()).PasswordHash);
        Assert.Equal(1, channel.DeliveryCount);
    }

    [Fact]
    public async Task ProvisionRequiresVerifiedEmptyDatabase()
    {
        using var harness = await Harness.CreateAsync();
        SchoolDirectorProvisioner provisioner = harness.Provisioner(
            new SyntheticSchoolDirectorDeliveryChannel(harness.Clock));

        SchoolDirectorProvisioningException ex = await Assert.ThrowsAsync<SchoolDirectorProvisioningException>(
            () => provisioner.ProvisionAsync(Request(verifiedEmpty: false)));

        Assert.Equal(SchoolDirectorProvisioningException.EmptyDatabaseNotVerifiedCode, ex.Code);
        Assert.Equal(0, await harness.UserCountAsync());
    }

    [Fact]
    public async Task ProvisionRefusesDatabaseWithExistingAccounts()
    {
        using var harness = await Harness.CreateAsync();
        await harness.SeedUserAsync(1, "existing.one");
        await harness.SeedUserAsync(2, "existing.two");
        SchoolDirectorProvisioner provisioner = harness.Provisioner(
            new SyntheticSchoolDirectorDeliveryChannel(harness.Clock));

        SchoolDirectorProvisioningException ex = await Assert.ThrowsAsync<SchoolDirectorProvisioningException>(
            () => provisioner.ProvisionAsync(Request()));

        Assert.Equal(SchoolDirectorProvisioningException.DatabaseNotEmptyCode, ex.Code);
        Assert.Equal(2, await harness.UserCountAsync());
    }

    [Fact]
    public async Task ProvisionTrimsUsernameAndStoresBlankEmailAsNull()
    {
        using var harness = await Harness.CreateAsync();
        SchoolDirectorProvisioner provisioner = harness.Provisioner(
            new SyntheticSchoolDirectorDeliveryChannel(harness.Clock));

        await provisioner.ProvisionAsync(Request(userName: "  directeur  ", email: "   "));

        UserAccount user = await harness.SingleUserAsync();
        Assert.Equal("directeur", user.Name);
        Assert.Null(user.Email);
    }

    [Fact]
    public async Task ReissueReplacesSecretInvalidatesReferencesAndRestartsExpiry()
    {
        using var harness = await Harness.CreateAsync();
        var channel = new SyntheticSchoolDirectorDeliveryChannel(harness.Clock);
        SchoolDirectorProvisioner provisioner = harness.Provisioner(channel);
        await provisioner.ProvisionAsync(Request());
        UserAccount before = await harness.SingleUserAsync();
        Assert.True(channel.TryGetCapturedSecret(TenantId, before.Id, "op-provision-1", out string? oldSecret));

        await harness.CreatePasswordChangeReferencesTableAsync();
        await harness.InsertReferenceAsync("ref-live", TenantId, before.Id, consumedAt: null);
        await harness.InsertReferenceAsync("ref-other-tenant", OtherTenantId, before.Id, consumedAt: null);
        await harness.InsertReferenceAsync("ref-consumed", TenantId, before.Id, consumedAt: "2026-12-14T09:00:00.0000000+00:00");

        harness.Clock.Now = FixedNow.AddHours(73);
        SchoolDirectorReissueResult result = await provisioner.ReissueAsync(
            new SchoolDirectorReissueRequest(
                TenantId,
                "op-reissue-1",
                "operator-ref",
                "secret not received",
                "directeur",
                "delegate-ref"));

        Assert.Equal(SchoolDirectorReissueOutcome.Reissued, result.Outcome);
        Assert.Equal(1, result.PasswordChangeReferencesInvalidated);
        Assert.Equal(FixedNow.AddHours(73 + 72), result.TemporaryPasswordExpiresAtUtc);
        Assert.True(channel.TryGetCapturedSecret(TenantId, before.Id, "op-reissue-1", out string? newSecret));
        Assert.NotEqual(oldSecret, newSecret);

        UserAccount after = await harness.SingleUserAsync();
        Assert.True(after.MustChangePassword);
        Assert.Equal(1, after.Revision);
        Assert.True(harness.Hasher.Verify(newSecret!, after.PasswordHash));
        Assert.False(harness.Hasher.Verify(oldSecret!, after.PasswordHash));

        Assert.NotNull(await harness.ReferenceConsumedAtAsync("ref-live"));
        Assert.Null(await harness.ReferenceConsumedAtAsync("ref-other-tenant"));
        Assert.Equal(
            "2026-12-14T09:00:00.0000000+00:00",
            await harness.ReferenceConsumedAtAsync("ref-consumed"));
    }

    [Fact]
    public async Task ReissueWithSameOperationIsNoOpResume()
    {
        using var harness = await Harness.CreateAsync();
        var synthetic = new SyntheticSchoolDirectorDeliveryChannel(harness.Clock);
        var counting = new CountingChannel(synthetic);
        SchoolDirectorProvisioner provisioner = harness.Provisioner(counting);
        await provisioner.ProvisionAsync(Request());
        var reissue = new SchoolDirectorReissueRequest(
            TenantId, "op-reissue-1", "operator-ref", "lost", "directeur", "delegate-ref");
        await provisioner.ReissueAsync(reissue);
        string? hashBefore = (await harness.SingleUserAsync()).PasswordHash;
        int callsBefore = counting.Calls;

        SchoolDirectorReissueResult resumed = await provisioner.ReissueAsync(reissue);

        Assert.Equal(SchoolDirectorReissueOutcome.AlreadyReissued, resumed.Outcome);
        Assert.Null(resumed.Delivery);
        Assert.Equal(hashBefore, (await harness.SingleUserAsync()).PasswordHash);
        Assert.Equal(callsBefore, counting.Calls);
    }

    [Fact]
    public async Task ReissueRefusedAfterPasswordWasChanged()
    {
        using var harness = await Harness.CreateAsync();
        SchoolDirectorProvisioner provisioner = harness.Provisioner(
            new SyntheticSchoolDirectorDeliveryChannel(harness.Clock));
        await provisioner.ProvisionAsync(Request());
        await harness.SetMustChangePasswordAsync(false);
        string? hashBefore = (await harness.SingleUserAsync()).PasswordHash;

        SchoolDirectorProvisioningException ex = await Assert.ThrowsAsync<SchoolDirectorProvisioningException>(
            () => provisioner.ReissueAsync(new SchoolDirectorReissueRequest(
                TenantId, "op-reissue-1", "operator-ref", "lost", "directeur", "delegate-ref")));

        Assert.Equal(SchoolDirectorProvisioningException.TemporaryPasswordNotIssuedCode, ex.Code);
        Assert.Equal(hashBefore, (await harness.SingleUserAsync()).PasswordHash);
    }

    [Fact]
    public async Task ReissueWithoutProvisioningThrows()
    {
        using var harness = await Harness.CreateAsync();
        SchoolDirectorProvisioner provisioner = harness.Provisioner(
            new SyntheticSchoolDirectorDeliveryChannel(harness.Clock));

        SchoolDirectorProvisioningException ex = await Assert.ThrowsAsync<SchoolDirectorProvisioningException>(
            () => provisioner.ReissueAsync(new SchoolDirectorReissueRequest(
                TenantId, "op-reissue-1", "operator-ref", "lost", "directeur", "delegate-ref")));

        Assert.Equal(SchoolDirectorProvisioningException.TemporaryPasswordNotIssuedCode, ex.Code);
    }

    [Fact]
    public async Task FailedDeliveryIsDocumentedWithoutSecretAndKeepsAccount()
    {
        using var harness = await Harness.CreateAsync();
        var channel = new ThrowingChannel();
        SchoolDirectorProvisioner provisioner = harness.Provisioner(channel);

        SchoolDirectorProvisionResult result = await provisioner.ProvisionAsync(Request());

        Assert.Equal(SchoolDirectorProvisionOutcome.Created, result.Outcome);
        Assert.NotNull(result.Delivery);
        Assert.Equal(SchoolDirectorDeliveryStatus.Failed, result.Delivery!.Status);
        Assert.Equal(nameof(InvalidOperationException), result.Delivery.ErrorCode);
        Assert.True(result.DeliveryOutcomeRecorded);

        UserAccount user = await harness.SingleUserAsync();
        Assert.True(harness.Hasher.Verify(channel.AttemptedSecret!, user.PasswordHash));

        AuditLogEntry row = Assert.Single(await harness.DeliveryAuditRowsAsync());
        Assert.Contains(SchoolDirectorDeliveryOutcomeCodes.Failed, row.AfterJson!, StringComparison.Ordinal);
        Assert.DoesNotContain(channel.AttemptedSecret!, row.AfterJson!, StringComparison.Ordinal);
        Assert.DoesNotContain(channel.AttemptedSecret!, row.Reason!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RecordDeliveryOutcomeIsIdempotentPerOperation()
    {
        using var harness = await Harness.CreateAsync();
        SchoolDirectorProvisioner provisioner = harness.Provisioner(
            new SyntheticSchoolDirectorDeliveryChannel(harness.Clock));
        SchoolDirectorProvisionResult provisioned = await provisioner.ProvisionAsync(Request());
        var outcome = new SchoolDirectorDeliveryOutcome(
            TenantId,
            provisioned.UserId,
            "op-manual-1",
            "synthetic-one-time",
            "delegate-ref",
            true,
            SchoolDirectorDeliveryOutcomeCodes.Delivered,
            harness.Clock.Now);

        SchoolDirectorDeliveryDocumentationResult first = await provisioner.RecordDeliveryOutcomeAsync(outcome);
        SchoolDirectorDeliveryDocumentationResult second = await provisioner.RecordDeliveryOutcomeAsync(outcome);

        Assert.False(first.AlreadyRecorded);
        Assert.True(second.AlreadyRecorded);
        Assert.Equal(
            2,
            (await harness.DeliveryAuditRowsAsync()).Count);
    }

    [Fact]
    public async Task ProvisionValidationRejectsEmptyTenantAndBlankOperation()
    {
        using var harness = await Harness.CreateAsync();
        SchoolDirectorProvisioner provisioner = harness.Provisioner(
            new SyntheticSchoolDirectorDeliveryChannel(harness.Clock));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => provisioner.ProvisionAsync(Request(tenantId: Guid.Empty)));
        await Assert.ThrowsAsync<ArgumentException>(
            () => provisioner.ProvisionAsync(Request(operationId: "  ")));
        Assert.Equal(0, await harness.UserCountAsync());
    }

    private static SchoolDirectorProvisionRequest Request(
        string operationId = "op-provision-1",
        Guid? tenantId = null,
        bool verifiedEmpty = true,
        string userName = "directeur",
        string? email = null) => new(
        tenantId ?? TenantId,
        operationId,
        "operator-ref",
        "synthetic rehearsal",
        userName,
        null,
        email,
        verifiedEmpty,
        "delegate-ref");

    private sealed class CountingChannel(ISchoolDirectorDeliveryChannel inner) : ISchoolDirectorDeliveryChannel
    {
        public int Calls { get; private set; }

        public string ChannelKind => inner.ChannelKind;

        public async Task<SchoolDirectorDeliveryReceipt> DeliverOnceAsync(
            SchoolDirectorDelivery delivery,
            CancellationToken ct = default)
        {
            Calls++;
            return await inner.DeliverOnceAsync(delivery, ct).ConfigureAwait(false);
        }
    }

    private sealed class ThrowingChannel : ISchoolDirectorDeliveryChannel
    {
        public string? AttemptedSecret { get; private set; }

        public string ChannelKind => "throwing-test";

        public Task<SchoolDirectorDeliveryReceipt> DeliverOnceAsync(
            SchoolDirectorDelivery delivery,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(delivery);
            AttemptedSecret = delivery.TemporaryPassword;
            throw new InvalidOperationException("synthetic delivery failure");
        }
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Harness : IDisposable
    {
        private Harness(string path, TestClock clock, Factory factory)
        {
            Path = path;
            Clock = clock;
            FactoryInternal = factory;
        }

        public TestClock Clock { get; }

        public PasswordHasher Hasher { get; } = new();

        private string Path { get; }

        private Factory FactoryInternal { get; }

        public static async Task<Harness> CreateAsync()
        {
            string path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"pencil2-director-{Guid.NewGuid():N}.db");
            var clock = new TestClock(FixedNow);
            var factory = new Factory(path, clock);
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                IMigrator migrator = context.GetService<IMigrator>();
                await migrator.MigrateAsync();
            }

            SqliteConnection.ClearAllPools();
            return new Harness(path, clock, factory);
        }

        public SchoolDirectorProvisioner Provisioner(ISchoolDirectorDeliveryChannel channel) =>
            new(FactoryInternal, Hasher, Clock, channel);

        public async Task<UserAccount> SingleUserAsync()
        {
            await using Pencil2DbContext context = FactoryInternal.CreateDbContext();
            return await context.Users.AsNoTracking().SingleAsync();
        }

        public async Task<long> UserCountAsync()
        {
            await using Pencil2DbContext context = FactoryInternal.CreateDbContext();
            return await context.Users.AsNoTracking().LongCountAsync();
        }

        public async Task<IReadOnlyList<AuditLogEntry>> DeliveryAuditRowsAsync()
        {
            await using Pencil2DbContext context = FactoryInternal.CreateDbContext();
            return await context.AuditLog.AsNoTracking()
                .Where(a => a.EntityType == "SchoolDirectorDelivery")
                .OrderBy(a => a.Id)
                .ToListAsync();
        }

        public async Task SetMustChangePasswordAsync(bool value)
        {
            await using Pencil2DbContext context = FactoryInternal.CreateDbContext();
            UserAccount user = await context.Users.SingleAsync();
            user.MustChangePassword = value;
            await context.SaveChangesAsync();
        }

        public async Task SeedUserAsync(long id, string name)
        {
            await ExecuteAsync($"""
                INSERT INTO users (id, name, full_name, email, role, password_hash, disabled, must_change_password, last_login_at, revision, created_at)
                VALUES ({id}, '{name}', '{name}', NULL, 'directeur', 'seed-hash', 0, 0, NULL, 0, '2026-12-14T08:00:00.000Z');
                """);
        }

        public async Task CreatePasswordChangeReferencesTableAsync()
        {
            await ExecuteAsync("""
                CREATE TABLE server_password_change_references (
                    reference_hash TEXT PRIMARY KEY,
                    tenant_id TEXT NOT NULL,
                    user_id BIGINT NOT NULL,
                    created_at_utc TEXT NOT NULL,
                    expires_at_utc TEXT NOT NULL,
                    consumed_at_utc TEXT NULL
                );
                """);
        }

        public async Task InsertReferenceAsync(
            string referenceHash,
            Guid tenantId,
            long userId,
            string? consumedAt)
        {
            await using SqliteConnection connection = await OpenAsync();
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO server_password_change_references
                    (reference_hash, tenant_id, user_id, created_at_utc, expires_at_utc, consumed_at_utc)
                VALUES (@hash, @tenant, @user, '2026-12-14T08:00:00.0000000+00:00', '2026-12-14T08:10:00.0000000+00:00', @consumed);
                """;
            command.Parameters.AddWithValue("@hash", referenceHash);
            command.Parameters.AddWithValue("@tenant", tenantId.ToString("D"));
            command.Parameters.AddWithValue("@user", userId);
            command.Parameters.AddWithValue("@consumed", (object?)consumedAt ?? DBNull.Value);
            await command.ExecuteNonQueryAsync();
        }

        public async Task<string?> ReferenceConsumedAtAsync(string referenceHash)
        {
            await using SqliteConnection connection = await OpenAsync();
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT consumed_at_utc FROM server_password_change_references WHERE reference_hash = @hash;";
            command.Parameters.AddWithValue("@hash", referenceHash);
            object? value = await command.ExecuteScalarAsync();
            return value is null or DBNull ? null : (string)value;
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            foreach (string candidate in new[] { Path, Path + "-wal", Path + "-shm", Path + "-journal" })
            {
                if (File.Exists(candidate))
                {
                    File.Delete(candidate);
                }
            }
        }

        private async Task<SqliteConnection> OpenAsync()
        {
            SqliteSourceInspector.EnsureInitialized();
            SqliteConnection connection = new($"Data Source={Path}");
            await connection.OpenAsync();
            return connection;
        }

        private async Task ExecuteAsync(string sql)
        {
            await using SqliteConnection connection = await OpenAsync();
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        private sealed class Factory(string path, TimeProvider clock) : IDbContextFactory<Pencil2DbContext>
        {
            public Pencil2DbContext CreateDbContext()
            {
                SqliteSourceInspector.EnsureInitialized();
                DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                    .UseSqlite($"Data Source={path}")
                    .AddInterceptors(new AuditSaveChangesInterceptor(clock, SystemCurrentUser.Instance))
                    .Options;
                return new Pencil2DbContext(options, clock, SystemCurrentUser.Instance);
            }
        }
    }
}
