using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Server.DirectorLicensing;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// SMTP delivery integration (stages 03/09/15): opt-in Delivery=Smtp,
/// environment-only credentials, TLS mandatory in production, Arabic
/// templates, fail-closed on every error. The end-to-end cases run the
/// real System.Net.Mail wire protocol against FakeSmtpSink -- a
/// disposable SMTP server on 127.0.0.1 with an ephemeral port -- via
/// LoopbackSmtpClientFactory, the test-only internal seam. Nothing here
/// contacts a public host, a real relay or a real person, and no
/// production code path can reach the loopback factory: registration
/// wires it only when a caller explicitly passes it (tests), while the
/// production host passes nothing and gets DirectorSmtpClientFactory
/// with EnableSsl hardcoded on.
/// </summary>
public sealed class DirectorLicenseSmtpTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 8, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Deadline = Now.AddDays(7);

    private static DirectorDeliverySmtpOptions ValidOptions(string host = "127.0.0.1", int port = 587) => new(
        host, port, "noreply@example.invalid", "Pencil2", "synthetic-user", "synthetic-password", TimeSpan.FromSeconds(10));

    private static IConfiguration SmtpConfig(int port, string host = "127.0.0.1") => ConfigWith(
        ("DirectorLicensing:Identity:Delivery", "Smtp"),
        ("DirectorLicensing:Identity:SmtpHost", host),
        ("DirectorLicensing:Identity:SmtpPort", port.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("DirectorLicensing:Identity:SmtpFromAddress", "noreply@example.invalid"),
        ("DirectorLicensing:Identity:SmtpFromName", "Pencil2"));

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
            || descriptor.ServiceType == typeof(IDirectorNotificationSourceProvider)
            || descriptor.ServiceType == typeof(IDirectorSmtpClientFactory));

        new DirectorIdentityModule().Register(services, ConfigWith());
        new DirectorNotificationsModule().Register(services, ConfigWith());
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<DirectorIdentityFailClosedDelivery>(
            provider.GetRequiredService<IDirectorContactDelivery>());
        Assert.IsType<DirectorNotificationFailClosedSender>(
            provider.GetRequiredService<IDirectorNotificationSender>());
    }

    [Fact]
    public async Task RegistrationSmtpRequestedButIncompleteLocksFailClosed()
    {
        await WithSmtpCredentialsAsync(null, null, async () =>
        {
            var services = new ServiceCollection();
            DirectorDeliveryRegistration.Register(services, SmtpConfig(587, "smtp.example.invalid"));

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
    public void RegistrationCredentialsOnlyInConfigurationStayFailClosed()
    {
        WithSmtpCredentials(null, null, () =>
        {
            var services = new ServiceCollection();
            DirectorDeliveryRegistration.Register(services, ConfigWith(
                ("DirectorLicensing:Identity:Delivery", "Smtp"),
                ("DirectorLicensing:Identity:SmtpHost", "smtp.example.invalid"),
                ("DirectorLicensing:Identity:SmtpFromAddress", "noreply@example.invalid"),
                ("DirectorLicensing:Identity:SmtpUsername", "must-be-ignored"),
                ("DirectorLicensing:Identity:SmtpPassword", "must-be-ignored")));

            Assert.Contains(services, descriptor =>
                descriptor.ServiceType == typeof(IDirectorContactDelivery)
                && descriptor.ImplementationType == typeof(DirectorIdentityFailClosedDelivery));
        });
    }

    [Fact]
    public void RegistrationSmtpValidPreRegisteredImplementationsSurviveModulesWithProductionTlsFactory()
    {
        WithSmtpCredentials("synthetic-user", "synthetic-password", () =>
        {
            IConfiguration config = SmtpConfig(587, "smtp.example.invalid");

            var services = new ServiceCollection();
            DirectorDeliveryRegistration.Register(services, config);

            // Modules run afterwards and must not replace SMTP (TryAdd for defaults).
            new DirectorIdentityModule().Register(services, config);
            new DirectorNotificationsModule().Register(services, config);
            using ServiceProvider provider = services.BuildServiceProvider();

            Assert.IsType<DirectorContactSmtpDelivery>(
                provider.GetRequiredService<IDirectorContactDelivery>());
            Assert.IsType<DirectorNotificationSmtpSender>(
                provider.GetRequiredService<IDirectorNotificationSender>());
            Assert.IsType<DirectorDeliveryEligibility>(
                provider.GetRequiredService<IDirectorNotificationEligibility>());
            // No DirectorDatabase is composed in this unit test: planning stays fail-closed/empty.
            Assert.IsType<DirectorDeliveryUnavailableSourceProvider>(
                provider.GetRequiredService<IDirectorNotificationSourceProvider>());
            // Default seam outcome: the production factory (TLS always on).
            Assert.IsType<DirectorSmtpClientFactory>(
                provider.GetRequiredService<IDirectorSmtpClientFactory>());
        });
    }

    [Fact]
    public void RegistrationSmtpRequireTlsFalseStaysFailClosed()
    {
        WithSmtpCredentials("synthetic-user", "synthetic-password", () =>
        {
            var services = new ServiceCollection();
            DirectorDeliveryRegistration.Register(services, ConfigWith(
                ("DirectorLicensing:Identity:Delivery", "Smtp"),
                ("DirectorLicensing:Identity:SmtpHost", "127.0.0.1"),
                ("DirectorLicensing:Identity:SmtpFromAddress", "noreply@example.invalid"),
                ("DirectorLicensing:Identity:SmtpRequireTls", "false")));

            Assert.Contains(services, descriptor =>
                descriptor.ServiceType == typeof(IDirectorContactDelivery)
                && descriptor.ImplementationType == typeof(DirectorIdentityFailClosedDelivery));
        });
    }

    // ------------------------------------------------------------ options

    [Fact]
    public void OptionsValidConfigIsConfiguredWithSmtpDefaults()
    {
        DirectorDeliverySmtpOptions options = DirectorDeliverySmtpOptions.From(
            ConfigWith(
                ("DirectorLicensing:Identity:SmtpHost", "smtp.example.invalid"),
                ("DirectorLicensing:Identity:SmtpFromAddress", "noreply@example.invalid")),
            "synthetic-user", "synthetic-password");

        Assert.True(options.IsConfigured);
        Assert.Equal(587, options.Port);
        Assert.Equal(TimeSpan.FromSeconds(10), options.Timeout);
        Assert.True(DirectorDeliverySmtpOptions.RequireTls);
        Assert.Null(options.FromName);
    }

    [Theory]
    [InlineData("smtp.example.invalid:587")] // embedded port
    [InlineData("https://smtp.example.invalid")] // scheme
    [InlineData("smtp.example.invalid/path")] // path
    [InlineData("")]
    [InlineData("   ")]
    public void OptionsInvalidHostIsNotConfigured(string host)
    {
        // Via From: surrounding-space host trims then validates; the rest stay invalid either way.
        DirectorDeliverySmtpOptions options = DirectorDeliverySmtpOptions.From(
            ConfigWith(
                ("DirectorLicensing:Identity:SmtpHost", host),
                ("DirectorLicensing:Identity:SmtpFromAddress", "noreply@example.invalid")),
            "user", "password");
        Assert.False(options.IsConfigured);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("587.5")]
    public void OptionsInvalidExplicitPortFailsClosed(string port)
    {
        DirectorDeliverySmtpOptions options = DirectorDeliverySmtpOptions.From(
            ConfigWith(
                ("DirectorLicensing:Identity:SmtpHost", "smtp.example.invalid"),
                ("DirectorLicensing:Identity:SmtpPort", port),
                ("DirectorLicensing:Identity:SmtpFromAddress", "noreply@example.invalid")),
            "user", "password");
        Assert.False(options.IsConfigured);
    }

    [Theory]
    [InlineData("+212600000000")] // phone contact: not an e-mail address
    [InlineData("Display <noreply@example.invalid>")] // embedded display name
    [InlineData("noreply@example.invalid\r\nBcc: victim@example.invalid")] // header injection
    [InlineData("not-an-address")]
    [InlineData("")]
    public void OptionsInvalidFromAddressIsNotConfigured(string fromAddress)
    {
        DirectorDeliverySmtpOptions options = DirectorDeliverySmtpOptions.From(
            ConfigWith(
                ("DirectorLicensing:Identity:SmtpHost", "smtp.example.invalid"),
                ("DirectorLicensing:Identity:SmtpFromAddress", fromAddress)),
            "user", "password");
        Assert.False(options.IsConfigured);
        Assert.False(DirectorDeliverySmtpOptions.IsValidBareAddress(fromAddress));
    }

    [Fact]
    public void OptionsMissingCredentialsInvalidTimeoutAndHeaderUnsafeFromNameFailClosed()
    {
        IConfiguration valid = ConfigWith(
            ("DirectorLicensing:Identity:SmtpHost", "smtp.example.invalid"),
            ("DirectorLicensing:Identity:SmtpFromAddress", "noreply@example.invalid"));
        Assert.False(DirectorDeliverySmtpOptions.From(valid, null, "password").IsConfigured);
        Assert.False(DirectorDeliverySmtpOptions.From(valid, "user", null).IsConfigured);
        Assert.False(DirectorDeliverySmtpOptions.From(valid, " ", "password").IsConfigured);
        Assert.False(DirectorDeliverySmtpOptions.From(valid, "user\r\n", "password").IsConfigured);
        Assert.True(DirectorDeliverySmtpOptions.From(valid, "user", "password").IsConfigured);

        IConfiguration badTimeout = ConfigWith(
            ("DirectorLicensing:Identity:SmtpHost", "smtp.example.invalid"),
            ("DirectorLicensing:Identity:SmtpFromAddress", "noreply@example.invalid"),
            ("DirectorLicensing:Identity:SmtpTimeoutSeconds", "abc"));
        Assert.False(DirectorDeliverySmtpOptions.From(badTimeout, "user", "password").IsConfigured);

        IConfiguration badFromName = ConfigWith(
            ("DirectorLicensing:Identity:SmtpHost", "smtp.example.invalid"),
            ("DirectorLicensing:Identity:SmtpFromAddress", "noreply@example.invalid"),
            ("DirectorLicensing:Identity:SmtpFromName", "Pencil2\r\nBcc: victim@example.invalid"));
        Assert.False(DirectorDeliverySmtpOptions.From(badFromName, "user", "password").IsConfigured);
    }

    [Fact]
    public void ProductionFactoryAlwaysEnablesTls()
    {
        using SmtpClient client = new DirectorSmtpClientFactory().Create(ValidOptions(host: "smtp.example.invalid"));
        Assert.True(client.EnableSsl);
        Assert.False(client.UseDefaultCredentials);
        Assert.Equal("smtp.example.invalid", client.Host);
    }

    // ------------------------------------------------------------ templates

    [Theory]
    [InlineData(DirectorIdentityPurposes.Verify, "رمز التحقق", "رمز التحقق التالي لتأكيد حساب المدير")]
    [InlineData(DirectorIdentityPurposes.Recovery, "استعادة الوصول", "رمز الاستعادة التالي")]
    [InlineData(DirectorIdentityPurposes.StepUp, "الجهاز الجديد", "رمز التأكيد التالي لتأكيد تسجيل هذا الجهاز")]
    public void CodeTemplatesAreArabicAndCarryTheCode(string purpose, string subjectFragment, string bodyFragment)
    {
        Assert.True(DirectorDeliverySmtpTemplates.TryCreateForCode(purpose, "123456", out DirectorDeliverySmtpEmail email));
        Assert.Contains(subjectFragment, email.Subject, StringComparison.Ordinal);
        Assert.Contains(bodyFragment, email.Body, StringComparison.Ordinal);
        Assert.Contains("123456", email.Body, StringComparison.Ordinal);
        Assert.Contains("إذا لم تطلب هذا الرمز", email.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void CodeTemplateRejectsUnknownPurposeAndInjectionAttempts()
    {
        Assert.False(DirectorDeliverySmtpTemplates.TryCreateForCode("Unknown", "123456", out _));
        Assert.False(DirectorDeliverySmtpTemplates.TryCreateForCode(null, "123456", out _));
        Assert.False(DirectorDeliverySmtpTemplates.TryCreateForCode("Verify", "123456\r\nInjected: x", out _));
        Assert.False(DirectorDeliverySmtpTemplates.TryCreateForCode("Verify", " ", out _));
    }

    [Theory]
    [InlineData(DirectorNotificationSourceKinds.License, 7, "ترخيص", "7 أيام")]
    [InlineData(DirectorNotificationSourceKinds.License, 3, "ترخيص", "3 أيام")]
    [InlineData(DirectorNotificationSourceKinds.License, 1, "آخر يوم", "يوم واحد")]
    [InlineData(DirectorNotificationSourceKinds.Archive, 30, "أرشيف", "30 يوماً")]
    [InlineData(DirectorNotificationSourceKinds.Archive, 7, "أرشيف", "7 أيام")]
    [InlineData(DirectorNotificationSourceKinds.Archive, 1, "آخر يوم", "يوم واحد")]
    public void NotificationTemplatesAreArabicWithDeadlineAndDaysPhrase(
        string sourceKind, int thresholdDays, string subjectFragment, string daysPhrase)
    {
        DirectorNotificationMessage message = Message(sourceKind, thresholdDays);
        Assert.True(DirectorDeliverySmtpTemplates.TryCreateForNotification(message, out DirectorDeliverySmtpEmail email));
        Assert.Contains(subjectFragment, email.Subject, StringComparison.Ordinal);
        Assert.Contains(daysPhrase, email.Body, StringComparison.Ordinal);
        Assert.Contains(
            DirectorCalendar.LocalTime(Deadline).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            email.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationTemplateRejectsKindThresholdMismatchAndUnknownKinds()
    {
        DirectorNotificationMessage mismatched = LicenseMessage(Guid.NewGuid()) with
        {
            Kind = DirectorNotificationKinds.Archive7Days,
        };
        Assert.False(DirectorDeliverySmtpTemplates.TryCreateForNotification(mismatched, out _));

        DirectorNotificationMessage unknownThreshold = LicenseMessage(Guid.NewGuid()) with
        {
            ThresholdDays = 99,
            Kind = "license.reminder.99d",
        };
        Assert.False(DirectorDeliverySmtpTemplates.TryCreateForNotification(unknownThreshold, out _));

        Assert.Equal("يوم واحد", DirectorDeliverySmtpTemplates.DaysPhrase(1));
        Assert.Equal("يومان", DirectorDeliverySmtpTemplates.DaysPhrase(2));
        Assert.Equal("3 أيام", DirectorDeliverySmtpTemplates.DaysPhrase(3));
        Assert.Equal("30 يوماً", DirectorDeliverySmtpTemplates.DaysPhrase(30));
    }

    [Theory]
    [InlineData(DirectorNotificationKinds.SubscriptionRequestApproved, "قبول طلب الاشتراك الشخصي", "تاريخي السريان")]
    [InlineData(DirectorNotificationKinds.SubscriptionRequestRejected, "قرار بشأن طلب الاشتراك الشخصي", "السبب المعلن")]
    [InlineData(DirectorNotificationKinds.SubscriptionRequestNeedsInfo, "استكمال معلومات طلب الاشتراك", "إعادة إرسال الطلب")]
    [InlineData(DirectorNotificationKinds.SubscriptionRequestResubmitted, "تم استكمال طلب اشتراك", "لوحة مالك المنصة")]
    [InlineData(DirectorNotificationKinds.TransferConfirmed, "تأكيد طلب الانتقال", "موعد القطع")]
    [InlineData(DirectorNotificationKinds.TransferRejected, "قرار بشأن طلب الانتقال", "السبب المعلن")]
    [InlineData(DirectorNotificationKinds.TransferCompleted, "إكمال انتقال التكليف", "للمتابعة")]
    [InlineData(DirectorNotificationKinds.SecurityChanged, "تنبيه أمني", "إبطال الجلسات السابقة")]
    [InlineData(DirectorNotificationKinds.ManualRecoveryRequested, "طلب استرجاع يدوي", "قيد المراجعة من مالك المنصة")]
    [InlineData(DirectorNotificationKinds.ArchiveHoldOverdue, "تنبيه فوري: فوات موعد مراجعة أرشيف", "لوحة مالك المنصة")]
    [InlineData(DirectorNotificationKinds.ArchiveHoldEscalation, "تصعيد يومي: أرشيف قيد التعليق", "لحسم المانع")]
    public void DecisionSecurityAndHoldEscalationTemplatesAreArabicAndLeakFree(
        string kind, string subjectFragment, string bodyFragment)
    {
        var message = new DirectorNotificationMessage(
            Guid.NewGuid(),
            $"dedup:{kind}",
            Guid.NewGuid(),
            kind,
            Deadline,
            string.Empty,
            Guid.Empty,
            0,
            0,
            1);
        Assert.True(DirectorDeliverySmtpTemplates.TryCreateForNotification(message, out DirectorDeliverySmtpEmail email));
        Assert.Contains(subjectFragment, email.Subject, StringComparison.Ordinal);
        Assert.Contains(bodyFragment, email.Body, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ eligibility (shared with gateway)

    [Fact]
    public async Task EligibilityLicenseRequiresActiveVerifiedAccount()
    {
        var store = new FakeEligibilityStore
        {
            Director = new DirectorDeliveryDirectorRow("Active", Now.AddDays(-1)),
        };
        var eligibility = new DirectorDeliveryEligibility(store, new FixedTimeProvider(Now));

        Assert.True(await eligibility.IsEligibleAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));

        store.Director = new DirectorDeliveryDirectorRow("Active", null);
        Assert.False(await eligibility.IsEligibleAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));

        store.Director = new DirectorDeliveryDirectorRow("Pending", Now.AddDays(-1));
        Assert.False(await eligibility.IsEligibleAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));
    }

    // ------------------------------------------------------------ end-to-end over loopback wire

    [Fact]
    public async Task ContactCodeEndToEndThroughRegistrationReachesLoopbackSinkOverRealWire()
    {
        using var sink = new FakeSmtpSink();
        await WithSmtpCredentialsAsync("synthetic-user", "synthetic-password", async () =>
        {
            var services = new ServiceCollection();
            // Test-only seam: loopback factory (TLS off, sink has no
            // certificate). Production host passes no factory.
            DirectorDeliveryRegistration.Register(
                services, SmtpConfig(sink.Port), new LoopbackSmtpClientFactory());
            using ServiceProvider provider = services.BuildServiceProvider();

            IDirectorContactDelivery delivery = provider.GetRequiredService<IDirectorContactDelivery>();
            await delivery.DeliverCodeAsync("director@example.invalid", "123456", DirectorIdentityPurposes.Verify, CancellationToken.None);
        });

        FakeSmtpSink.CapturedMessage captured = Assert.Single(sink.Messages);
        Assert.Contains("noreply@example.invalid", captured.MailFrom, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("director@example.invalid", captured.Recipients.Single(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("synthetic-user", Assert.Single(sink.AuthUsernames));
        Assert.StartsWith("contact-code:Verify:", captured.HeaderValue("X-Idempotency-Key"), StringComparison.Ordinal);
        Assert.Equal("رمز التحقق من حساب المدير", captured.DecodedHeader("Subject"));
        string body = captured.DecodedBody();
        Assert.Contains("123456", body, StringComparison.Ordinal);
        Assert.Contains("رمز التحقق التالي لتأكيد حساب المدير", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NotificationEndToEndReachesLoopbackSinkWithStableDedupHeader()
    {
        using var sink = new FakeSmtpSink();
        DirectorDeliverySmtpOptions options = ValidOptions(port: sink.Port);
        Guid recipientId = Guid.NewGuid();
        var sender = new DirectorNotificationSmtpSender(
            new LoopbackSmtpClientFactory(), options,
            (_, _) => Task.FromResult<string?>("director@example.invalid"));

        DirectorNotificationMessage message = LicenseMessage(recipientId);
        await sender.SendAsync(message, CancellationToken.None);

        FakeSmtpSink.CapturedMessage captured = Assert.Single(sink.Messages);
        Assert.Equal(message.DedupKey, captured.HeaderValue("X-Idempotency-Key"));
        Assert.Contains("ترخيصك الشخصي", captured.DecodedHeader("Subject"), StringComparison.Ordinal);
        string body = captured.DecodedBody();
        Assert.Contains("7 أيام", body, StringComparison.Ordinal);
        Assert.Contains(
            DirectorCalendar.LocalTime(Deadline).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SmtpRejectionFailsClosedWithSanitizedErrorsAndNoLeakage()
    {
        using var sink = new FakeSmtpSink { RejectRecipient = true };
        var delivery = new DirectorContactSmtpDelivery(
            new LoopbackSmtpClientFactory(), ValidOptions(port: sink.Port));

        DirectorIdentityDeliveryUnavailableException contactError =
            await Assert.ThrowsAsync<DirectorIdentityDeliveryUnavailableException>(() =>
                delivery.DeliverCodeAsync("director@example.invalid", "123456", DirectorIdentityPurposes.Verify, CancellationToken.None));
        Assert.DoesNotContain("123456", contactError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("director@example.invalid", contactError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-password", contactError.Message, StringComparison.Ordinal);
        Assert.Empty(sink.Messages);

        var sender = new DirectorNotificationSmtpSender(
            new LoopbackSmtpClientFactory(), ValidOptions(port: sink.Port),
            (_, _) => Task.FromResult<string?>("director@example.invalid"));
        DirectorNotificationDeliveryUnavailableException notificationError =
            await Assert.ThrowsAsync<DirectorNotificationDeliveryUnavailableException>(() =>
                sender.SendAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));
        Assert.DoesNotContain("synthetic-password", notificationError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonEmailContactNeverConnectsAndFailsClosed()
    {
        using var sink = new FakeSmtpSink();
        var delivery = new DirectorContactSmtpDelivery(
            new LoopbackSmtpClientFactory(), ValidOptions(port: sink.Port));

        await Assert.ThrowsAsync<DirectorIdentityDeliveryUnavailableException>(() =>
            delivery.DeliverCodeAsync("+212600000000", "123456", DirectorIdentityPurposes.Verify, CancellationToken.None));
        Assert.Empty(sink.Messages);
        Assert.Empty(sink.AuthUsernames);
    }

    [Fact]
    public async Task NotificationWithUnknownKindOrMissingContactFailsClosedWithoutConnecting()
    {
        using var sink = new FakeSmtpSink();
        var sender = new DirectorNotificationSmtpSender(
            new LoopbackSmtpClientFactory(), ValidOptions(port: sink.Port),
            (_, _) => Task.FromResult<string?>("director@example.invalid"));
        DirectorNotificationMessage unknown = LicenseMessage(Guid.NewGuid()) with { Kind = "something.else" };
        await Assert.ThrowsAsync<DirectorNotificationDeliveryUnavailableException>(() =>
            sender.SendAsync(unknown, CancellationToken.None));

        var noContactSender = new DirectorNotificationSmtpSender(
            new LoopbackSmtpClientFactory(), ValidOptions(port: sink.Port),
            (_, _) => Task.FromResult<string?>(null));
        await Assert.ThrowsAsync<DirectorNotificationDeliveryUnavailableException>(() =>
            noContactSender.SendAsync(LicenseMessage(Guid.NewGuid()), CancellationToken.None));

        Assert.Empty(sink.Messages);
    }

    // ------------------------------------------------------------ helpers + doubles

    private static DirectorNotificationMessage LicenseMessage(Guid directorId) => Message(
        DirectorNotificationSourceKinds.License, 7, directorId);

    private static DirectorNotificationMessage Message(string sourceKind, int thresholdDays, Guid? recipientId = null) => new(
        Guid.NewGuid(),
        DirectorNotificationPlanner.DedupKey(sourceKind, recipientId ?? Guid.NewGuid(), 1, thresholdDays),
        recipientId ?? Guid.NewGuid(),
        DirectorNotificationKinds.ForThreshold(sourceKind, thresholdDays),
        Deadline,
        sourceKind,
        Guid.NewGuid(),
        1,
        thresholdDays,
        1);

    private static IConfiguration ConfigWith(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(entry => entry.Key, entry => (string?)entry.Value))
            .Build();

    private static void WithSmtpCredentials(string? username, string? password, Action action)
    {
        string? previousUser = Environment.GetEnvironmentVariable(DirectorDeliverySmtpOptions.UsernameEnvironmentVariable);
        string? previousPassword = Environment.GetEnvironmentVariable(DirectorDeliverySmtpOptions.PasswordEnvironmentVariable);
        Environment.SetEnvironmentVariable(DirectorDeliverySmtpOptions.UsernameEnvironmentVariable, username);
        Environment.SetEnvironmentVariable(DirectorDeliverySmtpOptions.PasswordEnvironmentVariable, password);
        try
        {
            action();
        }
        finally
        {
            Environment.SetEnvironmentVariable(DirectorDeliverySmtpOptions.UsernameEnvironmentVariable, previousUser);
            Environment.SetEnvironmentVariable(DirectorDeliverySmtpOptions.PasswordEnvironmentVariable, previousPassword);
        }
    }

    private static async Task WithSmtpCredentialsAsync(string? username, string? password, Func<Task> action)
    {
        string? previousUser = Environment.GetEnvironmentVariable(DirectorDeliverySmtpOptions.UsernameEnvironmentVariable);
        string? previousPassword = Environment.GetEnvironmentVariable(DirectorDeliverySmtpOptions.PasswordEnvironmentVariable);
        Environment.SetEnvironmentVariable(DirectorDeliverySmtpOptions.UsernameEnvironmentVariable, username);
        Environment.SetEnvironmentVariable(DirectorDeliverySmtpOptions.PasswordEnvironmentVariable, password);
        try
        {
            await action();
        }
        finally
        {
            Environment.SetEnvironmentVariable(DirectorDeliverySmtpOptions.UsernameEnvironmentVariable, previousUser);
            Environment.SetEnvironmentVariable(DirectorDeliverySmtpOptions.PasswordEnvironmentVariable, previousPassword);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>
    /// TEST-ONLY factory: plain loopback SMTP (TLS off) because the local
    /// sink has no certificate. Production registration never supplies
    /// this; DirectorSmtpClientFactory hardcodes EnableSsl = true.
    /// </summary>
    internal sealed class LoopbackSmtpClientFactory : IDirectorSmtpClientFactory
    {
        public SmtpClient Create(DirectorDeliverySmtpOptions options) => new(options.Host, options.Port)
        {
            DeliveryMethod = SmtpDeliveryMethod.Network,
            EnableSsl = false,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(options.Username, options.Password),
            Timeout = (int)options.Timeout.TotalMilliseconds,
        };
    }

    private sealed class FakeEligibilityStore : IDirectorDeliveryEligibilityStore
    {
        internal DirectorDeliveryDirectorRow? Director { get; set; }

        public Task<DirectorDeliveryDirectorRow?> LoadDirectorAsync(Guid directorId, CancellationToken ct) =>
            Task.FromResult(Director);

        public Task<string?> LoadOwnerStatusAsync(Guid ownerId, CancellationToken ct) =>
            Task.FromResult<string?>(null);

        public Task<string?> LoadDirectorContactAsync(Guid directorId, CancellationToken ct) =>
            Task.FromResult<string?>(null);

        public Task<string?> LoadOwnerContactAsync(Guid ownerId, CancellationToken ct) =>
            Task.FromResult<string?>(null);

        public Task<DirectorDeliveryArchiveRow?> LoadArchiveAsync(Guid archiveId, CancellationToken ct) =>
            Task.FromResult<DirectorDeliveryArchiveRow?>(null);

        public Task<IReadOnlyList<DirectorDeliveryAssignmentRow>> LoadAssignmentsAsync(
            Guid directorId, Guid tenantId, CancellationToken ct) => Task.FromResult<IReadOnlyList<DirectorDeliveryAssignmentRow>>([]);

        public Task<IReadOnlyList<(Guid DirectorId, string Status)>> LoadClaimsAsync(Guid archiveId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<(Guid DirectorId, string Status)>>([]);

        public Task<bool> IsOpenHoldAsync(Guid archiveId, Guid holdId, CancellationToken ct) =>
            Task.FromResult(false);
    }

    /// <summary>
    /// Disposable fake SMTP sink on 127.0.0.1 (ephemeral port): speaks
    /// just enough SMTP (EHLO, AUTH LOGIN, MAIL/RCPT, DATA dot-block,
    /// QUIT) for the real System.Net.Mail client to complete sends, and
    /// records every DATA block. Never reachable from production code.
    /// </summary>
    internal sealed class FakeSmtpSink : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _shutdown = new();
        private readonly Task _acceptLoop;

        internal FakeSmtpSink()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        internal int Port { get; }

        internal bool RejectRecipient { get; set; }

        internal List<CapturedMessage> Messages { get; } = [];

        internal List<string> AuthUsernames { get; } = [];

        public void Dispose()
        {
            _shutdown.Cancel();
            _listener.Stop();
            try
            {
                _acceptLoop.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // Shutdown raced the accept loop; the port is closed either way.
            }

            _shutdown.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_shutdown.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_shutdown.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleAsync(client).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // Connection torn down by Dispose/shutdown; nothing to record.
                    }
                });
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { AutoFlush = true, NewLine = "\r\n" };

                Task WriteLineAsync(string line) => writer.WriteLineAsync(line);

                await WriteLineAsync("220 fake-smtp ready");
                string? mailFrom = null;
                var recipients = new List<string>();
                List<string>? dataLines = null;
                string? authStage = null;

                string? line;
                while ((line = await reader.ReadLineAsync(_shutdown.Token).ConfigureAwait(false)) is not null)
                {
                    if (dataLines is not null)
                    {
                        if (line == ".")
                        {
                            Messages.Add(new CapturedMessage(mailFrom ?? string.Empty, recipients.ToArray(), string.Join("\r\n", dataLines)));
                            dataLines = null;
                            await WriteLineAsync("250 OK queued");
                        }
                        else
                        {
                            dataLines.Add(line);
                        }

                        continue;
                    }

                    if (authStage == "user")
                    {
                        AuthUsernames.Add(DecodeBase64(line));
                        authStage = "pass";
                        await WriteLineAsync("334 " + EncodeBase64("Password:"));
                        continue;
                    }

                    if (authStage == "pass")
                    {
                        authStage = null;
                        await WriteLineAsync("235 Authentication successful");
                        continue;
                    }

                    string upper = line.ToUpperInvariant();
                    if (upper.StartsWith("EHLO", StringComparison.Ordinal) || upper.StartsWith("HELO", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync("250-localhost");
                        await writer.WriteLineAsync("250-AUTH LOGIN");
                        await writer.WriteLineAsync("250 OK");
                    }
                    else if (upper.StartsWith("AUTH LOGIN", StringComparison.Ordinal))
                    {
                        string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 3)
                        {
                            AuthUsernames.Add(DecodeBase64(parts[2]));
                            authStage = "pass";
                            await WriteLineAsync("334 " + EncodeBase64("Password:"));
                        }
                        else
                        {
                            authStage = "user";
                            await WriteLineAsync("334 " + EncodeBase64("Username:"));
                        }
                    }
                    else if (upper.StartsWith("MAIL FROM:", StringComparison.Ordinal))
                    {
                        mailFrom = ExtractAddress(line);
                        await WriteLineAsync("250 OK");
                    }
                    else if (upper.StartsWith("RCPT TO:", StringComparison.Ordinal))
                    {
                        if (RejectRecipient)
                        {
                            await WriteLineAsync("550 mailbox unavailable");
                        }
                        else
                        {
                            recipients.Add(ExtractAddress(line));
                            await WriteLineAsync("250 OK");
                        }
                    }
                    else if (upper == "DATA")
                    {
                        dataLines = [];
                        await WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                    }
                    else if (upper == "QUIT")
                    {
                        await WriteLineAsync("221 Bye");
                        break;
                    }
                    else
                    {
                        await WriteLineAsync("250 OK");
                    }
                }
            }
        }

        private static string ExtractAddress(string line)
        {
            int start = line.IndexOf('<');
            int end = line.IndexOf('>');
            return start >= 0 && end > start ? line[(start + 1)..end] : line.Trim();
        }

        private static string EncodeBase64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

        private static string DecodeBase64(string value) => Encoding.UTF8.GetString(Convert.FromBase64String(value.Trim()));

        internal sealed record CapturedMessage(string MailFrom, string[] Recipients, string RawData)
        {
            internal string HeaderValue(string name)
            {
                string? currentName = null;
                var currentValue = new StringBuilder();
                foreach (string headerLine in RawData.Split(["\r\n", "\n"], StringSplitOptions.None))
                {
                    if (headerLine.Length == 0)
                    {
                        break;
                    }

                    // Header unfolding: continuation lines start with whitespace.
                    if (headerLine[0] is ' ' or '\t')
                    {
                        if (currentName is not null)
                        {
                            currentValue.Append(' ').Append(headerLine.Trim());
                        }

                        continue;
                    }

                    if (currentName is not null
                        && string.Equals(currentName, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return currentValue.ToString().Trim();
                    }

                    int colon = headerLine.IndexOf(':');
                    currentName = colon > 0 ? headerLine[..colon].Trim() : null;
                    currentValue.Clear();
                    if (colon > 0)
                    {
                        currentValue.Append(headerLine[(colon + 1)..].Trim());
                    }
                }

                return currentName is not null
                    && string.Equals(currentName, name, StringComparison.OrdinalIgnoreCase)
                        ? currentValue.ToString().Trim()
                        : string.Empty;
            }

            internal string DecodedHeader(string name) => DecodeMimeEncodedWords(HeaderValue(name));

            internal string DecodedBody()
            {
                string[] parts = RawData.Split(["\r\n\r\n", "\n\n"], 2, StringSplitOptions.None);
                string body = parts.Length == 2 ? parts[1] : string.Empty;
                string encoding = HeaderValue("Content-Transfer-Encoding");
                if (encoding.Contains("base64", StringComparison.OrdinalIgnoreCase))
                {
                    string compact = string.Concat(body.Where(character => !char.IsWhiteSpace(character)));
                    return compact.Length == 0 ? string.Empty : Encoding.UTF8.GetString(Convert.FromBase64String(compact));
                }

                if (encoding.Contains("quoted-printable", StringComparison.OrdinalIgnoreCase))
                {
                    return DecodeQuotedPrintable(body);
                }

                return body;
            }

            private static string DecodeMimeEncodedWords(string value)
            {
                var result = new StringBuilder();
                int index = 0;
                bool previousWasEncodedWord = false;
                while (index < value.Length)
                {
                    int start = value.IndexOf("=?", index, StringComparison.Ordinal);
                    if (start < 0)
                    {
                        result.Append(value[index..]);
                        break;
                    }

                    // RFC 2047: whitespace between adjacent encoded-words is ignored.
                    string between = value[index..start];
                    if (!(previousWasEncodedWord && between.Trim().Length == 0))
                    {
                        result.Append(between);
                    }

                    previousWasEncodedWord = true;
                    int end = value.IndexOf("?=", start + 2, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        result.Append(value[start..]);
                        break;
                    }

                    string[] parts = value[(start + 2)..end].Split('?');
                    if (parts.Length == 3 && string.Equals(parts[0], "utf-8", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Append(parts[1].Equals("B", StringComparison.OrdinalIgnoreCase)
                            ? Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]))
                            : Encoding.UTF8.GetString(DecodeQuotedPrintableBytes(parts[2].Replace('_', ' '))));
                    }
                    else
                    {
                        result.Append(value[start..(end + 2)]);
                    }

                    index = end + 2;
                }

                return result.ToString();
            }

            private static string DecodeQuotedPrintable(string body) =>
                Encoding.UTF8.GetString(DecodeQuotedPrintableBytes(body.Replace("=\r\n", string.Empty).Replace("=\n", string.Empty)));

            private static byte[] DecodeQuotedPrintableBytes(string value)
            {
                var bytes = new List<byte>();
                for (int index = 0; index < value.Length; index++)
                {
                    char current = value[index];
                    if (current == '=' && index + 2 < value.Length
                        && Uri.IsHexDigit(value[index + 1]) && Uri.IsHexDigit(value[index + 2]))
                    {
                        bytes.Add(Convert.ToByte(new string([value[index + 1], value[index + 2]]), 16));
                        index += 2;
                    }
                    else
                    {
                        bytes.Add((byte)current);
                    }
                }

                return bytes.ToArray();
            }
        }
    }
}
