// Real opt-in HTTPS JSON contact/notification gateway (stages 03/09/15).
//
// Wire contract (implemented by whatever endpoint the deployment points
// DirectorLicensing:Identity:DeliveryGatewayUrl at; no provider is chosen
// here): POST the JSON body with header "Authorization: Bearer <token>"
// (token from PENCIL2_DIRECTOR_DELIVERY_TOKEN only) and header
// "X-Idempotency-Key: <key>". The gateway MUST deduplicate on that key:
// delivery is at-least-once (outbox retries, code re-issue after a lost
// response) and the key is stable per logical message. Any 2xx means
// accepted; 3xx is NEVER followed (the production handler disables
// redirects and a redirect status from any handler is a failure); every
// other status, transport error or timeout fails closed. Response bodies
// are never read or logged, and neither are contacts, codes or the token:
// this file logs nothing at all.
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Sanitized gateway failure: carries no URL, status body, contact, code or token.</summary>
internal sealed class DirectorDeliveryGatewayException : Exception
{
    internal DirectorDeliveryGatewayException()
        : base("Delivery gateway request failed.")
    {
    }
}

/// <summary>Shared POST core for both delivery ports. One HttpClient per call comes from the factory in registration.</summary>
internal sealed class DirectorDeliveryGatewayClient
{
    private readonly HttpClient _httpClient;
    private readonly DirectorDeliveryGatewayOptions _options;

    internal DirectorDeliveryGatewayClient(HttpClient httpClient, DirectorDeliveryGatewayOptions options)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsConfigured)
        {
            throw new ArgumentException("Delivery gateway options are not configured.", nameof(options));
        }

        _httpClient = httpClient;
        _options = options;
    }

    internal async Task PostAsync<T>(T payload, string idempotencyKey, CancellationToken ct)
    {
        Uri url = _options.GatewayUrl!;
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.Token);
        request.Headers.TryAddWithoutValidation("X-Idempotency-Key", idempotencyKey);
        request.Content = JsonContent.Create(payload);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_options.Timeout);
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // caller cancellation: propagate untouched
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or InvalidOperationException)
        {
            throw new DirectorDeliveryGatewayException();
        }

        using (response)
        {
            // 3xx included: redirects are neither followed nor treated as success.
            if (!response.IsSuccessStatusCode)
            {
                throw new DirectorDeliveryGatewayException();
            }
        }
    }
}

/// <summary>
/// Stage 03 port (<see cref="IDirectorContactDelivery"/>): delivers one-time
/// codes. Every non-cancellation failure becomes
/// <see cref="DirectorIdentityDeliveryUnavailableException"/> because the
/// identity service invalidates the just-issued challenge only on that type.
/// The idempotency key hashes (purpose|contact|code) so a lost response can
/// be retried without double-sending, while the raw code/contact travel only
/// in the HTTPS body to the configured gateway.
/// </summary>
internal sealed class DirectorContactGatewayDelivery : IDirectorContactDelivery
{
    private readonly DirectorDeliveryGatewayClient _gateway;

    internal DirectorContactGatewayDelivery(HttpClient httpClient, DirectorDeliveryGatewayOptions options)
        : this(new DirectorDeliveryGatewayClient(httpClient, options))
    {
    }

    internal DirectorContactGatewayDelivery(DirectorDeliveryGatewayClient gateway)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        _gateway = gateway;
    }

    public async Task DeliverCodeAsync(string contact, string code, string purpose, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(contact) || string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(purpose))
        {
            throw new DirectorIdentityDeliveryUnavailableException();
        }

        string idempotencyKey = "contact-code:" + purpose + ":" + StableHashHex(purpose + "|" + contact + "|" + code);
        var payload = new ContactCodePayload("contact-code", contact, code, purpose, idempotencyKey);
        try
        {
            await _gateway.PostAsync(payload, idempotencyKey, ct).ConfigureAwait(false);
        }
        catch (DirectorDeliveryGatewayException)
        {
            throw new DirectorIdentityDeliveryUnavailableException();
        }
    }

    private static string StableHashHex(string material) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));

    private sealed record ContactCodePayload(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("contact")] string Contact,
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("purpose")] string Purpose,
        [property: JsonPropertyName("idempotencyKey")] string IdempotencyKey);
}

/// <summary>
/// Stage 09/15 port (<see cref="IDirectorNotificationSender"/>): delivers one
/// planned outbox notification to the recipient's resolved contact. The
/// stable outbox dedup key is the provider idempotency key on every retry.
/// Failures become <see cref="DirectorNotificationDeliveryUnavailableException"/>
/// so the delivery service retries/dead-letters instead of pretending success.
/// </summary>
internal sealed class DirectorNotificationGatewaySender : IDirectorNotificationSender
{
    private readonly DirectorDeliveryGatewayClient _gateway;
    private readonly Func<Guid, CancellationToken, Task<string?>> _contactResolver;

    internal DirectorNotificationGatewaySender(
        HttpClient httpClient,
        DirectorDeliveryGatewayOptions options,
        Func<Guid, CancellationToken, Task<string?>> contactResolver)
        : this(new DirectorDeliveryGatewayClient(httpClient, options), contactResolver)
    {
    }

    internal DirectorNotificationGatewaySender(
        DirectorDeliveryGatewayClient gateway,
        Func<Guid, CancellationToken, Task<string?>> contactResolver)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(contactResolver);
        _gateway = gateway;
        _contactResolver = contactResolver;
    }

    public async Task SendAsync(DirectorNotificationMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();
        if (message.RecipientId == Guid.Empty || string.IsNullOrWhiteSpace(message.DedupKey))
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

        if (string.IsNullOrWhiteSpace(contact))
        {
            throw new DirectorNotificationDeliveryUnavailableException();
        }

        var payload = new NotificationPayload(
            "notification",
            message.DedupKey,
            message.OutboxId,
            message.RecipientId,
            contact,
            message.Kind,
            message.SourceKind,
            message.SourceId,
            message.SourceVersion,
            message.ThresholdDays,
            message.DeadlineUtc,
            message.Attempt);
        try
        {
            await _gateway.PostAsync(payload, message.DedupKey, ct).ConfigureAwait(false);
        }
        catch (DirectorDeliveryGatewayException)
        {
            throw new DirectorNotificationDeliveryUnavailableException();
        }
    }

    private sealed record NotificationPayload(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("idempotencyKey")] string IdempotencyKey,
        [property: JsonPropertyName("outboxId")] Guid OutboxId,
        [property: JsonPropertyName("recipientId")] Guid RecipientId,
        [property: JsonPropertyName("contact")] string Contact,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("sourceKind")] string SourceKind,
        [property: JsonPropertyName("sourceId")] Guid SourceId,
        [property: JsonPropertyName("sourceVersion")] long SourceVersion,
        [property: JsonPropertyName("thresholdDays")] int ThresholdDays,
        [property: JsonPropertyName("deadlineUtc")] DateTimeOffset? DeadlineUtc,
        [property: JsonPropertyName("attempt")] int Attempt);
}
