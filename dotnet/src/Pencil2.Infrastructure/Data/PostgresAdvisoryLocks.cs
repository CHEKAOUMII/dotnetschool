using System.Buffers.Binary;
using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Transaction-scoped PostgreSQL advisory locks (<c>pg_advisory_xact_lock</c> /
/// <c>pg_advisory_xact_lock_shared</c>). Never uses session-level <c>pg_advisory_lock</c>.
/// Keys are derived deterministically via SHA-256 with distinct domain prefixes so they are
/// stable across processes and restarts.
/// </summary>
public static class PostgresAdvisoryLocks
{
    private const string YearLockPrefix = "pencil2:year:";
    private const string AbsenceMonthLockPrefix = "pencil2:absence-month:";
    private const string AccountLockPrefix = "pencil2:user-accounts";

    /// <summary>
    /// Computes a deterministic 64-bit advisory lock key for a school year.
    /// </summary>
    public static long ComputeYearLockKey(string schoolYear)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return ComputeLockKey($"{YearLockPrefix}{schoolYear.Trim()}");
    }

    /// <summary>
    /// Computes a deterministic 64-bit advisory lock key for a student's monthly absence bucket.
    /// </summary>
    public static long ComputeAbsenceMonthLockKey(string studentCode, string schoolYear, string month)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(month);
        return ComputeLockKey(
            $"{AbsenceMonthLockPrefix}{studentCode.Trim()}\0{schoolYear.Trim()}\0{month.Trim()}");
    }

    /// <summary>
    /// Acquires a transaction-scoped shared advisory lock for <paramref name="schoolYear"/>.
    /// No-op on non-PostgreSQL providers; throws <see cref="InvalidOperationException"/> if called
    /// outside an active PostgreSQL transaction.
    /// </summary>
    public static Task AcquireSharedYearLockAsync(DbContext db, string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        long key = ComputeYearLockKey(schoolYear);
        return AcquireLockAsync(db, key, shared: true, ct);
    }

    /// <summary>
    /// Acquires a transaction-scoped exclusive advisory lock for <paramref name="schoolYear"/>.
    /// No-op on non-PostgreSQL providers; throws <see cref="InvalidOperationException"/> if called
    /// outside an active PostgreSQL transaction.
    /// </summary>
    public static Task AcquireExclusiveYearLockAsync(DbContext db, string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        long key = ComputeYearLockKey(schoolYear);
        return AcquireLockAsync(db, key, shared: false, ct);
    }

    /// <summary>
    /// Acquires a transaction-scoped exclusive advisory lock for a student's monthly absence bucket.
    /// No-op on non-PostgreSQL providers; throws <see cref="InvalidOperationException"/> if called
    /// outside an active PostgreSQL transaction.
    /// </summary>
    public static Task AcquireAbsenceMonthLockAsync(
        DbContext db, string studentCode, string schoolYear, string month, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        long key = ComputeAbsenceMonthLockKey(studentCode, schoolYear, month);
        return AcquireLockAsync(db, key, shared: false, ct);
    }

    /// <summary>
    /// Acquires the transaction-scoped advisory lock that serializes every account
    /// write across server instances. Holders re-read actor and target inside the
    /// transaction, so the active Directeur count and identifier reservation are
    /// evaluated against committed state. No-op on non-PostgreSQL providers; throws
    /// <see cref="InvalidOperationException"/> outside an active PostgreSQL transaction.
    /// </summary>
    public static Task AcquireAccountLockAsync(DbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return AcquireLockAsync(db, ComputeLockKey(AccountLockPrefix), shared: false, ct);
    }

    private static long ComputeLockKey(string domainInput)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(domainInput);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(utf8, hash);
        return BinaryPrimitives.ReadInt64LittleEndian(hash);
    }

    private static async Task AcquireLockAsync(DbContext db, long key, bool shared, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql())
        {
            return;
        }

        IDbContextTransaction? currentTransaction = db.Database.CurrentTransaction;
        if (currentTransaction is null)
        {
            throw new InvalidOperationException(
                "PostgreSQL transaction-scoped advisory locks require an active database transaction.");
        }

        DbConnection connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }

        await using DbCommand command = connection.CreateCommand();
        command.Transaction = currentTransaction.GetDbTransaction();
        if (shared)
        {
            command.CommandText = "SELECT pg_advisory_xact_lock_shared(@key)";
        }
        else
        {
            command.CommandText = "SELECT pg_advisory_xact_lock(@key)";
        }

        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = "@key";
        parameter.DbType = DbType.Int64;
        parameter.Value = key;
        command.Parameters.Add(parameter);

        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
