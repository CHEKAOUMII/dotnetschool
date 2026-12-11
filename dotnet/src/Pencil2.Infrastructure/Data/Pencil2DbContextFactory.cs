// F7/F8: runtime context factory + connection interceptor.
// Every physical connection opened through EF gets: SQLCipher key (when enabled),
// then the standard pragmas from Electron context.js R3
// (WAL, FK, busy_timeout=5000, synchronous=NORMAL, wal_autocheckpoint=1000).

using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;
using System.Globalization;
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
    private readonly string? _dbPath;
    private readonly Func<byte[]?>? _keyProvider;
    private readonly bool _encryptionEnabled;
    private readonly Lazy<bool>? _cipherProviderVerified;
    private readonly string? _connectionString;
    private readonly int? _maxPoolSize;
    private readonly int? _commandTimeoutSeconds;
    private readonly TimeProvider _clock;
    private readonly Func<ICurrentUser> _currentUserAccessor;
    private readonly AuditSaveChangesInterceptor _auditInterceptor;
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
        Provider = DatabaseProvider.Sqlite;
        _dbPath = dbPath;
        _keyProvider = keyProvider;
        _encryptionEnabled = encryptionEnabled;
        _clock = clock ?? TimeProvider.System;
        ICurrentUser resolvedUser = currentUser ?? SystemCurrentUser.Instance;
        _currentUserAccessor = () => resolvedUser;
        _snapshotAccessor = snapshotAccessor;
        _auditInterceptor = new AuditSaveChangesInterceptor(_clock, _currentUserAccessor);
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

    private Pencil2DbContextFactory(
        string connectionString,
        TimeProvider? clock,
        Func<ICurrentUser>? currentUserAccessor,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor,
        int? maxPoolSize,
        int? commandTimeoutSeconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        if (maxPoolSize.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPoolSize.Value);
        }

        if (commandTimeoutSeconds.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(commandTimeoutSeconds.Value);
        }

        Provider = DatabaseProvider.PostgreSql;
        _connectionString = connectionString;
        _maxPoolSize = maxPoolSize;
        _commandTimeoutSeconds = commandTimeoutSeconds;
        _clock = clock ?? TimeProvider.System;
        _currentUserAccessor = currentUserAccessor ?? (() => SystemCurrentUser.Instance);
        _snapshotAccessor = snapshotAccessor;
        _auditInterceptor = new AuditSaveChangesInterceptor(_clock, _currentUserAccessor);
    }

    /// <summary>Database engine provider targeted by this factory.</summary>
    public DatabaseProvider Provider { get; }

    /// <summary>Creates a <see cref="Pencil2DbContextFactory"/> configured for PostgreSQL via Npgsql.</summary>
    public static Pencil2DbContextFactory CreatePostgreSql(
        string connectionString,
        TimeProvider? clock = null,
        Func<ICurrentUser>? currentUserAccessor = null,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor = null,
        int? maxPoolSize = null,
        int? commandTimeoutSeconds = null) =>
        new(
            connectionString,
            clock,
            currentUserAccessor,
            snapshotAccessor,
            maxPoolSize,
            commandTimeoutSeconds);

    public Pencil2DbContext CreateDbContext()
    {
        long perfStartedAt = DbPerfDiagnostics.Enabled ? Stopwatch.GetTimestamp() : 0;

        // Do not suppress PendingModelChangesWarning: a model/migration mismatch must
        // fail at migrate/startup instead of silently running against a stale schema.
        var options = new DbContextOptionsBuilder<Pencil2DbContext>();
        if (Provider == DatabaseProvider.PostgreSql)
        {
            options
                .UseNpgsql(
                    PostgresConnectionStringHelper.BuildConnectionString(
                        _connectionString!,
                        _maxPoolSize,
                        _commandTimeoutSeconds),
                    npgsql => npgsql.MigrationsAssembly("Pencil2.Infrastructure.PostgreSql"))
                .AddInterceptors(_auditInterceptor);
        }
        else
        {
            // R4: fail closed before the first encrypted connection is opened.
            _ = _encryptionEnabled && _cipherProviderVerified!.Value;

            options
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(_dbPath!))
                .AddInterceptors(
                    new SqlitePragmaInterceptor(_keyProvider!, _encryptionEnabled),
                    _auditInterceptor);
        }

        if (perfStartedAt != 0)
        {
            options.AddInterceptors(new DbPerfConnectionInterceptor(), new DbPerfCommandInterceptor());
        }

        ICurrentUser currentUser = _currentUserAccessor() ?? SystemCurrentUser.Instance;
        var context = new Pencil2DbContext(options.Options, _clock, currentUser, _snapshotAccessor);
        if (perfStartedAt != 0)
        {
            DbPerfDiagnostics.RecordContextCreated(
                (Stopwatch.GetTimestamp() - perfStartedAt) * 1000.0 / Stopwatch.Frequency);
        }

        return context;
    }
}

/// <summary>
/// Discoverable DB marker provider:
/// <c>dotnet-trace collect --providers Pencil2-Performance-Db</c>. Payloads
/// carry only kinds, durations, and technical type names.
/// </summary>
[EventSource(Name = "Pencil2-Performance-Db")]
public sealed class Pencil2DbPerfEventSource : EventSource
{
    public static Pencil2DbPerfEventSource Instance { get; } = new();

    [Event(1, Level = EventLevel.Warning)]
    public void SlowCommand(
        string kind, double durationMs, double thresholdMs, string mode, string contextType)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(contextType);
        WriteEvent(1, kind, durationMs, thresholdMs, mode, contextType);
    }

    /// <summary>
    /// One EF-level (logical) connection open. <paramref name="durationMs"/> is
    /// -1 when no paired opening was observed (e.g. already-open connection);
    /// it measures EF open plus the pragma/key interceptor, not a proven
    /// physical native open (pool reuse inside Microsoft.Data.Sqlite is not
    /// observable from EF interceptors).
    /// </summary>
    [Event(2, Level = EventLevel.Informational)]
    public void ConnectionOpened(
        double durationMs,
        string mode,
        bool sameConnectionObjectAgain,
        long logicalOpenSequenceWithinContext,
        string contextType)
    {
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(contextType);
        WriteEvent(2, durationMs, mode, sameConnectionObjectAgain, logicalOpenSequenceWithinContext, contextType);
    }

    [Event(3, Level = EventLevel.Informational)]
    public void ContextCreated(double durationMs) => WriteEvent(3, durationMs);
}

/// <summary>
/// Entry points for the opt-in, sanitized DB diagnostics. The record methods
/// accept only durations, operation kinds, and technical type names, so SQL
/// text, parameter values, row data, and credentials cannot reach the
/// markers. Disabled by default (<c>PENCIL2_PERF</c> unset); every method is
/// then an immediate no-op and the interceptors below pass results through.
/// </summary>
public static class DbPerfDiagnostics
{
    private sealed record DbPerfOptions(bool Enabled, double SlowCommandThresholdMs, long MaxRepetitiveEvents);

    private static readonly Lazy<DbPerfOptions> s_options = new(LoadOptions);
    private static readonly Meter s_meter = new("Pencil2.Performance");
    private static readonly Histogram<double> s_commandMs =
        s_meter.CreateHistogram<double>("pencil2.perf.db.command_ms", unit: "ms");
    private static readonly Histogram<double> s_connectionOpenMs =
        s_meter.CreateHistogram<double>("pencil2.perf.db.connection_open_ms", unit: "ms");
    private static readonly Histogram<double> s_contextCreatedMs =
        s_meter.CreateHistogram<double>("pencil2.perf.db.context_created_ms", unit: "ms");
    private static readonly Counter<long> s_slowCommands =
        s_meter.CreateCounter<long>("pencil2.perf.db.slow_commands");
    private static readonly Counter<long> s_eventsDropped =
        s_meter.CreateCounter<long>("pencil2.perf.events_dropped");

    private static long s_repetitiveEventsEmitted;

    public static bool Enabled => s_options.Value.Enabled;

    public static double SlowCommandThresholdMs => s_options.Value.SlowCommandThresholdMs;

    public static void RecordContextCreated(double durationMs)
    {
        DbPerfOptions options = s_options.Value;
        if (!options.Enabled)
        {
            return;
        }

        try
        {
            s_contextCreatedMs.Record(durationMs);
            if (TryReserveRepetitiveEvent("context_created", options))
            {
                Pencil2DbPerfEventSource.Instance.ContextCreated(durationMs);
            }
        }
        catch (Exception)
        {
            // Diagnostics must never fault a database operation.
        }
    }

    public static void RecordConnectionOpened(
        double durationMs,
        bool durationKnown,
        bool isAsync,
        bool sameConnectionObjectAgain,
        long logicalOpenSequenceWithinContext,
        string? contextType)
    {
        DbPerfOptions options = s_options.Value;
        if (!options.Enabled)
        {
            return;
        }

        try
        {
            string mode = isAsync ? "async" : "sync";
            string safeContextType = SafeTechnicalName(contextType);
            if (durationKnown)
            {
                s_connectionOpenMs.Record(
                    durationMs,
                    new TagList
                    {
                        { "mode", mode },
                        { "same_connection_object", sameConnectionObjectAgain ? "true" : "false" },
                        { "context_type", safeContextType },
                    });
            }

            if (TryReserveRepetitiveEvent("connection_opened", options))
            {
                Pencil2DbPerfEventSource.Instance.ConnectionOpened(
                    durationKnown ? durationMs : -1,
                    mode,
                    sameConnectionObjectAgain,
                    logicalOpenSequenceWithinContext,
                    safeContextType);
            }
        }
        catch (Exception)
        {
            // Diagnostics must never fault a database operation.
        }
    }

    public static void RecordCommandExecuted(
        string kind, double durationMs, bool isAsync, string? contextType)
    {
        DbPerfOptions options = s_options.Value;
        if (!options.Enabled)
        {
            return;
        }

        try
        {
            string safeKind = kind switch
            {
                "reader" or "scalar" or "nonquery" => kind,
                _ => "unknown",
            };
            string mode = isAsync ? "async" : "sync";
            string safeContextType = SafeTechnicalName(contextType);
            s_commandMs.Record(
                durationMs,
                new TagList
                {
                    { "kind", safeKind },
                    { "mode", mode },
                    { "context_type", safeContextType },
                });

            if (durationMs < options.SlowCommandThresholdMs)
            {
                return;
            }

            s_slowCommands.Add(1, new TagList { { "kind", safeKind } });
            if (TryReserveRepetitiveEvent("slow_command", options))
            {
                Pencil2DbPerfEventSource.Instance.SlowCommand(
                    safeKind, durationMs, options.SlowCommandThresholdMs, mode, safeContextType);
            }
        }
        catch (Exception)
        {
            // Diagnostics must never fault a database operation.
        }
    }

    private static bool TryReserveRepetitiveEvent(string category, DbPerfOptions options)
    {
        if (Interlocked.Increment(ref s_repetitiveEventsEmitted) <= options.MaxRepetitiveEvents)
        {
            return true;
        }

        s_eventsDropped.Add(1, new TagList { { "category", category } });
        return false;
    }

    private static string SafeTechnicalName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "none";
        }

        string trimmed = value.Trim();
        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                return "none";
            }
        }

        return trimmed.Length <= 128 ? trimmed : "none";
    }

    private static DbPerfOptions LoadOptions()
    {
        string? enabledValue = Environment.GetEnvironmentVariable("PENCIL2_PERF")?.Trim();
        bool enabled = string.Equals(enabledValue, "1", StringComparison.Ordinal)
            || string.Equals(enabledValue, "true", StringComparison.OrdinalIgnoreCase);

        double slowMs = double.TryParse(
                Environment.GetEnvironmentVariable("PENCIL2_PERF_SLOW_SQL_MS"),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsedSlow)
            ? Math.Clamp(parsedSlow, 1, 60_000)
            : 50;

        long maxEvents = long.TryParse(
                Environment.GetEnvironmentVariable("PENCIL2_PERF_MAX_EVENTS"),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out long parsedMax)
            ? Math.Clamp(parsedMax, 0, 100_000)
            : 500;

        return new DbPerfOptions(enabled, slowMs, maxEvents);
    }
}

/// <summary>
/// Times EF-level connection opens for one context instance. The elapsed
/// opening-to-opened span includes the pragma/key interceptor registered
/// before this one. It is a logical (EF) open, not proof of a physical
/// native open: pooled reuse inside Microsoft.Data.Sqlite cannot be proven
/// from EF events, and the marker says so via <c>durationKnown</c>=-1 cases
/// and the same-object-again flag (same DbConnection object reopened within
/// this context only).
/// </summary>
public sealed class DbPerfConnectionInterceptor : DbConnectionInterceptor
{
    private long _openingTimestamp;
    private bool _hasOpening;
    private string? _openingContextType;
    private long _logicalOpenSequence;
    private WeakReference? _lastConnection;

    public override InterceptionResult ConnectionOpening(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        if (DbPerfDiagnostics.Enabled)
        {
            _openingTimestamp = Stopwatch.GetTimestamp();
            _openingContextType = eventData.Context?.GetType().Name;
            _hasOpening = true;
        }

        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        if (DbPerfDiagnostics.Enabled)
        {
            _openingTimestamp = Stopwatch.GetTimestamp();
            _openingContextType = eventData.Context?.GetType().Name;
            _hasOpening = true;
        }

        return new ValueTask<InterceptionResult>(result);
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        RecordOpened(connection, eventData.Context?.GetType().Name, isAsync: false);

    public override Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        RecordOpened(connection, eventData.Context?.GetType().Name, isAsync: true);
        return Task.CompletedTask;
    }

    private void RecordOpened(DbConnection connection, string? contextType, bool isAsync)
    {
        if (!DbPerfDiagnostics.Enabled)
        {
            return;
        }

        long sequence = Interlocked.Increment(ref _logicalOpenSequence);
        bool durationKnown = _hasOpening;
        double durationMs = durationKnown
            ? (Stopwatch.GetTimestamp() - _openingTimestamp) * 1000.0 / Stopwatch.Frequency
            : -1;
        _hasOpening = false;

        bool sameObjectAgain = _lastConnection?.Target is { } previous
            && ReferenceEquals(previous, connection);
        _lastConnection = new WeakReference(connection);

        DbPerfDiagnostics.RecordConnectionOpened(
            durationMs,
            durationKnown,
            isAsync,
            sameObjectAgain,
            sequence,
            contextType ?? _openingContextType);
        _openingContextType = null;
    }
}

/// <summary>
/// Records executed command durations (reader/scalar/non-query) for slow
/// diagnostics. Failed commands are not timed here; they surface through the
/// normal error paths. The command object is accepted by EF's signature but
/// never inspected: no SQL text, parameter, or row value is read.
/// </summary>
public sealed class DbPerfCommandInterceptor : DbCommandInterceptor
{
    public override DbDataReader ReaderExecuted(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        RecordExecuted("reader", eventData);
        return result;
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        RecordExecuted("reader", eventData);
        await base.ReaderExecutedAsync(command, eventData, result, cancellationToken)
            .ConfigureAwait(false);
        return result;
    }

    public override object? ScalarExecuted(
        DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        RecordExecuted("scalar", eventData);
        return result;
    }

    public override async ValueTask<object?> ScalarExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        object? result,
        CancellationToken cancellationToken = default)
    {
        RecordExecuted("scalar", eventData);
        await base.ScalarExecutedAsync(command, eventData, result, cancellationToken)
            .ConfigureAwait(false);
        return result;
    }

    public override int NonQueryExecuted(
        DbCommand command, CommandExecutedEventData eventData, int result)
    {
        RecordExecuted("nonquery", eventData);
        return result;
    }

    public override async ValueTask<int> NonQueryExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        RecordExecuted("nonquery", eventData);
        await base.NonQueryExecutedAsync(command, eventData, result, cancellationToken)
            .ConfigureAwait(false);
        return result;
    }

    private static void RecordExecuted(string kind, CommandExecutedEventData eventData)
    {
        if (DbPerfDiagnostics.Enabled)
        {
            DbPerfDiagnostics.RecordCommandExecuted(
                kind,
                eventData.Duration.TotalMilliseconds,
                eventData.IsAsync,
                eventData.Context?.GetType().Name);
        }
    }
}
