using System.Data.Common;
using Npgsql;
using Pencil2.Domain.Common;

namespace Pencil2.Infrastructure.Data;

/// <summary>Supported database engine providers for Pencil2.</summary>
public enum DatabaseProvider
{
    Sqlite,
    PostgreSql
}

/// <summary>Configuration options selecting and tuning the Pencil2 database provider.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Database engine provider (defaults to <see cref="DatabaseProvider.Sqlite"/>).</summary>
    public DatabaseProvider Provider { get; set; }

    /// <summary>Provider connection string or database path.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Maximum connection pool size when using PostgreSQL.</summary>
    public int MaxPoolSize { get; set; } = PostgresConnectionStringHelper.DefaultMaxPoolSize;

    /// <summary>Default command timeout in seconds when using PostgreSQL.</summary>
    public int CommandTimeoutSeconds { get; set; } = PostgresConnectionStringHelper.DefaultCommandTimeoutSeconds;
}

/// <summary>
/// Builds and normalizes PostgreSQL connection strings while preserving user-supplied
/// settings (including TLS/SSL options) and applying safe pooling/timeout defaults.
/// </summary>
public static class PostgresConnectionStringHelper
{
    public const int DefaultMaxPoolSize = 20;
    public const int DefaultCommandTimeoutSeconds = 30;
    public const int DefaultConnectionTimeoutSeconds = 15;

    /// <summary>
    /// Normalizes <paramref name="connectionString"/> using <see cref="NpgsqlConnectionStringBuilder"/>,
    /// applying <c>MaxPoolSize</c>, <c>CommandTimeout</c>, and <c>Timeout</c> only when not
    /// explicitly set in <paramref name="connectionString"/> and keeping TLS/SSL mode intact.
    /// </summary>
    public static string BuildConnectionString(
        string connectionString,
        int? maxPoolSize = null,
        int? commandTimeoutSeconds = null)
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

        var raw = new DbConnectionStringBuilder { ConnectionString = connectionString };
        var builder = new NpgsqlConnectionStringBuilder(connectionString);

        if (!HasExplicitSetting(raw, "Maximum Pool Size", "MaxPoolSize"))
        {
            builder.MaxPoolSize = maxPoolSize ?? DefaultMaxPoolSize;
        }

        if (!HasExplicitSetting(raw, "Command Timeout", "CommandTimeout"))
        {
            builder.CommandTimeout = commandTimeoutSeconds ?? DefaultCommandTimeoutSeconds;
        }

        if (!HasExplicitSetting(raw, "Timeout"))
        {
            builder.Timeout = DefaultConnectionTimeoutSeconds;
        }

        return builder.ConnectionString;
    }

    private static bool HasExplicitSetting(DbConnectionStringBuilder raw, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (raw.ContainsKey(key))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Async-flow-scoped <see cref="ICurrentUser"/> implementation so singleton services
/// (such as <see cref="Pencil2DbContextFactory"/> and <see cref="Audit.AuditSaveChangesInterceptor"/>)
/// resolve the active per-request user without captive scoped dependencies.
/// </summary>
public sealed class AmbientCurrentUser : ICurrentUser
{
    private readonly AsyncLocal<ICurrentUser?> _current = new();

    /// <summary>Gets the active <see cref="ICurrentUser"/> in the current async flow, or <see cref="SystemCurrentUser.Instance"/>.</summary>
    public ICurrentUser Current => _current.Value ?? SystemCurrentUser.Instance;

    public long? UserId => Current.UserId;

    public string? UserName => Current.UserName;

    /// <summary>Sets <paramref name="user"/> for the current async flow until the returned scope is disposed.</summary>
    public IDisposable BeginScope(ICurrentUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        ICurrentUser? previous = _current.Value;
        _current.Value = user;
        return new ScopeReset(this, previous);
    }

    private sealed class ScopeReset(AmbientCurrentUser owner, ICurrentUser? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                owner._current.Value = previous;
                _disposed = true;
            }
        }
    }
}
