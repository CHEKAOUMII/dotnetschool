// M0 EF stores: settings, school identity and sign-in credentials. Account
// administration lives in EfUserAdminStore. Contexts are leased from the ambient
// unit-of-work scope; outside a unit each operation keeps its short-lived context.

using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfSettingsStore : ISettingsStore
{
    private readonly AmbientDbScope _db;

    public EfSettingsStore(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        return await db.Settings.AsNoTracking().Where(s => s.Key == key)
            .Select(s => s.Value).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        SettingRow? row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct).ConfigureAwait(false);
        if (row is null)
        {
            db.Settings.Add(new SettingRow { Key = key, Value = value });
        }
        else
        {
            row.Value = value;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}

public sealed class EfSchoolIdentityStore : ISchoolIdentityStore
{
    private readonly AmbientDbScope _db;

    public EfSchoolIdentityStore(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        Dictionary<string, string> map = await db.SchoolIdentity.AsNoTracking()
            .ToDictionaryAsync(r => r.Key, r => r.Value, ct).ConfigureAwait(false);
        return SchoolIdentity.FromMap(map);
    }

    public async Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        Dictionary<string, SchoolIdentityRow> existing = await db.SchoolIdentity
            .ToDictionaryAsync(r => r.Key, ct).ConfigureAwait(false);
        foreach ((string key, string value) in identity.ToMap())
        {
            if (existing.TryGetValue(key, out SchoolIdentityRow? row))
            {
                row.Value = value;
            }
            else
            {
                db.SchoolIdentity.Add(new SchoolIdentityRow { Key = key, Value = value });
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>Login credentials + lockout state (<see cref="IUserCredentialStore"/>).</summary>
public sealed class EfUserCredentialStore : IUserCredentialStore
{
    private readonly AmbientDbScope _db;
    private readonly TimeProvider _clock;

    public EfUserCredentialStore(
        IDbContextFactory<Pencil2DbContext> factory, TimeProvider clock, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _clock = clock;
    }

    public async Task<IReadOnlyList<UserCredential>> FindByNameAsync(string userName, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        string name = userName.Trim();
        IQueryable<UserAccount> query;
        if (db.Database.IsNpgsql())
        {
            // Lock only the matching accounts until the session is issued. A reset
            // either precedes verification or revokes the new session afterwards.
            query = db.Users.FromSql($"""
                SELECT * FROM users
                WHERE NOT disabled AND (name = {name} OR email COLLATE pencil2_nocase = {name})
                ORDER BY id FOR UPDATE
                """);
        }
        else
        {
            query = db.Users.Where(u => !u.Disabled).Where(u =>
                EF.Functions.Collate(u.Name, "NOCASE") == name
                || (u.Email != null && EF.Functions.Collate(u.Email, "NOCASE") == name));
        }

        // Every matching account is returned on purpose: a username that equals
        // another account's email must surface as an ambiguous identifier, not as
        // whichever account happens to have the lower id.
        List<UserAccount> users = await query.AsNoTracking()
            .OrderBy(u => u.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return users
            .Select(user => new UserCredential(
                user.Id, user.Name, user.Email, user.Role, user.PasswordHash, user.MustChangePassword,
                AsUtc(user.TemporaryPasswordExpiresAtUtc)))
            .ToList();
    }

    public async Task<UserCredential?> FindByIdAsync(long userId, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        UserAccount? user = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId && !u.Disabled)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (user is null)
        {
            return null;
        }

        return new UserCredential(
            user.Id, user.Name, user.Email, user.Role, user.PasswordHash,
            user.MustChangePassword, AsUtc(user.TemporaryPasswordExpiresAtUtc));
    }

    public async Task<LockoutPolicy.AttemptRecord?> GetAttemptsAsync(long userId, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        LoginAttemptRow? row = await db.LoginAttempts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.UserId == userId, ct).ConfigureAwait(false);
        return row is null ? null : new LockoutPolicy.AttemptRecord(row.Attempts, row.LockedUntilMs, row.UpdatedAtMs);
    }

    public async Task SaveAttemptsAsync(long userId, LockoutPolicy.AttemptRecord? record, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        LoginAttemptRow? row = await db.LoginAttempts.FirstOrDefaultAsync(a => a.UserId == userId, ct).ConfigureAwait(false);
        if (record is null)
        {
            if (row is not null)
            {
                db.LoginAttempts.Remove(row);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return;
        }

        if (row is null)
        {
            row = new LoginAttemptRow { UserId = userId };
            db.LoginAttempts.Add(row);
        }

        row.Attempts = record.Attempts;
        row.LockedUntilMs = record.LockedUntilMs;
        row.UpdatedAtMs = record.UpdatedAtMs;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// N11: single-statement increment. SQLite evaluates the conflict update and
    /// RETURNING under one write lock, so concurrent failures both count.
    /// </summary>
    public async Task<LockoutPolicy.AttemptRecord> RegisterFailedAttemptAsync(
        long userId, long nowMs, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        await db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);

        (long Attempts, long LockedUntilMs, long UpdatedAtMs) row =
            await ExecuteAttemptUpsertAsync(db, userId, nowMs, ct).ConfigureAwait(false);

        // The increment is atomic; the schedule stays in LockoutPolicy so the
        // fixture parity tests keep covering it. A second statement is only
        // needed on the attempt that starts a lock.
        long lockUntil = row.Attempts >= LockoutPolicy.MaxAttemptsBeforeLock
            ? nowMs + LockoutPolicy.NextLockoutDurationMs(row.Attempts)
            : row.LockedUntilMs;
        if (lockUntil != row.LockedUntilMs)
        {
            await using DbCommand update = db.Database.GetDbConnection().CreateCommand();
            update.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            update.CommandText =
                "UPDATE login_attempts SET locked_until_ms = @lockUntil WHERE user_id = @userId " +
                "AND attempts = @attempts;";
            AddParameter(update, "@lockUntil", lockUntil);
            AddParameter(update, "@userId", userId);
            AddParameter(update, "@attempts", row.Attempts);
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            row = (row.Attempts, lockUntil, row.UpdatedAtMs);
        }

        return new LockoutPolicy.AttemptRecord(row.Attempts, row.LockedUntilMs, row.UpdatedAtMs);
    }

    private static async Task<(long Attempts, long LockedUntilMs, long UpdatedAtMs)>
        ExecuteAttemptUpsertAsync(
            Pencil2DbContext db, long userId, long nowMs, CancellationToken ct)
    {
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            INSERT INTO login_attempts (user_id, attempts, locked_until_ms, updated_at_ms)
            VALUES (@userId, 1, 0, @nowMs)
            ON CONFLICT(user_id) DO UPDATE SET
                attempts = CASE
                    WHEN login_attempts.updated_at_ms > 0
                     AND @nowMs - login_attempts.updated_at_ms > @ttl
                    THEN 1
                    ELSE login_attempts.attempts + 1
                END,
                locked_until_ms = CASE
                    WHEN login_attempts.updated_at_ms > 0
                     AND @nowMs - login_attempts.updated_at_ms > @ttl
                    THEN 0
                    ELSE login_attempts.locked_until_ms
                END,
                updated_at_ms = @nowMs
            RETURNING attempts, locked_until_ms, updated_at_ms;
            """;
        AddParameter(command, "@userId", userId);
        AddParameter(command, "@nowMs", nowMs);
        AddParameter(command, "@ttl", LockoutPolicy.AttemptTtlMs);
        await using DbDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException("login_attempts upsert returned no row.");
        }

        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    private static void AddParameter(DbCommand command, string name, long value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.Int64;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    public async Task UpdatePasswordHashAsync(long userId, string newHash, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        UserAccount? user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct).ConfigureAwait(false);
        if (user is null)
        {
            return;
        }

        user.PasswordHash = newHash;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdatePasswordAsync(
        long userId, string newHash, bool mustChange, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        UserAccount? user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct).ConfigureAwait(false);
        if (user is null)
        {
            return;
        }

        user.PasswordHash = newHash;
        user.MustChangePassword = mustChange;
        // A completed mandatory change clears the temporary-secret expiry; writing
        // a new must-change credential through this port issues a fresh 72-hour
        // window (creation and reset use EfUserAdminStore, which does the same).
        user.TemporaryPasswordExpiresAtUtc = mustChange
            ? _clock.GetUtcNow().UtcDateTime.Add(LoginService.TemporaryPasswordLifetime)
            : null;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static DateTimeOffset? AsUtc(DateTime? value) =>
        value.HasValue
            ? new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc))
            : null;

    /// <summary>Stamps last_login_at after a successful login.</summary>
    public async Task TouchLastLoginAsync(long userId, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        UserAccount? user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct).ConfigureAwait(false);
        if (user is null)
        {
            return;
        }

        user.LastLoginAt = _clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>Resolves absence/correspondence student ownership against the students table.</summary>
public sealed class EfAbsenceStudentResolver : IAbsenceStudentResolver
{
    private readonly AmbientDbScope _db;

    public EfAbsenceStudentResolver(
        IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<AbsenceStudentOwner?> ResolveAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        var row = await db.Students.AsNoTracking()
            .Where(s => s.Code == studentCode && s.SchoolYear == schoolYear)
            .Select(s => new { s.Id, s.Code, s.CycleCode })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return row is null ? null : ToOwner(row.Id, row.Code, row.CycleCode, cycleCode);
    }

    public async Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
        IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        string[] codes = keys
            .Select(k => (k.StudentCode ?? string.Empty).Trim())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        string[] years = keys
            .Select(k => k.SchoolYear)
            .Where(y => !string.IsNullOrWhiteSpace(y))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var students = new List<Student>(codes.Length);
        foreach (string[] chunk in codes.Chunk(500))
        {
            students.AddRange(await db.Students.AsNoTracking()
                .Where(s => years.Contains(s.SchoolYear) && chunk.Contains(s.Code))
                .ToListAsync(ct).ConfigureAwait(false));
        }

        Dictionary<(string Code, string Year), Student> byKey = students
            .GroupBy(s => (s.Code, s.SchoolYear))
            .ToDictionary(g => g.Key, g => g.First());
        var owners = new AbsenceStudentOwner?[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            string code = (keys[i].StudentCode ?? string.Empty).Trim();
            owners[i] = byKey.TryGetValue((code, keys[i].SchoolYear), out Student? student)
                ? ToOwner(student.Id, student.Code, student.CycleCode, cycleCode)
                : null;
        }

        return owners;
    }

    public async Task<AbsenceStudentOwner?> FindByIdAsync(
        long id, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        var row = await db.Students.AsNoTracking()
            .Where(s => s.Id == id && s.SchoolYear == schoolYear)
            .Select(s => new { s.Id, s.Code, s.CycleCode })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return row is null ? null : ToOwner(row.Id, row.Code, row.CycleCode, cycleCode);
    }

    private static AbsenceStudentOwner ToOwner(long id, string code, string rowCycle, string requestedCycle) =>
        new(id, code, rowCycle, ForeignCycle: !string.Equals(rowCycle, requestedCycle, StringComparison.Ordinal));
}
