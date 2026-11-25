// F7/F8: runtime context factory + connection interceptor.
// Every physical connection opened through EF gets: SQLCipher key (when enabled),
// then the standard pragmas from Electron context.js R3
// (WAL, FK, busy_timeout=5000, synchronous=NORMAL, wal_autocheckpoint=1000).

using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Encryption;

namespace Pencil2.Infrastructure.Data;

/// <summary>Runs PRAGMA key + standard pragmas on every opened connection (pool-safe).</summary>
public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
{
    private readonly Func<byte[]?> _keyProvider;
    private readonly bool _encryptionEnabled;

    public SqlitePragmaInterceptor(Func<byte[]?> keyProvider, bool encryptionEnabled)
    {
        _keyProvider = keyProvider;
        _encryptionEnabled = encryptionEnabled;
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        Apply(connection);

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await ApplyAsync(connection, cancellationToken).ConfigureAwait(false);
        await base.ConnectionOpenedAsync(connection, eventData, cancellationToken).ConfigureAwait(false);
    }

    private void Apply(DbConnection connection)
    {
        if (connection is SqliteConnection sqlite)
        {
            byte[]? key = _encryptionEnabled ? _keyProvider() : null;
            try
            {
                SqliteConnectionFactory.ApplyKeyAndPragmas(sqlite, key);
            }
            finally
            {
                ZeroKey(key);
            }
        }
    }

    private async Task ApplyAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        if (connection is SqliteConnection sqlite)
        {
            byte[]? key = _encryptionEnabled ? _keyProvider() : null;
            try
            {
                await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(sqlite, key, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                ZeroKey(key);
            }
        }
    }

    private static void ZeroKey(byte[]? key)
    {
        if (key is not null)
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }
    }
}

public sealed class Pencil2DbContextFactory : IDbContextFactory<Pencil2DbContext>
{
    private readonly string _dbPath;
    private readonly Func<byte[]?> _keyProvider;
    private readonly bool _encryptionEnabled;
    private readonly TimeProvider _clock;
    private readonly ICurrentUser _currentUser;
    private readonly AuditSaveChangesInterceptor _auditInterceptor;
    private readonly Lazy<bool> _cipherProviderVerified;
    private readonly Func<ISchoolYearCalendarSnapshot?>? _snapshotAccessor;

    public Pencil2DbContextFactory(
        string dbPath,
        Func<byte[]?> keyProvider,
        bool encryptionEnabled,
        TimeProvider? clock = null,
        ICurrentUser? currentUser = null,
        Func<string?>? cipherVersionProbe = null,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor = null)
    {
        _dbPath = dbPath;
        _keyProvider = keyProvider;
        _encryptionEnabled = encryptionEnabled;
        _clock = clock ?? TimeProvider.System;
        _currentUser = currentUser ?? SystemCurrentUser.Instance;
        _snapshotAccessor = snapshotAccessor;
        _auditInterceptor = new AuditSaveChangesInterceptor(_clock, _currentUser);
        _cipherProviderVerified = new Lazy<bool>(() =>
        {
            if (cipherVersionProbe is null)
            {
                SqliteConnectionFactory.AssertCipherProvider();
            }
            else
            {
                SqliteConnectionFactory.AssertCipherProvider(cipherVersionProbe);
            }

            return true;
        });
    }

    public Pencil2DbContext CreateDbContext()
    {
        // R4: fail closed before the first encrypted connection is opened.
        _ = _encryptionEnabled && _cipherProviderVerified.Value;

        // Do not suppress PendingModelChangesWarning: a model/migration mismatch must
        // fail at migrate/startup instead of silently running against a stale schema.
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(_dbPath))
            .AddInterceptors(
                new SqlitePragmaInterceptor(_keyProvider, _encryptionEnabled),
                _auditInterceptor)
            .Options;

        return new Pencil2DbContext(options, _clock, _currentUser, _snapshotAccessor);
    }
}
