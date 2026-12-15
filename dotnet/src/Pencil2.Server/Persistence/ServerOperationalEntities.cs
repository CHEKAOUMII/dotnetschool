namespace Pencil2.Server.Persistence;

/// <summary>Durable opaque session row keyed by SHA-256 hex digest of the bearer token.</summary>
public sealed class ServerSessionRow
{
    public string TokenHash { get; set; } = string.Empty;
    public long UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string Role { get; set; } = string.Empty;
    public string AllowedCyclesJson { get; set; } = "[]";
    public long LoginGeneration { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string AbsoluteExpiresAtUtc { get; set; } = string.Empty;
    public string SlidingExpiresAtUtc { get; set; } = string.Empty;

    /// <summary>Tenant bound at issuance (multi-school mode); null in single-school mode.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>Registry access generation bound at issuance (multi-school mode); null otherwise.</summary>
    public long? AccessGeneration { get; set; }
}

/// <summary>
/// One-use, short-lived password-change reference row keyed by SHA-256 hex digest of
/// the opaque reference. Bound to one tenant and one account; consumed atomically with
/// the password change inside the same unit of work.
/// </summary>
public sealed class ServerPasswordChangeReferenceRow
{
    public string ReferenceHash { get; set; } = string.Empty;
    public Guid TenantId { get; set; }
    public long UserId { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string ExpiresAtUtc { get; set; } = string.Empty;
    public string? ConsumedAtUtc { get; set; }
}

/// <summary>Per-user login generation and minimum valid generation for O(1) bulk session revocation.</summary>
public sealed class ServerUserSessionGenerationRow
{
    public long UserId { get; set; }
    public long LatestGeneration { get; set; }
    public long MinValidGeneration { get; set; }
    public string UpdatedAtUtc { get; set; } = string.Empty;
}

/// <summary>Durable idempotency record keyed by (UserId, RouteKey, OperationId).</summary>
public sealed class ServerIdempotencyRow
{
    public long UserId { get; set; }
    public string RouteKey { get; set; } = string.Empty;
    public string OperationId { get; set; } = string.Empty;
    public string RequestHash { get; set; } = string.Empty;
    public bool IsInFlight { get; set; }
    public int StatusCode { get; set; }
    public string ContentType { get; set; } = string.Empty;
    public string ResponseBodyJson { get; set; } = string.Empty;
    public string RecordedAtUtc { get; set; } = string.Empty;
}

/// <summary>Durable singleton configuration version counter for X-Config-Version cache invalidation.</summary>
public sealed class ServerConfigStateRow
{
    public int Id { get; set; }
    public long Version { get; set; }
    public string UpdatedAtUtc { get; set; } = string.Empty;
}

/// <summary>
/// ADR-0002 PostgreSQL Addendum durable import execution lease with heartbeat and monotonic fencing token.
/// </summary>
public sealed class ServerImportLeaseRow
{
    public string LeaseId { get; set; } = string.Empty;
    public long AttemptId { get; set; }
    public long FencingToken { get; set; }
    public long ActorUserId { get; set; }
    public string CycleCode { get; set; } = string.Empty;
    public string SchoolYear { get; set; } = string.Empty;
    public string TargetKind { get; set; } = string.Empty;
    public string Status { get; set; } = "Active";
    public string AcquiredAtUtc { get; set; } = string.Empty;
    public string LastHeartbeatAtUtc { get; set; } = string.Empty;
    public string ExpiresAtUtc { get; set; } = string.Empty;
    public string? ReleasedAtUtc { get; set; }
}

/// <summary>
/// Monotonic fencing counter per import attempt so recovery can fence out stalled executors
/// before marking an attempt Interrupted (ADR-0002 Addendum).
/// </summary>
public sealed class ServerImportAttemptFenceRow
{
    public long AttemptId { get; set; }
    public long HighestFencingToken { get; set; }
    public bool MarkedInterrupted { get; set; }
    public string UpdatedAtUtc { get; set; } = string.Empty;
}

/// <summary>
/// ADR-0002 Addendum server-side staged upload metadata bound to actor, session, and destination context.
/// </summary>
public sealed class ServerStagedUploadRow
{
    public string UploadId { get; set; } = string.Empty;
    public long ActorUserId { get; set; }
    public string SessionTokenHash { get; set; } = string.Empty;
    public string CycleCode { get; set; } = string.Empty;
    public string SchoolYear { get; set; } = string.Empty;
    public string TargetKind { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public string ContentSha256 { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string StorageRelativePath { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string ExpiresAtUtc { get; set; } = string.Empty;
    public bool Consumed { get; set; }
}
