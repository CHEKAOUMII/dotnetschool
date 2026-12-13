using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Server.Tests;

/// <summary>
/// ADR 0004 account lifecycle over HTTP: Directeur-only administration, forced
/// password change, identifier reservation, revision guards, session revocation,
/// redacted history, idempotent replay, concurrency and rollback atomicity.
/// Usernames keep their historical spellings; roles are exactly the four stored
/// slugs directeur/censeur/surveillant/specialiste.
/// </summary>
public sealed class UserAccountLifecycleEndpointsTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private const string TempPassword = "Temp#2026Pass";
    private const string NewPassword = "New#2026Pass!";

    private static readonly string[] VisibleHistoryFields =
        ["fullName", "userName", "email", "role", "disabled", "mustChangePassword", "password", "sessions"];

    [Fact]
    public async Task CreateForcesPasswordChangeAndOnlyCompletionIssuesOneUsableSession()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string userName = UserLifecycleTestSupport.Unique("life-spec");
        long id = await directeur.CreateUserIdAsync(
            new CreateUserRequest("أخصائية تجريبية", userName, Roles.Specialiste, TempPassword),
            UserLifecycleTestSupport.OpId());

        UserAdminDto created = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);
        Assert.Equal(userName, created.Name);
        Assert.Equal("أخصائية تجريبية", created.FullName);
        Assert.Null(created.Email);
        Assert.Equal(Roles.Specialiste, created.Role);
        Assert.False(created.Disabled);
        Assert.True(created.MustChangePassword);
        Assert.Null(created.LastLoginAt);
        long revisionAtCreation = created.Revision;

        // No normal session and no last-login stamp until the change succeeds.
        await UserLifecycleTestSupport.AssertRawLoginFailsAsync(
            factory, userName, TempPassword, HttpStatusCode.Forbidden, LoginService.PasswordChangeRequiredCode);
        Assert.Null((await UserLifecycleTestSupport.RequireUserAsync(directeur, id)).LastLoginAt);

        LoginResponse changed = await UserLifecycleTestSupport.CompletePasswordChangeAsync(
            factory, userName, TempPassword, NewPassword);
        Assert.False(string.IsNullOrWhiteSpace(changed.SessionToken));

        SessionInfoDto me = await UserLifecycleTestSupport.RawGetMeAsync(factory, changed.SessionToken);
        Assert.Equal(id, me.UserId);
        Assert.Equal(Roles.Specialiste, me.Role);
        Assert.Contains(CycleCodes.Collegial, me.AllowedCycles);
        Assert.Contains(CycleCodes.Qualifiant, me.AllowedCycles);
        Assert.Contains(CycleCodes.Primary, me.AllowedCycles);

        UserAdminDto afterChange = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);
        Assert.False(afterChange.MustChangePassword);
        Assert.NotNull(afterChange.LastLoginAt);
        // An ordinary sign-in stamp never advances the administrative revision.
        Assert.Equal(revisionAtCreation, afterChange.Revision);

        // The temporary password is spent; only the chosen password signs in now.
        await UserLifecycleTestSupport.AssertRawLoginFailsAsync(
            factory, userName, TempPassword, HttpStatusCode.Unauthorized, "INVALID_CREDENTIALS");
        _ = await UserLifecycleTestSupport.RawLoginAsync(factory, userName, NewPassword);
    }

    [Fact]
    public async Task SignInAcceptsUsernameOrEmailCaseInsensitively()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string userName = UserLifecycleTestSupport.Unique("life-mail");
        long id = await directeur.CreateUserIdAsync(
            new CreateUserRequest(
                "حساب البريد", userName, Roles.Censeur, TempPassword, "MixedCase@School.Test"),
            UserLifecycleTestSupport.OpId());

        UserAdminDto created = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);
        Assert.Equal("mixedcase@school.test", created.Email);

        _ = await UserLifecycleTestSupport.CompletePasswordChangeAsync(factory, userName, TempPassword, NewPassword);

        LoginResponse byEmail = await UserLifecycleTestSupport.RawLoginAsync(factory, "MIXEDCASE@SCHOOL.TEST", NewPassword);
        Assert.Equal(id, byEmail.Session.UserId);

        LoginResponse byName = await UserLifecycleTestSupport.RawLoginAsync(
            factory, userName.ToUpperInvariant(), NewPassword);
        Assert.Equal(id, byName.Session.UserId);
    }

    [Fact]
    public async Task DuplicateFullNamesAreAllowedButIdentifiersStayReservedIncludingDisabledAccounts()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string nameA = UserLifecycleTestSupport.Unique("life-dup-a");
        string nameB = UserLifecycleTestSupport.Unique("life-dup-b");
        long idA = await directeur.CreateUserIdAsync(
            new CreateUserRequest("اسم مكرر", nameA, Roles.Surveillant, TempPassword, $"{nameA}@school.test"),
            UserLifecycleTestSupport.OpId());
        long idB = await directeur.CreateUserIdAsync(
            new CreateUserRequest("اسم مكرر", nameB, Roles.Specialiste, TempPassword, $"{nameB}@school.test"),
            UserLifecycleTestSupport.OpId());
        Assert.NotEqual(idA, idB);

        // Username collision, case-insensitive.
        await AssertIdentifierTakenAsync(() => directeur.CreateUserAsync(
            new CreateUserRequest("آخر", nameA.ToUpperInvariant(), Roles.Censeur, TempPassword),
            UserLifecycleTestSupport.OpId()));
        // Email collision, case-insensitive.
        await AssertIdentifierTakenAsync(() => directeur.CreateUserAsync(
            new CreateUserRequest("آخر", UserLifecycleTestSupport.Unique("life-clash"), Roles.Censeur, TempPassword, $"{nameA}@SCHOOL.TEST"),
            UserLifecycleTestSupport.OpId()));
        // Cross-field: new username equal to an existing email.
        await AssertIdentifierTakenAsync(() => directeur.CreateUserAsync(
            new CreateUserRequest("آخر", $"{nameA}@school.test", Roles.Censeur, TempPassword),
            UserLifecycleTestSupport.OpId()));
        // Cross-field: new email equal to an existing (email-shaped) username.
        string emailShapedName = $"{UserLifecycleTestSupport.Unique("life-cross")}@school.test";
        _ = await directeur.CreateUserIdAsync(
            new CreateUserRequest("متقاطع", emailShapedName, Roles.Censeur, TempPassword),
            UserLifecycleTestSupport.OpId());
        await AssertIdentifierTakenAsync(() => directeur.CreateUserAsync(
            new CreateUserRequest("آخر", UserLifecycleTestSupport.Unique("life-clash"), Roles.Censeur, TempPassword, emailShapedName.ToUpperInvariant()),
            UserLifecycleTestSupport.OpId()));

        // Disabling B does not free its identifiers.
        UserAdminDto dtoB = await UserLifecycleTestSupport.RequireUserAsync(directeur, idB);
        _ = await directeur.SetUserDisabledAsync(
            idB, new SetUserDisabledRequest(Disabled: true, ExpectedRevision: dtoB.Revision), UserLifecycleTestSupport.OpId());
        await AssertIdentifierTakenAsync(() => directeur.CreateUserAsync(
            new CreateUserRequest("آخر", nameB, Roles.Censeur, TempPassword),
            UserLifecycleTestSupport.OpId()));
    }

    [Fact]
    public async Task ProfileRoleChangesAdvanceRevisionRejectStaleEditsAndMissingTargets()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string userName = UserLifecycleTestSupport.Unique("life-prof");
        long id = await directeur.CreateUserIdAsync(
            new CreateUserRequest("الاسم القديم", userName, Roles.Surveillant, TempPassword),
            UserLifecycleTestSupport.OpId());
        UserAdminDto dto = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);

        // Stale profile save is refused and persists nothing.
        await AssertCodeAsync(
            () => directeur.UpdateUserProfileAsync(
                id,
                new UpdateUserProfileRequest("اسم منحرف", userName, null, dto.Revision + 5),
                UserLifecycleTestSupport.OpId()),
            UserAdminException.RevisionConflictCode);
        UserAdminDto unchanged = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);
        Assert.Equal("الاسم القديم", unchanged.FullName);
        Assert.Equal(dto.Revision, unchanged.Revision);

        // Trimming, blank email -> null, revision advances; role/state/password untouched.
        string newName = UserLifecycleTestSupport.Unique("life-prof-new");
        UserAdminDto updated = await directeur.UpdateUserProfileAsync(
            id,
            new UpdateUserProfileRequest("  الاسم الجديد  ", $"  {newName}  ", "   ", dto.Revision),
            UserLifecycleTestSupport.OpId());
        Assert.Equal("الاسم الجديد", updated.FullName);
        Assert.Equal(newName, updated.Name);
        Assert.Null(updated.Email);
        Assert.Equal(Roles.Surveillant, updated.Role);
        Assert.False(updated.Disabled);
        Assert.True(updated.MustChangePassword);
        Assert.Equal(dto.Revision + 1, updated.Revision);
        Assert.Equal(id, updated.Id);

        // Profile edit colliding with the factory directeur username is refused.
        await AssertIdentifierTakenAsync(() => directeur.UpdateUserProfileAsync(
            id,
            new UpdateUserProfileRequest("الاسم الجديد", Pencil2ServerTestFactory.PrincipalUserName, null, updated.Revision),
            UserLifecycleTestSupport.OpId()));

        // Role change with the current revision succeeds; the old revision is now stale.
        UserAdminDto roleChanged = await directeur.SetUserRoleAsync(
            id, new ChangeUserRoleRequest(Roles.Specialiste, updated.Revision), UserLifecycleTestSupport.OpId());
        Assert.Equal(Roles.Specialiste, roleChanged.Role);
        Assert.Equal(updated.Revision + 1, roleChanged.Revision);
        await AssertCodeAsync(
            () => directeur.SetUserRoleAsync(
                id, new ChangeUserRoleRequest(Roles.Censeur, updated.Revision), UserLifecycleTestSupport.OpId()),
            UserAdminException.RevisionConflictCode);

        // Retired, internal and blank roles are refused on role change.
        foreach (string badRole in new[] { "viewer", "developer", "admin", "principal", "teacher", "" })
        {
            await AssertCodeAsync(
                () => directeur.SetUserRoleAsync(
                    id, new ChangeUserRoleRequest(badRole, roleChanged.Revision), UserLifecycleTestSupport.OpId()),
                UserAdminException.InvalidRoleCode);
        }
        Assert.Equal(Roles.Specialiste, (await UserLifecycleTestSupport.RequireUserAsync(directeur, id)).Role);

        // Missing targets: single-read is null, mutations/history report USER_NOT_FOUND.
        const long missingId = 999_999_999;
        Assert.Null(await directeur.GetUserByIdAsync(missingId));
        await AssertCodeAsync(
            () => directeur.SetUserRoleAsync(
                missingId, new ChangeUserRoleRequest(Roles.Censeur, 0), UserLifecycleTestSupport.OpId()),
            UserAdminException.UserNotFoundCode);
        await AssertCodeAsync(
            () => directeur.GetUserHistoryAsync(missingId),
            UserAdminException.UserNotFoundCode);
    }

    [Fact]
    public async Task PasswordResetRevokesSessionsForcesChangeAndRejectsStaleRevision()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string userName = UserLifecycleTestSupport.Unique("life-reset");
        long id = await directeur.CreateUserIdAsync(
            new CreateUserRequest("حساب إعادة التعيين", userName, Roles.Surveillant, TempPassword),
            UserLifecycleTestSupport.OpId());
        _ = await UserLifecycleTestSupport.CompletePasswordChangeAsync(factory, userName, TempPassword, NewPassword);
        LoginResponse login = await UserLifecycleTestSupport.RawLoginAsync(factory, userName, NewPassword);
        Assert.Equal(HttpStatusCode.OK, await UserLifecycleTestSupport.RawGetMeStatusAsync(factory, login.SessionToken));

        UserAdminDto dto = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);

        // Stale reset neither changes the password nor revokes the session.
        await AssertCodeAsync(
            () => directeur.ResetUserPasswordAsync(
                id, new ResetUserPasswordRequest("Reset#2026Pass", dto.Revision + 3), UserLifecycleTestSupport.OpId()),
            UserAdminException.RevisionConflictCode);
        Assert.Equal(HttpStatusCode.OK, await UserLifecycleTestSupport.RawGetMeStatusAsync(factory, login.SessionToken));

        _ = await directeur.ResetUserPasswordAsync(
            id, new ResetUserPasswordRequest("Reset#2026Pass", dto.Revision), UserLifecycleTestSupport.OpId());

        Assert.Equal(HttpStatusCode.Unauthorized, await UserLifecycleTestSupport.RawGetMeStatusAsync(factory, login.SessionToken));
        await UserLifecycleTestSupport.AssertRawLoginFailsAsync(
            factory, userName, NewPassword, HttpStatusCode.Unauthorized, "INVALID_CREDENTIALS");
        await UserLifecycleTestSupport.AssertRawLoginFailsAsync(
            factory, userName, "Reset#2026Pass", HttpStatusCode.Forbidden, LoginService.PasswordChangeRequiredCode);
        Assert.True((await UserLifecycleTestSupport.RequireUserAsync(directeur, id)).MustChangePassword);

        LoginResponse changed = await UserLifecycleTestSupport.CompletePasswordChangeAsync(
            factory, userName, "Reset#2026Pass", "Final#2026Pass");
        Assert.Equal(HttpStatusCode.OK, await UserLifecycleTestSupport.RawGetMeStatusAsync(factory, changed.SessionToken));
    }

    [Fact]
    public async Task SessionIssuedBeforePromotionCannotInheritTheNewRole()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string name = UserLifecycleTestSupport.Unique("life-promotion");
        long id = await directeur.CreateUserIdAsync(
            new CreateUserRequest("Promotion", name, Roles.Specialiste, TempPassword),
            UserLifecycleTestSupport.OpId());
        LoginResponse previous = await UserLifecycleTestSupport.CompletePasswordChangeAsync(
            factory, name, TempPassword, NewPassword);

        // Simulate the live state after promotion with a token already validated for
        // the old role. Bypass normal revocation to exercise the middleware itself.
        await using (Pencil2DbContext db = factory.CreateUnguardedDbContext())
        {
            var user = await db.Users.SingleAsync(row => row.Id == id);
            user.Role = Roles.Censeur;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized,
            await UserLifecycleTestSupport.RawGetMeStatusAsync(factory, previous.SessionToken));
        LoginResponse current = await UserLifecycleTestSupport.RawLoginAsync(factory, name, NewPassword);
        Assert.Equal(HttpStatusCode.OK,
            await UserLifecycleTestSupport.RawGetMeStatusAsync(factory, current.SessionToken));
    }

    [Fact]
    public async Task RoleChangeAndDisableRevokeSessionsAndReactivationRequiresExplicitRole()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string userName = UserLifecycleTestSupport.Unique("life-revoke");
        long id = await directeur.CreateUserIdAsync(
            new CreateUserRequest("حساب الإلغاء", userName, Roles.Surveillant, TempPassword),
            UserLifecycleTestSupport.OpId());
        _ = await UserLifecycleTestSupport.CompletePasswordChangeAsync(factory, userName, TempPassword, NewPassword);

        // Role change revokes the live session; re-login lands on the new role.
        LoginResponse login = await UserLifecycleTestSupport.RawLoginAsync(factory, userName, NewPassword);
        UserAdminDto dto = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);
        _ = await directeur.SetUserRoleAsync(
            id, new ChangeUserRoleRequest(Roles.Censeur, dto.Revision), UserLifecycleTestSupport.OpId());
        Assert.Equal(HttpStatusCode.Unauthorized, await UserLifecycleTestSupport.RawGetMeStatusAsync(factory, login.SessionToken));
        LoginResponse relogin = await UserLifecycleTestSupport.RawLoginAsync(factory, userName, NewPassword);
        Assert.Equal(Roles.Censeur, relogin.Session.Role);

        // Disablement revokes too and blocks sign-in.
        dto = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);
        _ = await directeur.SetUserDisabledAsync(
            id, new SetUserDisabledRequest(Disabled: true, ExpectedRevision: dto.Revision), UserLifecycleTestSupport.OpId());
        Assert.Equal(HttpStatusCode.Unauthorized, await UserLifecycleTestSupport.RawGetMeStatusAsync(factory, relogin.SessionToken));
        await UserLifecycleTestSupport.AssertRawLoginFailsAsync(
            factory, userName, NewPassword, HttpStatusCode.Unauthorized, "INVALID_CREDENTIALS");

        // Boolean-only reactivation is refused, as is an invalid role...
        dto = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);
        await AssertCodeAsync(
            () => directeur.SetUserDisabledAsync(
                id, new SetUserDisabledRequest(Disabled: false, ExpectedRevision: dto.Revision), UserLifecycleTestSupport.OpId()),
            UserAdminException.RoleRequiredCode);
        await AssertCodeAsync(
            () => directeur.SetUserDisabledAsync(
                id, new SetUserDisabledRequest(Disabled: false, ExpectedRevision: dto.Revision, Role: "admin"), UserLifecycleTestSupport.OpId()),
            UserAdminException.InvalidRoleCode);
        Assert.True((await UserLifecycleTestSupport.RequireUserAsync(directeur, id)).Disabled);

        // ...and supplying a role while disabling is refused.
        await AssertCodeAsync(
            () => directeur.SetUserDisabledAsync(
                id, new SetUserDisabledRequest(Disabled: true, ExpectedRevision: dto.Revision, Role: Roles.Censeur), UserLifecycleTestSupport.OpId()),
            "ROLE_UNEXPECTED");

        // Explicit reactivation applies role + enabled state together.
        UserAdminDto reactivated = await directeur.SetUserDisabledAsync(
            id, new SetUserDisabledRequest(Disabled: false, ExpectedRevision: dto.Revision, Role: Roles.Specialiste),
            UserLifecycleTestSupport.OpId());
        Assert.False(reactivated.Disabled);
        Assert.Equal(Roles.Specialiste, reactivated.Role);
        LoginResponse afterReactivation = await UserLifecycleTestSupport.RawLoginAsync(factory, userName, NewPassword);
        Assert.Equal(Roles.Specialiste, afterReactivation.Session.Role);
    }

    [Fact]
    public async Task ExplicitSignOutRevokesAuditIsRedactedAndHistoryIsPagedPerAccount()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string userName = UserLifecycleTestSupport.Unique("life-hist");
        long id = await directeur.CreateUserIdAsync(
            new CreateUserRequest("حساب السجل", userName, Roles.Censeur, TempPassword),
            UserLifecycleTestSupport.OpId());
        _ = await UserLifecycleTestSupport.CompletePasswordChangeAsync(factory, userName, TempPassword, NewPassword);
        LoginResponse login = await UserLifecycleTestSupport.RawLoginAsync(factory, userName, NewPassword);

        RevokeUserSessionsResponse revoked = await directeur.RevokeUserSessionsAsync(id, UserLifecycleTestSupport.OpId());
        Assert.Equal(id, revoked.TargetUserId);
        Assert.Equal(HttpStatusCode.Unauthorized, await UserLifecycleTestSupport.RawGetMeStatusAsync(factory, login.SessionToken));

        // A distinctive change on another account must not leak into this history.
        const string otherMarker = "MARKER-OTHER-ACCOUNT-ONLY";
        long otherId = await directeur.CreateUserIdAsync(
            new CreateUserRequest(otherMarker, UserLifecycleTestSupport.Unique("life-hist-other"), Roles.Surveillant, TempPassword),
            UserLifecycleTestSupport.OpId());
        _ = otherId;

        UserAccountHistoryPage page1 = await directeur.GetUserHistoryAsync(id, page: 1, pageSize: 1);
        Assert.Equal(id, page1.UserId);
        Assert.Single(page1.Entries);
        Assert.True(page1.HasMore);
        UserAccountHistoryPage page2 = await directeur.GetUserHistoryAsync(id, page: 2, pageSize: 1);
        Assert.NotEmpty(page2.Entries);
        Assert.NotEqual(page1.Entries[0].Id, page2.Entries[0].Id);

        UserAccountHistoryPage all = await directeur.GetUserHistoryAsync(id, page: 1, pageSize: 100);
        UserAccountHistoryEntry revocation = Assert.Single(
            all.Entries, entry => entry.Reason == EfUserAdminStore.SessionsRevokedReason);
        Assert.Equal(Pencil2.Domain.Common.AuditAction.SessionsRevoked, revocation.Action);
        Assert.Equal(factory.PrincipalUserId, revocation.ActorUserId);
        Assert.Contains(revocation.Changes, change => change.Field == "sessions" && change.NewValue == "revoked");

        // Newest first.
        for (int i = 1; i < all.Entries.Count; i++)
        {
            Assert.True(all.Entries[i - 1].UtcAt >= all.Entries[i].UtcAt);
        }

        // Redaction: no credentials, hashes, tokens or other accounts' data.
        string json = JsonSerializer.Serialize(all);
        await using Pencil2DbContext db = factory.CreateUnguardedDbContext();
        string? hash = await db.Users.Where(u => u.Id == id).Select(u => u.PasswordHash).SingleAsync();
        Assert.False(json.Contains(TempPassword, StringComparison.Ordinal));
        Assert.False(json.Contains(NewPassword, StringComparison.Ordinal));
        Assert.False(json.Contains(login.SessionToken, StringComparison.Ordinal));
        Assert.False(!string.IsNullOrEmpty(hash) && json.Contains(hash!, StringComparison.Ordinal));
        Assert.False(json.Contains(otherMarker, StringComparison.Ordinal));
        foreach (UserAccountHistoryEntry entry in all.Entries)
        {
            foreach (UserAccountChange change in entry.Changes)
            {
                Assert.Contains(change.Field, VisibleHistoryFields);
                if (change.Field == "password")
                {
                    Assert.Null(change.OldValue);
                    Assert.Null(change.NewValue);
                }
            }
        }
    }

    [Fact]
    public async Task CreateValidationRejectsBadInputWithoutPersisting()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);

        async Task AssertCreateRejectedAsync(CreateUserRequest request, string code)
        {
            await AssertCodeAsync(
                () => directeur.CreateUserAsync(request, UserLifecycleTestSupport.OpId()), code);
            if (!string.IsNullOrWhiteSpace(request.Name) && !request.Name.Any(char.IsWhiteSpace))
            {
                await using Pencil2DbContext db = factory.CreateDbContext();
                Assert.Equal(0, await db.Users.CountAsync(u => u.Name == request.Name.Trim()));
            }
        }

        string stamp = Guid.NewGuid().ToString("N")[..8];
        await AssertCreateRejectedAsync(
            new CreateUserRequest("   ", $"bad-full-{stamp}", Roles.Censeur, TempPassword), "FULL_NAME_REQUIRED");
        await AssertCreateRejectedAsync(
            new CreateUserRequest("اسم", "   ", Roles.Censeur, TempPassword), "USERNAME_REQUIRED");
        await AssertCreateRejectedAsync(
            new CreateUserRequest("اسم", $"bad name-{stamp}", Roles.Censeur, TempPassword), "USERNAME_INVALID");
        await AssertCreateRejectedAsync(
            new CreateUserRequest("اسم", $"bad-pass-{stamp}", Roles.Censeur, "short"), "PASSWORD_TOO_SHORT");
        await AssertCreateRejectedAsync(
            new CreateUserRequest("اسم", $"bad-mail-{stamp}", Roles.Censeur, TempPassword, "not-an-email"), "EMAIL_INVALID");
        foreach (string badRole in new[] { "", "viewer", "teacher", "admin", "developer", "principal", "supervisor" })
        {
            await AssertCreateRejectedAsync(
                new CreateUserRequest("اسم", $"bad-role-{stamp}-{badRole.Length}", badRole, TempPassword),
                UserAdminException.InvalidRoleCode);
        }
    }

    [Fact]
    public async Task IdempotentCreateAndResetReplayWithoutDuplicates()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string userName = UserLifecycleTestSupport.Unique("life-idem");
        string createOp = UserLifecycleTestSupport.OpId();
        var request = new CreateUserRequest("حساب التكرار", userName, Roles.Surveillant, TempPassword);

        long first = await directeur.CreateUserIdAsync(request, createOp);
        long replay = await directeur.CreateUserIdAsync(request, createOp);
        Assert.Equal(first, replay);
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            Assert.Equal(1, await db.Users.CountAsync(u => u.Name == userName));
            Assert.Equal(1, await db.AuditLog.CountAsync(a =>
                a.EntityType == nameof(UserAccount)
                && a.EntityId == first.ToString(System.Globalization.CultureInfo.InvariantCulture)
                && a.Action == Pencil2.Domain.Common.AuditAction.Created));
        }

        // Same operation id with a different payload conflicts instead of replaying.
        Pencil2ApiException mismatch = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            directeur.CreateUserAsync(request with { FullName = "اسم مختلف" }, createOp));
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.Equal("OPERATION_ID_PAYLOAD_MISMATCH", mismatch.ErrorCode);

        // Password-reset replay: one revision step, one audit event.
        UserAdminDto dto = await UserLifecycleTestSupport.RequireUserAsync(directeur, first);
        string resetOp = UserLifecycleTestSupport.OpId();
        var reset = new ResetUserPasswordRequest("Reset#2026Pass", dto.Revision);
        _ = await directeur.ResetUserPasswordAsync(first, reset, resetOp);
        _ = await directeur.ResetUserPasswordAsync(first, reset, resetOp);
        UserAdminDto after = await UserLifecycleTestSupport.RequireUserAsync(directeur, first);
        Assert.Equal(dto.Revision + 1, after.Revision);
        await using Pencil2DbContext verify = factory.CreateDbContext();
        Assert.Equal(1, await verify.AuditLog.CountAsync(a =>
            a.EntityType == nameof(UserAccount)
            && a.EntityId == first.ToString(System.Globalization.CultureInfo.InvariantCulture)
            && a.Reason == EfUserAdminStore.PasswordResetReason));
    }

    [Fact]
    public async Task EveryAccountActionIsDeniedForEveryNonDirecteurRole()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        UserAdminDto principalBefore = await UserLifecycleTestSupport.RequireUserAsync(directeur, factory.PrincipalUserId);
        string attemptedName = UserLifecycleTestSupport.Unique("life-denied");

        foreach (string userName in new[]
        {
            Pencil2ServerTestFactory.SupervisorUserName,
            Pencil2ServerTestFactory.GuardianUserName,
            Pencil2ServerTestFactory.SpecialisteUserName,
        })
        {
            Pencil2HttpPilotClient client = await UserLifecycleTestSupport.LoginPilotAsync(factory, userName);
            await UserLifecycleTestSupport.AssertForbiddenAsync(() => client.GetUserDirectoryAsync(), userName);
            await UserLifecycleTestSupport.AssertForbiddenAsync(
                () => client.GetUserByIdAsync(factory.PrincipalUserId), userName);
            await UserLifecycleTestSupport.AssertForbiddenAsync(
                () => client.GetUserHistoryAsync(factory.PrincipalUserId), userName);
            await UserLifecycleTestSupport.AssertForbiddenAsync(
                () => client.CreateUserAsync(
                    new CreateUserRequest("محظور", attemptedName, Roles.Censeur, TempPassword),
                    UserLifecycleTestSupport.OpId()),
                userName);
            await UserLifecycleTestSupport.AssertForbiddenAsync(
                () => client.UpdateUserProfileAsync(
                    factory.PrincipalUserId,
                    new UpdateUserProfileRequest("محظور", Pencil2ServerTestFactory.PrincipalUserName, null, principalBefore.Revision),
                    UserLifecycleTestSupport.OpId()),
                userName);
            await UserLifecycleTestSupport.AssertForbiddenAsync(
                () => client.SetUserRoleAsync(
                    factory.PrincipalUserId,
                    new ChangeUserRoleRequest(Roles.Specialiste, principalBefore.Revision),
                    UserLifecycleTestSupport.OpId()),
                userName);
            await UserLifecycleTestSupport.AssertForbiddenAsync(
                () => client.SetUserDisabledAsync(
                    factory.PrincipalUserId,
                    new SetUserDisabledRequest(Disabled: true, ExpectedRevision: principalBefore.Revision),
                    UserLifecycleTestSupport.OpId()),
                userName);
            await UserLifecycleTestSupport.AssertForbiddenAsync(
                () => client.ResetUserPasswordAsync(
                    factory.PrincipalUserId,
                    new ResetUserPasswordRequest("Reset#2026Pass", principalBefore.Revision),
                    UserLifecycleTestSupport.OpId()),
                userName);
            await UserLifecycleTestSupport.AssertForbiddenAsync(
                () => client.RevokeUserSessionsAsync(factory.PrincipalUserId, UserLifecycleTestSupport.OpId()),
                userName);
        }

        // Nothing mutated and nothing was created by the denied attempts.
        UserAdminDto principalAfter = await UserLifecycleTestSupport.RequireUserAsync(directeur, factory.PrincipalUserId);
        Assert.Equal(principalBefore.Role, principalAfter.Role);
        Assert.Equal(principalBefore.Revision, principalAfter.Revision);
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            Assert.Equal(0, await db.Users.CountAsync(u => u.Name == attemptedName));
        }

        // Unauthenticated reads are refused before any role check.
        using HttpClient raw = factory.CreateClient();
        using HttpResponseMessage unauthenticated = await raw.GetAsync("/api/v1/admin/users");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
    }

    [Fact]
    public async Task LegacyPageGrantCannotLetSpecialisteIntoUserAdministration()
    {
        await using (Pencil2DbContext db = factory.CreateUnguardedDbContext())
        {
            db.PageRoleAccess.Add(new PageRoleAccessRow
            {
                PageKey = "settings-users",
                Role = Roles.Specialiste,
                Allowed = true,
            });
            await db.SaveChangesAsync();
        }

        try
        {
            Pencil2HttpPilotClient specialiste = await UserLifecycleTestSupport.LoginPilotAsync(
                factory, Pencil2ServerTestFactory.SpecialisteUserName);
            await UserLifecycleTestSupport.AssertForbiddenAsync(
                () => specialiste.GetUserDirectoryAsync(), "specialiste with legacy grant");
        }
        finally
        {
            await using Pencil2DbContext cleanup = factory.CreateUnguardedDbContext();
            List<PageRoleAccessRow> rows = await cleanup.PageRoleAccess
                .Where(r => r.PageKey == "settings-users" && r.Role == Roles.Specialiste)
                .ToListAsync();
            cleanup.PageRoleAccess.RemoveRange(rows);
            await cleanup.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task BootstrapReturnsExactFixedMatrixAndArabicLabelsForEachRole()
    {
        (string UserName, IReadOnlyList<string> Pages, IReadOnlyList<string> Capabilities)[] expectations =
        [
            (Pencil2ServerTestFactory.PrincipalUserName, ExpectedPages.Directeur, ExpectedCapabilities.Directeur),
            (Pencil2ServerTestFactory.SupervisorUserName, ExpectedPages.Censeur, ExpectedCapabilities.Censeur),
            (Pencil2ServerTestFactory.GuardianUserName, ExpectedPages.Surveillant, ExpectedCapabilities.Surveillant),
            (Pencil2ServerTestFactory.SpecialisteUserName, ExpectedPages.Specialiste, ExpectedCapabilities.Specialiste),
        ];

        foreach ((string userName, IReadOnlyList<string> pages, IReadOnlyList<string> capabilities) in expectations)
        {
            Pencil2HttpPilotClient client = await UserLifecycleTestSupport.LoginPilotAsync(factory, userName);
            SettingsBootstrapResponse bootstrap = await client.GetSettingsBootstrapAsync();

            Assert.Equal(
                pages.OrderBy(p => p, StringComparer.Ordinal).ToArray(),
                bootstrap.AllowedPages.OrderBy(p => p, StringComparer.Ordinal).ToArray());
            Assert.Equal(
                capabilities.OrderBy(c => c, StringComparer.Ordinal).ToArray(),
                bootstrap.GrantedCapabilities.OrderBy(c => c, StringComparer.Ordinal).ToArray());

            Assert.Equal(4, bootstrap.RoleLabels.Count);
            Assert.Equal("مدير المؤسسة", bootstrap.RoleLabels[Roles.Directeur]);
            Assert.Equal("الناظر", bootstrap.RoleLabels[Roles.Censeur]);
            Assert.Equal("الحارس العام", bootstrap.RoleLabels[Roles.Surveillant]);
            Assert.Equal("المختص", bootstrap.RoleLabels[Roles.Specialiste]);
        }
    }

    [Fact]
    public async Task SpecialisteWritesStudentsAbsencesAndParentLettersButNotGradesImportsOrSchoolFiles()
    {
        using HttpClient http = factory.CreateClient();
        Pencil2HttpPilotClient pilot = new(http);
        LoginResponse login = await pilot.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.SpecialisteUserName, Pencil2ServerTestFactory.TestPassword));
        await AssertSpecialisteWorkflowAsync(http, pilot, login, factory.CurrentSchoolYear);
    }

    internal static async Task AssertSpecialisteWorkflowAsync(
        HttpClient http, Pencil2HttpPilotClient pilot, LoginResponse login, string year)
    {
        pilot.SetDestination(CycleCodes.Collegial, year);
        StudentListResponse students = await pilot.ListStudentsAsync(new StudentListRequest(year));
        Assert.Contains(students.Items, s => s.Code == Pencil2ServerTestFactory.CollegialStudent1Code);

        StudentManagementClient directory = new(http);
        StudentManagementCallScope studentScope = new(login.SessionToken, CycleCodes.Collegial, year, pilot.AppVersion);
        const string code = "STU-SPEC-001";
        var fields = new Dictionary<string, string?>
        {
            ["code"] = code, ["full_name"] = "تلميذ تجريبي", ["family_name"] = "تجريبي",
            ["birth_date"] = "2012-05-14", ["gender"] = "F", ["birth_place"] = "الرباط",
            ["section"] = "1AC-1", ["school_name"] = "مؤسسة تجريبية",
            ["status"] = StudentStatusCodes.Active, ["registration_type"] = "new",
        };
        var created = await directory.SaveStudentAsync(new(year, null, fields), UserLifecycleTestSupport.OpId(), studentScope);
        Assert.True(created.Success);
        var edited = await directory.SaveStudentAsync(new(year, created.StudentId,
            new Dictionary<string, string?> { ["full_name"] = "تلميذ بعد التعديل" }, ExpectedUpdatedAt: created.UpdatedAt),
            UserLifecycleTestSupport.OpId(), studentScope);
        Assert.Equal(1, edited.Updated);
        var moved = await directory.RecordMovementAsync(
            new(year, code, MovementTypeCodes.Internal, "1AC-1", "1AC-2",
                Pencil2ServerTestFactory.GetValidAbsenceDate().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                "انتقال داخلي"), UserLifecycleTestSupport.OpId(), studentScope);
        Assert.True(moved.Success);

        Assert.True(await pilot.RecordStudentAccessOutputAsync(
            [new StudentAccessOutputNotice(year, CycleCodes.Collegial, 1, "xlsx")],
            UserLifecycleTestSupport.OpId()));

        SaveDailyAbsencesResponse savedAbsence = await pilot.SaveDailyAbsencesAsync(
            new SaveDailyAbsencesRequest(
                year,
                Pencil2ServerTestFactory.CollegialSection,
                Pencil2ServerTestFactory.GetValidAbsenceDate(),
                [new DailyAbsenceRowDto(
                    Pencil2ServerTestFactory.CollegialStudent1Code,
                    Pencil2.Domain.Absences.AbsenceTypeText.Unjustified,
                    Hours: 1.0,
                    IsFullDay: false,
                    SlotKey: "8-9")],
                []),
            UserLifecycleTestSupport.OpId());
        Assert.True(savedAbsence.SavedCount >= 1);

        // Parent letters: single save, batch save, single + batch print status.
        CorrespondenceReadHttpClient letters = new(http);
        CorrespondenceCallScope scope = new(login.SessionToken, CycleCodes.Collegial, year, pilot.AppVersion);
        DateOnly letterDate = Pencil2ServerTestFactory.GetValidAbsenceDate();
        SaveCorrespondenceLetterResponse single = await letters.SaveLetterAsync(
            new CorrespondenceLetter
            {
                StudentCode = Pencil2ServerTestFactory.CollegialStudent1Code,
                LetterType = "convocation",
                LetterDate = letterDate,
                TotalHours = 6,
                SchoolYear = year,
                CycleCode = CycleCodes.Collegial,
            },
            scope,
            UserLifecycleTestSupport.OpId());
        Assert.True(single.Id > 0);

        SaveCorrespondenceBatchResponse batch = await letters.SaveBatchAsync(
            [
                new CorrespondenceLetter
                {
                    StudentCode = Pencil2ServerTestFactory.CollegialStudent2Code,
                    LetterType = "rappel",
                    LetterDate = letterDate,
                    TotalHours = 10,
                    SchoolYear = year,
                    CycleCode = CycleCodes.Collegial,
                },
            ],
            scope,
            UserLifecycleTestSupport.OpId());
        long batchId = Assert.Single(batch.Ids);

        Assert.True(await letters.MarkPrintedAsync(single.Id, year, scope, UserLifecycleTestSupport.OpId()));
        Assert.True(await letters.MarkPrintedBatchAsync(
            new MarkCorrespondencePrintedBatchRequest(year, [batchId]), scope, UserLifecycleTestSupport.OpId()));

        CorrespondenceListResponse listed = await letters.ListLettersAsync(year, scope);
        Assert.Contains(listed.Letters, letter => letter.Id == single.Id && letter.Printed);
        Assert.Contains(listed.Letters, letter => letter.Id == batchId && letter.Printed);

        // Denied: grades, imports and school-file correspondence.
        Pencil2ApiException grades = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => pilot.GetClassResultsAsync(new ClassResultsQuery(year, CycleCodes.Collegial)));
        Assert.Equal(HttpStatusCode.Forbidden, grades.StatusCode);

        using HttpRequestMessage importsRequest = new(
            HttpMethod.Get, $"/api/v1/imports/state?schoolYear={Uri.EscapeDataString(year)}");
        importsRequest.Headers.Add(Pencil2HttpHeaders.SessionToken, login.SessionToken);
        importsRequest.Headers.Add(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        importsRequest.Headers.Add(Pencil2HttpHeaders.SchoolYear, year);
        importsRequest.Headers.Add(Pencil2HttpHeaders.AppVersion, pilot.AppVersion);
        using HttpResponseMessage importsResponse = await http.SendAsync(importsRequest);
        Assert.Equal(HttpStatusCode.Forbidden, importsResponse.StatusCode);

        Pencil2ApiException schoolFiles = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => pilot.GetSchoolFileRegisterAsync(year, MovementType.Arrival));
        Assert.Equal(HttpStatusCode.Forbidden, schoolFiles.StatusCode);
    }

    [Fact]
    public async Task ConcurrentCreatesWithSameUsernameLetExactlyOneCreatorWin()
    {
        Pencil2HttpPilotClient first = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        Pencil2HttpPilotClient second = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string userName = UserLifecycleTestSupport.Unique("life-race-create");

        (AdminCreateUserResponse? Created, Pencil2ApiException? Error)[] results = await Task.WhenAll(
            UserLifecycleTestSupport.AttemptAsync(() => first.CreateUserAsync(
                new CreateUserRequest("سباق الإنشاء", userName, Roles.Censeur, TempPassword),
                UserLifecycleTestSupport.OpId())),
            UserLifecycleTestSupport.AttemptAsync(() => second.CreateUserAsync(
                new CreateUserRequest("سباق الإنشاء", userName, Roles.Surveillant, TempPassword),
                UserLifecycleTestSupport.OpId())));

        Assert.Single(results, r => r.Created is not null);
        Pencil2ApiException loser = Assert.Single(results, r => r.Error is not null).Error!;
        Assert.Contains(loser.ErrorCode, new[] { UserAdminException.IdentifierTakenCode, "DB_DUPLICATE" });

        await using Pencil2DbContext db = factory.CreateDbContext();
        List<string> names = await db.Users.AsNoTracking().Select(u => u.Name).ToListAsync();
        Assert.Equal(1, names.Count(n => string.Equals(n, userName, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task ConcurrentStaleProfileEditsLetExactlyOneWriterWin()
    {
        Pencil2HttpPilotClient first = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        Pencil2HttpPilotClient second = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        long id = await first.CreateUserIdAsync(
            new CreateUserRequest("سباق التحرير", UserLifecycleTestSupport.Unique("life-race-edit"), Roles.Surveillant, TempPassword),
            UserLifecycleTestSupport.OpId());
        UserAdminDto dto = await UserLifecycleTestSupport.RequireUserAsync(first, id);

        (UserAdminDto? Updated, Pencil2ApiException? Error)[] results = await Task.WhenAll(
            UserLifecycleTestSupport.AttemptAsync(() => first.UpdateUserProfileAsync(
                id, new UpdateUserProfileRequest("الفائز الأول", dto.Name, null, dto.Revision), UserLifecycleTestSupport.OpId())),
            UserLifecycleTestSupport.AttemptAsync(() => second.UpdateUserProfileAsync(
                id, new UpdateUserProfileRequest("الفائز الثاني", dto.Name, null, dto.Revision), UserLifecycleTestSupport.OpId())));

        UserAdminDto winner = Assert.Single(results, r => r.Updated is not null).Updated!;
        Pencil2ApiException loser = Assert.Single(results, r => r.Error is not null).Error!;
        Assert.Contains(loser.ErrorCode,
            new[] { UserAdminException.RevisionConflictCode, "DB_BUSY", "DB_CONCURRENT_CHANGE" });

        UserAdminDto persisted = await UserLifecycleTestSupport.RequireUserAsync(first, id);
        Assert.Equal(dto.Revision + 1, persisted.Revision);
        Assert.Equal(winner.FullName, persisted.FullName);
    }

    [Fact]
    public async Task FailedSessionRevocationRollsBackTheRoleChangeAndKeepsTheSession()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(factory);
        string userName = UserLifecycleTestSupport.Unique("life-atomic");
        long id = await directeur.CreateUserIdAsync(
            new CreateUserRequest("حساب الذرية", userName, Roles.Surveillant, TempPassword),
            UserLifecycleTestSupport.OpId());
        _ = await UserLifecycleTestSupport.CompletePasswordChangeAsync(factory, userName, TempPassword, NewPassword);
        LoginResponse login = await UserLifecycleTestSupport.RawLoginAsync(factory, userName, NewPassword);
        UserAdminDto before = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);
        int auditsBefore = await UserLifecycleTestSupport.CountAuditAsync(factory, id);

        using WebApplicationFactory<Program> faultedHost = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IUserSessionRevocation>();
                services.AddSingleton<IUserSessionRevocation, ThrowingSessionRevocation>();
            }));
        using HttpClient faultedHttp = faultedHost.CreateClient();
        var faultedDirecteur = new Pencil2HttpPilotClient(faultedHttp);
        await faultedDirecteur.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        faultedDirecteur.SetDestination(CycleCodes.Collegial, factory.CurrentSchoolYear);

        Pencil2ApiException failure = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            faultedDirecteur.SetUserRoleAsync(
                id, new ChangeUserRoleRequest(Roles.Censeur, before.Revision), UserLifecycleTestSupport.OpId()));
        Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);

        // Nothing committed: role, revision, audit trail and the live session survive.
        UserAdminDto after = await UserLifecycleTestSupport.RequireUserAsync(directeur, id);
        Assert.Equal(before.Role, after.Role);
        Assert.Equal(before.Revision, after.Revision);
        Assert.Equal(auditsBefore, await UserLifecycleTestSupport.CountAuditAsync(factory, id));
        Assert.Equal(HttpStatusCode.OK, await UserLifecycleTestSupport.RawGetMeStatusAsync(factory, login.SessionToken));
    }

    private sealed class ThrowingSessionRevocation : IUserSessionRevocation
    {
        public Task RevokeAllForUserAsync(long userId, CancellationToken ct = default) =>
            Task.FromException(new InvalidOperationException("Simulated session revocation failure."));
    }

    private static async Task AssertIdentifierTakenAsync(Func<Task> action) =>
        await AssertCodeAsync(action, UserAdminException.IdentifierTakenCode);

    private static async Task AssertCodeAsync(Func<Task> action, string expectedCode)
    {
        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(action);
        Assert.Equal(expectedCode, ex.ErrorCode);
    }

    /// <summary>Independent literal expectations copied from expected-permissions.json (ADR 0004).</summary>
    private static class ExpectedPages
    {
        public static IReadOnlyList<string> Directeur { get; } =
        [
            "index", "students-list", "students-files", "students-register", "students-movement",
            "students-arrivals", "students-departures", "students-status", "students-access-codes",
            "students-orientation", "student-profile-prototype", "student-support",
            "absence-daily", "absence-students", "absence-weekly", "absence-analytics", "absence-correspondence",
            "school-file-request", "school-file-send",
            "grades-sheets", "periodic-grade-sheets", "exam-paper-tracking", "class-council", "exam-papers",
            "grades-results", "grades-continuous-assessment-marks", "results-hub",
            "exams-schedule", "exams-rooms", "exams-proctors", "exams-tests",
            "teachers-list", "inspectors", "teachers-schedule", "teachers-performance", "teachers-absence",
            "staff-attendance", "staff-daily-report", "staff-work-certificates", "staff-minutes",
            "timetable", "timetable-teachers", "timetable-students", "timetable-rooms", "timetable-redistribution",
            "compensation-tracking", "tracking-teachers-performance", "analytics",
            "reports-forms", "reports-certificates", "reports-semester",
            "settings-school", "settings-imports", "settings-users", "settings-defaults",
            "app-admin", "settings-license", "settings-logs", "settings-sync",
        ];

        public static IReadOnlyList<string> Censeur { get; } =
        [
            "index", "students-list", "students-files", "students-register", "students-movement",
            "students-arrivals", "students-departures", "students-status", "students-orientation",
            "student-profile-prototype", "student-support",
            "absence-daily", "absence-students", "absence-weekly", "absence-analytics", "absence-correspondence",
            "school-file-request", "school-file-send",
            "grades-sheets", "periodic-grade-sheets", "exam-paper-tracking", "class-council",
            "grades-results", "grades-continuous-assessment-marks", "results-hub",
            "teachers-list", "inspectors", "teachers-schedule", "teachers-performance", "teachers-absence",
            "staff-attendance", "staff-daily-report", "staff-work-certificates", "staff-minutes",
            "timetable", "timetable-teachers", "timetable-students", "timetable-rooms", "timetable-redistribution",
            "compensation-tracking", "tracking-teachers-performance", "analytics",
            "reports-forms", "reports-certificates", "reports-semester",
            "settings-imports", "settings-sync",
        ];

        public static IReadOnlyList<string> Surveillant { get; } =
        [
            "index", "students-list", "students-files", "students-register", "students-movement",
            "students-arrivals", "students-departures", "students-status", "students-orientation",
            "student-profile-prototype", "student-support",
            "absence-daily", "absence-students", "absence-weekly", "absence-analytics", "absence-correspondence",
            "school-file-request", "school-file-send",
            "grades-sheets", "periodic-grade-sheets", "exam-paper-tracking", "class-council",
            "grades-results", "grades-continuous-assessment-marks", "results-hub",
            "teachers-list", "inspectors", "teachers-schedule", "teachers-performance", "teachers-absence",
            "staff-attendance", "staff-daily-report", "staff-work-certificates", "staff-minutes",
            "timetable", "timetable-teachers", "timetable-students", "timetable-rooms",
            "compensation-tracking", "tracking-teachers-performance", "analytics",
            "reports-forms", "reports-certificates", "reports-semester",
            "settings-school", "settings-imports", "settings-sync",
        ];

        public static IReadOnlyList<string> Specialiste { get; } =
        [
            "index", "students-list", "students-files", "students-register", "students-movement",
            "students-arrivals", "students-departures", "students-status", "students-access-codes",
            "student-profile-prototype", "student-support",
            "absence-daily", "absence-weekly", "absence-students", "absence-correspondence", "absence-analytics",
        ];
    }

    private static class ExpectedCapabilities
    {
        public static IReadOnlyList<string> Directeur { get; } =
        [
            "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite", "GradesWrite",
            "ExamPaperReceiptWrite", "ClassCouncilReview", "ClassCouncilApprove", "TeachersWrite",
            "TeachersDelete", "StaffWrite", "InspectorsWrite", "ProfileWrite", "OrientationWrite",
            "OrientationApprove", "ImportWrite", "SchoolSettingsWrite", "UserAdmin", "RuleEdit",
            "YearReopen", "TimetableWrite", "AbsenceLettersWrite",
        ];

        public static IReadOnlyList<string> Censeur { get; } =
        [
            "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite", "GradesWrite",
            "ExamPaperReceiptWrite", "ClassCouncilReview", "ClassCouncilApprove", "TeachersWrite",
            "StaffWrite", "InspectorsWrite", "ProfileWrite", "OrientationWrite", "OrientationApprove",
            "ImportWrite", "TimetableWrite", "AbsenceLettersWrite",
        ];

        public static IReadOnlyList<string> Surveillant { get; } =
        [
            "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite", "GradesWrite",
            "ExamPaperReceiptWrite", "ClassCouncilReview", "TeachersWrite",
            "StaffWrite", "InspectorsWrite", "ProfileWrite", "OrientationWrite",
            "ImportWrite", "TimetableWrite", "AbsenceLettersWrite",
        ];

        public static IReadOnlyList<string> Specialiste { get; } =
        [
            "StudentsWrite", "StudentFilesWrite", "ProfileWrite", "AbsencesWrite", "AbsenceLettersWrite",
        ];
    }
}

/// <summary>
/// Last-active-Directeur protection needs a database where the guard count is
/// fully controlled, so each test gets its own factory (its own SQLite file).
/// </summary>
public sealed class LastDirecteurGuardTests : IAsyncLifetime, IAsyncDisposable
{
    private const string TempPassword = "Temp#2026Pass";

    private Pencil2ServerTestFactory _factory = null!;

    public async Task InitializeAsync()
    {
        _factory = new Pencil2ServerTestFactory();
        await _factory.InitializeAsync();
    }

    async Task IAsyncLifetime.DisposeAsync() => await DisposeAsync();

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task SoleDirecteurCannotDemoteOrDisableThemselves()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(_factory);
        UserAdminDto self = await UserLifecycleTestSupport.RequireUserAsync(directeur, _factory.PrincipalUserId);
        Assert.Equal(Roles.Directeur, self.Role);

        Pencil2ApiException demote = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            directeur.SetUserRoleAsync(
                _factory.PrincipalUserId,
                new ChangeUserRoleRequest(Roles.Censeur, self.Revision),
                UserLifecycleTestSupport.OpId()));
        Assert.Equal(UserAdminException.LastDirecteurCode, demote.ErrorCode);

        Pencil2ApiException disable = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            directeur.SetUserDisabledAsync(
                _factory.PrincipalUserId,
                new SetUserDisabledRequest(Disabled: true, ExpectedRevision: self.Revision),
                UserLifecycleTestSupport.OpId()));
        Assert.Equal(UserAdminException.SelfDisableCode, disable.ErrorCode);

        UserAdminDto after = await UserLifecycleTestSupport.RequireUserAsync(directeur, _factory.PrincipalUserId);
        Assert.Equal(Roles.Directeur, after.Role);
        Assert.False(after.Disabled);
        Assert.Equal(self.Revision, after.Revision);
    }

    [Fact]
    public async Task WithASecondDirecteurDemotionAndDisablementSucceedUntilOneRemains()
    {
        Pencil2HttpPilotClient directeur = await UserLifecycleTestSupport.LoginDirecteurAsync(_factory);
        long secondId = await directeur.CreateUserIdAsync(
            new CreateUserRequest(
                "مدير ثان", UserLifecycleTestSupport.Unique("life-second-dir"), Roles.Directeur, TempPassword),
            UserLifecycleTestSupport.OpId());
        UserAdminDto second = await UserLifecycleTestSupport.RequireUserAsync(directeur, secondId);

        // Demoting the second Directeur succeeds: the first remains active.
        UserAdminDto demoted = await directeur.SetUserRoleAsync(
            secondId, new ChangeUserRoleRequest(Roles.Censeur, second.Revision), UserLifecycleTestSupport.OpId());
        Assert.Equal(Roles.Censeur, demoted.Role);

        // Now the first is sole again and protected.
        UserAdminDto self = await UserLifecycleTestSupport.RequireUserAsync(directeur, _factory.PrincipalUserId);
        Pencil2ApiException demoteSelf = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            directeur.SetUserRoleAsync(
                _factory.PrincipalUserId,
                new ChangeUserRoleRequest(Roles.Surveillant, self.Revision),
                UserLifecycleTestSupport.OpId()));
        Assert.Equal(UserAdminException.LastDirecteurCode, demoteSelf.ErrorCode);

        // Restoring then disabling the second Directeur also succeeds...
        UserAdminDto restored = await directeur.SetUserRoleAsync(
            secondId, new ChangeUserRoleRequest(Roles.Directeur, demoted.Revision), UserLifecycleTestSupport.OpId());
        UserAdminDto disabled = await directeur.SetUserDisabledAsync(
            secondId, new SetUserDisabledRequest(Disabled: true, ExpectedRevision: restored.Revision),
            UserLifecycleTestSupport.OpId());
        Assert.True(disabled.Disabled);

        // ...but a disabled Directeur does not count, so the first stays protected.
        self = await UserLifecycleTestSupport.RequireUserAsync(directeur, _factory.PrincipalUserId);
        Pencil2ApiException demoteSelfAgain = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            directeur.SetUserRoleAsync(
                _factory.PrincipalUserId,
                new ChangeUserRoleRequest(Roles.Specialiste, self.Revision),
                UserLifecycleTestSupport.OpId()));
        Assert.Equal(UserAdminException.LastDirecteurCode, demoteSelfAgain.ErrorCode);
    }
}

internal static class UserLifecycleTestSupport
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Creates an account through the typed client and returns its stable id.</summary>
    public static async Task<long> CreateUserIdAsync(
        this Pencil2HttpPilotClient directeur, CreateUserRequest request, string operationId, CancellationToken ct = default)
    {
        AdminCreateUserResponse created = await directeur.CreateUserAsync(request, operationId, ct);
        return created.Id;
    }

    public static string OpId() => Guid.NewGuid().ToString("N");

    public static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    public static async Task<Pencil2HttpPilotClient> LoginDirecteurAsync(Pencil2ServerTestFactory factory) =>
        await LoginPilotAsync(factory, Pencil2ServerTestFactory.PrincipalUserName);

    public static async Task<Pencil2HttpPilotClient> LoginPilotAsync(Pencil2ServerTestFactory factory, string userName)
    {
        Pencil2HttpPilotClient client = factory.CreatePilotClient();
        await client.LoginAsync(new LoginRequest(userName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, factory.CurrentSchoolYear);
        return client;
    }

    public static async Task<UserAdminDto> RequireUserAsync(Pencil2HttpPilotClient directeur, long id) =>
        await directeur.GetUserByIdAsync(id)
        ?? throw new InvalidOperationException($"User {id} was not returned by the directory.");

    public static async Task<LoginResponse> RawLoginAsync(
        Pencil2ServerTestFactory factory, string userName, string password)
    {
        using HttpClient http = factory.CreateClient();
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login", new LoginRequest(userName, password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        LoginResponse? login = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        Assert.NotNull(login);
        return login;
    }

    public static async Task AssertRawLoginFailsAsync(
        Pencil2ServerTestFactory factory, string userName, string password,
        HttpStatusCode expectedStatus, string expectedCode)
    {
        using HttpClient http = factory.CreateClient();
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login", new LoginRequest(userName, password));
        Assert.Equal(expectedStatus, response.StatusCode);
        ApiErrorResponse? error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.NotNull(error);
        Assert.Equal(expectedCode, error.Code);
    }

    public static async Task<LoginResponse> CompletePasswordChangeAsync(
        Pencil2ServerTestFactory factory, string userName, string currentPassword, string newPassword)
    {
        using HttpClient http = factory.CreateClient();
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/change-password",
            new ChangePasswordRequest(userName, currentPassword, newPassword));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        LoginResponse? login = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        Assert.NotNull(login);
        Assert.False(string.IsNullOrWhiteSpace(login.SessionToken));
        return login;
    }

    public static async Task<SessionInfoDto> RawGetMeAsync(Pencil2ServerTestFactory factory, string token)
    {
        using HttpClient http = factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
        using HttpResponseMessage response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        SessionInfoDto? me = await response.Content.ReadFromJsonAsync<SessionInfoDto>(JsonOptions);
        Assert.NotNull(me);
        return me;
    }

    public static async Task<HttpStatusCode> RawGetMeStatusAsync(Pencil2ServerTestFactory factory, string token)
    {
        using HttpClient http = factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
        using HttpResponseMessage response = await http.SendAsync(request);
        return response.StatusCode;
    }

    public static async Task AssertForbiddenAsync(Func<Task> action, string because)
    {
        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(action);
        Assert.True(ex.StatusCode == HttpStatusCode.Forbidden,
            $"{because}: expected 403 but got {(int)ex.StatusCode} ({ex.ErrorCode}).");
        Assert.Equal(AuthorizationErrorCodes.Forbidden, ex.ErrorCode);
    }

    public static async Task<(T? Value, Pencil2ApiException? Error)> AttemptAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return (await action(), null);
        }
        catch (Pencil2ApiException ex)
        {
            return (default, ex);
        }
    }

    public static async Task<int> CountAuditAsync(Pencil2ServerTestFactory factory, long userId)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        return await db.AuditLog.AsNoTracking().CountAsync(a =>
            a.EntityType == nameof(UserAccount)
            && a.EntityId == userId.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
