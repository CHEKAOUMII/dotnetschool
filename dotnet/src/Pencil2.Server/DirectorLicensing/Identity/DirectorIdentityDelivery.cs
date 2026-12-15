using System.Collections.Concurrent;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Sends a one-time contact-verification / recovery / step-up code to the
/// director's contact channel (SMS/e-mail). Implementations must never log the
/// code, the contact, or any credential. The production provider is selected
/// by the parent host once a real channel is approved; until then the
/// registered implementation fails closed (see <see cref="DirectorIdentityFailClosedDelivery"/>).
/// </summary>
internal interface IDirectorContactDelivery
{
    Task DeliverCodeAsync(string contact, string code, string purpose, CancellationToken ct);
}

/// <summary>
/// Default delivery provider: always refuses. With no approved provider wired,
/// code issuance fails with 503 and no usable challenge remains, instead of
/// silently pretending a message was sent. Production must never fall back to
/// the synthetic provider.
/// </summary>
internal sealed class DirectorIdentityFailClosedDelivery : IDirectorContactDelivery
{
    public Task DeliverCodeAsync(string contact, string code, string purpose, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        throw new DirectorIdentityDeliveryUnavailableException();
    }
}

/// <summary>
/// Test-only delivery provider: retains the last code per contact+purpose in
/// memory so synthetic tests can complete verification/recovery flows. It sends
/// nothing anywhere. The module wires it only when explicitly configured with
/// Delivery=Synthetic in a Testing/Development environment; tests may also
/// register their own instance directly. Never register it in production.
/// </summary>
internal sealed class DirectorIdentitySyntheticDelivery : IDirectorContactDelivery
{
    private readonly ConcurrentDictionary<string, string> _codes = new(StringComparer.Ordinal);

    public Task DeliverCodeAsync(string contact, string code, string purpose, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _codes[Key(contact, purpose)] = code;
        return Task.CompletedTask;
    }

    internal bool TryGetCode(string contact, string purpose, out string? code) =>
        _codes.TryGetValue(Key(contact, purpose), out code);

    internal void Clear(string contact, string purpose) =>
        _codes.TryRemove(Key(contact, purpose), out _);

    private static string Key(string contact, string purpose) => purpose + "|" + contact;
}

/// <summary>Raised when no delivery provider can send a code (fail-closed path).</summary>
internal sealed class DirectorIdentityDeliveryUnavailableException : Exception
{
    internal DirectorIdentityDeliveryUnavailableException()
        : base("Contact code delivery is unavailable.")
    {
    }
}

/// <summary>
/// Tunable quotas and lifetimes for stage 03 (implementation plan P03). Values
/// are policy, not contract: tests use the 30-day/2-device assumptions with
/// small quotas overridden through configuration
/// (<c>DirectorLicensing:Identity:*</c>, see DirectorIdentityModule).
/// </summary>
internal sealed class DirectorIdentityOptions
{
    /// <summary>Lifetime of verification, recovery and step-up codes.</summary>
    internal int CodeLifetimeMinutes { get; init; } = 10;

    /// <summary>Wrong-code attempts allowed per issued code before it is invalidated.</summary>
    internal int MaxCodeAttempts { get; init; } = 5;

    /// <summary>Lifetime of a personal (director) session token.</summary>
    internal int SessionLifetimeDays { get; init; } = 30;

    /// <summary>Maximum simultaneously active personal devices (V04: two; a third needs step-up replacement).</summary>
    internal int MaxActiveDevices { get; init; } = 2;

    internal int RegisterMaxPerHour { get; init; } = 5;
    internal int VerifyMaxPerHour { get; init; } = 20;
    internal int LoginMaxPerWindow { get; init; } = 10;
    internal int LoginWindowMinutes { get; init; } = 15;
    internal int RecoveryStartMaxPerHour { get; init; } = 5;
    internal int RecoveryCompleteMaxPerHour { get; init; } = 10;
    internal int ManualRecoveryMaxPerHour { get; init; } = 5;

    /// <summary>Code sends (verify/recovery/step-up) per contact or director per hour.</summary>
    internal int CodeSendMaxPerHour { get; init; } = 5;

    internal int DeviceRegisterMaxPerHour { get; init; } = 20;
}
