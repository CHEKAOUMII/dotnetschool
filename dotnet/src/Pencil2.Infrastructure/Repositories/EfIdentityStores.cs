// M0 EF stores: settings, school identity, users (login + administration),
// page-role overrides. Short-lived contexts per operation (factory pattern).

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfSettingsStore : ISettingsStore
{
    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public EfSettingsStore(IDbContextFactory<Pencil2DbContext> factory) => _factory = factory;

    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Settings.AsNoTracking().Where(s => s.Key == key)
            .Select(s => s.Value).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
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
    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public EfSchoolIdentityStore(IDbContextFactory<Pencil2DbContext> factory) => _factory = factory;

    public async Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        Dictionary<string, string> map = await db.SchoolIdentity.AsNoTracking()
            .ToDictionaryAsync(r => r.Key, r => r.Value, ct).ConfigureAwait(false);
        return SchoolIdentity.FromMap(map);
    }

    public async Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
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
    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly TimeProvider _clock;

    public EfUserCredentialStore(IDbContextFactory<Pencil2DbContext> factory, TimeProvider clock)
    {
        _factory = factory;
        _clock = clock;
    }

    public async Task<UserCredential?> FindByNameAsync(string userName, CancellationToken ct = default)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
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
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        LoginAttemptRow? row = await db.LoginAttempts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.UserId == userId, ct).ConfigureAwait(false);
        return row is null ? null : new LockoutPolicy.AttemptRecord(row.Attempts, row.LockedUntilMs, row.UpdatedAtMs);
    }

    public async Task SaveAttemptsAsync(long userId, LockoutPolicy.AttemptRecord? record, CancellationToken ct = default)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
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
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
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
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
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
    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly IPasswordHasher _hasher;

    public EfUserAdminStore(IDbContextFactory<Pencil2DbContext> factory, IPasswordHasher hasher)
    {
        _factory = factory;
        _hasher = hasher;
    }

    public async Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<UserAccount> users = await db.Users.AsNoTracking().OrderBy(u => u.Id).ToListAsync(ct).ConfigureAwait(false);
        ILookup<long, string> access = (await db.UserCycleAccess.AsNoTracking().ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(a => a.UserId, a => a.CycleCode);
        return users.Select(u => ToDto(u, access[u.Id].ToList())).ToList();
    }

    public async Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        UserAccount? user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct).ConfigureAwait(false);
        if (user is null)
        {
            return null;
        }

        List<string> cycles = await db.UserCycleAccess.AsNoTracking().Where(a => a.UserId == id)
            .Select(a => a.CycleCode).ToListAsync(ct).ConfigureAwait(false);
        return ToDto(user, cycles);
    }

    public async Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        UserAccount user = new()
        {
            Name = request.Name,
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email,
            Role = request.Role,
            PasswordHash = _hasher.Hash(request.Password),
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        foreach (string cycle in request.CycleAccess.Distinct(StringComparer.Ordinal))
        {
            db.UserCycleAccess.Add(new UserCycleAccessRow { UserId = user.Id, CycleCode = cycle });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return user.Id;
    }

    public Task SetRoleAsync(long id, string role, CancellationToken ct = default) =>
        MutateAsync(id, u => u.Role = role, ct);

    public Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default) =>
        MutateAsync(id, u => u.Disabled = disabled, ct);

    public async Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycleCodes, CancellationToken ct = default)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        List<UserCycleAccessRow> current = await db.UserCycleAccess.Where(a => a.UserId == id).ToListAsync(ct).ConfigureAwait(false);
        CycleAccess.AssertKeepsLastUsableCycle(current.Select(c => c.CycleCode), cycleCodes);
        db.UserCycleAccess.RemoveRange(current);
        foreach (string cycle in cycleCodes.Distinct(StringComparer.Ordinal))
        {
            db.UserCycleAccess.Add(new UserCycleAccessRow { UserId = id, CycleCode = cycle });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public Task ResetPasswordAsync(long id, string newPassword, bool mustChange, CancellationToken ct = default) =>
        MutateAsync(id, u =>
        {
            u.PasswordHash = _hasher.Hash(newPassword);
            u.MustChangePassword = mustChange;
        }, ct);

    private async Task MutateAsync(long id, Action<UserAccount> change, CancellationToken ct)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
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
    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public EfPageRoleAccessRepository(IDbContextFactory<Pencil2DbContext> factory) => _factory = factory;

    public async Task<IReadOnlyList<string>?> GetPageRolesAsync(string pageId, CancellationToken ct = default)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<PageRoleAccessRow> rows = await db.PageRoleAccess.AsNoTracking()
            .Where(r => r.PageKey == pageId).ToListAsync(ct).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows.Where(r => r.Allowed).Select(r => r.Role).ToList();
    }

    /// <summary>H5/D5: one query for the whole override table (startup cache).</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetAllAsync(
        CancellationToken ct = default)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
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
    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public EfAbsenceStudentResolver(IDbContextFactory<Pencil2DbContext> factory) => _factory = factory;

    public AbsenceStudentOwner? Resolve(string studentCode, string schoolYear, string cycleCode)
    {
        using Pencil2DbContext db = _factory.CreateDbContext();
        var row = db.Students.AsNoTracking()
            .Where(s => s.Code == studentCode && s.SchoolYear == schoolYear)
            .Select(s => new { s.Id, s.Code, s.CycleCode })
            .FirstOrDefault();
        return row is null ? null : ToOwner(row.Id, row.Code, row.CycleCode, cycleCode);
    }

    public AbsenceStudentOwner? FindById(long id, string cycleCode)
    {
        using Pencil2DbContext db = _factory.CreateDbContext();
        var row = db.Students.AsNoTracking().Where(s => s.Id == id)
            .Select(s => new { s.Id, s.Code, s.CycleCode }).FirstOrDefault();
        return row is null ? null : ToOwner(row.Id, row.Code, row.CycleCode, cycleCode);
    }

    private static AbsenceStudentOwner ToOwner(long id, string code, string rowCycle, string requestedCycle) =>
        new(id, code, rowCycle, ForeignCycle: !string.Equals(rowCycle, requestedCycle, StringComparison.Ordinal));
}
