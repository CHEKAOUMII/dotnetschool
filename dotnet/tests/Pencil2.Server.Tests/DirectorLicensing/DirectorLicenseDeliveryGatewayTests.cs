using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Server.DirectorLicensing;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Delivery-gateway integration (stages 03/09/15): opt-in HTTPS JSON gateway
/// registered BEFORE the modules, fail-closed by default, environment-only
/// token, no redirects. Every HTTP case runs against SyntheticGatewayHandler
/// below -- a test-only mock handler. Nothing here contacts a real gateway,
/// provider or person, and no production code path can reach this double.
/// </summary>
public sealed class DirectorLicenseDeliveryGatewayTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 8, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Deadline = Now.AddDays(7);

    private static DirectorDeliveryGatewayOptions ValidOptions(TimeSpan? timeout = null) => new(
        new Uri("https://gateway.example.invalid/deliver"),
        "synthetic-test-token",
        timeout ?? TimeSpan.FromSeconds(10));

    // ------------------------------------------------------------ registration / defaults

    [Fact]
    public void RegistrationDefaultOffAddsNothingAndModulesKeepFailClosedDefaults()
    {
        var services = new ServiceCollection();
        DirectorDeliveryRegistration.Register(services, ConfigWith());

        Assert.DoesNotContain(services, descriptor =>
            descriptor.ServiceType == typeof(IDirectorContactDelivery)
            || descriptor.ServiceType == typeof(IDirectorNotificationSender)
            || descriptor.ServiceType == typeof(IDirectorNotificationEligibility)
            || descriptor.ServiceType == typeof(IDirectorNotificationSourceProvider));

        new DirectorIdentityModule().Register(services, ConfigWith());
        new DirectorNotificationsModule().Register(services, ConfigWith());
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<DirectorIdentityFailClosedDelivery>(
            provider.GetRequiredService<IDirectorContactDelivery>());
        Assert.IsType<DirectorNotificationFailClosedSender>(
            provider.GetRequiredService<IDirectorNotificationSender>());
    }

    [Fact]
    public async Task RegistrationGatewayRequestedButIncompleteLocksFailClosed()
    {
        await WithEnvironmentTokenAsync(null, async () =>
        {
            var services = new ServiceCollection();
            DirectorDeliveryRegistration.Register(services, ConfigWith(
                ("DirectorLicensing:Identity:Delivery", "Gateway")));

            new DirectorIdentityModule().Register(services, ConfigWith());
            new DirectorNotificationsModule().Register(services, ConfigWith());
            using ServiceProvider provider = services.BuildServiceProvider();

            Assert.IsType<DirectorIdentityFailClosedDelivery>(
                provider.GetRequiredService<IDirectorContactDelivery>());
            Assert.IsType<DirectorNotificationFailClosedSender>(
                provider.GetRequiredService<IDirectorNotificationSender>());
            Assert.IsType<DirectorDeliveryFailClosedEligibility>(
                provider.GetRequiredService<IDirectorNotificationEligibility>());

            DirectorNotificationMessage message = LicenseMessage(Guid.NewGuid());
            await Assert.ThrowsAsync<DirectorNotificationDeliveryUnavailableException>(() =>
                provider.GetRequiredService<IDirectorNotificationEligibility>().IsEligibleAsync(message, CancellationToken.None));

            IReadOnlyList<DirectorNotificationSource> sources = await provider
                .GetRequiredService<IDirectorNotificationSourceProvider>()
                .LoadAsync(Now, CancellationToken.None);
            Assert.Empty(sources);
        });
    }

    [Fact]
    public void RegistrationTokenOnlyInConfigurationStaysFailClosed()
    {
        WithEnvironmentToken(null, () =>
        {
            var services = new ServiceCollection();
            DirectorDeliveryRegistration.Register(services, ConfigWith(
                ("DirectorLicensing:Identity:Delivery", "Gateway"),
                ("DirectorLicensing:Identity:DeliveryGatewayUrl", "https://gateway.example.invalid/deliver"),
                ("DirectorLicensing:Identity:DeliveryGatewayToken", "must-be-ignored")));

            Assert.Contains(services, descriptor =>
                descriptor.ServiceType == typeof(IDirectorContactDelivery)
                && descriptor.ImplementationType == typeof(DirectorIdentityFailClosedDelivery));
        });
    }

    [Fact]
    public void RegistrationGatewayValidPreRegisteredImplementationsSurviveModules()
    {
        WithEnvironmentToken("synthetic-test-token", () =>
        {
            IConfiguration config = ConfigWith(
                ("DirectorLicensing:Identity:Delivery", "Gateway"),
                ("DirectorLicensing:Identity:DeliveryGatewayUrl", "https://gateway.example.invalid/deliver"),
                ("DirectorLicensing:Identity:Environment", "Testing"));

            var services = new ServiceCollection();
            DirectorDeliveryRegistration.Register(services, config);

            // Modules run afterwards and must not replace the gateway (TryAdd).
            new DirectorIdentityModule().Register(services, config);
            new DirectorNotificationsModule().Register(services, config);
            using ServiceProvider provider = services.BuildServiceProvider();

            Assert.IsType<DirectorContactGatewayDelivery>(
                provider.GetRequiredService<IDirectorContactDelivery>());
            Assert.IsType<DirectorNotificationGatewaySender>(
                provider.GetRequiredService<IDirectorNotificationSender>());
            Assert.IsType<DirectorDeliveryEligibility>(
                provider.GetRequiredService<IDirectorNotificationEligibility>());
            // No DirectorDatabase is composed in this unit test: planning stays fail-closed/empty.
            Assert.IsType<DirectorDeliveryUnavailableSourceProvider>(
                provider.GetRequiredService<IDirectorNotificationSourceProvider>());
        });
    }

    [Fact]
    public void RegistrationHttpUrlStaysFailClosed()
    {
        WithEnvironmentToken("synthetic-test-token", () =>
        {
            var services = new ServiceCollection();
            DirectorDeliveryRegistration.Register(services, ConfigWith(
                ("DirectorLicensing:Identity:Delivery", "Gateway"),
                ("DirectorLicensing:Identity:DeliveryGatewayUrl", "http://gateway.example.invalid/deliver")));

            Assert.Contains(services, descriptor =>
                descriptor.ServiceType == typeof(IDirectorContactDelivery)
                && descriptor.ImplementationType == typeof(DirectorIdentityFailClosedDelivery));
        });
    }

    // ------------------------------------------------------------ options

    [Theory]
    [InlineData("https://gateway.example.invalid/deliver")]
    [InlineData("https://gateway.example.invalid:8443/a/b")]
    public void OptionsValidHttpsUrlIsConfigured(string url)
    {
        DirectorDeliveryGatewayOptions options = DirectorDeliveryGatewayOptions.From(
            ConfigWith(("DirectorLicensing:Identity:DeliveryGatewayUrl", url)), "token");
        Assert.True(options.IsConfigured);
    }

    [Theory]
    [InlineData("http://gateway.example.invalid/deliver")] // not HTTPS
    [InlineData("https://user:pass@gateway.example.invalid/deliver")] // user-info
    [InlineData("https://gateway.example.invalid/deliver?key=secret")] // query
    [InlineData("https://gateway.example.invalid/deliver#fragment")] // fragment
    [InlineData("/relative")] // not absolute
    [InlineData("")] // missing
    public void OptionsInvalidUrlIsNotConfigured(string url)
    {
        DirectorDeliveryGatewayOptions options = DirectorDeliveryGatewayOptions.From(
            ConfigWith(("DirectorLicensing:Identity:DeliveryGatewayUrl", url)), "token");
        Assert.False(options.IsConfigured);
    }

    [Fact]
    public void OptionsNoEnvironmentTokenIsNotConfiguredInvalidTimeoutFailsClosed()
    {
        IConfiguration config = ConfigWith(
            ("DirectorLicensing:Identity:DeliveryGatewayUrl", "https://gateway.example.invalid/deliver"));
        Assert.False(DirectorDeliveryGatewayOptions.From(config, null).IsConfigured);
        Assert.False(DirectorDeliveryGatewayOptions.From(config, " ").IsConfigured);
        Assert.True(DirectorDeliveryGatewayOptions.From(config, "token").IsConfigured);

        IConfiguration badTimeout = ConfigWith(
            ("DirectorLicensing:Identity:DeliveryGatewayUrl", "https://gateway.example.invalid/deliver"),
            ("DirectorLicensing:Identity:DeliveryGatewayTimeoutSeconds", "abc"));
        Assert.False(DirectorDeliveryGatewayOptions.From(badTimeout, "token").IsConfigured);
    }

    // ------------------------------------------------------------ contact gateway (stage 03)

    [Fact]
    public async Task ContactGatewayPostsBearerJsonWithStableIdempotencyKey()
    {
        var handler = new SyntheticGatewayHandler(_ => SyntheticGatewayHandler.Respond(HttpStatusCode.Accepted));
        var delivery = new DirectorContactGatewayDelivery(new HttpClient(handler), ValidOptions());

        await delivery.DeliverCodeAsync("director@example.invalid", "123456", "Verify", CancellationToken.None);
        await delivery.DeliverCodeAsync("director@example.invalid", "123456", "Verify", CancellationToken.None);
        await delivery.DeliverCodeAsync("director@example.invalid", "999999", "Recovery", CancellationToken.None);

        Assert.Equal(3, handler.Requests.Count);
        SyntheticGatewayHandler.RecordedRequest first = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, first.Method);
        Assert.Equal("https://gateway.example.invalid/deliver", first.Uri);
        Assert.Equal("Bearer synthetic-test-token", first.Authorization);
        Assert.Equal("application/json", first.ContentType);
        Assert.StartsWith("contact-code:Verify:", first.IdempotencyKey, StringComparison.Ordinal);
        Assert.Equal(first.IdempotencyKey, handler.Requests[1].IdempotencyKey); // retry dedups
        Assert.NotEqual(first.IdempotencyKey, handler.Requests[2].IdempotencyKey);

        using JsonDocument body = JsonDocument.Parse(first.Body);
        Assert.Equal("contact-code", body.RootElement.GetProperty("type").GetString());
        Assert.Equal("director@example.invalid", body.RootElement.GetProperty("contact").GetString());
        Assert.Equal("123456", body.RootElement.GetProperty("code").GetString());
        Assert.Equal("Verify", body.RootElement.GetProperty("purpose").GetString());
    }

    [Fact]
    public async Task ContactGatewayRedirectAndServerErrorFailClosedAsUnavailable()
    {
        var redirectHandler = new SyntheticGatewayHandler(_ =>
        {
            HttpResponseMessage response = SyntheticGatewayHandler.Respond(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://elsewhere.example.invalid/steal");
            return response;
        });
        var redirectDelivery = new DirectorContactGatewayDelivery(new HttpClient(redirectHandler), ValidOptions());
        await Assert.ThrowsAsync<DirectorIdentityDeliveryUnavailableException>(() =>
            redirectDelivery.DeliverCodeAsync("director@example.invalid", "123456", "Verify", CancellationToken.None));
        Assert.Single(redirectHandler.Requests); // never followed

        var errorHandler = new SyntheticGatewayHandler(_ => SyntheticGatewayHandler.Respond(HttpStatusCode.InternalServerError));
        var errorDelivery = new DirectorContactGatewayDelivery(new HttpClient(errorHandler), ValidOptions());
        await Assert.ThrowsAsync<DirectorIdentityDeliveryUnavailableException>(() =>
            errorDelivery.DeliverCodeAsync("director@example.invalid", "123456", "Verify", CancellationToken.None));
    }

    [Fact]
    public async Task ContactGatewayTimeoutFailsClosedQuicklyAndInvalidInputNeverCalls()
    {
        var slowHandler = new SyntheticGatewayHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return SyntheticGatewayHandler.Respond(HttpStatusCode.OK);
        });
        var slowDelivery = new DirectorContactGatewayDelivery(
            new HttpClient(slowHandler), ValidOptions(TimeSpan.FromMilliseconds(100)));

        DateTimeOffset started = DateTimeOffset.UtcNow;
        await Assert.ThrowsAsync<DirectorIdentityDeliveryUnavailableException>(() =>
            slowDelivery.DeliverCodeAsync("director@example.invalid", "123456", "Verify", CancellationToken.None));
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(5));

        var countingHandler = new SyntheticGatewayHandler(_ => SyntheticGatewayHandler.Respond(HttpStatusCode.OK));
        var countingDelivery = new DirectorContactGatewayDelivery(new HttpClient(countingHandler), ValidOptions());
        await Assert.ThrowsAsync<DirectorIdentityDeliveryUnavailableException>(() =>
            countingDelivery.DeliverCodeAsync("director@example.invalid", " ", "Verify", CancellationToken.None));
        Assert.Empty(countingHandler.Requests);
    }

    // ------------------------------------------------------------ notification gateway (stages 09/15)

    [Fact]
    public async Task NotificationGatewayPostsDedupKeyAndRecipientContact()
    {
        var handler = new SyntheticGatewayHandler(_ => SyntheticGatewayHandler.Respond(HttpStatusCode.NoContent));
        Guid recipientId = Guid.NewGuid();
        var sender = new DirectorNotificationGatewaySender(
            new HttpClient(handler), ValidOptions(),
            (id, _) => Task.FromResult<string?>(id == recipientId ? "director@example.invalid" : null));

        await sender.SendAsync(LicenseMessage(recipientId), CancellationToken.None);
        await sender.SendAsync(LicenseMessage(recipientId), CancellationToken.None); // retry: same key

        SyntheticGatewayHandler.RecordedRequest first = Assert.Single(handler.Requests.Take(1));
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal(LicenseMessage(recipientId).DedupKey, request.IdempotencyKey);
            Assert.Equal("Bearer synthetic-test-token", request.Authorization);
        });

        using JsonDocument body = JsonDocument.Parse(first.Body);
        Assert.Equal("notification", body.RootElement.GetProperty("type").GetString());
        Assert.Equal("director@example.invalid", body.RootElement.GetProperty("contact").GetString());
        Assert.Equal(recipientId, body.RootElement.GetProperty("recipientId").GetGuid());
        Assert.Equal(DirectorNotificationKinds.License7Days, body.RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task NotificationGatewayMissingContactOrGatewayErrorFailsClosedWithoutFakeSuccess()
    {
        var handler = new SyntheticGatewayHandler(_ => SyntheticGatewayHandler.Respond(HttpStatusCode.OK));
        var noContactSender = new DirectorNotificationGatewaySender(
            new HttpClient(handler), ValidOptions(), (_, _) => Task.FromResult<string?>(null));
        await Assert.ThrowsAsync<DirectorNotificationDeliveryUnavailableException>(() =>
            noContactSender.SendAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));
        Assert.Empty(handler.Requests);

        var errorHandler = new SyntheticGatewayHandler(_ => SyntheticGatewayHandler.Respond(HttpStatusCode.BadGateway));
        var errorSender = new DirectorNotificationGatewaySender(
            new HttpClient(errorHandler), ValidOptions(),
            (_, _) => Task.FromResult<string?>("director@example.invalid"));
        await Assert.ThrowsAsync<DirectorNotificationDeliveryUnavailableException>(() =>
            errorSender.SendAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));
    }

    // ------------------------------------------------------------ eligibility (fake store)

    [Fact]
    public async Task EligibilityLicenseRequiresActiveVerifiedAccount()
    {
        var store = new FakeEligibilityStore
        {
            Director = new DirectorDeliveryDirectorRow("Active", Now.AddDays(-1)),
        };
        var eligibility = new DirectorDeliveryEligibility(store, FixedClock(Now));
        Assert.True(await eligibility.IsEligibleAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));

        store.Director = new DirectorDeliveryDirectorRow("Active", null);
        Assert.False(await eligibility.IsEligibleAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));

        store.Director = new DirectorDeliveryDirectorRow("Pending", Now.AddDays(-1));
        Assert.False(await eligibility.IsEligibleAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));

        store.Director = null;
        Assert.False(await eligibility.IsEligibleAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));
    }

    [Fact]
    public async Task EligibilityArchiveRequiresVerifiedCoveringAssignmentOrActiveClaimOrOwner()
    {
        Guid archiveId = Guid.NewGuid();
        Guid recipientId = Guid.NewGuid();
        var store = new FakeEligibilityStore
        {
            Archive = new DirectorDeliveryArchiveRow(Guid.NewGuid(), DirectorArchiveStatuses.Sealed),
            Director = new DirectorDeliveryDirectorRow("Active", Now.AddDays(-1)),
            Assignments =
            [
                new DirectorDeliveryAssignmentRow("Verified", Now.AddDays(-2), Now.AddDays(30)),
            ],
        };
        var eligibility = new DirectorDeliveryEligibility(store, FixedClock(Now));
        DirectorNotificationMessage message = ArchiveMessage(archiveId, recipientId);
        Assert.True(await eligibility.IsEligibleAsync(message, CancellationToken.None));

        // Verified but no longer covering -> ineligible.
        store.Assignments = [new DirectorDeliveryAssignmentRow("Verified", Now.AddDays(-30), Now.AddDays(-1))];
        Assert.False(await eligibility.IsEligibleAsync(message, CancellationToken.None));

        // Active (unverified-for-archive) assignment does not qualify.
        store.Assignments = [new DirectorDeliveryAssignmentRow("Active", Now.AddDays(-2), Now.AddDays(30))];
        Assert.False(await eligibility.IsEligibleAsync(message, CancellationToken.None));

        // Hold archive with a covering verified assignment still qualifies; Reserved/Restoring/Restored stops reminders.
        store.Assignments = [new DirectorDeliveryAssignmentRow("Verified", Now.AddDays(-2), Now.AddDays(30))];
        store.Archive = new DirectorDeliveryArchiveRow(Guid.NewGuid(), DirectorArchiveStatuses.Hold);
        Assert.True(await eligibility.IsEligibleAsync(message, CancellationToken.None));

        // Terminal or reserved/restoring archive: no reminder even for a claimant or verified successor.
        store.Archive = new DirectorDeliveryArchiveRow(Guid.NewGuid(), DirectorArchiveStatuses.Restored);
        Assert.False(await eligibility.IsEligibleAsync(message, CancellationToken.None));

        store.Archive = new DirectorDeliveryArchiveRow(Guid.NewGuid(), DirectorArchiveStatuses.Reserved);
        Assert.False(await eligibility.IsEligibleAsync(message, CancellationToken.None));

        store.Archive = new DirectorDeliveryArchiveRow(Guid.NewGuid(), DirectorArchiveStatuses.Restoring);
        Assert.False(await eligibility.IsEligibleAsync(message, CancellationToken.None));

        // Owner recipient (no director row): only an Active owner qualifies.
        store.Archive = new DirectorDeliveryArchiveRow(Guid.NewGuid(), DirectorArchiveStatuses.Sealed);
        store.Director = null;
        store.Claims = [];
        store.OwnerStatus = "Active";
        Assert.True(await eligibility.IsEligibleAsync(message, CancellationToken.None));
        store.OwnerStatus = "Disabled";
        Assert.False(await eligibility.IsEligibleAsync(message, CancellationToken.None));
    }

    [Fact]
    public void ArchiveRecipientRulesClaimThenSingleSuccessorThenSingleOwner()
    {
        Guid claimant = Guid.NewGuid();
        Guid successor = Guid.NewGuid();
        Guid otherSuccessor = Guid.NewGuid();
        Guid owner = Guid.NewGuid();

        Assert.Equal(claimant, DirectorDeliveryArchiveRecipientRules.Resolve(claimant, [successor], [owner]));
        Assert.Equal(successor, DirectorDeliveryArchiveRecipientRules.Resolve(null, [successor, successor], [owner]));
        Assert.Equal(owner, DirectorDeliveryArchiveRecipientRules.Resolve(null, [successor, otherSuccessor], [owner])); // ambiguous -> owner
        Assert.Equal(owner, DirectorDeliveryArchiveRecipientRules.Resolve(null, [], [owner]));
        Assert.Null(DirectorDeliveryArchiveRecipientRules.Resolve(null, [], []));
        Assert.Null(DirectorDeliveryArchiveRecipientRules.Resolve(null, [successor, otherSuccessor], [owner, Guid.NewGuid()]));

        // D2 multi-recipient rule: owner + single verified successor alerted together; ambiguous -> owner alone.
        Assert.Equal([owner, successor], DirectorDeliveryArchiveRecipientRules.ResolveRecipients([successor, successor], [owner]));
        Assert.Equal([owner], DirectorDeliveryArchiveRecipientRules.ResolveRecipients([successor, otherSuccessor], [owner]));
        Assert.Equal([owner], DirectorDeliveryArchiveRecipientRules.ResolveRecipients([], [owner]));
        Assert.Empty(DirectorDeliveryArchiveRecipientRules.ResolveRecipients([successor], []));
        Assert.Empty(DirectorDeliveryArchiveRecipientRules.ResolveRecipients([successor], [owner, Guid.NewGuid()]));
    }

    [Fact]
    public async Task EligibilitySupportsDecisionSecurityAndHoldEscalationNotifications()
    {
        Guid directorId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        Guid archiveId = Guid.NewGuid();
        Guid holdId = Guid.NewGuid();
        var store = new FakeEligibilityStore
        {
            Director = new DirectorDeliveryDirectorRow("Active", Now.AddDays(-1)),
            OwnerStatus = "Active",
            Archive = new DirectorDeliveryArchiveRow(Guid.NewGuid(), DirectorArchiveStatuses.Hold),
            OpenHolds = [(archiveId, holdId)],
        };
        var eligibility = new DirectorDeliveryEligibility(store, FixedClock(Now));

        // Director decision & security notifications (SourceKind empty).
        foreach (string kind in new[]
        {
            DirectorNotificationKinds.SubscriptionRequestApproved,
            DirectorNotificationKinds.SubscriptionRequestRejected,
            DirectorNotificationKinds.SubscriptionRequestNeedsInfo,
            DirectorNotificationKinds.TransferConfirmed,
            DirectorNotificationKinds.TransferRejected,
            DirectorNotificationKinds.TransferCompleted,
            DirectorNotificationKinds.SecurityChanged,
            DirectorNotificationKinds.ManualRecoveryRequested,
        })
        {
            var msg = new DirectorNotificationMessage(
                Guid.NewGuid(), $"k:{kind}", directorId, kind, Now, string.Empty, Guid.Empty, 0, 0, 1);
            Assert.True(await eligibility.IsEligibleAsync(msg, CancellationToken.None));
        }

        // Owner-directed SubscriptionRequestResubmitted requires Active owner.
        var resubmitted = new DirectorNotificationMessage(
            Guid.NewGuid(), "k:resub", ownerId, DirectorNotificationKinds.SubscriptionRequestResubmitted,
            Now, string.Empty, Guid.Empty, 0, 0, 1);
        Assert.True(await eligibility.IsEligibleAsync(resubmitted, CancellationToken.None));

        // Hold escalation requires Hold archive + open hold + Active owner (SourceKind empty, id encoded in DedupKey).
        var escalation = new DirectorNotificationMessage(
            Guid.NewGuid(),
            DirectorNotificationPlanner.HoldEscalationDedupKey(archiveId, holdId, 0),
            ownerId,
            DirectorNotificationKinds.ArchiveHoldOverdue,
            Now,
            string.Empty,
            Guid.Empty,
            0,
            0,
            1);
        Assert.True(await eligibility.IsEligibleAsync(escalation, CancellationToken.None));

        store.OpenHolds = [];
        Assert.False(await eligibility.IsEligibleAsync(escalation, CancellationToken.None));

        store.OpenHolds = [(archiveId, holdId)];
        store.Archive = new DirectorDeliveryArchiveRow(Guid.NewGuid(), DirectorArchiveStatuses.Sealed);
        Assert.False(await eligibility.IsEligibleAsync(escalation, CancellationToken.None));
    }

    [Fact]
    public void DeliverySqlUsesExactShippedSchemaNamesAndStatuses()
    {
        Assert.Contains("director.accounts", DirectorDeliverySql.DirectorContactById, StringComparison.Ordinal);
        Assert.Contains("verified_at IS NOT NULL", DirectorDeliverySql.DirectorContactById, StringComparison.Ordinal);
        Assert.Contains("director.owner_accounts", DirectorDeliverySql.OwnerContactById, StringComparison.Ordinal);
        Assert.Contains("director.assignments", DirectorDeliverySql.VerifiedSuccessorAssignments, StringComparison.Ordinal);
        Assert.Contains("a.status = 'Verified'", DirectorDeliverySql.VerifiedSuccessorAssignments, StringComparison.Ordinal);
        Assert.Contains("director.archive_claims", DirectorDeliverySql.ActiveClaimDirector, StringComparison.Ordinal);
        Assert.Contains("c.status IN ('Reserved', 'Restoring')", DirectorDeliverySql.ActiveClaimDirector, StringComparison.Ordinal);
        Assert.Contains("director.archives", DirectorDeliverySql.ArchiveById, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ helpers + doubles

    private static DirectorNotificationMessage LicenseMessage(Guid directorId) => new(
        Guid.NewGuid(),
        DirectorNotificationPlanner.DedupKey(DirectorNotificationSourceKinds.License, directorId, 1, 7),
        directorId,
        DirectorNotificationKinds.License7Days,
        Deadline,
        DirectorNotificationSourceKinds.License,
        directorId,
        1,
        7,
        1);

    private static DirectorNotificationMessage ArchiveMessage(Guid archiveId, Guid recipientId) => new(
        Guid.NewGuid(),
        DirectorNotificationPlanner.DedupKey(DirectorNotificationSourceKinds.Archive, archiveId, 2, 30),
        recipientId,
        DirectorNotificationKinds.Archive30Days,
        Deadline.AddDays(90),
        DirectorNotificationSourceKinds.Archive,
        archiveId,
        2,
        30,
        1);

    private static IConfiguration ConfigWith(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(entry => entry.Key, entry => (string?)entry.Value))
            .Build();

    private static FixedTimeProvider FixedClock(DateTimeOffset now) => new FixedTimeProvider(now);

    private static void WithEnvironmentToken(string? value, Action action)
    {
        string? previous = Environment.GetEnvironmentVariable(DirectorDeliveryGatewayOptions.TokenEnvironmentVariable);
        Environment.SetEnvironmentVariable(DirectorDeliveryGatewayOptions.TokenEnvironmentVariable, value);
        try
        {
            action();
        }
        finally
        {
            Environment.SetEnvironmentVariable(DirectorDeliveryGatewayOptions.TokenEnvironmentVariable, previous);
        }
    }

    private static async Task WithEnvironmentTokenAsync(string? value, Func<Task> action)
    {
        string? previous = Environment.GetEnvironmentVariable(DirectorDeliveryGatewayOptions.TokenEnvironmentVariable);
        Environment.SetEnvironmentVariable(DirectorDeliveryGatewayOptions.TokenEnvironmentVariable, value);
        try
        {
            await action();
        }
        finally
        {
            Environment.SetEnvironmentVariable(DirectorDeliveryGatewayOptions.TokenEnvironmentVariable, previous);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Test-only mock HTTP handler: records requests, answers synthetically, never touches a network.</summary>
    private sealed class SyntheticGatewayHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        internal SyntheticGatewayHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            : this((request, _) => Task.FromResult(responder(request)))
        {
        }

        internal List<RecordedRequest> Requests { get; } = [];

        internal sealed record RecordedRequest(
            HttpMethod Method, string Uri, string? Authorization, string? IdempotencyKey, string? ContentType, string Body);

        internal static HttpResponseMessage Respond(HttpStatusCode status) => new(status);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri?.ToString() ?? string.Empty,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("X-Idempotency-Key", out IEnumerable<string>? values)
                    ? string.Join(",", values)
                    : null,
                request.Content?.Headers.ContentType?.MediaType,
                body));
            return await responder(request, cancellationToken);
        }
    }

    private sealed class FakeEligibilityStore : IDirectorDeliveryEligibilityStore
    {
        internal DirectorDeliveryDirectorRow? Director { get; set; }

        internal string? OwnerStatus { get; set; }

        internal DirectorDeliveryArchiveRow? Archive { get; set; }

        internal IReadOnlyList<DirectorDeliveryAssignmentRow> Assignments { get; set; } = [];

        internal IReadOnlyList<(Guid DirectorId, string Status)> Claims { get; set; } = [];

        internal IReadOnlyList<(Guid ArchiveId, Guid HoldId)> OpenHolds { get; set; } = [];

        public Task<DirectorDeliveryDirectorRow?> LoadDirectorAsync(Guid directorId, CancellationToken ct) =>
            Task.FromResult(Director);

        public Task<string?> LoadOwnerStatusAsync(Guid ownerId, CancellationToken ct) =>
            Task.FromResult(OwnerStatus);

        public Task<string?> LoadDirectorContactAsync(Guid directorId, CancellationToken ct) =>
            Task.FromResult<string?>(null);

        public Task<string?> LoadOwnerContactAsync(Guid ownerId, CancellationToken ct) =>
            Task.FromResult<string?>(null);

        public Task<DirectorDeliveryArchiveRow?> LoadArchiveAsync(Guid archiveId, CancellationToken ct) =>
            Task.FromResult(Archive);

        public Task<IReadOnlyList<DirectorDeliveryAssignmentRow>> LoadAssignmentsAsync(
            Guid directorId, Guid tenantId, CancellationToken ct) => Task.FromResult(Assignments);

        public Task<IReadOnlyList<(Guid DirectorId, string Status)>> LoadClaimsAsync(Guid archiveId, CancellationToken ct) =>
            Task.FromResult(Claims);

        public Task<bool> IsOpenHoldAsync(Guid archiveId, Guid holdId, CancellationToken ct) =>
            Task.FromResult(OpenHolds.Contains((archiveId, holdId)));
    }
}
