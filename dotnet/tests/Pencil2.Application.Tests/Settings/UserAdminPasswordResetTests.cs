using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Tests.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Settings;

/// <summary>
/// D3/H21/N6 under ADR 0004: a password reset hashes before the store opens its
/// unit, stages the DB-key password slot inside that unit (the store invokes the
/// staging callback), and promotes only after the store commits. A failed hash
/// write therefore never stages or promotes, and a promotion failure leaves the
/// committed reset in place.
/// </summary>
public sealed class UserAdminPasswordResetTests
{
    private static readonly ActorContext Directeur =
        new(1, "C", new HashSet<string> { Roles.Directeur });

    private static UserAdminDto User(long id) =>
        new(id, "u" + id, "User " + id, $"u{id}@example.test", Roles.Specialiste, false, false, null, 4);

    private sealed class FakeStore : IUserAdminStore
    {
        public List<string> Calls { get; } = [];
        public List<UserAdminDto> Users { get; } = [User(7)];
        public long ResetId { get; private set; }
        public string? ResetHash { get; private set; }
        public long ResetRevision { get; private set; }
        public bool FailHashWrite { get; set; }

        public async Task<UserAdminDto> ResetPasswordAsync(
            long id, string passwordHash, long expectedRevision, long actorUserId,
            Func<CancellationToken, Task>? stageWithinUnit = null, CancellationToken ct = default)
        {
            Calls.Add("store:reset");
            if (FailHashWrite)
            {
                throw new IOException("simulated hash write failure");
            }

            UserAdminDto user = Users.FirstOrDefault(u => u.Id == id)
                ?? throw new UserAdminException(UserAdminException.UserNotFoundCode, "المستخدم غير موجود");
            ResetId = id;
            ResetHash = passwordHash;
            ResetRevision = expectedRevision;
            if (stageWithinUnit is not null)
            {
                await stageWithinUnit(ct);
            }

            return user with { MustChangePassword = true };
        }

        public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UserAdminDto>>(Users);

        public Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default) =>
            Task.FromResult(Users.FirstOrDefault(u => u.Id == id));

        public Task<long> CreateAsync(
            NewUserAccount account, string passwordHash, long actorUserId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<UserAdminDto> UpdateProfileAsync(
            long id, UpdateUserProfileRequest request, long actorUserId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<UserAdminDto> SetRoleAsync(
            long id, ChangeUserRoleRequest request, long actorUserId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<UserAdminDto> SetDisabledAsync(
            long id, SetUserDisabledRequest request, long actorUserId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task RevokeSessionsAsync(long id, long actorUserId, CancellationToken ct = default) =>
            Task.CompletedTask;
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

    private sealed class StubHasher : IPasswordHasher
    {
        public string Hash(string password) => "hash:" + password;

        public bool Verify(string password, string? storedHash) => true;

        public bool NeedsRehash(string? storedHash) => false;
    }

    private static UserAdminService Service(
        FakeStore store, FakeKeySlot? slot = null, ActorContext? actor = null,
        Action<Exception, long>? reportPromotionFailure = null) =>
        new(store, new StubActorProvider(actor ?? Directeur), slot, new StubHasher(),
            reportPromotionFailure);

    private static ResetUserPasswordRequest Request(string password = "New-passw0rd!") =>
        new(password, 4);

    [Fact]
    public async Task OwnerResetStagesInsideTheStoreUnitThenPromotesAfterCommit()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store);
        UserAdminService service = Service(store, slot);

        PasswordResetResult result = await service.ResetPasswordAsync(7, Request());

        Assert.Equal(["store:reset", "slot:stage", "slot:promote"], store.Calls);
        Assert.True(result.KeySlotRewrapped);
        Assert.False(result.KeySlotOwnerMismatch);
        Assert.Equal(7, store.ResetId);
        Assert.Equal("hash:New-passw0rd!", store.ResetHash);
        Assert.Equal(4, store.ResetRevision);
    }

    [Fact]
    public async Task NonOwnerResetWarnsWithoutTouchingTheKeySlot()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store) { Owner = 9 };
        UserAdminService service = Service(store, slot);

        PasswordResetResult result = await service.ResetPasswordAsync(7, Request());

        Assert.Equal(["store:reset"], store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.True(result.KeySlotOwnerMismatch);
    }

    [Fact]
    public async Task ResetDoesNotStageOrPromoteWhenTheHashWriteFails()
    {
        FakeStore store = new() { FailHashWrite = true };
        FakeKeySlot slot = new(store);
        UserAdminService service = Service(store, slot);

        await Assert.ThrowsAsync<IOException>(() =>
            service.ResetPasswordAsync(7, Request()));

        Assert.Equal(["store:reset"], store.Calls);
        Assert.Equal(0, store.ResetId);
    }

    [Fact]
    public async Task PromotionFailureLeavesTheCommittedResetAndDoesNotThrow()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store) { FailPromote = true };
        UserAdminService service = Service(store, slot);

        PasswordResetResult result = await service.ResetPasswordAsync(7, Request());

        Assert.Equal(["store:reset", "slot:stage", "slot:promote"], store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.Equal(7, store.ResetId);
    }

    [Fact]
    public async Task UnknownOwnerResetsThePasswordWithoutAWarning()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store) { Owner = 0 };
        UserAdminService service = Service(store, slot);

        PasswordResetResult result = await service.ResetPasswordAsync(7, Request());

        Assert.Equal(["store:reset"], store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.False(result.KeySlotOwnerMismatch);
    }

    [Fact]
    public async Task ResetReportsPromotionFailure()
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
        UserAdminService service = Service(store, slot, reportPromotionFailure: reporter);

        PasswordResetResult result = await service.ResetPasswordAsync(7, Request());

        Assert.False(result.KeySlotRewrapped);
        Assert.NotNull(reportedEx);
        Assert.Equal("simulated promotion failure", reportedEx.Message);
        Assert.Equal(7L, reportedUserId);
    }

    [Fact]
    public async Task ResetWorksWithoutAKeySlotPort()
    {
        FakeStore store = new();
        UserAdminService service = Service(store);

        PasswordResetResult result = await service.ResetPasswordAsync(7, Request());

        Assert.Equal(["store:reset"], store.Calls);
        Assert.False(result.KeySlotRewrapped);
        Assert.False(result.KeySlotOwnerMismatch);
    }

    [Fact]
    public async Task ResetStillRejectsShortPasswordsBeforeAnySideEffect()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store);
        UserAdminService service = Service(store, slot);

        await Assert.ThrowsAsync<ApplicationValidationException>(() =>
            service.ResetPasswordAsync(7, Request("short")));

        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task ResetIsForbiddenForNonDirecteurActors()
    {
        FakeStore store = new();
        FakeKeySlot slot = new(store);
        UserAdminService service = Service(
            store, slot, new ActorContext(2, "C", new HashSet<string> { Roles.Censeur }));

        await Assert.ThrowsAsync<AuthorizationException>(
            () => service.ResetPasswordAsync(7, Request()));

        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task UnknownUserIsReportedAsUserNotFoundWithoutPromotion()
    {
        FakeStore store = new();
        store.Users.Clear();
        FakeKeySlot slot = new(store);
        UserAdminService service = Service(store, slot);

        UserAdminException error = await Assert.ThrowsAsync<UserAdminException>(
            () => service.ResetPasswordAsync(7, Request()));

        Assert.Equal(UserAdminException.UserNotFoundCode, error.Code);
        Assert.Equal(0, store.ResetId);
        Assert.Equal(["store:reset"], store.Calls);
    }
}
