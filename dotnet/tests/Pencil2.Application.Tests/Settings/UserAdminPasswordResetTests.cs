using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Settings;

/// <summary>D3/H21: the DB-key password slot follows the owning admin's password.</summary>
public sealed class UserAdminPasswordResetTests
{
    private static readonly ActorContext Admin = new(1, "C", new HashSet<string> { "admin" });

    private sealed class FakeStore : IUserAdminStore
    {
        public List<string> Calls { get; } = [];
        public long ResetId { get; private set; }
        public string? ResetPassword { get; private set; }

        public Task ResetPasswordAsync(
            long id, string newPassword, bool mustChange, CancellationToken ct = default)
        {
            ResetId = id;
            ResetPassword = newPassword;
            Calls.Add("store:reset");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SetRoleAsync(long id, string role, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycleCodes, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeKeySlot : IDatabaseKeyPasswordSlot
    {
        private readonly FakeStore _store;

        public FakeKeySlot(FakeStore store) => _store = store;

        public long Owner { get; set; } = 7;
        public bool FailRewrap { get; set; }

        public Task<long> GetOwnerUserIdAsync(CancellationToken ct = default) =>
            Task.FromResult(Owner);

        public Task<bool> RewrapAsync(long userId, string newPassword, CancellationToken ct = default)
        {
            _store.Calls.Add("slot:rewrap");
            if (FailRewrap)
            {
                throw new InvalidOperationException("slot update failed");
            }

            return Task.FromResult(userId == Owner);
        }
    }

    [Fact]
    public async Task OwnerResetRewrapsTheKeySlotBeforeChangingTheLoginHash()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store);
        UserAdminService service = new(store, new StubActorProvider(Admin), slot);

        PasswordResetResult result = await service.ResetPasswordAsync(7, "New-passw0rd!");

        Assert.Equal(["slot:rewrap", "store:reset"], store.Calls);
        Assert.True(result.KeySlotRewrapped);
        Assert.False(result.KeySlotOwnerMismatch);
        Assert.Equal("New-passw0rd!", store.ResetPassword);
    }

    [Fact]
    public async Task NonOwnerResetWarnsWithoutTouchingTheKeySlot()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store);
        UserAdminService service = new(store, new StubActorProvider(Admin), slot);

        PasswordResetResult result = await service.ResetPasswordAsync(9, "New-passw0rd!");

        Assert.Equal(["store:reset"], store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.True(result.KeySlotOwnerMismatch);
    }

    [Fact]
    public async Task RewrapFailureAbortsTheResetSoTheSecretsCannotDrift()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store) { FailRewrap = true };
        UserAdminService service = new(store, new StubActorProvider(Admin), slot);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ResetPasswordAsync(7, "New-passw0rd!"));

        Assert.Equal(0, store.ResetId);
        Assert.Equal(["slot:rewrap"], store.Calls);
    }

    [Fact]
    public async Task UnknownOwnerResetsThePasswordWithoutAWarning()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store) { Owner = 0 };
        UserAdminService service = new(store, new StubActorProvider(Admin), slot);

        PasswordResetResult result = await service.ResetPasswordAsync(7, "New-passw0rd!");

        Assert.Equal(["store:reset"], store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.False(result.KeySlotOwnerMismatch);
    }

    [Fact]
    public async Task ResetWorksWithoutAKeySlotPort()
    {
        FakeStore store = new();
        UserAdminService service = new(store, new StubActorProvider(Admin));

        PasswordResetResult result = await service.ResetPasswordAsync(7, "New-passw0rd!");

        Assert.Equal(["store:reset"], store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.False(result.KeySlotOwnerMismatch);
    }

    [Fact]
    public async Task ResetStillRejectsShortPasswordsBeforeAnySideEffect()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store);
        UserAdminService service = new(store, new StubActorProvider(Admin), slot);

        await Assert.ThrowsAsync<Pencil2.Domain.Students.StudentValidationException>(() =>
            service.ResetPasswordAsync(7, "short"));

        Assert.Empty(store.Calls);
    }
}
