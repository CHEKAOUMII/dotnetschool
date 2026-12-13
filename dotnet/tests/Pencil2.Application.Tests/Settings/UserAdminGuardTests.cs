using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.Settings;

/// <summary>
/// ADR 0004 account administration boundary: only a Directeur may administer
/// accounts; creation, profile, role, enable/disable and reset requests are
/// validated and normalized by <see cref="UserAdminService"/> before the store
/// runs its transaction (last-Directeur guard, identifier reservation and
/// revision checks live in the store and are covered by Infrastructure tests).
/// </summary>
public sealed class UserAdminGuardTests
{
    private static readonly ActorContext Directeur =
        new(1, "C", new HashSet<string> { Roles.Directeur });

    private sealed class FakeStore : IUserAdminStore
    {
        public List<UserAdminDto> Users { get; } = [];
        public List<string> Calls { get; } = [];
        public NewUserAccount? CreatedAccount { get; private set; }
        public string? CreatedHash { get; private set; }
        public long CreatedActor { get; private set; }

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

        public Task<long> CreateAsync(
            NewUserAccount account, string passwordHash, long actorUserId, CancellationToken ct = default)
        {
            Calls.Add("store:create");
            CreatedAccount = account;
            CreatedHash = passwordHash;
            CreatedActor = actorUserId;
            long id = Users.Count == 0 ? 42 : Users.Max(u => u.Id) + 1;
            Users.Add(new UserAdminDto(id, account.Name, account.FullName, account.Email, account.Role, false, true, null, 0));
            return Task.FromResult(id);
        }

        public Task<UserAdminDto> UpdateProfileAsync(
            long id, UpdateUserProfileRequest request, long actorUserId, CancellationToken ct = default)
        {
            Calls.Add($"store:profile:{request.FullName}|{request.Name}|{request.Email}|{request.ExpectedRevision}");
            return Task.FromResult(FindOrThrow(id) with
            {
                FullName = request.FullName,
                Name = request.Name,
                Email = request.Email,
            });
        }

        public Task<UserAdminDto> SetRoleAsync(
            long id, ChangeUserRoleRequest request, long actorUserId, CancellationToken ct = default)
        {
            Calls.Add($"store:role:{request.Role}@{request.ExpectedRevision}");
            return Task.FromResult(FindOrThrow(id) with { Role = request.Role });
        }

        public Task<UserAdminDto> SetDisabledAsync(
            long id, SetUserDisabledRequest request, long actorUserId, CancellationToken ct = default)
        {
            Calls.Add($"store:disabled:{request.Disabled}:{request.Role}@{request.ExpectedRevision}");
            return Task.FromResult(FindOrThrow(id) with { Disabled = request.Disabled });
        }

        public Task<UserAdminDto> ResetPasswordAsync(
            long id, string passwordHash, long expectedRevision, long actorUserId,
            Func<CancellationToken, Task>? stageWithinUnit = null, CancellationToken ct = default)
        {
            Calls.Add($"store:reset:{passwordHash}@{expectedRevision}");
            return Task.FromResult(FindOrThrow(id));
        }

        public Task RevokeSessionsAsync(long id, long actorUserId, CancellationToken ct = default)
        {
            Calls.Add($"store:revoke:{id}");
            return Task.CompletedTask;
        }

        private UserAdminDto FindOrThrow(long id) =>
            Users.FirstOrDefault(u => u.Id == id)
            ?? throw new UserAdminException(UserAdminException.UserNotFoundCode, "المستخدم غير موجود");
    }

    private sealed class FakeHistory : IUserAccountHistoryReader
    {
        public List<UserAccountHistoryEntry> Entries { get; } = [];

        public Task<IReadOnlyList<UserAccountHistoryEntry>> ListAsync(
            long userId, int page, int pageSize, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UserAccountHistoryEntry>>(Entries);
    }

    private sealed class StubHasher : IPasswordHasher
    {
        public string Hash(string password) => "hash:" + password;

        public bool Verify(string password, string? storedHash) => true;

        public bool NeedsRehash(string? storedHash) => false;
    }

    private static UserAdminDto User(long id, string role, bool disabled = false) =>
        new(id, "u" + id, "User " + id, $"u{id}@example.test", role, disabled, false, null, 3);

    private static UserAdminService Service(FakeStore store, ActorContext? actor = null, FakeHistory? history = null) =>
        new(store, new StubActorProvider(actor ?? Directeur), hasher: new StubHasher(), history: history);

    [Theory]
    [InlineData("censeur")]
    [InlineData("surveillant")]
    [InlineData("specialiste")]
    [InlineData("admin")]
    [InlineData("developer")]
    public async Task NonDirecteurIsForbiddenForEveryAccountOperation(string role)
    {
        FakeStore store = new();
        store.Users.Add(User(1, Roles.Directeur));
        store.Users.Add(User(2, Roles.Specialiste));
        UserAdminService service = Service(store, new ActorContext(9, "C", new HashSet<string> { role }), new FakeHistory());

        await Assert.ThrowsAsync<AuthorizationException>(() => service.ListAsync());
        await Assert.ThrowsAsync<AuthorizationException>(() => service.GetByIdAsync(2));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.CreateAsync(new CreateUserRequest(
            "New User", "new-user", Roles.Specialiste, "ValidPass123!")));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.UpdateProfileAsync(
            2, new UpdateUserProfileRequest("Renamed", "renamed", null, 3)));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.SetRoleAsync(
            2, new ChangeUserRoleRequest(Roles.Censeur, 3)));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.SetDisabledAsync(
            2, new SetUserDisabledRequest(true, 3)));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.ResetPasswordAsync(
            2, new ResetUserPasswordRequest("ValidPass123!", 3)));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.RevokeSessionsAsync(2));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.GetHistoryAsync(2));

        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task DirecteurCanListAndReadTheDirectory()
    {
        FakeStore store = new();
        store.Users.Add(User(1, Roles.Directeur));
        UserAdminService service = Service(store);

        Assert.Contains(await service.ListAsync(), u => u.Id == 1 && u.Role == Roles.Directeur);
        Assert.Equal(Roles.Directeur, (await service.GetByIdAsync(1))!.Role);
    }

    [Fact]
    public async Task CreateTrimsNormalizesAndStoresNullForABlankEmail()
    {
        FakeStore store = new();
        UserAdminService service = Service(store);

        long id = await service.CreateAsync(new CreateUserRequest(
            "  سارة العلوي  ", " sara ", " SPECIALISTE ", "ValidPass123!", "  "));

        Assert.Equal(42, id);
        Assert.NotNull(store.CreatedAccount);
        Assert.Equal("سارة العلوي", store.CreatedAccount!.FullName);
        Assert.Equal("sara", store.CreatedAccount.Name);
        Assert.Equal(Roles.Specialiste, store.CreatedAccount.Role);
        Assert.Null(store.CreatedAccount.Email);
        Assert.Equal("hash:ValidPass123!", store.CreatedHash);
        Assert.Equal(1, store.CreatedActor);
    }

    [Fact]
    public async Task CreateStoresTheEmailLowercasedOnceTrimmed()
    {
        FakeStore store = new();
        UserAdminService service = Service(store);

        await service.CreateAsync(new CreateUserRequest(
            "Sara", "sara", Roles.Specialiste, "ValidPass123!", "  SARA@Example.Test "));

        Assert.Equal("sara@example.test", store.CreatedAccount!.Email);
    }

    [Theory]
    [InlineData("", "user", "FULL_NAME_REQUIRED")]
    [InlineData("   ", "user", "FULL_NAME_REQUIRED")]
    [InlineData("Full Name", "", "USERNAME_REQUIRED")]
    [InlineData("Full Name", "   ", "USERNAME_REQUIRED")]
    public async Task CreateRejectsBlankFullNameOrUsername(string fullName, string name, string expectedCode)
    {
        FakeStore store = new();
        UserAdminService service = Service(store);

        ApplicationValidationException ex = await Assert.ThrowsAsync<ApplicationValidationException>(
            () => service.CreateAsync(new CreateUserRequest(fullName, name, Roles.Specialiste, "ValidPass123!")));

        Assert.Equal(expectedCode, ex.Code);
        Assert.Empty(store.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("admin")]
    [InlineData("principal")]
    [InlineData("supervisor")]
    [InlineData("teacher")]
    [InlineData("viewer")]
    [InlineData("developer")]
    [InlineData("owner")]
    public async Task CreateRejectsNonStoredRoles(string role)
    {
        FakeStore store = new();
        UserAdminService service = Service(store);

        UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(
            () => service.CreateAsync(new CreateUserRequest("Full Name", "user", role, "ValidPass123!")));

        Assert.Equal(UserAdminException.InvalidRoleCode, ex.Code);
        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task CreateRejectsAShortPasswordBeforeTheStore()
    {
        FakeStore store = new();
        UserAdminService service = Service(store);

        ApplicationValidationException ex = await Assert.ThrowsAsync<ApplicationValidationException>(
            () => service.CreateAsync(new CreateUserRequest("Full Name", "user", Roles.Censeur, "short")));

        Assert.Equal("PASSWORD_TOO_SHORT", ex.Code);
        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task CreateRejectsAMalformedEmailBeforeTheStore()
    {
        FakeStore store = new();
        UserAdminService service = Service(store);

        ApplicationValidationException ex = await Assert.ThrowsAsync<ApplicationValidationException>(
            () => service.CreateAsync(new CreateUserRequest(
                "Full Name", "user", Roles.Censeur, "ValidPass123!", "not-an-email")));

        Assert.Equal("EMAIL_INVALID", ex.Code);
        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task SetRoleNormalizesTheRoleAndForwardsTheRevision()
    {
        FakeStore store = new();
        store.Users.Add(User(2, Roles.Specialiste));
        UserAdminService service = Service(store);

        UserAdminDto changed = await service.SetRoleAsync(2, new ChangeUserRoleRequest(" Censeur ", 7));

        Assert.Equal(Roles.Censeur, changed.Role);
        Assert.Contains("store:role:censeur@7", store.Calls);
    }

    [Theory]
    [InlineData("principal")]
    [InlineData("teacher")]
    [InlineData("developer")]
    [InlineData("")]
    public async Task SetRoleRejectsNonStoredRolesBeforeTheStore(string role)
    {
        FakeStore store = new();
        store.Users.Add(User(2, Roles.Specialiste));
        UserAdminService service = Service(store);

        UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(
            () => service.SetRoleAsync(2, new ChangeUserRoleRequest(role, 3)));

        Assert.Equal(UserAdminException.InvalidRoleCode, ex.Code);
        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task SelfDisablementIsRejectedBeforeTheStore()
    {
        FakeStore store = new();
        store.Users.Add(User(1, Roles.Directeur));
        UserAdminService service = Service(store);

        UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(
            () => service.SetDisabledAsync(1, new SetUserDisabledRequest(true, 3)));

        Assert.Equal(UserAdminException.SelfDisableCode, ex.Code);
        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task DisablingWithARoleIsRejectedBeforeTheStore()
    {
        FakeStore store = new();
        store.Users.Add(User(2, Roles.Specialiste));
        UserAdminService service = Service(store);

        ApplicationValidationException ex = await Assert.ThrowsAsync<ApplicationValidationException>(
            () => service.SetDisabledAsync(2, new SetUserDisabledRequest(true, 3, Roles.Censeur)));

        Assert.Equal("ROLE_UNEXPECTED", ex.Code);
        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task ReactivationWithoutAnExplicitRoleIsRejectedBeforeTheStore()
    {
        FakeStore store = new();
        store.Users.Add(User(2, Roles.Specialiste, disabled: true));
        UserAdminService service = Service(store);

        UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(
            () => service.SetDisabledAsync(2, new SetUserDisabledRequest(false, 3)));

        Assert.Equal(UserAdminException.RoleRequiredCode, ex.Code);
        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task ReactivationWithARetiredRoleIsRejectedBeforeTheStore()
    {
        FakeStore store = new();
        store.Users.Add(User(2, Roles.Specialiste, disabled: true));
        UserAdminService service = Service(store);

        UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(
            () => service.SetDisabledAsync(2, new SetUserDisabledRequest(false, 3, "viewer")));

        Assert.Equal(UserAdminException.InvalidRoleCode, ex.Code);
        Assert.Empty(store.Calls);
    }

    [Fact]
    public async Task ReactivationAppliesTheChosenRoleWithTheEnabledState()
    {
        FakeStore store = new();
        store.Users.Add(User(2, Roles.Specialiste, disabled: true));
        UserAdminService service = Service(store);

        await service.SetDisabledAsync(2, new SetUserDisabledRequest(false, 3, " Surveillant "));

        Assert.Contains("store:disabled:False:surveillant@3", store.Calls);
    }

    [Fact]
    public async Task UpdateProfileNormalizesIdentifiersAndForwardsTheRevision()
    {
        FakeStore store = new();
        store.Users.Add(User(2, Roles.Specialiste));
        UserAdminService service = Service(store);

        await service.UpdateProfileAsync(2, new UpdateUserProfileRequest("  New Name ", " new-name ", " NEW@Example.Test ", 5));

        Assert.Contains("store:profile:New Name|new-name|new@example.test|5", store.Calls);
    }

    [Fact]
    public async Task ResetPasswordForwardsHashAndRevisionToTheStore()
    {
        FakeStore store = new();
        store.Users.Add(User(2, Roles.Specialiste));
        UserAdminService service = Service(store);

        PasswordResetResult result = await service.ResetPasswordAsync(
            2, new ResetUserPasswordRequest("ValidPass123!", 9));

        Assert.Contains("store:reset:hash:ValidPass123!@9", store.Calls);
        Assert.False(result.KeySlotRewrapped);
    }

    [Fact]
    public async Task HistoryOfAnUnknownAccountIsUserNotFound()
    {
        FakeStore store = new();
        UserAdminService service = Service(store, history: new FakeHistory());

        UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(
            () => service.GetHistoryAsync(99));

        Assert.Equal(UserAdminException.UserNotFoundCode, ex.Code);
    }

    [Fact]
    public async Task HistoryReturnsTheAccountsEntriesNewestFirstAsPaged()
    {
        FakeStore store = new();
        store.Users.Add(User(2, Roles.Specialiste));
        FakeHistory history = new();
        history.Entries.Add(new UserAccountHistoryEntry(
            2, new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc), 1,
            AuditAction.Updated, "role-changed",
            [new UserAccountChange("Role", "censeur", "specialiste")]));
        UserAdminService service = Service(store, history: history);

        UserAccountHistoryPage page = await service.GetHistoryAsync(2);

        Assert.Equal(2, page.UserId);
        Assert.Single(page.Entries);
        Assert.False(page.HasMore);
        Assert.Equal("censeur", page.Entries[0].Changes[0].NewValue);
    }

    [Fact]
    public void RoleVocabulariesStayInSync()
    {
        Assert.Equal(Roles.All, WellKnownRoles.Allowed);
        Assert.Equal(Roles.Directeur, WellKnownRoles.Directeur);
        Assert.Equal(Roles.Censeur, WellKnownRoles.Censeur);
        Assert.Equal(Roles.Surveillant, WellKnownRoles.Surveillant);
        Assert.Equal(Roles.Specialiste, WellKnownRoles.Specialiste);
        Assert.True(WellKnownRoles.IsStorable(" directeur "));
        Assert.True(WellKnownRoles.IsStorable("SPECIALISTE"));
        Assert.False(WellKnownRoles.IsStorable("teacher"));
        Assert.False(WellKnownRoles.IsStorable("admin"));
        Assert.False(WellKnownRoles.IsStorable("developer"));
        Assert.False(WellKnownRoles.IsStorable("owner"));
        Assert.False(WellKnownRoles.IsStorable(""));
    }

    [Fact]
    public void RetiredRoleChecksFailClosedIgnoreCase()
    {
        ActorContext retired = new(1, "C", new HashSet<string> { "Viewer" });
        Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(retired, Capability.StudentFilesWrite));

        ActorContext directeur = new(1, "C", new HashSet<string> { "DIRECTEUR" });
        AccessPolicy.Require(directeur, Capability.UserAdmin);

        Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(new ActorContext(1, "C", new HashSet<string> { "ADMIN" }), Capability.UserAdmin));
    }
}
