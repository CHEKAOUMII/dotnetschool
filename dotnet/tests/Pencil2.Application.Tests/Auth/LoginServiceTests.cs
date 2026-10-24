using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>Task 11: login hardening, must-change enforcement and password handoff.</summary>
public sealed class LoginServiceTests
{
    private static readonly UserCredential Admin =
        new(7, "admin", "admin@school.test", Roles.Admin, "stored-hash");

    [Fact]
    public async Task SuccessfulLoginTouchesLastLoginThroughThePort()
    {
        FakeCredentialStore store = new() { User = Admin };
        LoginService service = Create(store);

        LoginResult result = await service.LoginAsync("admin", "secret");

        Assert.True(result.Succeeded);
        Assert.Equal([7], store.Touched);
    }

    [Fact]
    public async Task FailedPasswordDoesNotTouchLastLogin()
    {
        FakeCredentialStore store = new() { User = Admin };
        LoginService service = Create(store, verify: false);

        LoginResult result = await service.LoginAsync("admin", "wrong");

        Assert.False(result.Succeeded);
        Assert.Empty(store.Touched);
    }

    [Fact]
    public async Task RehashHappensBeforeLastLoginIsStamped()
    {
        FakeCredentialStore store = new() { User = Admin };
        LoginService service = Create(store, needsRehash: true);

        await service.LoginAsync("admin", "secret");

        Assert.Single(store.UpdatedHashes);
        Assert.Equal(["hash:secret"], store.UpdatedHashes);
        Assert.Equal([7], store.Touched);
        Assert.Equal(["rehash", "touch"], store.Calls);
    }

    [Fact]
    public async Task UnknownUserStillRunsTheDummyHashVerificationOnce()
    {
        FakeCredentialStore store = new() { User = null };
        SpyHasher hasher = new();
        SessionContext session = new();
        LoginService service = new(hasher, store, session, TimeProvider.System);

        LoginResult result = await service.LoginAsync("ghost", "secret");

        Assert.False(result.Succeeded);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
        Assert.Equal(1, hasher.VerifyCount);
        Assert.Equal("secret", hasher.LastPassword);
        Assert.False(string.IsNullOrWhiteSpace(hasher.LastStoredHash));
        Assert.NotEqual("stored-hash", hasher.LastStoredHash);
    }

    [Fact]
    public async Task FailedPasswordUsesTheAtomicAttemptRegistration()
    {
        FakeCredentialStore store = new() { User = Admin };
        LoginService service = Create(store, verify: false);

        await service.LoginAsync("admin", "wrong");

        Assert.Equal([7], store.AttemptRegistrations);
    }

    [Fact]
    public async Task MustChangeLoginChallengesWithoutSigningIn()
    {
        FakeCredentialStore store = new() { User = Admin with { MustChangePassword = true } };
        SessionContext session = new();
        LoginService service = new(new SpyHasher(), store, session, TimeProvider.System);

        LoginResult result = await service.LoginAsync("admin", "secret");

        Assert.False(result.Succeeded);
        Assert.True(result.PasswordChangeRequired);
        Assert.Equal(LoginService.PasswordChangeRequiredCode, result.ErrorCode);
        Assert.Null(result.User);
        Assert.Equal(7, result.UserId);
        Assert.Null(session.Current);
        Assert.Empty(store.Touched);
    }

    [Fact]
    public async Task CompletePasswordChangeStagesInsideTheUnitAndPromotesAfterward()
    {
        FakeCredentialStore store = new()
        {
            User = Admin with { MustChangePassword = true },
            ById = Admin,
        };
        FakeKeySlot slot = new(store) { Owner = 7 };
        RecordingUnit unit = new(store);
        SessionContext session = new();
        LoginService service = new(
            new SpyHasher(), store, session, TimeProvider.System, slot, unit);

        LoginResult result = await service.CompletePasswordChangeAsync(
            7, "Old-passw0rd!", "New-passw0rd!");

        Assert.True(result.Succeeded);
        Assert.NotNull(session.Current);
        Assert.Equal(
            ["unit:begin", "store:password", "slot:stage", "unit:end", "slot:promote", "touch"],
            store.Calls);
        Assert.Equal([("hash:New-passw0rd!", false)], store.UpdatedPasswords);
        Assert.Equal([(7L, "New-passw0rd!")], slot.Staged);
        Assert.Equal([7L], slot.Promoted);
        Assert.Equal([7], store.Touched);
    }

    [Fact]
    public async Task CompletePasswordChangeRefusesTheSamePassword()
    {
        FakeCredentialStore store = new()
        {
            User = Admin with { MustChangePassword = true },
            ById = Admin,
        };
        FakeKeySlot slot = new(store) { Owner = 7 };
        SessionContext session = new();
        LoginService service = new(
            new SpyHasher(), store, session, TimeProvider.System, slot, new RecordingUnit(store));

        LoginResult result = await service.CompletePasswordChangeAsync(
            7, "Old-passw0rd!", "Old-passw0rd!");

        Assert.False(result.Succeeded);
        Assert.Equal(LoginService.PasswordReusedCode, result.ErrorCode);
        Assert.Empty(store.UpdatedPasswords);
        Assert.Empty(slot.Staged);
        Assert.Null(session.Current);
    }

    [Fact]
    public async Task CompletePasswordChangeRejectsAWrongOldPassword()
    {
        FakeCredentialStore store = new()
        {
            User = Admin with { MustChangePassword = true },
            ById = Admin,
        };
        SessionContext session = new();
        LoginService service = new(
            new SpyHasher { AcceptPassword = false }, store, session, TimeProvider.System);

        LoginResult result = await service.CompletePasswordChangeAsync(
            7, "Wrong-passw0rd!", "New-passw0rd!");

        Assert.False(result.Succeeded);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
        Assert.Equal([7], store.AttemptRegistrations);
        Assert.Empty(store.UpdatedPasswords);
        Assert.Null(session.Current);
    }

    private static LoginService Create(
        FakeCredentialStore store, bool verify = true, bool needsRehash = false)
    {
        return new LoginService(
            new SpyHasher { AcceptPassword = verify, NeedsRehashValue = needsRehash },
            store,
            new SessionContext(),
            TimeProvider.System);
    }

    private sealed class SpyHasher : IPasswordHasher
    {
        public bool AcceptPassword { get; set; } = true;

        public bool NeedsRehashValue { get; set; }

        public int VerifyCount { get; private set; }

        public string? LastPassword { get; private set; }

        public string? LastStoredHash { get; private set; }

        public string Hash(string password) => "hash:" + password;

        public bool Verify(string password, string? storedHash)
        {
            VerifyCount++;
            LastPassword = password;
            LastStoredHash = storedHash;
            return AcceptPassword;
        }

        public bool NeedsRehash(string? storedHash) => NeedsRehashValue;
    }

    private sealed class FakeCredentialStore : IUserCredentialStore
    {
        public UserCredential? User { get; set; }

        public UserCredential? ById { get; set; }

        public List<long> Touched { get; } = [];

        public List<string> UpdatedHashes { get; } = [];

        public List<(string Hash, bool MustChange)> UpdatedPasswords { get; } = [];

        public List<long> AttemptRegistrations { get; } = [];

        public List<string> Calls { get; } = [];

        public Task<UserCredential?> FindByNameAsync(string userName, CancellationToken ct = default) =>
            Task.FromResult(User);

        public Task<UserCredential?> FindByIdAsync(long userId, CancellationToken ct = default) =>
            Task.FromResult(ById);

        public Task<LockoutPolicy.AttemptRecord?> GetAttemptsAsync(
            long userId, CancellationToken ct = default) =>
            Task.FromResult<LockoutPolicy.AttemptRecord?>(null);

        public Task SaveAttemptsAsync(
            long userId, LockoutPolicy.AttemptRecord? record, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<LockoutPolicy.AttemptRecord> RegisterFailedAttemptAsync(
            long userId, long nowMs, CancellationToken ct = default)
        {
            AttemptRegistrations.Add(userId);
            return Task.FromResult(new LockoutPolicy.AttemptRecord(1, 0, nowMs));
        }

        public Task UpdatePasswordHashAsync(
            long userId, string newHash, CancellationToken ct = default)
        {
            Calls.Add("rehash");
            UpdatedHashes.Add(newHash);
            return Task.CompletedTask;
        }

        public Task UpdatePasswordAsync(
            long userId, string newHash, bool mustChange, CancellationToken ct = default)
        {
            Calls.Add("store:password");
            UpdatedPasswords.Add((newHash, mustChange));
            return Task.CompletedTask;
        }

        public Task TouchLastLoginAsync(long userId, CancellationToken ct = default)
        {
            Calls.Add("touch");
            Touched.Add(userId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeKeySlot(FakeCredentialStore store) : IDatabaseKeyPasswordSlot
    {
        public long Owner { get; set; }

        public List<(long UserId, string Password)> Staged { get; } = [];

        public List<long> Promoted { get; } = [];

        public Task<long> GetOwnerUserIdAsync(CancellationToken ct = default) =>
            Task.FromResult(Owner);

        public Task<bool> StagePasswordAsync(
            long userId, string newPassword, CancellationToken ct = default)
        {
            store.Calls.Add("slot:stage");
            Staged.Add((userId, newPassword));
            return Task.FromResult(userId == Owner);
        }

        public Task<bool> PromoteStagedPasswordAsync(
            long userId, CancellationToken ct = default)
        {
            store.Calls.Add("slot:promote");
            Promoted.Add(userId);
            return Task.FromResult(userId == Owner);
        }
    }

    private sealed class RecordingUnit(FakeCredentialStore store) : IUnitOfWork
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
}
