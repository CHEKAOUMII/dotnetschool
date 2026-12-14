namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>
/// Isolated, not activated: in-memory, thread-safe invitation state machine for
/// batch 14 rehearsal (spec §5.1, parallel-acceptance P14-I01–I06). It models
/// the registry-side reservation/consume contract — one atomic reservation per
/// invitation, single use, resume by the same operation id after interruption,
/// rejection of a different operation id — without any database, account
/// creation or HTTP wiring. Expiry gates both reservation and consumption, so
/// an expired start can never open a school. Production wiring (limited
/// activation role, school-database account trace, D06 channel) is out of scope.
/// </summary>
public sealed class IsolatedInvitationStateService
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, IsolatedInvitationRecord> _currentByTenant = [];
    private readonly Dictionary<Guid, IsolatedInvitationRecord> _byInvitationId = [];

    /// <summary>
    /// Issues a new invitation, immediately superseding any outstanding
    /// (issued or reserved) predecessor for the same school.
    /// </summary>
    public IsolatedInvitationIssuance Issue(
        Guid tenantId,
        string schoolCode,
        string schoolDisplayName,
        string delegatorReference,
        string purpose,
        DateTimeOffset nowUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant id is required.", nameof(tenantId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(schoolCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(delegatorReference);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        byte[] tokenBytes = IsolatedInvitationTokenFingerprint.GenerateTokenBytes();
        string tokenText = IsolatedInvitationTokenFingerprint.EncodeTokenText(tokenBytes);
        string fingerprintHex = IsolatedInvitationTokenFingerprint.ComputeFingerprintHex(tokenBytes);
        var record = new IsolatedInvitationRecord(
            Guid.NewGuid(),
            tenantId,
            schoolCode,
            schoolDisplayName,
            delegatorReference,
            purpose,
            fingerprintHex,
            nowUtc,
            IsolatedInvitationTokenFingerprint.ComputeExpiresAtUtc(nowUtc));

        lock (_gate)
        {
            if (_currentByTenant.TryGetValue(tenantId, out IsolatedInvitationRecord? previous)
                && previous.Status is IsolatedInvitationStatus.Issued or IsolatedInvitationStatus.Reserved)
            {
                IsolatedInvitationRecord superseded = previous with
                {
                    Status = IsolatedInvitationStatus.Superseded,
                    HasUnresolvedRevocationConflict = previous.Status == IsolatedInvitationStatus.Reserved
                        || previous.HasUnresolvedRevocationConflict,
                };
                _byInvitationId[previous.InvitationId] = superseded;
            }

            _currentByTenant[tenantId] = record;
            _byInvitationId[record.InvitationId] = record;
        }

        return new IsolatedInvitationIssuance(record, tokenText);
    }

    /// <summary>
    /// Identity preview before any account exists: a valid, still-issued token
    /// reveals only the target school identity. Preview never reserves or consumes.
    /// </summary>
    public IsolatedInvitationPreviewResult TryPreview(
        Guid tenantId,
        string? candidateTokenText,
        DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (!_currentByTenant.TryGetValue(tenantId, out IsolatedInvitationRecord? current)
                || current.Status != IsolatedInvitationStatus.Issued
                || current.IsExpiredAt(nowUtc)
                || current.HasUnresolvedRevocationConflict
                || !current.MatchesCandidateToken(candidateTokenText))
            {
                return IsolatedInvitationPreviewResult.Invalid;
            }

            return new IsolatedInvitationPreviewResult(
                true,
                new IsolatedInvitationPreview(
                    current.TenantId,
                    current.SchoolCode,
                    current.SchoolDisplayName,
                    current.InvitationId,
                    current.ExpiresAtUtc));
        }
    }

    /// <summary>
    /// Atomically reserves the invitation for one operation. Repeating the call
    /// with the same operation id (the resume path after an interruption) is
    /// idempotent and changes nothing; any other operation id is rejected while
    /// the first reservation stands.
    /// </summary>
    public IsolatedInvitationReserveOutcome TryReserve(
        Guid tenantId,
        string? candidateTokenText,
        string operationId,
        DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        string operation = operationId.Trim();

        lock (_gate)
        {
            if (!_currentByTenant.TryGetValue(tenantId, out IsolatedInvitationRecord? current)
                || HasUnresolvedConflictLocked(tenantId)
                || current.IsExpiredAt(nowUtc)
                || !current.MatchesCandidateToken(candidateTokenText))
            {
                return IsolatedInvitationReserveOutcome.Rejected;
            }

            switch (current.Status)
            {
                case IsolatedInvitationStatus.Issued:
                    Store(current with
                    {
                        Status = IsolatedInvitationStatus.Reserved,
                        ReservationOperationId = operation,
                        ReservedAtUtc = nowUtc,
                    });
                    return IsolatedInvitationReserveOutcome.Reserved;
                case IsolatedInvitationStatus.Reserved:
                    return string.Equals(current.ReservationOperationId, operation, StringComparison.Ordinal)
                        ? IsolatedInvitationReserveOutcome.AlreadyReservedBySameOperation
                        : IsolatedInvitationReserveOutcome.Rejected;
                case IsolatedInvitationStatus.Consumed:
                    return string.Equals(current.ConsumedOperationId, operation, StringComparison.Ordinal)
                        ? IsolatedInvitationReserveOutcome.AlreadyConsumedBySameOperation
                        : IsolatedInvitationReserveOutcome.Rejected;
                default:
                    return IsolatedInvitationReserveOutcome.Rejected;
            }
        }
    }

    /// <summary>
    /// Consumes the reservation once the caller presents the trace of the account
    /// created inside the school database for the same operation. Repeating the
    /// confirmation with the same operation and trace is idempotent — no second
    /// account, no password reset (the service owns neither).
    /// </summary>
    public IsolatedInvitationConsumeOutcome ConfirmAccountCreatedAndConsume(
        Guid tenantId,
        string? candidateTokenText,
        string operationId,
        string accountCreationTraceId,
        DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountCreationTraceId);
        string operation = operationId.Trim();
        string trace = accountCreationTraceId.Trim();

        lock (_gate)
        {
            if (!_currentByTenant.TryGetValue(tenantId, out IsolatedInvitationRecord? current)
                || HasUnresolvedConflictLocked(tenantId)
                || current.IsExpiredAt(nowUtc)
                || !current.MatchesCandidateToken(candidateTokenText))
            {
                return IsolatedInvitationConsumeOutcome.Rejected;
            }

            switch (current.Status)
            {
                case IsolatedInvitationStatus.Reserved
                    when string.Equals(current.ReservationOperationId, operation, StringComparison.Ordinal):
                    Store(current with
                    {
                        Status = IsolatedInvitationStatus.Consumed,
                        ConsumedOperationId = operation,
                        ConsumedAtUtc = nowUtc,
                        AccountCreationTraceId = trace,
                    });
                    return IsolatedInvitationConsumeOutcome.Consumed;
                case IsolatedInvitationStatus.Consumed
                    when string.Equals(current.ConsumedOperationId, operation, StringComparison.Ordinal)
                        && string.Equals(current.AccountCreationTraceId, trace, StringComparison.Ordinal):
                    return IsolatedInvitationConsumeOutcome.AlreadyConsumedBySameOperation;
                default:
                    return IsolatedInvitationConsumeOutcome.Rejected;
            }
        }
    }

    /// <summary>
    /// Revokes the current invitation. Revoking a reserved invitation leaves the
    /// school blocked (unresolved conflict) until the delegation outcome is
    /// recorded — it never silently opens or strands the pending operation.
    /// </summary>
    public IsolatedInvitationRevokeOutcome Revoke(Guid tenantId, DateTimeOffset nowUtc)
    {
        _ = nowUtc;
        lock (_gate)
        {
            if (!_currentByTenant.TryGetValue(tenantId, out IsolatedInvitationRecord? current))
            {
                return IsolatedInvitationRevokeOutcome.Rejected;
            }

            switch (current.Status)
            {
                case IsolatedInvitationStatus.Issued:
                    Store(current with { Status = IsolatedInvitationStatus.Revoked });
                    return IsolatedInvitationRevokeOutcome.Revoked;
                case IsolatedInvitationStatus.Reserved:
                    Store(current with
                    {
                        Status = IsolatedInvitationStatus.Revoked,
                        HasUnresolvedRevocationConflict = true,
                    });
                    return IsolatedInvitationRevokeOutcome.RevokedWhileReservedRequiresResolution;
                case IsolatedInvitationStatus.Revoked:
                    return IsolatedInvitationRevokeOutcome.AlreadyRevoked;
                default:
                    return IsolatedInvitationRevokeOutcome.Rejected;
            }
        }
    }

    /// <summary>
    /// Records the documented resolution of a revocation/supersession conflict.
    /// The decision reference is mandatory; clearing the flag only unblocks the
    /// school for a fresh, valid invitation — it never activates anything.
    /// </summary>
    public bool ResolveRevocationConflict(
        Guid tenantId,
        string delegationDecisionReference,
        DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(delegationDecisionReference);
        _ = nowUtc;

        lock (_gate)
        {
            bool resolvedAny = false;
            foreach (IsolatedInvitationRecord record in _byInvitationId.Values.ToArray())
            {
                if (record.TenantId == tenantId && record.HasUnresolvedRevocationConflict)
                {
                    Store(record with { HasUnresolvedRevocationConflict = false });
                    resolvedAny = true;
                }
            }

            return resolvedAny;
        }
    }

    public bool IsSchoolBlockedByUnresolvedConflict(Guid tenantId)
    {
        lock (_gate)
        {
            return HasUnresolvedConflictLocked(tenantId);
        }
    }

    public IsolatedInvitationRecord? GetCurrentSnapshot(Guid tenantId)
    {
        lock (_gate)
        {
            return _currentByTenant.TryGetValue(tenantId, out IsolatedInvitationRecord? current)
                ? current
                : null;
        }
    }

    public IsolatedInvitationRecord? GetSnapshot(Guid invitationId)
    {
        lock (_gate)
        {
            return _byInvitationId.TryGetValue(invitationId, out IsolatedInvitationRecord? record)
                ? record
                : null;
        }
    }

    private void Store(IsolatedInvitationRecord record)
    {
        _byInvitationId[record.InvitationId] = record;
        if (_currentByTenant.TryGetValue(record.TenantId, out IsolatedInvitationRecord? current)
            && current.InvitationId == record.InvitationId)
        {
            _currentByTenant[record.TenantId] = record;
        }
    }

    private bool HasUnresolvedConflictLocked(Guid tenantId) =>
        _byInvitationId.Values.Any(record =>
            record.TenantId == tenantId && record.HasUnresolvedRevocationConflict);
}
