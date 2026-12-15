using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// Task 11 + ADR 0004: login hardening, must-change enforcement and password
/// handoff. Only the four stored roles may sign in; a retired slug is refused
/// exactly like a wrong password, and an identifier matching more than one
/// account is never resolved by picking the first match.
/// </summary>
public sealed class LoginServiceTests
{
    private static readonly UserCredential Admin =
        new(7, "directeur", "directeur@school.test", Roles.Directeur, "stored-hash");

    [Fact]
    public async Task SuccessfulLoginTouchesLastLoginThroughThePort()
    {
        FakeCredentialStore store = new() { User = Admin };
        LoginService service = Create(store);

        LoginResult result = await service.LoginAsync("directeur", "secret");

        Assert.True(result.Succeeded);
        Assert.Equal([7], store.Touched);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("principal")]
    [InlineData("supervisor")]
    [InlineData("teacher")]
    [InlineData("viewer")]
    [InlineData("developer")]
    public async Task RetiredRoleAccountCannotSignIn(string retiredRole)
    {
        FakeCredentialStore store = new()
        {
            User = new UserCredential(7, "old-account", null, retiredRole, "stored-hash"),
        };
        SessionContext session = new();
        SpyHasher hasher = new();
        LoginService service = new(hasher, store, session, TimeProvider.System);

        LoginResult result = await service.LoginAsync("old-account", "secret");

        Assert.False(result.Succeeded);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
        Assert.Null(session.Current);
        Assert.Empty(store.Touched);
        Assert.Equal(1, hasher.VerifyCount);
    }

    [Fact]
    public async Task AmbiguousIdentifierMatchingTwoAccountsIsRefused()
    {
        FakeCredentialStore store = new()
        {
            Candidates =
            [
                Admin,
                Admin with { Id = 8, Name = "autre-directeur" },
            ],
        };
        SessionContext session = new();
        LoginService service = new(new SpyHasher(), store, session, TimeProvider.System);

        LoginResult result = await service.LoginAsync("directeur", "secret");

        Assert.False(result.Succeeded);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
        Assert.Null(session.Current);
        Assert.Empty(store.Touched);
    }

    [Theory]
    [InlineData("directeur")]
    [InlineData("censeur")]
    [InlineData("surveillant")]
    [InlineData("specialiste")]
    public async Task EveryStoredRoleCanSignIn(string role)
    {
        FakeCredentialStore store = new()
        {
            User = new UserCredential(7, "compte", null, role, "stored-hash"),
        };
        SessionContext session = new();
        LoginService service = new(new SpyHasher(), store, session, TimeProvider.System);

        LoginResult result = await service.LoginAsync("compte", "secret");

        Assert.True(result.Succeeded);
        Assert.Equal(role, result.User!.Role);
        Assert.Equal(role, session.Current!.Role);
    }

    [Fact]
    public async Task FailedPasswordDoesNotTouchLastLogin()
    {
        FakeCredentialStore store = new() { User = Admin };
        LoginService service = Create(store, verify: false);

        LoginResult result = await service.LoginAsync("directeur", "wrong");

        Assert.False(result.Succeeded);
        Assert.Empty(store.Touched);
    }

    [Fact]
    public async Task RehashHappensBeforeLastLoginIsStamped()
    {
        FakeCredentialStore store = new() { User = Admin };
        LoginService service = Create(store, needsRehash: true);

        await service.LoginAsync("directeur", "secret");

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

        await service.LoginAsync("directeur", "wrong");

        Assert.Equal([7], store.AttemptRegistrations);
    }

    [Fact]
    public async Task MustChangeLoginChallengesWithoutSigningIn()
    {
        FakeCredentialStore store = new() { User = Admin with { MustChangePassword = true } };
        SessionContext session = new();
        LoginService service = new(new SpyHasher(), store, session, TimeProvider.System);

        LoginResult result = await service.LoginAsync("directeur", "secret");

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
            ById = Admin with { MustChangePassword = true },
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
            ById = Admin with { MustChangePassword = true },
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
            ById = Admin with { MustChangePassword = true },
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

    [Fact]
    public async Task PasswordChangeReportsPromotionFailure()
    {
        FakeCredentialStore store = new()
        {
            User = Admin with { MustChangePassword = true },
            ById = Admin with { MustChangePassword = true },
        };
        FakeKeySlot slot = new(store) { Owner = 7, FailPromote = true };
        RecordingUnit unit = new(store);
        SessionContext session = new();
        Exception? reportedEx = null;
        long reportedUserId = 0;
        Action<Exception, long> reporter = (ex, uid) =>
        {
            reportedEx = ex;
            reportedUserId = uid;
        };

        LoginService service = new(
            new SpyHasher(), store, session, TimeProvider.System, slot, unit,
            reportPromotionFailure: reporter);

        LoginResult result = await service.CompletePasswordChangeAsync(
            7, "Old-passw0rd!", "New-passw0rd!");

        Assert.True(result.Succeeded);
        Assert.NotNull(reportedEx);
        Assert.Equal("simulated promotion failure", reportedEx.Message);
        Assert.Equal(7L, reportedUserId);
    }

    [Fact]
    public async Task PasswordChangeIsRefusedForARetiredRoleAccount()
    {
        var retired = new UserCredential(7, "ancien-compte", null, "teacher", "stored-hash", true);
        FakeCredentialStore store = new() { User = retired, ById = retired };
        SessionContext session = new();
        SpyHasher hasher = new();
        LoginService service = new(hasher, store, session, TimeProvider.System);

        LoginResult result = await service.CompletePasswordChangeAsync(
            7, "Old-passw0rd!", "New-passw0rd!");

        Assert.False(result.Succeeded);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
        Assert.Equal(0, hasher.VerifyCount);
        Assert.Empty(store.UpdatedPasswords);
        Assert.Null(session.Current);
    }

    [Fact]
    public async Task PasswordChangeIsRefusedWithoutMustChangeFlag()
    {
        FakeCredentialStore store = new()
        {
            User = Admin with { MustChangePassword = false },
            ById = Admin with { MustChangePassword = false },
        };
        SessionContext session = new();
        SpyHasher hasher = new();
        LoginService service = new(hasher, store, session, TimeProvider.System);

        LoginResult result = await service.CompletePasswordChangeAsync(
            7, "Old-passw0rd!", "New-passw0rd!");

        Assert.False(result.Succeeded);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
        Assert.Equal(0, hasher.VerifyCount);
        Assert.Empty(store.UpdatedPasswords);
        Assert.Null(session.Current);
    }

    [Fact]
    public async Task PasswordChangeIsRefusedWhileLocked()
    {
        long now = 100_000L;
        FakeCredentialStore store = new()
        {
            User = Admin with { MustChangePassword = true },
            ById = Admin with { MustChangePassword = true },
            Attempts = new LockoutPolicy.AttemptRecord(5, now + 60_000L, now),
        };
        SessionContext session = new();
        SpyHasher hasher = new();
        LoginService service = new(
            hasher, store, session,
            new FixedTime(DateTimeOffset.FromUnixTimeMilliseconds(now + 1000)));

        LoginResult result = await service.CompletePasswordChangeAsync(
            7, "Old-passw0rd!", "New-passw0rd!");

        Assert.False(result.Succeeded);
        Assert.Equal("LOCKED_OUT", result.ErrorCode);
        Assert.True(result.RetryAfterMs > 0);
        Assert.Equal(0, hasher.VerifyCount);
        Assert.Empty(store.UpdatedPasswords);
        Assert.Null(session.Current);
    }

    [Fact]
    public async Task PasswordChangeFailureCountsTowardLockout()
    {
        long now = 100_000L;
        FakeCredentialStore store = new()
        {
            User = Admin with { MustChangePassword = true },
            ById = Admin with { MustChangePassword = true },
        };
        SessionContext session = new();
        SpyHasher hasher = new() { AcceptPassword = false };
        LoginService service = new(
            hasher, store, session,
            new FixedTime(DateTimeOffset.FromUnixTimeMilliseconds(now)));

        LoginResult result = await service.CompletePasswordChangeAsync(
            7, "Wrong-passw0rd!", "New-passw0rd!");

        Assert.False(result.Succeeded);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
        Assert.Equal([7], store.AttemptRegistrations);
        Assert.NotNull(store.Attempts);
        Assert.Equal(1, store.Attempts.Attempts);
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

        public IReadOnlyList<UserCredential>? Candidates { get; set; }

        public UserCredential? ById { get; set; }

        public List<long> Touched { get; } = [];

        public List<string> UpdatedHashes { get; } = [];

        public List<(string Hash, bool MustChange)> UpdatedPasswords { get; } = [];

        public List<long> AttemptRegistrations { get; } = [];

        public List<string> Calls { get; } = [];

        public Task<IReadOnlyList<UserCredential>> FindByNameAsync(string userName, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UserCredential>>(
                Candidates ?? (User is null ? [] : [User]));

        public Task<UserCredential?> FindByIdAsync(long userId, CancellationToken ct = default) =>
            Task.FromResult(ById);

        public LockoutPolicy.AttemptRecord? Attempts { get; set; }

        public Task<LockoutPolicy.AttemptRecord?> GetAttemptsAsync(
            long userId, CancellationToken ct = default) =>
            Task.FromResult(Attempts);

        public Task SaveAttemptsAsync(
            long userId, LockoutPolicy.AttemptRecord? record, CancellationToken ct = default)
        {
            Attempts = record;
            return Task.CompletedTask;
        }

        public Task<LockoutPolicy.AttemptRecord> RegisterFailedAttemptAsync(
            long userId, long nowMs, CancellationToken ct = default)
        {
            AttemptRegistrations.Add(userId);
            long count = (Attempts?.Attempts ?? 0) + 1;
            Attempts = new LockoutPolicy.AttemptRecord(count, 0, nowMs);
            return Task.FromResult(Attempts);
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

        public bool FailPromote { get; set; }

        public Task<bool> PromoteStagedPasswordAsync(
            long userId, CancellationToken ct = default)
        {
            store.Calls.Add("slot:promote");
            if (FailPromote)
            {
                throw new InvalidOperationException("simulated promotion failure");
            }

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
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
