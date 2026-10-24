// M0 EF stores: settings, school identity, users (login + administration),
// page-role overrides. Contexts are leased from the ambient unit-of-work scope;
// outside a unit each operation keeps its short-lived context.

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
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

    public async Task<UserCredential?> FindByNameAsync(string userName, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        string name = userName.Trim();
        UserAccount? user = await db.Users.AsNoTracking()
            .Where(u => !u.Disabled
                && (EF.Functions.Collate(u.Name, "NOCASE") == name
                    || (u.Email != null && EF.Functions.Collate(u.Email, "NOCASE") == name)))
            .OrderBy(u => u.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return user is null ? null : new UserCredential(user.Id, user.Name, user.Email, user.Role, user.PasswordHash);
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

/// <summary>User directory administration (<see cref="IUserAdminStore"/>).</summary>
public sealed class EfUserAdminStore : IUserAdminStore
{
    private readonly AmbientDbScope _db;
    private readonly IPasswordHasher _hasher;
    private readonly IUnitOfWork _unit;

    public EfUserAdminStore(
        IDbContextFactory<Pencil2DbContext> factory,
        IPasswordHasher hasher,
        AmbientDbScope? ambient = null,
        IUnitOfWork? unit = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _hasher = hasher;
        _unit = unit ?? new EfUnitOfWork(_db);
    }

    public async Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        List<UserAccount> users = await db.Users.AsNoTracking().OrderBy(u => u.Id).ToListAsync(ct).ConfigureAwait(false);
        ILookup<long, string> access = (await db.UserCycleAccess.AsNoTracking().ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(a => a.UserId, a => a.CycleCode);
        return users.Select(u => ToDto(u, access[u.Id].ToList())).ToList();
    }

    public async Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        UserAccount? user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct).ConfigureAwait(false);
        if (user is null)
        {
            return null;
        }

        List<string> cycles = await db.UserCycleAccess.AsNoTracking().Where(a => a.UserId == id)
            .Select(a => a.CycleCode).ToListAsync(ct).ConfigureAwait(false);
        return ToDto(user, cycles);
    }

    public Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Hash before opening the unit: scrypt/PBKDF2 is intentionally slow, and the
        // SQLite write lock must not be held during that CPU-bound window.
        string passwordHash = _hasher.Hash(request.Password);
        return _unit.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _db.Lease();
            Pencil2DbContext db = lease.Context;
            UserAccount user = new()
            {
                Name = request.Name,
                Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email,
                Role = request.Role,
                PasswordHash = passwordHash,
            };
            db.Users.Add(user);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            foreach (string cycle in request.CycleAccess.Distinct(StringComparer.Ordinal))
            {
                db.UserCycleAccess.Add(new UserCycleAccessRow { UserId = user.Id, CycleCode = cycle });
            }

            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return user.Id;
        }, ct);
    }

    public Task SetRoleAsync(long id, string role, CancellationToken ct = default) =>
        MutateAsync(id, u => u.Role = role, ct);

    public Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default) =>
        MutateAsync(id, u => u.Disabled = disabled, ct);

    public Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycleCodes, CancellationToken ct = default) =>
        _unit.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _db.Lease();
            Pencil2DbContext db = lease.Context;
            List<UserCycleAccessRow> current = await db.UserCycleAccess.Where(a => a.UserId == id)
                .ToListAsync(token).ConfigureAwait(false);
            CycleAccess.AssertKeepsLastUsableCycle(current.Select(c => c.CycleCode), cycleCodes);
            db.UserCycleAccess.RemoveRange(current);
            foreach (string cycle in cycleCodes.Distinct(StringComparer.Ordinal))
            {
                db.UserCycleAccess.Add(new UserCycleAccessRow { UserId = id, CycleCode = cycle });
            }

            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);

    public Task ResetPasswordAsync(long id, string newPassword, bool mustChange, CancellationToken ct = default) =>
        MutateAsync(id, u =>
        {
            u.PasswordHash = _hasher.Hash(newPassword);
            u.MustChangePassword = mustChange;
        }, ct);

    private async Task MutateAsync(long id, Action<UserAccount> change, CancellationToken ct)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        UserAccount user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("USER_NOT_FOUND");
        change(user);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static UserAdminDto ToDto(UserAccount u, IReadOnlyList<string> cycles) =>
        new(u.Id, u.Name, u.Email ?? string.Empty, u.Role, u.Disabled, u.MustChangePassword, cycles,
            u.LastLoginAt?.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
}

/// <summary>page_role_access overrides: null when a page has no rows.</summary>
public sealed class EfPageRoleAccessRepository
{
    private readonly AmbientDbScope _db;

    public EfPageRoleAccessRepository(
        IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<string>?> GetPageRolesAsync(string pageId, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        List<PageRoleAccessRow> rows = await db.PageRoleAccess.AsNoTracking()
            .Where(r => r.PageKey == pageId).ToListAsync(ct).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows.Where(r => r.Allowed).Select(r => r.Role).ToList();
    }

    /// <summary>H5/D5: one query for the whole override table (startup cache).</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetAllAsync(
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        List<PageRoleAccessRow> rows = await db.PageRoleAccess.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        return rows
            .GroupBy(r => r.PageKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)g.Where(r => r.Allowed).Select(r => r.Role).ToList(),
                StringComparer.OrdinalIgnoreCase);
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
