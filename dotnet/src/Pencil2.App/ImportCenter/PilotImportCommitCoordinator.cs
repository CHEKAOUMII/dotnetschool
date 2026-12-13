using Pencil2.App.Services;
using Pencil2.Contracts.Client;

namespace Pencil2.App.ImportCenter;

/// <summary>What a pilot commit failure means for the pending operation id.</summary>
public enum PilotCommitFailureDisposition
{
    /// <summary>Keep the operation id and stage identity; the outcome is unknown.</summary>
    RetainedUncertain,

    /// <summary>Clear the operation id: it was reused for a different payload server-side.</summary>
    ClearedPayloadMismatch,

    /// <summary>Clear the operation id: the server reached a definitive outcome.</summary>
    ClearedDefinitive,
}

/// <summary>
/// Keeps the operation ID for manual retries of an unchanged staged request.
/// </summary>
public sealed class PilotImportCommitCoordinator
{
    private string? _operationId;
    private string? _fingerprint;

    public bool HasPendingOperation => _operationId is not null;

    /// <summary>The retained operation id, when one is pending a possible replay.</summary>
    public string? PendingOperationId => _operationId;

    /// <summary>
    /// True while the last attempt ended without durable evidence of its
    /// outcome (transport failure, in-flight operation, or an undecided
    /// server outcome). A manual retry replays the same operation id; the
    /// screen must not start a different import automatically.
    /// </summary>
    public bool IsOutcomeUncertain { get; private set; }

    /// <summary>
    /// Returns the pending operation id for <paramref name="fingerprint"/>,
    /// minting a new one when there is none or the request changed. A changed
    /// fingerprint therefore never reuses an id issued for other input, a
    /// different stage, or another session scope.
    /// </summary>
    public string GetOrCreateOperationId(string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        if (_operationId is not null
            && string.Equals(_fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return _operationId;
        }

        _operationId = Guid.NewGuid().ToString("N");
        _fingerprint = fingerprint;
        IsOutcomeUncertain = false;
        return _operationId;
    }

    /// <summary>The server returned a durable outcome (success or confirmed failure).</summary>
    public void MarkDefinitiveOutcome() => ClearPending();

    /// <summary>Explicit abandonment: new preview, reset, or destination/session change.</summary>
    public void ClearPending()
    {
        _operationId = null;
        _fingerprint = null;
        IsOutcomeUncertain = false;
    }

    /// <summary>
    /// Applies a gateway failure outcome. An outcome the server could not
    /// decide (<paramref name="outcomeConfirmed"/> is false) retains the
    /// operation id and marks the outcome uncertain, exactly like a lost
    /// response after commit.
    /// </summary>
    public PilotCommitFailureDisposition ApplyFailureOutcome(bool outcomeConfirmed)
    {
        if (outcomeConfirmed)
        {
            ClearPending();
            return PilotCommitFailureDisposition.ClearedDefinitive;
        }

        IsOutcomeUncertain = true;
        return PilotCommitFailureDisposition.RetainedUncertain;
    }

    // Without an API response even caller cancellation can follow a successful
    // server commit. Only a definitive response can retire the operation ID.
    public PilotCommitFailureDisposition ApplyException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is not Pencil2ApiException apiEx)
        {
            return RetainUncertain();
        }

        return PilotIdempotentOperationRunner.ClassifyApiException(apiEx) switch
        {
            PilotOperationFailureKind.PayloadMismatch => Clear(PilotCommitFailureDisposition.ClearedPayloadMismatch),
            PilotOperationFailureKind.Retryable => RetainUncertain(),
            _ => Clear(PilotCommitFailureDisposition.ClearedDefinitive),
        };
    }

    /// <summary>Joins request identity parts into a stable fingerprint string.</summary>
    public static string Fingerprint(params string?[] parts) =>
        string.Join("\u001f", parts.Select(part => part?.Trim() ?? string.Empty));

    private PilotCommitFailureDisposition RetainUncertain()
    {
        IsOutcomeUncertain = true;
        return PilotCommitFailureDisposition.RetainedUncertain;
    }

    private PilotCommitFailureDisposition Clear(PilotCommitFailureDisposition disposition)
    {
        ClearPending();
        return disposition;
    }
}
