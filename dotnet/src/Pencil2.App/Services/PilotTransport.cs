using System.Net.Http;
using Pencil2.Contracts;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Pencil2.App.Services;

/// <summary>
/// Central HTTP transport for pilot (central-server) traffic: no redirects, no cookies,
/// normal platform TLS validation, plus optional SPKI certificate pinning.
/// Pins are rotation-capable: any configured pin may match, so production can ship the
/// current certificate pin together with the next/backup pin before rotating Caddy.
/// </summary>
public static class PilotTransport
{
    /// <summary>Creates a hardened handler bound to <paramref name="options"/> transport settings.</summary>
    public static HttpClientHandler CreateHandler(ServerPilotOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = (request, certificate, _, errors) =>
                request.RequestUri is { } uri && options.IsAuthorizedServerUri(uri)
                && ValidateServerCertificate(options, certificate, errors),
        };
    }

    /// <summary>Creates an <see cref="HttpClient"/> with hardened transport and the configured timeout.</summary>
    public static HttpClient CreateHttpClient(ServerPilotOptions options, Uri baseUri, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(baseUri);
        if (!baseUri.IsAbsoluteUri || !ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                baseUri.AbsoluteUri, options, out Uri? authorizedUri, out _))
        {
            throw new ArgumentException("The server address is outside the configured transport policy.", nameof(baseUri));
        }

        return new HttpClient(new PassiveReadHandler(CreateHandler(options)))
        {
            BaseAddress = authorizedUri,
            Timeout = timeout ?? TimeSpan.FromSeconds(Math.Clamp(options.RequestTimeoutSeconds, 5, 120)),
        };
    }

    private static readonly AsyncLocal<bool> Passive = new();

    internal static async Task<T> ReadPassivelyAsync<T>(Func<Task<T>> read)
    {
        bool previous = Passive.Value;
        Passive.Value = true;
        try { return await read(); }
        finally { Passive.Value = previous; }
    }

    private sealed class PassiveReadHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Passive.Value) { request.Headers.TryAddWithoutValidation(OfficeWatch.PassiveReadHeader, "1"); }
            return base.SendAsync(request, ct);
        }
    }

    /// <summary>
    /// Normal TLS must pass first (<paramref name="errors"/> must be clean); when pins are
    /// configured the certificate SPKI SHA-256 (base64) must match one of them. A non-empty
    /// pin list that contains no decodable 32-byte pin fails closed.
    /// </summary>
    public static bool ValidateServerCertificate(
        ServerPilotOptions options,
        X509Certificate2? certificate,
        SslPolicyErrors errors)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (certificate is null || errors != SslPolicyErrors.None)
        {
            return false;
        }

        IReadOnlyList<string> configuredPins = options.EffectiveCertificateSpkiPinsSha256Base64;
        if (configuredPins.Count == 0)
        {
            return true;
        }

        List<byte[]> decodedPins = [];
        foreach (string pin in configuredPins)
        {
            if (TryDecodePin(pin, out byte[]? decoded))
            {
                decodedPins.Add(decoded);
            }
        }

        if (decodedPins.Count == 0)
        {
            return false;
        }

        byte[] presentedPin = ComputeSpkiPinSha256(certificate);
        return decodedPins.Any(pin => CryptographicOperations.FixedTimeEquals(pin, presentedPin));
    }

    /// <summary>Decodes a base64 SPKI pin; only 32-byte SHA-256 digests are accepted.</summary>
    public static bool TryDecodePin(string? pin, out byte[] decoded)
    {
        decoded = [];
        if (string.IsNullOrWhiteSpace(pin))
        {
            return false;
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(pin.Trim());
            if (bytes.Length != 32)
            {
                return false;
            }

            decoded = bytes;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string ComputeSpkiPinSha256Base64(X509Certificate2 certificate) =>
        Convert.ToBase64String(ComputeSpkiPinSha256(certificate));

    /// <summary>SHA-256 over the DER SubjectPublicKeyInfo element of the certificate.</summary>
    public static byte[] ComputeSpkiPinSha256(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo());
    }
}
