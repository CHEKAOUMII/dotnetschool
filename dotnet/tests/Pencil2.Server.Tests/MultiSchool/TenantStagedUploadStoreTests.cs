using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Persistence;
using Pencil2.Server.Tenancy.Resources;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 07 staged-upload isolation (spec T12/T13/T27). Two synthetic operational
/// databases stand in for the two per-tenant databases in real hosting; a switching
/// factory mirrors the tenant context factory by resolving the database of the
/// tenant entered in <see cref="TenantOperationScope"/>. Payload files live under
/// per-tenant directories beneath one storage root. No PostgreSQL is contacted.
/// </summary>
public sealed class TenantStagedUploadStoreTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private readonly string _testDir = Path.Combine(Path.GetTempPath(), $"pencil2-tenant-uploads-{Guid.NewGuid():N}");
    private readonly Guid _tenantA = Guid.NewGuid();
    private readonly Guid _tenantB = Guid.NewGuid();
    private readonly TenantOperationScope _scope = new();
    private readonly MutableClock _clock = new(Now);
    private readonly List<NpgsqlDataSource> _dataSources = [];
    private readonly Dictionary<Guid, IDbContextFactory<ServerOperationalDbContext>> _factories = new();
    private Guid _currentTenant;

    public TenantStagedUploadStoreTests()
    {
        Directory.CreateDirectory(_testDir);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (NpgsqlDataSource source in _dataSources)
        {
            await source.DisposeAsync();
        }

        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, recursive: true);
        }
    }

    [Fact]
    public async Task T12StagedUploadFromSchoolAIsRejectedInSchoolBAndStaysValidInA()
    {
        TenantStagedUploadStore store = await CreateStoreAsync();
        ImportStagedUploadResponse staged = await StageInScopeAsync(store, _tenantA, "payload-a");

        using (EnterTenant(_tenantB))
        {
            StagedUploadAccessException openError = await Assert.ThrowsAsync<StagedUploadAccessException>(() =>
                store.OpenVerifiedClaimAsync(staged.UploadId, 7, "hash", "collegial", "2026/2027", "massar-roster"));
            Assert.Equal(StagedUploadAccessException.NotFoundErrorCode, openError.ErrorCode);

            StagedUploadAccessException consumeError = await Assert.ThrowsAsync<StagedUploadAccessException>(() =>
                store.ConsumeAndDeleteAsync(staged.UploadId, 7, "hash"));
            Assert.Equal(StagedUploadAccessException.NotFoundErrorCode, consumeError.ErrorCode);
        }

        // The original upload in A is untouched by the refused B attempts.
        Assert.True(File.Exists(Path.Combine(
            Layout().StagedUploadsDirectory(_tenantA),
            await StorageFileNameAsync(_tenantA, staged.UploadId))));

        using (EnterTenant(_tenantA))
        {
            await using (StagedUploadClaim claim = await store.OpenVerifiedClaimAsync(
                staged.UploadId, 7, "hash", "collegial", "2026/2027", "massar-roster"))
            {
                Assert.Equal("payload-a", await ReadAllAsync(claim.Content));
            }
            await store.ConsumeAndDeleteAsync(staged.UploadId, 7, "hash");
        }

        Assert.False(File.Exists(Path.Combine(
            Layout().StagedUploadsDirectory(_tenantA),
            await StorageFileNameAsync(_tenantA, staged.UploadId))));
    }

    [Fact]
    public async Task T13TenantQuotaExhaustedInADoesNotBlockB()
    {
        TenantStagedUploadStore store = await CreateStoreAsync(perTenantMaxTotalBytes: 10);

        await StageInScopeAsync(store, _tenantA, "12345678");
        using (EnterTenant(_tenantA))
        {
            StagedUploadTooLargeException quota = await Assert.ThrowsAsync<StagedUploadTooLargeException>(() =>
                store.StageAsync(Payload("87654321"), "second.xlsx", 7, "hash", "collegial", "2026/2027", "massar-roster"));
            Assert.Equal(StagedUploadTooLargeException.QuotaExceededErrorCode, quota.ErrorCode);
        }

        ImportStagedUploadResponse stagedB = await StageInScopeAsync(store, _tenantB, "12345678");
        Assert.False(string.IsNullOrWhiteSpace(stagedB.UploadId));
    }

    [Fact]
    public async Task T13PurgeInARemovesOnlyASchoolExpiredUploads()
    {
        TenantStagedUploadStore store = await CreateStoreAsync();
        ImportStagedUploadResponse expiredA = await StageInScopeAsync(store, _tenantA, "expired-a");
        ImportStagedUploadResponse expiredB = await StageInScopeAsync(store, _tenantB, "expired-b");

        _clock.Advance(TimeSpan.FromMinutes(61));
        ImportStagedUploadResponse validA = await StageInScopeAsync(store, _tenantA, "valid-a");
        ImportStagedUploadResponse validB = await StageInScopeAsync(store, _tenantB, "valid-b");

        StagedUploadPurgeResult result;
        using (EnterTenant(_tenantA))
        {
            result = await store.PurgeWithSummaryAsync();
        }

        Assert.Equal(1, result.PurgedCount);
        Assert.False(await RowExistsAsync(_tenantA, expiredA.UploadId));
        Assert.True(await RowExistsAsync(_tenantA, validA.UploadId));
        Assert.True(await RowExistsAsync(_tenantB, expiredB.UploadId));
        Assert.True(await RowExistsAsync(_tenantB, validB.UploadId));

        using (EnterTenant(_tenantB))
        {
            var expired = await Assert.ThrowsAsync<StagedUploadAccessException>(() => store.OpenVerifiedClaimAsync(
                expiredB.UploadId, 7, "hash", "collegial", "2026/2027", "massar-roster"));
            Assert.Equal(StagedUploadAccessException.ExpiredErrorCode, expired.ErrorCode);
            await using StagedUploadClaim claim = await store.OpenVerifiedClaimAsync(
                validB.UploadId, 7, "hash", "collegial", "2026/2027", "massar-roster");
            Assert.Equal("valid-b", await ReadAllAsync(claim.Content));
        }
    }

    [Fact]
    public async Task T27StorageFailureDuringStageLeavesNoPartialFileOrRowAndReadsContinue()
    {
        TenantStagedUploadStore store = await CreateStoreAsync();

        using (EnterTenant(_tenantA))
        {
            TenantStorageUnavailableException failure = await Assert.ThrowsAsync<TenantStorageUnavailableException>(() =>
                store.StageAsync(new FailingStream(), "roster.xlsx", 7, "hash", "collegial", "2026/2027", "massar-roster"));
            Assert.Equal(TenantStorageUnavailableException.DefaultErrorCode, failure.ErrorCode);
            Assert.Equal(503, failure.StatusCode);
        }

        string stagedDirectory = Layout().StagedUploadsDirectory(_tenantA);
        Assert.True(!Directory.Exists(stagedDirectory)
            || !Directory.EnumerateFiles(stagedDirectory).Any());
        Assert.Equal(0, await CountRowsAsync(_tenantA));

        // Reads and further staging in both tenants keep working afterwards.
        ImportStagedUploadResponse stagedA = await StageInScopeAsync(store, _tenantA, "after-failure-a");
        ImportStagedUploadResponse stagedB = await StageInScopeAsync(store, _tenantB, "after-failure-b");
        Assert.False(string.IsNullOrWhiteSpace(stagedA.UploadId));
        Assert.False(string.IsNullOrWhiteSpace(stagedB.UploadId));

        using (EnterTenant(_tenantA))
        {
            await using StagedUploadClaim claim = await store.OpenVerifiedClaimAsync(
                stagedA.UploadId, 7, "hash", "collegial", "2026/2027", "massar-roster");
            Assert.Equal("after-failure-a", await ReadAllAsync(claim.Content));
        }
    }

    [Fact]
    public async Task T27PlatformQuotaBlocksNewStagingWhileVerifiedReadsContinue()
    {
        TenantStagedUploadStore store = await CreateStoreAsync(
            perTenantMaxTotalBytes: 1_000_000,
            platformMaxTotalBytes: 10);

        ImportStagedUploadResponse stagedA = await StageInScopeAsync(store, _tenantA, "12345678");
        await Assert.ThrowsAsync<StagedUploadTooLargeException>(() =>
            StageInScopeAsync(store, _tenantB, "12345678"));
        await StageInScopeAsync(store, _tenantB, "12");

        using (EnterTenant(_tenantA))
        {
            StagedUploadTooLargeException quota = await Assert.ThrowsAsync<StagedUploadTooLargeException>(() =>
                store.StageAsync(Payload("more-data"), "more.xlsx", 7, "hash", "collegial", "2026/2027", "massar-roster"));
            Assert.Equal(StagedUploadTooLargeException.QuotaExceededErrorCode, quota.ErrorCode);

            await using StagedUploadClaim claim = await store.OpenVerifiedClaimAsync(
                stagedA.UploadId, 7, "hash", "collegial", "2026/2027", "massar-roster");
            Assert.Equal("12345678", await ReadAllAsync(claim.Content));
        }
    }

    [Fact]
    public async Task StagedUploadWithoutTenantOperationFailsClosed()
    {
        TenantStagedUploadStore store = await CreateStoreAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.StageAsync(Payload("x"), "x.xlsx", 7, "hash", "collegial", "2026/2027", "massar-roster"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PurgeExpiredAsync());
    }

    [Fact]
    public async Task T21StagedUploadPurgerRunsPerTenantWithFreshScopes()
    {
        TenantStagedUploadStore store = await CreateStoreAsync();
        ImportStagedUploadResponse expiredA = await StageInScopeAsync(store, _tenantA, "purge-a");
        ImportStagedUploadResponse expiredB = await StageInScopeAsync(store, _tenantB, "purge-b");
        _clock.Advance(TimeSpan.FromMinutes(61));

        var runner = new TenantBackgroundJobRunner(
            (tenantId, ct) =>
            {
                _currentTenant = tenantId;
                return Task.FromResult(NewDestination(tenantId));
            },
            _scope,
            _clock);
        var purger = new TenantStagedUploadPurger(runner, store);

        // MaxParallelism 1: the synthetic switching factory keys off one current-tenant
        // field, which only mirrors reality when attempts do not overlap.
        IReadOnlyList<TenantBackgroundJobOutcome> outcomes =
            await purger.PurgeTenantsAsync(
                [_tenantA, _tenantB],
                new TenantBackgroundJobOptions(MaxParallelism: 1));

        Assert.Equal(2, outcomes.Count);
        Assert.All(outcomes, outcome => Assert.Equal(TenantBackgroundJobStatus.Succeeded, outcome.Status));
        Assert.False(await RowExistsAsync(_tenantA, expiredA.UploadId));
        Assert.False(await RowExistsAsync(_tenantB, expiredB.UploadId));
    }

    private async Task<TenantStagedUploadStore> CreateStoreAsync(
        long perTenantMaxTotalBytes = 50L * 1024L * 1024L,
        long platformMaxTotalBytes = 512L * 1024L * 1024L)
    {
        Pencil2.Infrastructure.Encryption.SqliteConnectionFactory.EnsureInitialized();
        foreach (Guid tenantId in new[] { _tenantA, _tenantB })
        {
            if (_factories.ContainsKey(tenantId))
            {
                continue;
            }

            string dbPath = Path.Combine(_testDir, $"operational-{tenantId:N}.db");
            var options = new DbContextOptionsBuilder<ServerOperationalDbContext>()
                .UseSqlite($"Data Source={dbPath};Default Timeout=30;Pooling=False")
                .Options;
            var factory = new TestDbContextFactory(options);
            _factories.Add(tenantId, factory);
            await using ServerOperationalDbContext db = await factory.CreateDbContextAsync();
            await db.EnsureOperationalSchemaAsync();
        }

        var resourceOptions = new TenantResourceOptions
        {
            StorageRoot = Path.Combine(_testDir, "storage"),
            StagedUploadsPerTenantMaxTotalBytes = perTenantMaxTotalBytes,
            StagedUploadsPlatformMaxTotalBytes = platformMaxTotalBytes,
        };
        var layout = new TenantFileLayout(resourceOptions);
        var baseOptions = new StagedUploadOptions
        {
            RootDirectory = Path.Combine(_testDir, "unused-shared-root"),
            MaxFileSizeBytes = 1024L * 1024L,
            MaxTotalBytes = 512L * 1024L * 1024L,
            DefaultTtlMinutes = 60,
            PurgeBatchSize = 100,
        };
        return new TenantStagedUploadStore(
            new SwitchingFactory(() => _currentTenant, _factories),
            _clock,
            Options.Create(baseOptions),
            layout,
            resourceOptions,
            _scope,
            new TenantStorageQuotaGuard(layout, resourceOptions));
    }

    private TenantResourceOptions ResourceOptions() => new()
    {
        StorageRoot = Path.Combine(_testDir, "storage"),
        StagedUploadsPerTenantMaxTotalBytes = 50L * 1024L * 1024L,
        StagedUploadsPlatformMaxTotalBytes = 512L * 1024L * 1024L,
    };

    private TenantFileLayout Layout() => new(ResourceOptions());

    private IDisposable EnterTenant(Guid tenantId)
    {
        _currentTenant = tenantId;
        return _scope.Enter(NewDestination(tenantId));
    }

    private TenantDestination NewDestination(Guid tenantId)
    {
        NpgsqlDataSource source = NpgsqlDataSource.Create(
            $"Host=127.0.0.1;Port=5432;Database=tenant_{tenantId:N};Username=synthetic_app;Password=synthetic-test-password");
        _dataSources.Add(source);
        return new TenantDestination(
            tenantId,
            "cluster-test",
            $"tenant_{tenantId:N}",
            AccessGeneration: 1,
            Revision: 1,
            CredentialVersion: 1,
            DataSource: source);
    }

    private async Task<ImportStagedUploadResponse> StageInScopeAsync(
        TenantStagedUploadStore store, Guid tenantId, string payload)
    {
        using (EnterTenant(tenantId))
        {
            return await store.StageAsync(
                Payload(payload), "roster.xlsx", 7, "hash", "collegial", "2026/2027", "massar-roster");
        }
    }

    private async Task<string> StorageFileNameAsync(Guid tenantId, string uploadId)
    {
        await using ServerOperationalDbContext db = await _factories[tenantId].CreateDbContextAsync();
        ServerStagedUploadRow? row = await db.StagedUploads.AsNoTracking().SingleAsync(r => r.UploadId == uploadId);
        return row.StorageRelativePath;
    }

    private async Task<bool> RowExistsAsync(Guid tenantId, string uploadId)
    {
        await using ServerOperationalDbContext db = await _factories[tenantId].CreateDbContextAsync();
        return await db.StagedUploads.AsNoTracking().AnyAsync(r => r.UploadId == uploadId);
    }

    private async Task<int> CountRowsAsync(Guid tenantId)
    {
        await using ServerOperationalDbContext db = await _factories[tenantId].CreateDbContextAsync();
        return await db.StagedUploads.AsNoTracking().CountAsync();
    }

    private static MemoryStream Payload(string text) => new(Encoding.UTF8.GetBytes(text));

    private static async Task<string> ReadAllAsync(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current { get; private set; } = now;

        public override DateTimeOffset GetUtcNow() => Current;

        public void Advance(TimeSpan delta) => Current = Current.Add(delta);
    }

    private sealed class TestDbContextFactory(DbContextOptions<ServerOperationalDbContext> options)
        : IDbContextFactory<ServerOperationalDbContext>
    {
        public ServerOperationalDbContext CreateDbContext() => new(options);

        public Task<ServerOperationalDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ServerOperationalDbContext(options));
        }
    }

    private sealed class SwitchingFactory(
        Func<Guid> currentTenant,
        IReadOnlyDictionary<Guid, IDbContextFactory<ServerOperationalDbContext>> factories)
        : IDbContextFactory<ServerOperationalDbContext>
    {
        public ServerOperationalDbContext CreateDbContext() =>
            factories[currentTenant()].CreateDbContext();

        public Task<ServerOperationalDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            factories[currentTenant()].CreateDbContextAsync(cancellationToken);
    }

    /// <summary>Yields one chunk, then simulates a full disk mid-write.</summary>
    private sealed class FailingStream : Stream
    {
        private bool _yielded;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!_yielded)
            {
                _yielded = true;
                byte[] bytes = Encoding.UTF8.GetBytes("partial");
                Array.Copy(bytes, 0, buffer, offset, bytes.Length);
                return bytes.Length;
            }

            throw new IOException("Synthetic storage full.");
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_yielded)
            {
                _yielded = true;
                byte[] bytes = Encoding.UTF8.GetBytes("partial");
                bytes.AsSpan().CopyTo(buffer.Span);
                return ValueTask.FromResult(bytes.Length);
            }

            throw new IOException("Synthetic storage full.");
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
