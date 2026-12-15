using Pencil2.Contracts;

namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>
/// One-time activation delivery payload produced from a
/// <see cref="RegistryInvitationIssuance"/>. Separates the secret-free
/// <see cref="ActivationLink"/> (which opens the desktop wizard directly on
/// the school without manual login-code typing) from the one-time
/// <see cref="PlaintextToken"/> (delivered once through the approved channel
/// and never embedded in links or logs).
/// </summary>
public sealed class OneTimeInvitationDeliveryHandoff
{
    public OneTimeInvitationDeliveryHandoff(
        Guid tenantId,
        Guid invitationId,
        string loginCodeNormalized,
        DateTimeOffset expiresAtUtc,
        string activationLink,
        string plaintextToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(invitationId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(loginCodeNormalized);
        ArgumentException.ThrowIfNullOrWhiteSpace(activationLink);
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintextToken);

        if (activationLink.Contains(plaintextToken, StringComparison.Ordinal)
            || !InvitationActivationLink.TryParse(activationLink, out ParsedInvitationActivationLink? parsed, out _)
            || parsed is null)
        {
            throw new InvalidOperationException(
                "Activation links must never embed the invitation token or any secret.");
        }

        TenantId = tenantId;
        InvitationId = invitationId;
        LoginCodeNormalized = loginCodeNormalized;
        ExpiresAtUtc = expiresAtUtc;
        ActivationLink = activationLink;
        PlaintextToken = plaintextToken;
    }

    public Guid TenantId { get; }
    public Guid InvitationId { get; }
    public string LoginCodeNormalized { get; }
    public DateTimeOffset ExpiresAtUtc { get; }

    /// <summary>Secret-free link carrying only routing code + invitation id.</summary>
    public string ActivationLink { get; }

    /// <summary>One-time secret delivered once via the approved channel. Never logged or put in links.</summary>
    public string PlaintextToken { get; }

    public override string ToString() =>
        $"OneTimeInvitationDeliveryHandoff(Invitation={InvitationId:D}, Tenant={TenantId:D}, " +
        $"LoginCode={LoginCodeNormalized}, ExpiresAtUtc={ExpiresAtUtc:O}, Link={ActivationLink}, Token=<redacted>)";
}

public static class InvitationDeliveryHandoffExtensions
{
    /// <summary>
    /// Builds a one-time delivery handoff containing a secret-free activation
    /// link (for opening the desktop wizard without typing the school code)
    /// alongside the in-memory plaintext token.
    /// </summary>
    public static OneTimeInvitationDeliveryHandoff ToOneTimeDeliveryHandoff(
        this RegistryInvitationIssuance issuance,
        Uri? baseUri = null)
    {
        ArgumentNullException.ThrowIfNull(issuance);
        string link = InvitationActivationLink.Create(
            issuance.Invitation.LoginCodeNormalized,
            issuance.Invitation.InvitationId,
            baseUri);
        return new OneTimeInvitationDeliveryHandoff(
            issuance.Invitation.TenantId,
            issuance.Invitation.InvitationId,
            issuance.Invitation.LoginCodeNormalized,
            issuance.Invitation.ExpiresAtUtc,
            link,
            issuance.PlaintextToken);
    }
}
