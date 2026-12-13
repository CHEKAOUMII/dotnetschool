using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

public sealed class AccountTransactionTests
{
    private sealed class Actor(long id) : IActorProvider
    {
        public ActorContext Current { get; } = new(id, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur });
    }

    private sealed class UnavailableSessions : IUserSessionRevocation
    {
        public Task RevokeAllForUserAsync(long userId, CancellationToken ct = default) =>
            throw new InvalidOperationException("Simulated revocation failure.");
    }

    [Fact]
    public async Task FailedRevocationRollsBackRoleRevisionAndHistory()
    {
        await using var env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        var (actor, target) = await SeedAsync(env.Factory);
        var store = new EfUserAdminStore(env.Factory, TimeProvider.System, sessions: new UnavailableSessions());
        var history = new EfUserAccountHistoryReader(new AuditReader(env.Factory));
        var service = new UserAdminService(store, new Actor(actor), history: history);
        var before = await service.GetHistoryAsync(target);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SetRoleAsync(target, new ChangeUserRoleRequest(Roles.Censeur, 0)));
        Assert.Equal("Simulated revocation failure.", error.Message);
        UserAdminDto row = Assert.Single(await service.ListAsync(), u => u.Id == target);
        Assert.Equal(Roles.Directeur, row.Role);
        Assert.Equal(0, row.Revision);
        var after = await service.GetHistoryAsync(target);
        Assert.Equal(before.Entries.Select(e => e.Id), after.Entries.Select(e => e.Id));
    }

    [Fact]
    public async Task AdjacentHistoryPagesKeepLookaheadAndCorrectOldAndNewValues()
    {
        await using var env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        var (actor, target) = await SeedAsync(env.Factory);
        var store = new EfUserAdminStore(env.Factory, TimeProvider.System);
        var service = new UserAdminService(store, new Actor(actor),
            history: new EfUserAccountHistoryReader(new AuditReader(env.Factory)));
        var edit = new UpdateUserProfileRequest("First name", "second", null, 0);
        var saved = await service.UpdateProfileAsync(target, edit);
        await service.UpdateProfileAsync(target, edit with { FullName = "Second name", ExpectedRevision = saved.Revision });
        var stale = await Assert.ThrowsAsync<UserAdminException>(() => service.UpdateProfileAsync(target, edit));
        Assert.Equal(UserAdminException.RevisionConflictCode, stale.Code);

        // A long run of sign-ins must not hide earlier account edits.
        await using (var db = env.Factory.CreateDbContext())
        {
            var stamp = DateTime.UtcNow.AddDays(1);
            string id = target.ToString(System.Globalization.CultureInfo.InvariantCulture);
            db.AuditLog.AddRange(Enumerable.Range(0, 2001).Select(i => new AuditLogEntry
            {
                UtcAt = stamp.AddSeconds(i),
                EntityType = nameof(UserAccount),
                EntityId = id,
                Action = AuditAction.Updated,
                AfterJson = "{\"LastLoginAt\":\"2026-01-01\"}",
            }));
            await db.SaveChangesAsync();
        }

        var newest = await service.GetHistoryAsync(target, 1, 1);
        var previous = await service.GetHistoryAsync(target, 2, 1);
        Assert.True(newest.HasMore);
        var change = Assert.Single(Assert.Single(newest.Entries).Changes);
        Assert.Equal("First name", change.OldValue);
        Assert.Equal("Second name", change.NewValue);
        Assert.Equal("First name", Assert.Single(Assert.Single(previous.Entries).Changes).NewValue);
    }

    [Fact]
    public async Task ConcurrentSelfDemotionsFromIndependentUnitsKeepOneDirecteur()
    {
        await using var env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        var (first, second) = await SeedAsync(env.Factory);
        async Task<string?> DemoteAsync(long id)
        {
            var store = new EfUserAdminStore(env.Factory, TimeProvider.System);
            try
            {
                await store.SetRoleAsync(id, new ChangeUserRoleRequest(Roles.Surveillant, 0), id);
                return null;
            }
            catch (UserAdminException ex)
            {
                return ex.Code;
            }
        }

        string?[] outcomes = await Task.WhenAll(DemoteAsync(first), DemoteAsync(second));
        Assert.Single(outcomes, code => code is null);
        Assert.Single(outcomes, code => code == UserAdminException.LastDirecteurCode);
        await using var db = env.Factory.CreateDbContext();
        Assert.Equal(1, await db.Users.CountAsync(u => !u.Disabled && u.Role == Roles.Directeur));
    }

    private static async Task<(long Actor, long Target)> SeedAsync(Pencil2DbContextFactory factory)
    {
        await using var db = factory.CreateDbContext();
        var first = new UserAccount { Name = "first", Role = Roles.Directeur };
        var second = new UserAccount { Name = "second", Role = Roles.Directeur };
        db.Users.AddRange(first, second);
        await db.SaveChangesAsync();
        return (first.Id, second.Id);
    }
}
