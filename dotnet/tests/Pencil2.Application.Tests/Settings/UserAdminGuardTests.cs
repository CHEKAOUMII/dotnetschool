using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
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

        public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UserAdminDto>>(Users);

        public Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default) =>
            Task.FromResult(Users.FirstOrDefault(u => u.Id == id));

        public Task SetRoleAsync(long id, string role, CancellationToken ct = default)
        {
            Calls.Add("role:" + role);
            return Task.CompletedTask;
        }

        public Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default)
        {
            Calls.Add("disabled:" + disabled);
            return Task.CompletedTask;
        }

        public Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycleCodes, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task ResetPasswordAsync(long id, string newPassword, bool mustChange, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private static UserAdminDto User(long id, string role, bool disabled = false) =>
        new(id, "User " + id, "u" + id + "@example.test", role, disabled, false, [], null);

    [Fact]
    public async Task DemotingTheLastActiveAdminIsRejected()
    {
        FakeStore store = new();
        store.Users.Add(User(1, WellKnownRoles.Admin));
        store.Users.Add(User(2, WellKnownRoles.Teacher));
        UserAdminService service = new(store);

        await Assert.ThrowsAsync<StudentValidationException>(() =>
            service.SetRoleAsync(1, WellKnownRoles.Teacher, Admin));

        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task DemotingOneOfTwoAdminsIsAllowed()
    {
        FakeStore store = new();
        store.Users.Add(User(1, WellKnownRoles.Admin));
        store.Users.Add(User(2, WellKnownRoles.Admin));
        UserAdminService service = new(store);

        await service.SetRoleAsync(1, WellKnownRoles.Teacher, Admin);

        Assert.Equal(["role:teacher"], store.Calls);
    }

    [Fact]
    public async Task DisablingTheLastActiveAdminIsRejected()
    {
        FakeStore store = new();
        store.Users.Add(User(1, WellKnownRoles.Admin));
        UserAdminService service = new(store);

        await Assert.ThrowsAsync<StudentValidationException>(() =>
            service.SetDisabledAsync(1, true, new ActorContext(2, "C", new HashSet<string> { "admin" })));

        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task RoleSlugsAreMatchedCaseInsensitively()
    {
        FakeStore store = new();
        store.Users.Add(User(1, WellKnownRoles.Admin));
        store.Users.Add(User(2, "Admin"));
        UserAdminService service = new(store);

        await service.SetRoleAsync(1, WellKnownRoles.Teacher, Admin);

        Assert.Equal(["role:teacher"], store.Calls);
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
        Assert.Throws<AuthorizationException>(() => AccessPolicy.Require(viewer, Permission.Write));

        ActorContext admin = new(1, "C", new HashSet<string> { "ADMIN" });
        AccessPolicy.Require(admin, Permission.Admin);

        ImportContext import = new(
            "2025-2026", "I", "secondary_collegial", 1,
            new HashSet<string> { "VIEWER" });
        Assert.False(import.CanWrite);
    }
}
