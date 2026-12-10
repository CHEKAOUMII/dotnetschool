using System.Text.Json.Serialization;

namespace Pencil2.Contracts;

/// <summary>Request to prepare a short-lived historical correction confirmation token.</summary>
public sealed record CorrectionPrepareRequest(
    string OperationName,
    string SchoolYear,
    string CycleCode,
    string CapabilityName,
    string EntityType,
    string EntityId,
    string? RelatedSection = null,
    string? InputDigest = null,
    bool SectionSpecified = false,
    [property: JsonRequired]
    string? Reason = null);

/// <summary>Issued confirmation token and expiration timestamp for a prepared correction.</summary>
public sealed record CorrectionPrepareResponse(
    string Token,
    DateTimeOffset ExpiresAtUtc);

/// <summary>Confirmed correction token and operator reason attached to guarded writes.</summary>
public sealed record ConfirmedCorrectionEnvelope(
    string Token,
    string Reason);
