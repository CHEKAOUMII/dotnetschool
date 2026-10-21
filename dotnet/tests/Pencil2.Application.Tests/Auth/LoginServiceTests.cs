using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>Task 13: last-login stamping moved behind the credential port.</summary>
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

    private static LoginService Create(
        FakeCredentialStore store, bool verify = true, bool needsRehash = false)
    {
        return new LoginService(
            new StubHasher(verify, needsRehash),
            store,
            new SessionContext(),
            TimeProvider.System);
    }

    private sealed class StubHasher(bool verify, bool needsRehash) : IPasswordHasher
    {
        public string Hash(string password) => "hash:" + password;

        public bool Verify(string password, string? storedHash) => verify;

        public bool NeedsRehash(string? storedHash) => needsRehash;
    }

    private sealed class FakeCredentialStore : IUserCredentialStore
    {
        public UserCredential? User { get; set; }

        public List<long> Touched { get; } = [];

        public List<string> UpdatedHashes { get; } = [];

        public List<string> Calls { get; } = [];

        public Task<UserCredential?> FindByNameAsync(string userName, CancellationToken ct = default) =>
            Task.FromResult(User);

        public Task<LockoutPolicy.AttemptRecord?> GetAttemptsAsync(
            long userId, CancellationToken ct = default) =>
            Task.FromResult<LockoutPolicy.AttemptRecord?>(null);

        public Task SaveAttemptsAsync(
            long userId, LockoutPolicy.AttemptRecord? record, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task UpdatePasswordHashAsync(
            long userId, string newHash, CancellationToken ct = default)
        {
            Calls.Add("rehash");
            UpdatedHashes.Add(newHash);
            return Task.CompletedTask;
        }

        public Task TouchLastLoginAsync(long userId, CancellationToken ct = default)
        {
            Calls.Add("touch");
            Touched.Add(userId);
            return Task.CompletedTask;
        }
    }
}
