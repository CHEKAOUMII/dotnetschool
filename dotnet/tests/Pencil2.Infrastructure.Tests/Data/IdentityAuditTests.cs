using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>
/// Task 7 + ADR 0004: identity, access and settings changes are audited with
/// secrets redacted. Account writes go through <see cref="EfUserAdminStore"/>
/// as a seeded active Directeur; the retired per-account cycle table is never
/// written by account administration.
/// </summary>
public sealed class IdentityAuditTests
{
    private sealed class FixedUser(long id) : ICurrentUser
    {
        public long? UserId => id;

        public string? UserName => "tester";
    }

    private static async Task<long> SeedDirecteurAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        var directeur = new UserAccount
        {
            Name = "directeur",
            FullName = "Directeur",
            Email = null,
            Role = Roles.Directeur,
            PasswordHash = "seed-hash",
            Disabled = false,
            MustChangePassword = false,
            Revision = 0,
        };
        db.Users.Add(directeur);
        await db.SaveChangesAsync();
        return directeur.Id;
    }

    private static async Task<long> CreateSpecialisteAsync(
        EfUserAdminStore store, long directeurId, string name = "teacher-user")
    {
        long userId = await store.CreateAsync(
            new NewUserAccount("Teacher One", name, Roles.Specialiste, name + "@example.com"),
            new PasswordHasher().Hash("Secret123!"),
            directeurId);
        UserAdminDto created = await store.GetByIdAsync(userId)
            ?? throw new InvalidOperationException("created user missing");
        Assert.Equal(0, created.Revision);
        Assert.True(created.MustChangePassword);
        return userId;
    }

    private static string NewDbPath() =>
        Path.Combine(Path.GetTempPath(), "pencil2-identity-audit-" + Guid.NewGuid().ToString("N") + ".db");

    private static Pencil2DbContextFactory Factory(string dbPath, long actorId = 7) =>
        new(dbPath, () => null, encryptionEnabled: false, TimeProvider.System, new FixedUser(actorId));

    private static async Task MigrateAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        // user_cycle_access has FKs to users and cycles; production seeds cycles
        // through RuleProvisioner before any user can be granted access.
        db.Cycles.AddRange(
            new Cycle { Code = CycleCodes.Collegial, LabelAr = "إعدادي", IsActive = true },
            new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "تأهيلي", IsActive = true });
        await db.SaveChangesAsync();
    }

    private static void Cleanup(string dbPath)
    {        TestDb.ClearPool(dbPath);
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            try
            {
                File.Delete(dbPath + suffix);
            }
            catch (IOException)
            {
                // best effort: SQLite may still hold a handle briefly
            }
        }
    }

    private static async Task<int> LastAuditIdAsync(Pencil2DbContext db) =>
        await db.AuditLog.AsNoTracking().OrderByDescending(a => a.Id)
            .Select(a => a.Id).FirstOrDefaultAsync();

    private static JsonElement Property(string json, string name)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(name).Clone();
    }

    [Fact]
    public async Task RoleChangeWritesOneUpdatedRowForTheUser()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await MigrateAsync(factory);
            long directeurId = await SeedDirecteurAsync(factory);
            factory = Factory(dbPath, directeurId);
            var store = new EfUserAdminStore(factory, TimeProvider.System);
            long userId = await CreateSpecialisteAsync(store, directeurId);

            int watermark;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                watermark = await LastAuditIdAsync(db);
            }

            UserAdminDto before = await store.GetByIdAsync(userId)
                ?? throw new InvalidOperationException("user missing");
            await store.SetRoleAsync(
                userId, new ChangeUserRoleRequest(Roles.Surveillant, before.Revision), directeurId);

            await using Pencil2DbContext verify = factory.CreateDbContext();
            AuditLogEntry row = await verify.AuditLog.AsNoTracking().SingleAsync(
                a => a.Id > watermark && a.EntityType == nameof(UserAccount));

            Assert.Equal(AuditAction.Updated, row.Action);
            Assert.Equal(userId.ToString(CultureInfo.InvariantCulture), row.EntityId);
            Assert.Equal(directeurId, row.ActorUserId);
            Assert.Equal("specialiste", Property(row.BeforeJson!, "Role").GetString());
            Assert.Equal("surveillant", Property(row.AfterJson!, "Role").GetString());
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task PasswordResetNeverWritesTheHashToTheAuditLog()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await MigrateAsync(factory);
            long directeurId = await SeedDirecteurAsync(factory);
            factory = Factory(dbPath, directeurId);
            var store = new EfUserAdminStore(factory, TimeProvider.System);
            long userId = await CreateSpecialisteAsync(store, directeurId);

            int watermark;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                watermark = await LastAuditIdAsync(db);
            }

            UserAdminDto before = await store.GetByIdAsync(userId)
                ?? throw new InvalidOperationException("user missing");
            await store.ResetPasswordAsync(
                userId, new PasswordHasher().Hash("NewSecret456!"), before.Revision, directeurId);

            await using Pencil2DbContext verify = factory.CreateDbContext();
            AuditLogEntry row = await verify.AuditLog.AsNoTracking().SingleAsync(
                a => a.Id > watermark && a.EntityType == nameof(UserAccount));
            string storedHash = await verify.Users.AsNoTracking()
                .Where(u => u.Id == userId).Select(u => u.PasswordHash!).SingleAsync();

            Assert.Equal(AuditAction.Updated, row.Action);
            Assert.NotNull(row.BeforeJson);
            Assert.NotNull(row.AfterJson);
            Assert.Equal("***", Property(row.BeforeJson!, "PasswordHash").GetString());
            Assert.Equal("***", Property(row.AfterJson!, "PasswordHash").GetString());
            Assert.DoesNotContain(storedHash, row.BeforeJson, StringComparison.Ordinal);
            Assert.DoesNotContain(storedHash, row.AfterJson, StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task ProfileUpdateAuditsTheChangedFieldsAndWritesNoCycleRows()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await MigrateAsync(factory);
            long directeurId = await SeedDirecteurAsync(factory);
            factory = Factory(dbPath, directeurId);
            var store = new EfUserAdminStore(factory, TimeProvider.System);
            long userId = await CreateSpecialisteAsync(store, directeurId);

            int watermark;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                watermark = await LastAuditIdAsync(db);
            }

            UserAdminDto before = await store.GetByIdAsync(userId)
                ?? throw new InvalidOperationException("user missing");
            await store.UpdateProfileAsync(
                userId,
                new UpdateUserProfileRequest("Teacher Two", "teacher-two", "teacher2@example.com", before.Revision),
                directeurId);

            await using Pencil2DbContext verify = factory.CreateDbContext();
            AuditLogEntry row = await verify.AuditLog.AsNoTracking().SingleAsync(
                a => a.Id > watermark && a.EntityType == nameof(UserAccount));
            Assert.Equal(AuditAction.Updated, row.Action);
            Assert.Equal("Teacher One", Property(row.BeforeJson!, "FullName").GetString());
            Assert.Equal("Teacher Two", Property(row.AfterJson!, "FullName").GetString());

            // ADR 0004: per-account cycle grants are retired history; an account
            // edit must not write any user_cycle_access rows.
            Assert.Equal(0, await verify.AuditLog.AsNoTracking()
                .CountAsync(a => a.Id > watermark && a.EntityType == nameof(UserCycleAccessRow)));
            Assert.Equal(0, await verify.UserCycleAccess.AsNoTracking()
                .CountAsync(r => r.UserId == userId));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task PageRoleOverrideChangeIsAuditedWithTheCompositeKey()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.PageRoleAccess.Add(new PageRoleAccessRow
                {
                    PageKey = "settings",
                    Role = "directeur",
                    Allowed = true,
                });
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                PageRoleAccessRow row = await db.PageRoleAccess.SingleAsync(
                    p => p.PageKey == "settings" && p.Role == "directeur");
                row.Allowed = false;
                await db.SaveChangesAsync();
            }

            await using Pencil2DbContext verify = factory.CreateDbContext();
            List<AuditLogEntry> rows = await verify.AuditLog.AsNoTracking()
                .Where(a => a.EntityType == nameof(PageRoleAccessRow))
                .OrderBy(a => a.Id)
                .ToListAsync();

            Assert.Equal(2, rows.Count);
            Assert.Equal(AuditAction.Created, rows[0].Action);
            Assert.Equal("settings|directeur", rows[0].EntityId);
            Assert.Equal(AuditAction.Updated, rows[1].Action);
            Assert.Equal("settings|directeur", rows[1].EntityId);
            Assert.True(Property(rows[1].BeforeJson!, "Allowed").GetBoolean());
            Assert.False(Property(rows[1].AfterJson!, "Allowed").GetBoolean());
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task SettingsChangeWritesAnAuditRowWithBeforeAndAfterValues()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await MigrateAsync(factory);
            var store = new EfSettingsStore(factory);
            await store.SetAsync("current_school_year", "2024/2025");
            await store.SetAsync("current_school_year", "2025/2026");

            await using Pencil2DbContext verify = factory.CreateDbContext();
            List<AuditLogEntry> rows = await verify.AuditLog.AsNoTracking()
                .Where(a => a.EntityType == nameof(SettingRow))
                .OrderBy(a => a.Id)
                .ToListAsync();

            Assert.Equal(2, rows.Count);
            Assert.Equal(AuditAction.Created, rows[0].Action);
            Assert.Equal(AuditAction.Updated, rows[1].Action);
            Assert.Equal("current_school_year", rows[1].EntityId);
            Assert.Equal("2024/2025", Property(rows[1].BeforeJson!, "Value").GetString());
            Assert.Equal("2025/2026", Property(rows[1].AfterJson!, "Value").GetString());
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task SchoolIdentityChangeIsAuditedPerKey()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await MigrateAsync(factory);
            var store = new EfSchoolIdentityStore(factory);
            await store.SaveAsync(SchoolIdentity.Defaults with { SchoolName = "Old School" });
            await store.SaveAsync(SchoolIdentity.Defaults with { SchoolName = "New School" });

            await using Pencil2DbContext verify = factory.CreateDbContext();
            AuditLogEntry row = await verify.AuditLog.AsNoTracking()
                .Where(a => a.EntityType == nameof(SchoolIdentityRow)
                    && a.EntityId == SchoolIdentityKeys.SchoolName)
                .OrderByDescending(a => a.Id)
                .FirstAsync();

            Assert.Equal(AuditAction.Updated, row.Action);
            Assert.Equal("Old School", Property(row.BeforeJson!, "Value").GetString());
            Assert.Equal("New School", Property(row.AfterJson!, "Value").GetString());
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task ImportAuditSinkWritesOneImportedRowWithACountsSummary()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
            }

            var sink = new EfImportAuditSink(factory, TimeProvider.System);
            var context = new ImportContext("2025/2026", "INST1", "collegial", 7);
            var result = new ImportCommitResult(
                ImportKind.MassarStudents, "students.xlsx", 12, 2,
                new[] { new RowReject(-1, "CYCLE_MISMATCH", null) },
                ImportSaveState.PartiallySaved);

            await sink.RecordCommittedAsync(result, context, CancellationToken.None);

            await using Pencil2DbContext verify = factory.CreateDbContext();
            AuditLogEntry row = await verify.AuditLog.AsNoTracking().SingleAsync();

            Assert.Equal(AuditAction.Imported, row.Action);
            Assert.Equal("ImportRun", row.EntityType);
            Assert.Equal(nameof(ImportKind.MassarStudents), row.EntityId);
            Assert.Equal("collegial", row.CycleCode);
            Assert.Equal(7L, row.ActorUserId);
            Assert.Equal("students.xlsx", row.Reason);
            Assert.Null(row.BeforeJson);
            Assert.Equal(12, Property(row.AfterJson!, "committedRows").GetInt32());
            Assert.Equal(2, Property(row.AfterJson!, "skippedRows").GetInt32());
            Assert.Equal(1, Property(row.AfterJson!, "rejectCount").GetInt32());
            Assert.Equal(nameof(ImportSaveState.PartiallySaved),
                Property(row.AfterJson!, "saveState").GetString());
        }
        finally
        {
            Cleanup(dbPath);
        }
    }
}
