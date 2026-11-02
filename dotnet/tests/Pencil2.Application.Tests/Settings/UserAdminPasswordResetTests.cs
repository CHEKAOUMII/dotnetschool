using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Tests.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Settings;

/// <summary>D3/H21/N6: reset stages the DB-key password slot inside the unit.</summary>
public sealed class UserAdminPasswordResetTests
{
    private static readonly ActorContext Admin = new(1, "C", new HashSet<string> { "admin" });

    private static UserAdminDto User(long id) =>
        new(id, "User " + id, $"u{id}@example.test", WellKnownRoles.Teacher, false, false, [], null);

    private sealed class FakeStore : IUserAdminStore
    {
        public List<string> Calls { get; } = [];
        public List<UserAdminDto> Users { get; } = [User(7)];
        public long ResetId { get; private set; }
        public string? ResetHash { get; private set; }
        public bool? ResetMustChange { get; private set; }
        public bool FailHashWrite { get; set; }

        public Task ResetPasswordAsync(
            long id, string passwordHash, bool mustChange, CancellationToken ct = default)
        {
            Calls.Add("store:reset");
            if (FailHashWrite)
            {
                throw new IOException("simulated hash write failure");
            }

            ResetId = id;
            ResetHash = passwordHash;
            ResetMustChange = mustChange;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UserAdminDto>>(Users);

        public Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default) =>
            Task.FromResult(Users.FirstOrDefault(u => u.Id == id));

        public Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SetRoleAsync(long id, string role, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycleCodes, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeKeySlot(FakeStore store) : IDatabaseKeyPasswordSlot
    {
        public long Owner { get; set; } = 7;
        public bool FailPromote { get; set; }

        public Task<long> GetOwnerUserIdAsync(CancellationToken ct = default) =>
            Task.FromResult(Owner);

        public Task<bool> StagePasswordAsync(
            long userId, string newPassword, CancellationToken ct = default)
        {
            store.Calls.Add("slot:stage");
            return Task.FromResult(userId == Owner);
        }

        public Task<bool> PromoteStagedPasswordAsync(
            long userId, CancellationToken ct = default)
        {
            store.Calls.Add("slot:promote");
            if (FailPromote)
            {
                throw new InvalidOperationException("simulated promotion failure");
            }

            return Task.FromResult(userId == Owner);
        }
    }

    private sealed class RecordingUnit(FakeStore store) : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            ExecuteAsync(async token =>
            {
                await work(token);
                return true;
            }, ct);

        public async Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            store.Calls.Add("unit:begin");
            try
            {
                return await work(ct);
            }
            finally
            {
                store.Calls.Add("unit:end");
            }
        }
    }

    private sealed class StubHasher : IPasswordHasher
    {
        public string Hash(string password) => "hash:" + password;

        public bool Verify(string password, string? storedHash) => true;

        public bool NeedsRehash(string? storedHash) => false;
    }

    [Fact]
    public async Task OwnerResetStagesInsideTheUnitThenPromotesAfterCommit()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store);
        UserAdminService service = new(
            store, new StubActorProvider(Admin), slot, new StubHasher(), new RecordingUnit(store));

        PasswordResetResult result = await service.ResetPasswordAsync(7, "New-passw0rd!");

        Assert.Equal(
            ["unit:begin", "store:reset", "slot:stage", "unit:end", "slot:promote"],
            store.Calls);
        Assert.True(result.KeySlotRewrapped);
        Assert.False(result.KeySlotOwnerMismatch);
        Assert.Equal(7, store.ResetId);
        Assert.Equal("hash:New-passw0rd!", store.ResetHash);
        Assert.True(store.ResetMustChange);
    }

    [Fact]
    public async Task NonOwnerResetWarnsWithoutTouchingTheKeySlot()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store) { Owner = 9 };
        UserAdminService service = new(
            store, new StubActorProvider(Admin), slot, new StubHasher(), new RecordingUnit(store));

        PasswordResetResult result = await service.ResetPasswordAsync(7, "New-passw0rd!");

        Assert.Equal(["unit:begin", "store:reset", "unit:end"], store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.True(result.KeySlotOwnerMismatch);
    }

    [Fact]
    public async Task ResetDoesNotStageOrPromoteWhenTheHashWriteFails()
    {
        FakeStore store = new() { FailHashWrite = true };
        FakeKeySlot slot = new(store);
        UserAdminService service = new(
            store, new StubActorProvider(Admin), slot, new StubHasher(), new RecordingUnit(store));

        await Assert.ThrowsAsync<IOException>(() =>
            service.ResetPasswordAsync(7, "New-passw0rd!"));

        Assert.Equal(["unit:begin", "store:reset", "unit:end"], store.Calls);
        Assert.Equal(0, store.ResetId);
    }

    [Fact]
    public async Task PromotionFailureLeavesTheCommittedResetAndDoesNotThrow()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store) { FailPromote = true };
        UserAdminService service = new(
            store, new StubActorProvider(Admin), slot, new StubHasher(), new RecordingUnit(store));

        PasswordResetResult result = await service.ResetPasswordAsync(7, "New-passw0rd!");

        Assert.Equal(
            ["unit:begin", "store:reset", "slot:stage", "unit:end", "slot:promote"],
            store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.Equal(7, store.ResetId);
    }

    [Fact]
    public async Task UnknownOwnerResetsThePasswordWithoutAWarning()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store) { Owner = 0 };
        UserAdminService service = new(
            store, new StubActorProvider(Admin), slot, new StubHasher(), new RecordingUnit(store));

        PasswordResetResult result = await service.ResetPasswordAsync(7, "New-passw0rd!");

        Assert.Equal(["unit:begin", "store:reset", "unit:end"], store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.False(result.KeySlotOwnerMismatch);
    }

    [Fact]
    public async Task AdminResetReportsPromotionFailure()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store) { Owner = 7, FailPromote = true };
        Exception? reportedEx = null;
        long reportedUserId = 0;
        Action<Exception, long> reporter = (ex, uid) =>
        {
            reportedEx = ex;
            reportedUserId = uid;
        };

        UserAdminService service = new(
            store, new StubActorProvider(Admin), slot, new StubHasher(), new RecordingUnit(store),
            reportPromotionFailure: reporter);

        PasswordResetResult result = await service.ResetPasswordAsync(7, "New-passw0rd!");

        Assert.False(result.KeySlotRewrapped);
        Assert.NotNull(reportedEx);
        Assert.Equal("simulated promotion failure", reportedEx.Message);
        Assert.Equal(7L, reportedUserId);
    }

    [Fact]
    public async Task ResetWorksWithoutAKeySlotPort()
    {
        FakeStore store = new();
        UserAdminService service = new(
            store, new StubActorProvider(Admin), hasher: new StubHasher(),
            unit: new RecordingUnit(store));

        PasswordResetResult result = await service.ResetPasswordAsync(7, "New-passw0rd!");

        Assert.Equal(["unit:begin", "store:reset", "unit:end"], store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.False(result.KeySlotOwnerMismatch);
    }

    [Fact]
    public async Task ResetStillRejectsShortPasswordsBeforeAnySideEffect()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store);
        UserAdminService service = new(
            store, new StubActorProvider(Admin), slot, new StubHasher(), new RecordingUnit(store));

        await Assert.ThrowsAsync<ApplicationValidationException>(() =>
            service.ResetPasswordAsync(7, "short"));

        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task UnknownUserIsReportedAsUserNotFound()
    {
        FakeStore store = new();
        store.Users.Clear();
        UserAdminService service = new(
            store, new StubActorProvider(Admin), hasher: new StubHasher(),
            unit: new RecordingUnit(store));

        UserAdminException error = await Assert.ThrowsAsync<UserAdminException>(() =>
            service.ResetPasswordAsync(7, "New-passw0rd!"));

        Assert.Equal(UserAdminException.UserNotFoundCode, error.Code);
        Assert.Equal(0, store.ResetId);
    }
}
