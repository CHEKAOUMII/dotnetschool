using System.Security.Cryptography;
using System.Text.Json;

namespace Pencil2.Application.Auth;

/// <summary>
/// Canonical confirmed-correction matching shared by the correction types that adopt it
/// (grade value and grade teacher corrections first). One routine builds the canonical
/// <see cref="CorrectionOperation"/> payload digest and one routine performs the exact
/// match: session validity (actor, cycle, session stamp, capabilities — via
/// <see cref="ConfirmedCorrection.Matches"/>, which calls <see cref="ConfirmedCorrection.RequireValid"/>),
/// full operation equality (name, historical data school year, cycle, capability, target
/// entity, related section, input digest), and the trimmed reason. Independent
/// authorization, single-use lifetime, audit, persisted-effect, and transaction checks
/// stay where they are; this type only centralizes operation construction and matching.
/// </summary>
public static class ConfirmedCorrectionMatching
{
    /// <summary>
    /// Canonical input digest binding a confirmed operation to its exact payload:
    /// SHA-256 over the default JSON encoding of the payload, uppercase hex.
    /// </summary>
    public static string ComputeInputDigest<T>(T payload)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    /// <summary>
    /// Canonical operation construction: name, historical data school year, cycle,
    /// capability, and target (entity type, entity id, optional related section and
    /// input digest).
    /// </summary>
    public static CorrectionOperation BuildOperation(
        string name,
        string schoolYear,
        string cycleCode,
        Capability capability,
        string entityType,
        string entityId,
        string? relatedSection = null,
        string? inputDigest = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        return new CorrectionOperation(
            name,
            schoolYear,
            cycleCode,
            capability,
            new CorrectionTarget(
                entityType,
                entityId,
                RelatedSection: relatedSection,
                InputDigest: inputDigest));
    }

    /// <summary>
    /// Exact operation match only (no reason comparison): session validity plus full
    /// operation equality. Same semantics as <see cref="ConfirmedCorrection.Matches"/>,
    /// routed through one shared routine.
    /// </summary>
    public static bool MatchesOperation(ConfirmedCorrection confirmation, CorrectionOperation operation)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        ArgumentNullException.ThrowIfNull(operation);
        return confirmation.Matches(operation);
    }

    /// <summary>
    /// Exact match of operation AND reason (trimmed, ordinal — the same comparison the
    /// grade correction call sites performed inline).
    /// </summary>
    public static bool MatchesExactly(
        ConfirmedCorrection confirmation, CorrectionOperation operation, string? reason)
    {
        return MatchesOperation(confirmation, operation)
            && string.Equals(reason?.Trim(), confirmation.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> with <paramref name="failureMessage"/>
    /// unless the confirmation exactly matches the operation and reason.
    /// </summary>
    public static void RequireExactMatch(
        ConfirmedCorrection confirmation,
        CorrectionOperation operation,
        string? reason,
        string failureMessage)
    {
        if (!MatchesExactly(confirmation, operation, reason))
        {
            throw new InvalidOperationException(failureMessage);
        }
    }
}
