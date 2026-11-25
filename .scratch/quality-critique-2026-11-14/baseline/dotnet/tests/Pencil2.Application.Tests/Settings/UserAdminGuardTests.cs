using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Tests.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Settings;

/// <summary>M: role vocabulary, case-insensitive checks and the last-admin guard.</summary>
public sealed class UserAdminGuardTests
{
    private static readonly ActorContext Admin = new(1, "C", new HashSet<string> { "admin" });

    private sealed class FakeStore : IUserAdminStore
    {
        public List<UserAdminDto> Users { get; } = [];
        public List<string> Calls { get; } = [];

        public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default)
        {
            Calls.Add("store:list");
            return Task.FromResult<IReadOnlyList<UserAdminDto>>(Users);
        }

        public Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default)
        {
            Calls.Add("store:get");
            return Task.FromResult(Users.FirstOrDefault(u => u.Id == id));
        }

        public Task SetRoleAsync(long id, string role, CancellationToken ct = default)
        {
            Calls.Add("role:" + role);
            UserAdminDto? user = Users.FirstOrDefault(u => u.Id == id);
            if (user is not null)
            {
                Users[Users.IndexOf(user)] = user with { Role = role };
            }

            return Task.CompletedTask;
        }

        public Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default)
        {
            Calls.Add("disabled:" + disabled);
            UserAdminDto? user = Users.FirstOrDefault(u => u.Id == id);
            if (user is not null)
            {
                Users[Users.IndexOf(user)] = user with { Disabled = disabled };
            }

            return Task.CompletedTask;
        }

        public Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycleCodes, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task ResetPasswordAsync(long id, string passwordHash, bool mustChange, CancellationToken ct = default) =>
            throw new NotImplementedException();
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

    private static UserAdminDto User(long id, string role, bool disabled = false) =>
        new(id, "User " + id, "u" + id + "@example.test", role, disabled, false, [], null);

    [Fact]
    public async Task DemotingTheLastActiveAdminIsRejected()
    {
        FakeStore store = new();
        store.Users.Add(User(1, WellKnownRoles.Admin));
        store.Users.Add(User(2, WellKnownRoles.Teacher));
        UserAdminService service = new(store, new StubActorProvider(Admin));

        ApplicationValidationException ex = await Assert.ThrowsAsync<ApplicationValidationException>(() =>
            service.SetRoleAsync(1, WellKnownRoles.Teacher));

        Assert.Equal("LAST_ADMIN", ex.Code);
        Assert.DoesNotContain("role:" + WellKnownRoles.Teacher, store.Calls);
    }

    [Fact]
    public async Task DemotingOneOfTwoAdminsIsAllowed()
    {
        FakeStore store = new();
        store.Users.Add(User(1, WellKnownRoles.Admin));
        store.Users.Add(User(2, WellKnownRoles.Admin));
        UserAdminService service = new(store, new StubActorProvider(Admin));

        await service.SetRoleAsync(1, WellKnownRoles.Teacher);

        Assert.Equal(["role:teacher"], store.Calls.Where(c => c.StartsWith("role:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task DisablingTheLastActiveAdminIsRejected()
    {
        FakeStore store = new();
        store.Users.Add(User(1, WellKnownRoles.Admin));
        UserAdminService service = new(
            store, new StubActorProvider(new ActorContext(2, "C", new HashSet<string> { "admin" })));

        ApplicationValidationException ex = await Assert.ThrowsAsync<ApplicationValidationException>(() =>
            service.SetDisabledAsync(1, true));

        Assert.Equal("LAST_ADMIN", ex.Code);
        Assert.DoesNotContain("disabled:True", store.Calls);
    }

    [Fact]
    public async Task RoleSlugsAreMatchedCaseInsensitively()
    {
        FakeStore store = new();
        store.Users.Add(User(1, WellKnownRoles.Admin));
        store.Users.Add(User(2, "Admin"));
        UserAdminService service = new(store, new StubActorProvider(Admin));

        await service.SetRoleAsync(1, WellKnownRoles.Teacher);

        Assert.Contains("role:teacher", store.Calls);
    }

    [Fact]
    public async Task ConcurrentDemotionsLeaveExactlyOneActiveAdmin()
    {
        FakeStore store = new();
        store.Users.Add(User(1, WellKnownRoles.Admin));
        store.Users.Add(User(2, WellKnownRoles.Admin));
        UserAdminService service = new(store, new StubActorProvider(Admin));

        Task first = service.SetRoleAsync(1, WellKnownRoles.Teacher);
        Task second = service.SetRoleAsync(2, WellKnownRoles.Teacher);
        int refusals = 0;
        foreach (Task task in new[] { first, second })
        {
            try
            {
                await task;
            }
            catch (ApplicationValidationException)
            {
                refusals++;
            }
        }

        Assert.Equal(1, refusals);
        Assert.Single(store.Users, u => !u.Disabled && u.Role == WellKnownRoles.Admin);
        Assert.Single(store.Calls, c => c.StartsWith("role:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LastAdminCheckAndUpdateRunInsideOneUnit()
    {
        FakeStore store = new();
        store.Users.Add(User(1, WellKnownRoles.Admin));
        store.Users.Add(User(2, WellKnownRoles.Admin));
        UserAdminService service = new(
            store, new StubActorProvider(Admin), unit: new RecordingUnit(store));

        await service.SetRoleAsync(1, WellKnownRoles.Teacher);

        Assert.Equal(
            ["unit:begin", "store:get", "store:list", "role:teacher", "unit:end"],
            store.Calls);
    }

    [Fact]
    public async Task UnknownRoleTargetIsReportedAsUserNotFound()
    {
        FakeStore store = new();
        UserAdminService service = new(store, new StubActorProvider(Admin));

        UserAdminException error = await Assert.ThrowsAsync<UserAdminException>(() =>
            service.SetRoleAsync(99, WellKnownRoles.Teacher));

        Assert.Equal(UserAdminException.UserNotFoundCode, error.Code);
    }

    [Fact]
    public async Task UnknownDisableTargetIsReportedAsUserNotFound()
    {
        FakeStore store = new();
        UserAdminService service = new(store, new StubActorProvider(Admin));

        UserAdminException error = await Assert.ThrowsAsync<UserAdminException>(() =>
            service.SetDisabledAsync(99, true));

        Assert.Equal(UserAdminException.UserNotFoundCode, error.Code);
    }

    [Fact]
    public void RoleVocabulariesStayInSync()
    {
        Assert.Equal(Roles.AllowedRoles, WellKnownRoles.Allowed);
        Assert.DoesNotContain(WellKnownRoles.Viewer, WellKnownRoles.WriteRoles);
        Assert.True(WellKnownRoles.IsStorable(" teacher "));
        Assert.False(WellKnownRoles.IsStorable("owner"));
    }

    [Fact]
    public void ViewerChecksIgnoreCase()
    {
        ActorContext viewer = new(1, "C", new HashSet<string> { "Viewer" });
        Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(viewer, Capability.StudentFilesWrite));

        ActorContext admin = new(1, "C", new HashSet<string> { "ADMIN" });
        AccessPolicy.Require(admin, Capability.UserAdmin);
    }
}
