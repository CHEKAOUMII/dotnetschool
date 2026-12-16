// Real opt-in SMTP delivery of director contact codes (stage 03) and
// threshold notifications (stages 09/15): the SMTP sibling of the HTTPS
// gateway in DirectorDeliveryGateway.cs.
//
// Security invariants (mirroring the gateway):
//   * TLS is always on in the production client factory; there is no
//     configuration that disables it (see
//     DirectorDeliverySmtpClientFactory and options IsConfigured).
//   * Credentials come only from the environment (captured into options
//     at registration) and are used solely as the SMTP AUTH credential.
//   * Nothing is logged here at all: no recipient, code, credential,
//     host response body or server reply ever reaches an exception
//     message. Failures surface as the ports' existing sanitized
//     unavailable exceptions, exactly like the gateway.
//   * A contact that is not a bare e-mail address (e.g. a phone number
//     for SMS) is undeliverable over SMTP and fails closed instead of
//     being silently dropped or misrouted.
//   * Every message carries an X-Idempotency-Key header (the same stable
//     key the gateway sends) so a receiving relay/operator can dedup
//     at-least-once retries; SMTP itself offers no dedup guarantee.
//
// Test seam: IDirectorSmtpClientFactory is internal. The production
// registration always passes DirectorSmtpClientFactory (TLS on). Tests
// (InternalsVisibleTo) may substitute a loopback factory with TLS off
// talking to a disposable local sink; no production code path accepts
// that substitution -- DirectorLicenseHost never supplies a factory.
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Sanitized SMTP failure: carries no host, reply, contact, code or credential.</summary>
internal sealed class DirectorDeliverySmtpException : Exception
{
    internal DirectorDeliverySmtpException()
        : base("SMTP delivery request failed.")
    {
    }
}

/// <summary>
/// Creates the <see cref="SmtpClient"/> a send runs on. Internal seam:
/// the production implementation is the only one registration wires by
/// default and it always enables TLS. Test doubles live in the test
/// project only and must never be reachable from production config.
/// </summary>
internal interface IDirectorSmtpClientFactory
{
    SmtpClient Create(DirectorDeliverySmtpOptions options);
}

/// <summary>Production factory: network delivery, environment credentials, TLS always enabled.</summary>
internal sealed class DirectorSmtpClientFactory : IDirectorSmtpClientFactory
{
    public SmtpClient Create(DirectorDeliverySmtpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsConfigured)
        {
            throw new ArgumentException("SMTP options are not configured.", nameof(options));
        }

        return new SmtpClient(options.Host, options.Port)
        {
            DeliveryMethod = SmtpDeliveryMethod.Network,
            // Mandatory: hardcoded on, independent of configuration.
            // Options refuses to be configured at all when TLS was
            // explicitly disabled, so this can never downgrade.
            EnableSsl = true,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(options.Username, options.Password),
            Timeout = (int)options.Timeout.TotalMilliseconds,
        };
    }
}

/// <summary>
/// Shared SMTP send core for both delivery ports. One client per send
/// from the injected factory; a linked timeout from the options bounds
/// the whole dialogue; caller cancellation propagates untouched.
/// </summary>
internal sealed class DirectorDeliverySmtpMailer
{
    private readonly IDirectorSmtpClientFactory _clientFactory;
    private readonly DirectorDeliverySmtpOptions _options;

    internal DirectorDeliverySmtpMailer(
        IDirectorSmtpClientFactory clientFactory, DirectorDeliverySmtpOptions options)
    {
        ArgumentNullException.ThrowIfNull(clientFactory);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsConfigured)
        {
            throw new ArgumentException("SMTP options are not configured.", nameof(options));
        }

        _clientFactory = clientFactory;
        _options = options;
    }

    internal async Task SendAsync(string toAddress, DirectorDeliverySmtpEmail email, string idempotencyKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(email);
        ct.ThrowIfCancellationRequested();

        using var message = new MailMessage
        {
            From = new MailAddress(
                _options.FromAddress!,
                string.IsNullOrEmpty(_options.FromName) ? null : _options.FromName),
            Subject = email.Subject,
            SubjectEncoding = Encoding.UTF8,
            Body = email.Body,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false,
        };
        message.To.Add(new MailAddress(toAddress));
        // Stable per logical message, mirroring the gateway header, so
        // relays/operators can dedup retries. Carries no personal data.
        message.Headers["X-Idempotency-Key"] = idempotencyKey;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_options.Timeout);
        SmtpClient? client = null;
        try
        {
            client = _clientFactory.Create(_options);
            await client.SendMailAsync(message, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // caller cancellation: propagate untouched
        }
        catch (Exception ex) when (ex is OperationCanceledException or SmtpException
            or InvalidOperationException or IOException or System.Net.Sockets.SocketException
            or ArgumentException or FormatException)
        {
            // OCE here is the options timeout (linked token), not the
            // caller's. The sanitized exception drops the inner error:
            // SMTP/Socket messages can echo server replies or hosts.
            throw new DirectorDeliverySmtpException();
        }
        finally
        {
            client?.Dispose();
        }
    }
}

/// <summary>
/// Stage 03 port (<see cref="IDirectorContactDelivery"/>): e-mails one-time
/// codes. Every non-cancellation failure becomes
/// <see cref="DirectorIdentityDeliveryUnavailableException"/> because the
/// identity service invalidates the just-issued challenge only on that
/// type. The idempotency key hashes (purpose|contact|code), stable per
/// logical message exactly like the gateway.
/// </summary>
internal sealed class DirectorContactSmtpDelivery : IDirectorContactDelivery
{
    private readonly DirectorDeliverySmtpMailer _mailer;

    internal DirectorContactSmtpDelivery(
        IDirectorSmtpClientFactory clientFactory, DirectorDeliverySmtpOptions options)
        : this(new DirectorDeliverySmtpMailer(clientFactory, options))
    {
    }

    internal DirectorContactSmtpDelivery(DirectorDeliverySmtpMailer mailer)
    {
        ArgumentNullException.ThrowIfNull(mailer);
        _mailer = mailer;
    }

    public async Task DeliverCodeAsync(string contact, string code, string purpose, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(contact)
            || string.IsNullOrWhiteSpace(code)
            || string.IsNullOrWhiteSpace(purpose)
            || !DirectorDeliverySmtpOptions.IsValidBareAddress(contact.Trim())
            || !DirectorDeliverySmtpTemplates.TryCreateForCode(purpose, code, out DirectorDeliverySmtpEmail email))
        {
            throw new DirectorIdentityDeliveryUnavailableException();
        }

        string idempotencyKey =
            "contact-code:" + purpose + ":" + StableHashHex(purpose + "|" + contact.Trim() + "|" + code.Trim());
        try
        {
            await _mailer.SendAsync(contact.Trim(), email, idempotencyKey, ct).ConfigureAwait(false);
        }
        catch (DirectorDeliverySmtpException)
        {
            throw new DirectorIdentityDeliveryUnavailableException();
        }
    }

    private static string StableHashHex(string material) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
}

/// <summary>
/// Stage 09/15 port (<see cref="IDirectorNotificationSender"/>): e-mails
/// one planned outbox notification to the recipient's resolved contact.
/// The stable outbox dedup key rides as X-Idempotency-Key on every retry.
/// Failures become <see cref="DirectorNotificationDeliveryUnavailableException"/>
/// so the delivery service retries/dead-letters instead of pretending success.
/// </summary>
internal sealed class DirectorNotificationSmtpSender : IDirectorNotificationSender
{
    private readonly DirectorDeliverySmtpMailer _mailer;
    private readonly Func<Guid, CancellationToken, Task<string?>> _contactResolver;

    internal DirectorNotificationSmtpSender(
        IDirectorSmtpClientFactory clientFactory,
        DirectorDeliverySmtpOptions options,
        Func<Guid, CancellationToken, Task<string?>> contactResolver)
        : this(new DirectorDeliverySmtpMailer(clientFactory, options), contactResolver)
    {
    }

    internal DirectorNotificationSmtpSender(
        DirectorDeliverySmtpMailer mailer,
        Func<Guid, CancellationToken, Task<string?>> contactResolver)
    {
        ArgumentNullException.ThrowIfNull(mailer);
        ArgumentNullException.ThrowIfNull(contactResolver);
        _mailer = mailer;
        _contactResolver = contactResolver;
    }

    public async Task SendAsync(DirectorNotificationMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();
        if (message.RecipientId == Guid.Empty
            || string.IsNullOrWhiteSpace(message.DedupKey)
            || DirectorDeliverySmtpOptions.ContainsCrLf(message.DedupKey)
            || !DirectorDeliverySmtpTemplates.TryCreateForNotification(message, out DirectorDeliverySmtpEmail email))
        {
            throw new DirectorNotificationDeliveryUnavailableException();
        }

        string? contact;
        try
        {
            contact = await _contactResolver(message.RecipientId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new DirectorNotificationDeliveryUnavailableException();
        }

        if (string.IsNullOrWhiteSpace(contact) || !DirectorDeliverySmtpOptions.IsValidBareAddress(contact.Trim()))
        {
            throw new DirectorNotificationDeliveryUnavailableException();
        }

        try
        {
            await _mailer.SendAsync(contact.Trim(), email, message.DedupKey, ct).ConfigureAwait(false);
        }
        catch (DirectorDeliverySmtpException)
        {
            throw new DirectorNotificationDeliveryUnavailableException();
        }
    }
}
