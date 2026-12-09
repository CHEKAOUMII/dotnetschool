namespace Pencil2.Contracts;

/// <summary>Request payload to acquire an exclusive, fenced lease on an import attempt.</summary>
public sealed record ImportLeaseAcquireRequest(
    long AttemptId,
    string SchoolYear,
    string TargetKind,
    int LeaseDurationSeconds = 120);

/// <summary>Active lease details including the server-assigned monotonic fencing token.</summary>
public sealed record ImportLeaseResponse(
    string LeaseId,
    long AttemptId,
    long FencingToken,
    string CycleCode,
    string SchoolYear,
    string TargetKind,
    DateTimeOffset ExpiresAtUtc);

/// <summary>Request payload to renew an active import lease heartbeat.</summary>
public sealed record ImportLeaseHeartbeatRequest(
    string LeaseId,
    long FencingToken,
    int ExtensionSeconds = 120);

/// <summary>Request payload to release an active import lease cleanly.</summary>
public sealed record ImportLeaseReleaseRequest(
    string LeaseId,
    long FencingToken);

/// <summary>Metadata describing a verified, server-side staged import upload.</summary>
public sealed record ImportStagedUploadResponse(
    string UploadId,
    string OriginalFileName,
    string ContentSha256,
    long SizeBytes,
    string CycleCode,
    string SchoolYear,
    string TargetKind,
    DateTimeOffset ExpiresAtUtc);
