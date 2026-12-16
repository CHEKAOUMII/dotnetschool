using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Application.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Auth;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool.Wave9Integration;

/// <summary>
/// Wave-9 agent-8 independent integration verification (synthetic data only,
/// disposable loopback PostgreSQL 19 lab). Unlike the wave-7/8 per-feature
/// tests, each scenario chains the full lifecycle on ONE combined host:
/// invitation provisioning -> first-director activation -> login ->
/// directeur user administration -> two-school isolation, and subscription
/// expiry -> write-gate denial -> operator renewal -> operational-suspension
/// precedence -> reactivation. Feature gates keep their production defaults
/// unless a scenario flips them explicitly for the test process only; the
/// static facts at the end pin the default-off policy in the shipped
/// configuration files. Nothing here touches production composition
/// (Program.cs) — binding gaps found by these scenarios are reported to the
/// coordinator, not fixed here.
/// </summary>
public sealed class Wave9IntegrationVerificationTests
{
    private const string CodeA = "DEMO-A";
    private const string CodeB = "DEMO-B";
    private const string Version = Pencil2HttpHeaders.SyntheticTenantVersion;
    private const string StudentAName = "أحمد التجريبي";
    private const string StudentBName = "سلمى التجريبية";
    private const string DirectorPasswordA = "Wave9DirectorA#2026";
    private const string DirectorPasswordB = "Wave9DirectorB#2026";
    private const string SpecialistPassword = "Wave9Specialist#2026";
    private const string SpecialistNewPassword = "Wave9SpecialistNew#2026";
    private const string SeededDirectorPassword = "Wave9SeededDirector#2026";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
    private static readonly PasswordHasher Hasher = new();

    // ------------------------------------------------------------------ cycle 1

    [MultiSchoolPostgreSqlFact]
    public async Task InvitationToLoginToUserAdminTwoSchoolsStayIsolatedWhenChainedOnOneHost()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a", "AwaitingActivation");
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b", "AwaitingActivation");
        await ApplySqlFileAsync(db.RegistryAdmin, FindRepoFile(
            Path.Combine("src", "Pencil2.Migrator", "Schools", "Invitations", "registry-invitations-migration.sql.txt")));
        // First-director activation requires an empty school. Seed each roster only after activation.

        var clock = new MutableClock(T0);
        await using WebApplication app = await CreateCombinedHostAsync(
            db, clock, invitationsEnabled: true, subscriptionGateEnabled: false);
        using HttpClient http = app.GetTestClient();

        string tokenA = await IssueTokenAsync(db, db.IdA, CodeA, "Demo A School", clock.Now);
        string tokenB = await IssueTokenAsync(db, db.IdB, CodeB, "Demo B School", clock.Now);

        // Before activation the tenant is not loginable (uniform credential refusal).
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await LoginAsync(http, CodeA, "directeur", DirectorPasswordA)).Status);

        // Foreign token under A's code: refused, no account anywhere.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await PostInvitationAsync(http, "activate", CodeA,
                new InvitationActivationRequest(tokenB, "w9-cross-op", "directeur", "Demo Director", null, DirectorPasswordA))).StatusCode);
        Assert.Equal(0, await CountUsersAsync(db.AdminA));
        Assert.Equal(0, await CountUsersAsync(db.AdminB));

        // A's own invitation activates A only.
        HttpResponseMessage activateA = await PostInvitationAsync(http, "activate", CodeA,
            new InvitationActivationRequest(tokenA, "w9-activate-a", "directeur", "Demo Director", null, DirectorPasswordA));
        Assert.Equal(HttpStatusCode.OK, activateA.StatusCode);
        await SeedSchoolDataAsync(db.AdminA, StudentAName, []);
        InvitationActivationResponse receiptA =
            JsonSerializer.Deserialize<InvitationActivationResponse>(await activateA.Content.ReadAsStringAsync(), JsonOptions)!;
        Assert.Equal(InvitationTenantStatuses.Active, receiptA.Status);
        Assert.Equal(db.IdA, receiptA.TenantId);
        Assert.Equal("Active", await TenantStatusAsync(db.RegistryAdmin, db.IdA));
        Assert.Equal("AwaitingActivation", await TenantStatusAsync(db.RegistryAdmin, db.IdB));
        Assert.Equal(1, await CountUsersAsync(db.AdminA));
        Assert.Equal(0, await CountUsersAsync(db.AdminB));

        // The activated directeur logs in and resolves to school A's own data.
        LoginResponse loginA = await LoginOkAsync(http, CodeA, "directeur", DirectorPasswordA);
        ProbeResponse whoA = await WhoAmIOkAsync(http, CodeA, loginA.SessionToken);
        Assert.Equal(db.IdA, whoA.TenantId);
        Assert.Equal(StudentAName, whoA.Student);
        Assert.Equal(Roles.Directeur, whoA.Role);

        // Directeur administers users inside A only.
        long createdId = await CreateUserOkAsync(http, CodeA, loginA.SessionToken,
            new CreateUserRequest("مختصة تجريبية", "specialiste2", Roles.Specialiste, SpecialistPassword));
        Assert.True(createdId > 0);
        Assert.Equal(2, await CountUsersAsync(db.AdminA));

        // API-created accounts must change the temporary password at first sign-in
        // (ADR-0004): 403 + one-use reference, then change-password, then a session.
        using (HttpResponseMessage firstLogin = await http.SendAsync(CredentialRequest(
            HttpMethod.Post, "/api/v1/auth/login", CodeA,
            body: new LoginRequest("specialiste2", SpecialistPassword))))
        {
            Assert.Equal(HttpStatusCode.Forbidden, firstLogin.StatusCode);
            ApiErrorResponse required = (await firstLogin.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions))!;
            Assert.Equal(LoginService.PasswordChangeRequiredCode, required.Code);
            string reference = Assert.IsType<string>(required.PasswordChangeReference);
            using HttpResponseMessage changed = await http.SendAsync(CredentialRequest(
                HttpMethod.Post, "/api/v1/auth/change-password", CodeA,
                body: new ChangePasswordRequest("specialiste2", SpecialistPassword, SpecialistNewPassword)
                {
                    PasswordChangeReference = reference,
                }));
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        }

        LoginResponse specialistA = await LoginOkAsync(http, CodeA, "specialiste2", SpecialistNewPassword);
        Assert.Equal(db.IdA, (await WhoAmIOkAsync(http, CodeA, specialistA.SessionToken)).TenantId);

        // Same credentials under school B's code fail uniformly (no account there yet).
        // A's session token under B's code before B activates: exact 503
        // TENANT_NOT_ACTIVE (routing/state gate precedes session proof;
        // strengthened in wave 10 from the weak "not OK" assertion, W-2/G-1).
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await LoginAsync(http, CodeB, "specialiste2", SpecialistNewPassword)).Status);
        using HttpResponseMessage crossBeforeActivation =
            await WhoAmIAsync(http, CodeB, specialistA.SessionToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, crossBeforeActivation.StatusCode);
        ApiErrorResponse crossError = (await crossBeforeActivation.Content
            .ReadFromJsonAsync<ApiErrorResponse>(JsonOptions))!;
        Assert.Equal("TENANT_NOT_ACTIVE", crossError.Code);

        // B activates with its own token/password; B's data stays B's.
        HttpResponseMessage activateB = await PostInvitationAsync(http, "activate", CodeB,
            new InvitationActivationRequest(tokenB, "w9-activate-b", "directeur", "Demo Director", null, DirectorPasswordB));
        Assert.Equal(HttpStatusCode.OK, activateB.StatusCode);
        await SeedSchoolDataAsync(db.AdminB, StudentBName, []);
        Assert.Equal(1, await CountUsersAsync(db.AdminB));
        Assert.Equal(2, await CountUsersAsync(db.AdminA));

        LoginResponse loginB = await LoginOkAsync(http, CodeB, "directeur", DirectorPasswordB);
        ProbeResponse whoB = await WhoAmIOkAsync(http, CodeB, loginB.SessionToken);
        Assert.Equal(db.IdB, whoB.TenantId);
        Assert.Equal(StudentBName, whoB.Student);

        // B's directeur password does not open A's directeur account and vice versa.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await LoginAsync(http, CodeA, "directeur", DirectorPasswordB)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await LoginAsync(http, CodeB, "directeur", DirectorPasswordA)).Status);

        // Disabling A's specialist revokes only A's specialist session.
        using HttpResponseMessage disabled = await SendAdminAsync(http, HttpMethod.Put,
            $"/api/v1/admin/users/{createdId}/disabled", CodeA, loginA.SessionToken,
            new SetUserDisabledRequest(true, await GetUserRevisionAsync(http, CodeA, loginA.SessionToken, createdId)));
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await WhoAmIAsync(http, CodeA, specialistA.SessionToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await WhoAmIAsync(http, CodeB, loginB.SessionToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await WhoAmIAsync(http, CodeA, loginA.SessionToken)).StatusCode);
    }

    // ------------------------------------------------------------------ cycle 2

    [MultiSchoolPostgreSqlFact]
    public async Task SubscriptionExpiryAndRecoveryOperationalSuspensionWinsOverRenewalOtherSchoolUnaffected()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a", "Active");
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b", "Active");
        await ApplySqlFileAsync(db.RegistryAdmin, FindRepoFile(
            Path.Combine("src", "Pencil2.Server", "Tenancy", "Subscriptions", "subscription-registry-migration.sql.txt")));
        await SeedSchoolDataAsync(db.AdminA, StudentAName,
            [new SeedUser(1, "directeur", Roles.Directeur, SeededDirectorPassword)]);
        await SeedSchoolDataAsync(db.AdminB, StudentBName,
            [new SeedUser(1, "directeur", Roles.Directeur, SeededDirectorPassword)]);

        // Clock after A's grace end (derived Expired) but inside B's period (Active).
        var clock = new MutableClock(new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero));
        await InsertSubscriptionAsync(db.RegistryAdmin, db.IdA,
            periodStart: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            periodEnd: new DateTimeOffset(2026, 6, 30, 0, 0, 0, TimeSpan.Zero),
            graceEnd: new DateTimeOffset(2026, 7, 14, 0, 0, 0, TimeSpan.Zero),
            retentionEnd: new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));
        await InsertSubscriptionAsync(db.RegistryAdmin, db.IdB,
            periodStart: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            periodEnd: new DateTimeOffset(2027, 6, 30, 0, 0, 0, TimeSpan.Zero),
            graceEnd: new DateTimeOffset(2027, 7, 14, 0, 0, 0, TimeSpan.Zero),
            retentionEnd: new DateTimeOffset(2027, 12, 31, 0, 0, 0, TimeSpan.Zero));

        await using WebApplication app = await CreateCombinedHostAsync(
            db, clock, invitationsEnabled: false, subscriptionGateEnabled: true);
        using HttpClient http = app.GetTestClient();
        var gate = app.Services.GetRequiredService<SubscriptionWriteGate>();
        var platform = app.Services.GetRequiredService<PlatformAdminService>();
        var operatorActor = ActorIdentityIsolated.FromPlatformOperator(Guid.NewGuid());

        // Expired (derived) still admits authenticated reads for A; writes are gated off.
        LoginResponse loginA = await LoginOkAsync(http, CodeA, "directeur", SeededDirectorPassword);
        Assert.Equal(StudentAName, (await WhoAmIOkAsync(http, CodeA, loginA.SessionToken)).Student);
        LoginResponse loginB = await LoginOkAsync(http, CodeB, "directeur", SeededDirectorPassword);

        SubscriptionEnforcementDecision readDecision = await gate.RequireAllowedAsync(
            db.IdA, TenantOperationalState.Active, isWrite: false);
        Assert.True(readDecision.Allowed);

        bool mutationRan = false;
        SubscriptionWriteDeniedException denied = await Assert.ThrowsAsync<SubscriptionWriteDeniedException>(async () =>
        {
            await gate.RequireWriteAllowedAsync(db.IdA, TenantOperationalState.Active);
            mutationRan = true;
        });
        Assert.False(mutationRan, "Guarded mutation must never run past a subscription denial.");
        // Stored-Active contracts derive to ReadOnly once the grace end passes
        // (only a stored Expired state derives Expired); writes deny either way.
        Assert.Equal(SubscriptionState.ReadOnly, readDecision.EffectiveSubscriptionState);
        Assert.Equal("SubscriptionReadOnly", denied.ReasonCode);

        // B's active subscription permits writes.
        Assert.True((await gate.RequireWriteAllowedAsync(db.IdB, TenantOperationalState.Active)).Allowed);

        // Operator renewal recovers A's writes without touching operational routing/security generations.
        (long revisionBefore, long generationBefore, string statusBefore) =
            await TenantCountersAsync(db.RegistryAdmin, db.IdA);
        PlatformSubscriptionMutationResult renewal = await platform.RenewAsync(
            operatorActor, db.IdA, Guid.NewGuid(),
            new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 6, 30, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 7, 14, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 12, 31, 0, 0, 0, TimeSpan.Zero),
            "wave9 synthetic renewal");
        Assert.False(renewal.AlreadyApplied);
        Assert.False(renewal.RevivesExistingSessions);
        Assert.False(renewal.ReactivatesOperationalState);
        (long revisionAfter, long generationAfter, string statusAfter) =
            await TenantCountersAsync(db.RegistryAdmin, db.IdA);
        Assert.Equal(revisionBefore, revisionAfter);
        Assert.Equal(generationBefore, generationAfter);
        Assert.Equal(statusBefore, statusAfter);
        Assert.True((await gate.RequireWriteAllowedAsync(db.IdA, TenantOperationalState.Active)).Allowed);
        // The pre-renewal session was never killed by the commercial renewal.
        Assert.Equal(HttpStatusCode.OK, (await WhoAmIAsync(http, CodeA, loginA.SessionToken)).StatusCode);

        // Operational suspension wins over any subscription state, renewed or active.
        await SetOperationalStatusAsync(db.RegistryAdmin, db.IdB, "Suspended");
        PlatformSubscriptionMutationResult renewedB = await platform.RenewAsync(
            operatorActor, db.IdB, Guid.NewGuid(),
            new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2028, 6, 30, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2028, 7, 14, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2028, 12, 31, 0, 0, 0, TimeSpan.Zero),
            "wave9 synthetic renewal while suspended");
        Assert.False(renewedB.AlreadyApplied);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await LoginAsync(http, CodeB, "directeur", SeededDirectorPassword)).Status);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await WhoAmIAsync(http, CodeB, loginB.SessionToken)).StatusCode);
        SubscriptionWriteDeniedException suspendedDenied =
            await Assert.ThrowsAsync<SubscriptionWriteDeniedException>(() =>
                gate.RequireWriteAllowedAsync(db.IdB, TenantOperationalState.Suspended));
        Assert.Equal("OperationalSuspended", suspendedDenied.ReasonCode);

        // A is untouched by B's suspension/renewal chain.
        Assert.Equal(HttpStatusCode.OK, (await WhoAmIAsync(http, CodeA, loginA.SessionToken)).StatusCode);
        Assert.True((await gate.RequireWriteAllowedAsync(db.IdA, TenantOperationalState.Active)).Allowed);

        // Reactivation: old B session stays dead (generation moved), fresh login works, A untouched.
        await SetOperationalStatusAsync(db.RegistryAdmin, db.IdB, "Active");
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await WhoAmIAsync(http, CodeB, loginB.SessionToken)).StatusCode);
        LoginResponse loginB2 = await LoginOkAsync(http, CodeB, "directeur", SeededDirectorPassword);
        Assert.Equal(StudentBName, (await WhoAmIOkAsync(http, CodeB, loginB2.SessionToken)).Student);
        Assert.Equal(HttpStatusCode.OK, (await WhoAmIAsync(http, CodeA, loginA.SessionToken)).StatusCode);
    }

    // ------------------------------------------------------------------ cycle 3

    [MultiSchoolPostgreSqlFact]
    public async Task GateOnMissingSubscriptionFailsClosedForThatTenantOnly()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a", "Active");
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b", "Active");
        await ApplySqlFileAsync(db.RegistryAdmin, FindRepoFile(
            Path.Combine("src", "Pencil2.Server", "Tenancy", "Subscriptions", "subscription-registry-migration.sql.txt")));
        await SeedSchoolDataAsync(db.AdminA, StudentAName,
            [new SeedUser(1, "directeur", Roles.Directeur, SeededDirectorPassword)]);
        await SeedSchoolDataAsync(db.AdminB, StudentBName,
            [new SeedUser(1, "directeur", Roles.Directeur, SeededDirectorPassword)]);
        // Only B has a contract; A has none (gate on => fail closed for A only).
        await InsertSubscriptionAsync(db.RegistryAdmin, db.IdB,
            periodStart: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            periodEnd: new DateTimeOffset(2027, 6, 30, 0, 0, 0, TimeSpan.Zero),
            graceEnd: new DateTimeOffset(2027, 7, 14, 0, 0, 0, TimeSpan.Zero),
            retentionEnd: new DateTimeOffset(2027, 12, 31, 0, 0, 0, TimeSpan.Zero));

        var clock = new MutableClock(new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero));
        await using WebApplication app = await CreateCombinedHostAsync(
            db, clock, invitationsEnabled: false, subscriptionGateEnabled: true);
        using HttpClient http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await LoginAsync(http, CodeA, "directeur", SeededDirectorPassword)).Status);
        LoginResponse loginB = await LoginOkAsync(http, CodeB, "directeur", SeededDirectorPassword);
        Assert.Equal(StudentBName, (await WhoAmIOkAsync(http, CodeB, loginB.SessionToken)).Student);

        var gate = app.Services.GetRequiredService<SubscriptionWriteGate>();
        SubscriptionWriteDeniedException missing = await Assert.ThrowsAsync<SubscriptionWriteDeniedException>(() =>
            gate.RequireAllowedAsync(db.IdA, TenantOperationalState.Active, isWrite: false));
        Assert.Equal("SubscriptionMissing", missing.ReasonCode);
    }

    // ------------------------------------------------- cycle 3b (coordinator)
    // Wave-9 central write policy ENABLED on the combined host: an expired
    // subscription keeps read admission (login/roster) but the policy must
    // deny the inventoried daily-absences write with 403, while the active
    // school's identical write is not policy-denied. This proves the enabled
    // wiring is not masked by the disabled-by-default registration.

    [MultiSchoolPostgreSqlFact]
    public async Task SubscriptionPolicyEnabledOnCombinedHostDeniesExpiredSchoolWriteOnly()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a", "Active");
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b", "Active");
        await ApplySqlFileAsync(db.RegistryAdmin, FindRepoFile(
            Path.Combine("src", "Pencil2.Server", "Tenancy", "Subscriptions", "subscription-registry-migration.sql.txt")));
        await SeedSchoolDataAsync(db.AdminA, StudentAName,
            [new SeedUser(1, "directeur", Roles.Directeur, SeededDirectorPassword)]);
        await SeedSchoolDataAsync(db.AdminB, StudentBName,
            [new SeedUser(1, "directeur", Roles.Directeur, SeededDirectorPassword)]);
        // A: active contract covering the clock. B: period+grace both past
        // the clock -> effective Expired (reads allowed, writes denied).
        await InsertSubscriptionAsync(db.RegistryAdmin, db.IdA,
            periodStart: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            periodEnd: new DateTimeOffset(2027, 6, 30, 0, 0, 0, TimeSpan.Zero),
            graceEnd: new DateTimeOffset(2027, 7, 14, 0, 0, 0, TimeSpan.Zero),
            retentionEnd: new DateTimeOffset(2027, 12, 31, 0, 0, 0, TimeSpan.Zero));
        await InsertSubscriptionAsync(db.RegistryAdmin, db.IdB,
            periodStart: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            periodEnd: new DateTimeOffset(2026, 6, 30, 0, 0, 0, TimeSpan.Zero),
            graceEnd: new DateTimeOffset(2026, 7, 14, 0, 0, 0, TimeSpan.Zero),
            retentionEnd: new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));

        // Clock after B's grace end (expired) but before the absence date
        // used below (2026-09-04, a Friday in school year 2026/2027).
        var clock = new MutableClock(new DateTimeOffset(2026, 9, 7, 0, 0, 0, TimeSpan.Zero));
        await using WebApplication app = await CreateCombinedHostAsync(
            db, clock, invitationsEnabled: false, subscriptionGateEnabled: true,
            subscriptionPolicyEnabled: true);
        Assert.True(app.Services.GetRequiredService<SubscriptionWritePolicyOptions>().Enabled);
        using HttpClient http = app.GetTestClient();

        // Expired B: read admission still works (login + probe).
        LoginResponse loginB = await LoginOkAsync(http, CodeB, "directeur", SeededDirectorPassword);
        Assert.Equal(StudentBName, (await WhoAmIOkAsync(http, CodeB, loginB.SessionToken)).Student);

        // Valid inventoried business write (POST /api/v1/absences/daily-save)
        // with a real DTO for the seeded student (code 100, section
        // 1APIC-1): the policy must deny expired B with 403 carrying a
        // subscription reason code, and B's screen must stay empty (no
        // change). Identical valid write for active A must succeed 2xx and
        // be read back from A's daily screen (proof of save).
        SaveDailyAbsencesRequest ValidSave() => new(
            "2026/2027", "1APIC-1", new DateOnly(2026, 9, 4),
            [new DailyAbsenceRowDto("100", "unjustified", 1, false, SlotKey: "8-9")],
            []) { ExpectedDayRows = [] };

        async Task<DailyAbsencesScreenResponse> DailyScreenOkAsync(string code, string token)
        {
            using HttpRequestMessage get = CredentialRequest(
                HttpMethod.Get,
                "/api/v1/absences/daily-screen?schoolYear=2026%2F2027&section=1APIC-1&date=2026-09-04",
                code, token);
            HttpResponseMessage response = await http.SendAsync(get);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            DailyAbsencesScreenResponse? screen =
                await response.Content.ReadFromJsonAsync<DailyAbsencesScreenResponse>(JsonOptions);
            Assert.NotNull(screen);
            return screen!;
        }

        using HttpRequestMessage writeB = CredentialRequest(
            HttpMethod.Post, "/api/v1/absences/daily-save", CodeB, loginB.SessionToken,
            body: ValidSave(), operationId: "w9-policy-b-expired-save");
        HttpResponseMessage denied = await http.SendAsync(writeB);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        string deniedBody = await denied.Content.ReadAsStringAsync();
        Assert.Contains("Subscription", deniedBody);
        Assert.Empty((await DailyScreenOkAsync(CodeB, loginB.SessionToken)).AbsenceDays);

        LoginResponse loginA = await LoginOkAsync(http, CodeA, "directeur", SeededDirectorPassword);
        using HttpRequestMessage writeA = CredentialRequest(
            HttpMethod.Post, "/api/v1/absences/daily-save", CodeA, loginA.SessionToken,
            body: ValidSave(), operationId: "w9-policy-a-active-save");
        HttpResponseMessage saved = await http.SendAsync(writeA);
        string savedText = await saved.Content.ReadAsStringAsync();
        Assert.True(saved.StatusCode == HttpStatusCode.OK,
            $"daily-save for active school must succeed; got {(int)saved.StatusCode}: {savedText}");
        SaveDailyAbsencesResponse? savedBody =
            JsonSerializer.Deserialize<SaveDailyAbsencesResponse>(savedText, JsonOptions);
        Assert.NotNull(savedBody);
        Assert.True(savedBody!.SavedCount >= 1);
        Assert.Contains(
            (await DailyScreenOkAsync(CodeA, loginA.SessionToken)).AbsenceDays,
            row => row.StudentCode == "100");
    }

    // ------------------------------------------------------------------ cycle 4

    [MultiSchoolPostgreSqlFact]
    public async Task FlagsDisabledByDefaultInvitationsUnmappedAndGateOffIgnoresExpiredSubscription()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        await RegisterTenantAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a", "AwaitingActivation");
        await RegisterTenantAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b", "Active");
        await ApplySqlFileAsync(db.RegistryAdmin, FindRepoFile(
            Path.Combine("src", "Pencil2.Migrator", "Schools", "Invitations", "registry-invitations-migration.sql.txt")));
        await ApplySqlFileAsync(db.RegistryAdmin, FindRepoFile(
            Path.Combine("src", "Pencil2.Server", "Tenancy", "Subscriptions", "subscription-registry-migration.sql.txt")));
        await SeedSchoolDataAsync(db.AdminA, StudentAName, []);
        await SeedSchoolDataAsync(db.AdminB, StudentBName,
            [new SeedUser(1, "directeur", Roles.Directeur, SeededDirectorPassword)]);
        await InsertSubscriptionAsync(db.RegistryAdmin, db.IdB,
            periodStart: new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            periodEnd: new DateTimeOffset(2026, 6, 30, 0, 0, 0, TimeSpan.Zero),
            graceEnd: new DateTimeOffset(2026, 7, 14, 0, 0, 0, TimeSpan.Zero),
            retentionEnd: new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));

        var clock = new MutableClock(new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero));
        await using WebApplication app = await CreateCombinedHostAsync(
            db, clock, invitationsEnabled: false, subscriptionGateEnabled: false);
        using HttpClient http = app.GetTestClient();

        string tokenA = await IssueTokenAsync(db, db.IdA, CodeA, "Demo A School", clock.Now);

        // Feature 14 off: no routes at all, nothing created, tenant still awaiting.
        Assert.Equal(HttpStatusCode.NotFound,
            (await PostInvitationAsync(http, "preview", CodeA, new InvitationPreviewRequest(tokenA))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await PostInvitationAsync(http, "activate", CodeA,
                new InvitationActivationRequest(tokenA, "w9-off-op", "directeur", "Demo Director", null, DirectorPasswordA))).StatusCode);
        Assert.Equal(0, await CountUsersAsync(db.AdminA));
        Assert.Equal("AwaitingActivation", await TenantStatusAsync(db.RegistryAdmin, db.IdA));

        // Feature 15 off: B's expired contract is never consulted (today's parity).
        LoginResponse loginB = await LoginOkAsync(http, CodeB, "directeur", SeededDirectorPassword);
        Assert.Equal(StudentBName, (await WhoAmIOkAsync(http, CodeB, loginB.SessionToken)).Student);
        var gate = app.Services.GetRequiredService<SubscriptionWriteGate>();
        SubscriptionEnforcementDecision decision = await gate.RequireWriteAllowedAsync(
            db.IdB, TenantOperationalState.Active);
        Assert.True(decision.Allowed);
        Assert.False(decision.GateEnabled);
        Assert.Equal(SubscriptionEnforcement.GateDisabledOperationalActiveCode, decision.ReasonCode);
    }

    // ------------------------------------------------------------- host/helpers

    private sealed record SeedUser(long Id, string Name, string Role, string Password);

    private sealed record ProbeResponse(long UserId, string Role, string Student, Guid TenantId, long Generation);

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class MapCredentials(IReadOnlyDictionary<string, string> byReference) : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            byReference.TryGetValue(credentialRef, out string? cs)
                ? Task.FromResult(cs)
                : throw new InvalidOperationException("Unknown synthetic credential reference.");
    }

    private static async Task<WebApplication> CreateCombinedHostAsync(
        MultiSchoolFixture db, MutableClock clock, bool invitationsEnabled, bool subscriptionGateEnabled,
        bool subscriptionPolicyEnabled = false)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["Server:MinClientVersion"] = Version;
        builder.Configuration["Server:AuthRateLimitPermitLimit"] = "100000";
        builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";
        AuthEndpointProtection.Add(builder);
        builder.Services.AddSingleton<TimeProvider>(clock);

        var routerCredentials = new MapCredentials(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ref-a"] = db.SchoolA,
            ["ref-b"] = db.SchoolB,
        });
        // The hosting registry connection is the admin connection in this test
        // process so the subscription store (built from the same source) can
        // read contracts; production least-privilege grants are a coordinator
        // deployment decision and are covered by the wave-8 role tests.
        builder.Services.AddTenantHosting(db.RegistryAdmin, routerCredentials, subscriptionGateEnabled);
        builder.Services.AddTenantAcademics();
        builder.Services.AddTenantAuthentication();
        if (subscriptionPolicyEnabled)
        {
            // Coordinator wave-9: bind the central write-policy middleware on
            // this combined host to the same key as the router gate, so the
            // enabled-policy path is proven end-to-end (not hidden behind
            // the disabled-by-default registration).
            builder.Configuration[SubscriptionEnforcement.ProposedGateConfigurationKey] = "true";
            builder.Services.AddSubscriptionWritePolicy(builder.Configuration);
        }

        builder.Services.AddSingleton<IServerCorrectionTokenService, ServerCorrectionTokenService>();
        builder.Services.AddSingleton<CalculationPreviewTokenService>();

        builder.Services.AddInvitationActivationServices(options => options.Enabled = invitationsEnabled);
        var invitationCredentials = new MapCredentials(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ref-a"] = db.AdminA,
            ["ref-b"] = db.AdminB,
        });
        var registrySource = NpgsqlDataSource.Create(WithPoolingOff(db.RegistryAdmin));
        IInvitationTenantDestinationResolver resolver = new LimitedInvitationDestinationResolver(
            registrySource, invitationCredentials, (_, _) => Task.FromResult(true));
        builder.Services.AddSingleton<IInvitationTenantDestinationResolver>(resolver);
        builder.Services.AddSingleton<IInvitationActivationPort>(
            new InvitationActivationPortAdapter(resolver, registrySource, Hasher, clock));
        builder.Services.AddProblemDetails();

        WebApplication app = builder.Build();
        app.UseExceptionHandler();
        app.UseTenantAuthentication();
        app.MapTenantHealth();
        app.MapInvitationEndpoints();
        app.UseTenantAcademics();
        app.MapGet("/api/v1/probe/whoami", async (
            ServerRequestContextAccessor accessor,
            IDbContextFactory<Pencil2DbContext> factory,
            CancellationToken ct) =>
        {
            ServerRequestContext? ctx = accessor.Current;
            if (ctx is null)
            {
                return Results.Unauthorized();
            }

            await using Pencil2DbContext context = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            string student = await context.Students.Where(s => s.Id == 100)
                .Select(s => s.FullName).SingleAsync(ct).ConfigureAwait(false);
            return Results.Ok(new ProbeResponse(
                ctx.Session.UserId, ctx.Session.Role, student,
                ctx.Session.TenantId ?? Guid.Empty, ctx.Session.AccessGeneration ?? 0));
        });

        await app.StartAsync();
        return app;
    }

    private static string WithPoolingOff(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        return builder.ConnectionString;
    }

    private static HttpRequestMessage CredentialRequest(
        HttpMethod method, string path, string? code, string? token = null, object? body = null, string? operationId = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Version);
        if (code is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        }

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
        }

        if (operationId is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.OperationId, operationId);
        }

        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, "secondary_collegial");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return request;
    }

    private static async Task<HttpResponseMessage> PostInvitationAsync(
        HttpClient http, string action, string code, object body)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"/api/v1/auth/invitations/{action}")
        {
            Content = JsonContent.Create(body, options: JsonOptions),
        };
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, Version);
        return await http.SendAsync(request);
    }

    private static async Task<(HttpStatusCode Status, LoginResponse? Body)> LoginAsync(
        HttpClient http, string code, string userName, string password)
    {
        using HttpRequestMessage request = CredentialRequest(
            HttpMethod.Post, "/api/v1/auth/login", code, body: new LoginRequest(userName, password));
        using HttpResponseMessage response = await http.SendAsync(request);
        LoginResponse? body = response.StatusCode == HttpStatusCode.OK
            ? await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions)
            : null;
        return (response.StatusCode, body);
    }

    private static async Task<LoginResponse> LoginOkAsync(HttpClient http, string code, string userName, string password)
    {
        (HttpStatusCode status, LoginResponse? body) = await LoginAsync(http, code, userName, password);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotNull(body);
        Assert.False(string.IsNullOrWhiteSpace(body!.SessionToken));
        return body!;
    }

    private static Task<HttpResponseMessage> WhoAmIAsync(HttpClient http, string code, string token) =>
        http.SendAsync(CredentialRequest(HttpMethod.Get, "/api/v1/probe/whoami", code, token));

    private static async Task<ProbeResponse> WhoAmIOkAsync(HttpClient http, string code, string token)
    {
        using HttpResponseMessage response = await WhoAmIAsync(http, code, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        ProbeResponse? probe = await response.Content.ReadFromJsonAsync<ProbeResponse>(JsonOptions);
        Assert.NotNull(probe);
        return probe!;
    }

    private static async Task<HttpResponseMessage> SendAdminAsync(
        HttpClient http, HttpMethod method, string path, string code, string token, object body)
    {
        using HttpRequestMessage request = CredentialRequest(
            method, path, code, token, body, operationId: "w9-op-" + Guid.NewGuid().ToString("N"));
        return await http.SendAsync(request);
    }

    private static async Task<long> CreateUserOkAsync(HttpClient http, string code, string token, CreateUserRequest body)
    {
        using HttpResponseMessage response = await SendAdminAsync(http, HttpMethod.Post, "/api/v1/admin/users", code, token, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AdminCreateUserResponse? created = await response.Content.ReadFromJsonAsync<AdminCreateUserResponse>(JsonOptions);
        Assert.NotNull(created);
        return created!.Id;
    }

    private static async Task<long> GetUserRevisionAsync(HttpClient http, string code, string token, long userId)
    {
        using HttpResponseMessage response = await http.SendAsync(
            CredentialRequest(HttpMethod.Get, $"/api/v1/admin/users/{userId}", code, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        UserAdminDto? user = await response.Content.ReadFromJsonAsync<UserAdminDto>(JsonOptions);
        Assert.NotNull(user);
        return user!.Revision;
    }

    private static async Task<string> IssueTokenAsync(
        MultiSchoolFixture db, Guid tenantId, string loginCode, string displayName, DateTimeOffset issuedAtUtc)
    {
        byte[] tokenBytes = RandomNumberGenerator.GetBytes(32);
        string token = Convert.ToBase64String(tokenBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string fingerprint = Convert.ToHexString(SHA256.HashData(tokenBytes)).ToLowerInvariant();
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO registry.invitations (
                invitation_id, tenant_id, login_code_normalized, school_display_name,
                delegator_reference, purpose, token_fingerprint_hex, status,
                issued_at_utc, expires_at_utc)
            VALUES (@id, @tenant, @code, @name, 'wave9-agent8-delegator', 'first-director-activation',
                @fp, 'Issued', @issued, @expires)
            """;
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
        command.Parameters.Add(new NpgsqlParameter("tenant", NpgsqlDbType.Uuid) { Value = tenantId });
        command.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Text) { Value = loginCode });
        command.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text) { Value = displayName });
        command.Parameters.Add(new NpgsqlParameter("fp", NpgsqlDbType.Text) { Value = fingerprint });
        command.Parameters.Add(new NpgsqlParameter("issued", NpgsqlDbType.TimestampTz) { Value = issuedAtUtc });
        command.Parameters.Add(new NpgsqlParameter("expires", NpgsqlDbType.TimestampTz) { Value = issuedAtUtc.AddDays(2) });
        await command.ExecuteNonQueryAsync();
        return token;
    }

    private static async Task RegisterTenantAsync(
        string admin, Guid id, string code, string schoolConnection, string reference, string status)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,'Demo',@code,@status,'synthetic',@database,@reference,1)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", LoginCode.Normalize(code));
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("database", new NpgsqlConnectionStringBuilder(schoolConnection).Database!);
        command.Parameters.AddWithValue("reference", reference);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SeedSchoolDataAsync(string adminConnection, string studentName, IReadOnlyList<SeedUser> users)
    {
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();
        foreach (SeedUser user in users)
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO users(id,name,full_name,email,role,password_hash,disabled,must_change_password,revision,created_at)
                VALUES (@id,@name,@full_name,@email,@role,@hash,false,false,0,'2026-12-13T10:00:00.000Z')
                """;
            insert.Parameters.AddWithValue("id", user.Id);
            insert.Parameters.AddWithValue("name", user.Name);
            insert.Parameters.AddWithValue("full_name", user.Name);
            insert.Parameters.AddWithValue("email", user.Name + "@school.local");
            insert.Parameters.AddWithValue("role", user.Role);
            insert.Parameters.AddWithValue("hash", Hasher.Hash(user.Password));
            await insert.ExecuteNonQueryAsync();
        }

        await using var seed = new NpgsqlCommand("""
            INSERT INTO school_identity(key,value) VALUES ('logo','logo-seed');
            INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
                VALUES ('1AC','secondary_collegial','الأولى',1,true,false,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,is_active,
                                 normalizer_version,created_at,updated_at)
                VALUES ('1APIC-1','1APIC-1','1apic-1','secondary_collegial','1AC','2026/2027',true,1,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO students(id,code,full_name,birth_place,section,level,school_name,school_year,status,
                                 registration_type,cycle_code,created_at,updated_at)
                VALUES (100,'100',@student,'','1APIC-1','1AC','seed','2026/2027','active','new','secondary_collegial','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z')
            """, connection);
        seed.Parameters.AddWithValue("student", studentName);
        await seed.ExecuteNonQueryAsync();
    }

    private static async Task InsertSubscriptionAsync(
        string admin, Guid tenantId,
        DateTimeOffset periodStart, DateTimeOffset periodEnd, DateTimeOffset graceEnd, DateTimeOffset retentionEnd)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO registry.tenant_subscriptions
                (tenant_id, stored_state, period_start_utc, period_end_utc, grace_end_utc, retention_end_utc, revision)
            VALUES (@tenant_id, 'Active', @start, @end, @grace, @retention, 1)
            """;
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        command.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = periodStart });
        command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = periodEnd });
        command.Parameters.Add(new NpgsqlParameter("grace", NpgsqlDbType.TimestampTz) { Value = graceEnd });
        command.Parameters.Add(new NpgsqlParameter("retention", NpgsqlDbType.TimestampTz) { Value = retentionEnd });
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SetOperationalStatusAsync(string admin, Guid tenantId, string status)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            UPDATE registry.tenants
               SET status = @status, access_generation = access_generation + 1, revision = revision + 1
             WHERE tenant_id = @tenant_id
            """, connection);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<(long Revision, long Generation, string Status)> TenantCountersAsync(string admin, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT revision, access_generation, status FROM registry.tenants WHERE tenant_id = @tenant_id", connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2));
    }

    private static async Task<string> TenantStatusAsync(string admin, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT status FROM registry.tenants WHERE tenant_id = @tenant_id", connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        return Assert.IsType<string>(await command.ExecuteScalarAsync());
    }

    private static async Task<long> CountUsersAsync(string admin)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM users", connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only migration application; SQL text comes from the owned migration .sql.txt files and values are parameterized.")]
    private static async Task ApplySqlFileAsync(string admin, string path)
    {
        string sql = await File.ReadAllTextAsync(path);
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static string FindRepoFile(string relativeUnderDotnet, [CallerFilePath] string callerFilePath = "")
    {
        string? overridePath = Environment.GetEnvironmentVariable("PENCIL2_WAVE9_MIGRATION_DIR");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            string candidate = Path.Combine(overridePath.Trim(), Path.GetFileName(relativeUnderDotnet));
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        string[] roots =
        [
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        ];
        foreach (string root in roots)
        {
            DirectoryInfo? directory = string.IsNullOrEmpty(root) ? null : new DirectoryInfo(root);
            for (int depth = 0; depth < 16 && directory is not null; depth++)
            {
                string candidate = Path.Combine(directory.FullName, "dotnet", relativeUnderDotnet);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                candidate = Path.Combine(directory.FullName, relativeUnderDotnet);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException(
            $"Could not locate {relativeUnderDotnet} within the repository tree from the test base directory.");
    }
}

/// <summary>
/// Pure default-off policy facts (no database): the shipped option objects
/// default to disabled, the desktop/server config files contain no enabling
/// key, and the write-path inventory the coordinator must wire stays intact.
/// </summary>
public sealed class Wave9DefaultOffPolicyTests
{
    [Fact]
    public void FeatureOptionsDefaultToDisabled()
    {
        Assert.False(new InvitationActivationOptions().Enabled);
        Assert.False(new PlatformPanelOptions().Enabled);
        Assert.Equal("Tenancy:SubscriptionEnforcementEnabled", SubscriptionEnforcement.ProposedGateConfigurationKey);

        SubscriptionEnforcementDecision gateOff = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, null,
            new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero), isWrite: true, gateEnabled: false);
        Assert.True(gateOff.Allowed);
        Assert.False(gateOff.GateEnabled);
    }

    [Fact]
    public void WritePathInventoryCoversEveryWriteVerbRoute()
    {
        // Wave-8 inventory: 124 write-verb routes, 100 of them write-gated.
        Assert.Equal(130, SubscriptionWritePathInventory.Entries.Count);
        Assert.Equal(106, SubscriptionWritePathInventory.Entries.Count(entry => entry.IsWriteGated));
    }

    [Fact]
    public void ShippedConfigFilesKeepFeaturesOffAndDesktopInServerPilotMode()
    {
        string serverSettings = ReadRepoText(Path.Combine("src", "Pencil2.Server", "appsettings.json"));
        Assert.DoesNotContain("Invitations", serverSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("SubscriptionEnforcementEnabled", serverSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("PlatformPanelEnabled", serverSettings, StringComparison.Ordinal);

        string appSettings = ReadRepoText(Path.Combine("src", "Pencil2.App", "appsettings.json"));
        Assert.Contains("\"Enabled\": true", appSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("FirstSetupEnabled", appSettings, StringComparison.Ordinal);
    }

    private static string ReadRepoText(string relativeUnderDotnet, [CallerFilePath] string callerFilePath = "")
    {
        string[] roots =
        [
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        ];
        foreach (string root in roots)
        {
            DirectoryInfo? directory = string.IsNullOrEmpty(root) ? null : new DirectoryInfo(root);
            for (int depth = 0; depth < 16 && directory is not null; depth++)
            {
                string candidate = Path.Combine(directory.FullName, "dotnet", relativeUnderDotnet);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }

                candidate = Path.Combine(directory.FullName, relativeUnderDotnet);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }

                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException($"Could not locate {relativeUnderDotnet} within the repository tree.");
    }
}
