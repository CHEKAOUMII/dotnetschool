using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Contracts.Client;

namespace Pencil2.App.Services;

/// <summary>How a failed pilot write should affect its pending operation id.</summary>
public enum PilotOperationFailureKind
{
    /// <summary>The operation id was already used for a different payload; never replay it.</summary>
    PayloadMismatch,

    /// <summary>The outcome is uncertain or still in flight; retain the id for a manual replay.</summary>
    Retryable,

    /// <summary>A definitive permanent failure; the server abandoned the claim.</summary>
    Permanent,
}

/// <summary>
/// Coordinates <c>X-Operation-Id</c> stability and safe bounded retries for idempotent
/// server writes. Reuses the same <c>OperationId</c> across transient/ambiguous failures
/// when the payload and academic scope are unchanged, and rotates it when the payload changes.
/// </summary>
public sealed class PilotIdempotentOperationRunner
{
    // A UI checkpoint owns its immutable request across manual retries. Propagate its
    // id through the existing service stack only for this async flow and route.
    private static readonly AsyncLocal<(string Route, string Id)?> Checkpoint = new();

    internal static async Task<TResult> SendCheckpointAsync<TResult>(
        string route, string id, Func<Task<TResult>> send)
    {
        var previous = Checkpoint.Value;
        Checkpoint.Value = (route, id);
        try { return await send().ConfigureAwait(false); }
        finally { Checkpoint.Value = previous; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<string, PendingOperation> _pendingByKey = new(StringComparer.Ordinal);
    private readonly int _maxTransientRetries;
    private readonly TimeSpan _retryDelay;
    private readonly TimeProvider _clock;
    private readonly Func<string> _newOperationId;

    public PilotIdempotentOperationRunner(
        int maxTransientRetries = 2,
        TimeSpan? retryDelay = null,
        TimeProvider? clock = null,
        Func<string>? newOperationId = null)
    {
        _maxTransientRetries = Math.Clamp(maxTransientRetries, 0, 5);
        _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(250);
        _clock = clock ?? TimeProvider.System;
        _newOperationId = newOperationId ?? (() => Guid.NewGuid().ToString("N"));
    }

    public Task<TResponse> ExecuteAsync<TPayload, TResponse>(
        string operationKey,
        string cycleCode,
        string schoolYear,
        TPayload payload,
        Func<string, CancellationToken, Task<TResponse>> sendAsync,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sendAsync);
        return ExecuteCoreAsync(operationKey, cycleCode, schoolYear, payload,
            (pending, token) => sendAsync(pending.OperationId, token), ct);
    }

    internal Task<TResponse> ExecutePreparedAsync<TPayload, TCommand, TResponse>(
        string operationKey, string cycleCode, string schoolYear, TPayload payload,
        Func<CancellationToken, Task<TCommand>> prepareAsync,
        Func<TCommand, string, CancellationToken, Task<TResponse>> sendAsync, CancellationToken ct)
        where TCommand : class => ExecuteCoreAsync(operationKey, cycleCode, schoolYear, payload,
            async (pending, token) =>
            {
                TCommand command = await pending.PrepareOnceAsync(prepareAsync, token).ConfigureAwait(false);
                return await sendAsync(command, pending.OperationId, token).ConfigureAwait(false);
            }, ct);

    private async Task<TResponse> ExecuteCoreAsync<TPayload, TResponse>(
        string operationKey, string cycleCode, string schoolYear, TPayload payload,
        Func<PendingOperation, CancellationToken, Task<TResponse>> sendAsync, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationKey);

        if (Checkpoint.Value is { } checkpoint && checkpoint.Route == operationKey)
        {
            // Never automatically replay an interactive checkpoint after a transport failure.
            ct.ThrowIfCancellationRequested();
            return await sendAsync(new PendingOperation(string.Empty, checkpoint.Id), ct).ConfigureAwait(false);
        }

        string fingerprint = ComputeFingerprint(operationKey, cycleCode, schoolYear, payload);
        PendingOperation pending = GetOrRotateOperation(operationKey, fingerprint);

        int attempt = 0;
        async Task<bool> CanRetryAsync()
        {
            if (attempt >= _maxTransientRetries)
            {
                return false;
            }

            attempt++;
            await DelayAsync(ct).ConfigureAwait(false);
            // A session reset, a replacement operation or a mutable form can invalidate
            // the captured send delegate while the transport is unavailable.
            return _pendingByKey.TryGetValue(operationKey, out var current)
                && ReferenceEquals(current, pending)
                && ComputeFingerprint(operationKey, cycleCode, schoolYear, payload) == fingerprint;
        }

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                TResponse response = await sendAsync(pending, ct).ConfigureAwait(false);
                _pendingByKey.TryRemove(new KeyValuePair<string, PendingOperation>(operationKey, pending));
                return response;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Preserve operationId in case the server committed before cancellation/timeout.
                throw;
            }
            catch (Pencil2ApiException apiEx)
            {
                if (IsPayloadMismatch(apiEx))
                {
                    _pendingByKey.TryRemove(new KeyValuePair<string, PendingOperation>(operationKey, pending));
                    throw;
                }

                if (IsRetryableApiException(apiEx))
                {
                    if (await CanRetryAsync().ConfigureAwait(false))
                    {
                        continue;
                    }

                    // Keep operationId so a subsequent manual retry by the operator replays cleanly.
                    throw;
                }

                // Permanent validation/business/auth failure (400/401/403/422/etc.):
                // server abandoned the idempotency claim; clear so next edit/attempt gets a clean ID.
                _pendingByKey.TryRemove(new KeyValuePair<string, PendingOperation>(operationKey, pending));
                throw;
            }
            catch (Exception ex) when (IsTransientTransportException(ex, ct))
            {
                if (await CanRetryAsync().ConfigureAwait(false))
                {
                    continue;
                }

                // Keep operationId so a manual retry after network recovery replays without double-applying.
                throw;
            }
        }
    }

    public string? PeekPendingOperationId(string operationKey) =>
        _pendingByKey.TryGetValue(operationKey, out PendingOperation? pending)
            ? pending.OperationId
            : null;

    public void Clear(string operationKey) =>
        _pendingByKey.TryRemove(operationKey, out _);

    internal void ResetSession() => _pendingByKey.Clear();

    internal static string ComputeFingerprint<TPayload>(
        string operationKey,
        string cycleCode,
        string schoolYear,
        TPayload payload)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Operation = operationKey.Trim(),
            CycleCode = cycleCode?.Trim() ?? string.Empty,
            SchoolYear = schoolYear?.Trim() ?? string.Empty,
            Payload = payload,
        }, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private PendingOperation GetOrRotateOperation(string operationKey, string fingerprint)
    {
        while (true)
        {
            if (_pendingByKey.TryGetValue(operationKey, out PendingOperation? existing))
            {
                if (string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
                {
                    return existing;
                }

                PendingOperation rotated = new(fingerprint, _newOperationId());
                if (_pendingByKey.TryUpdate(operationKey, rotated, existing))
                {
                    return rotated;
                }

                continue;
            }

            PendingOperation created = new(fingerprint, _newOperationId());
            if (_pendingByKey.TryAdd(operationKey, created))
            {
                return created;
            }
        }
    }

    private static bool IsPayloadMismatch(Pencil2ApiException apiEx) =>
        ClassifyApiException(apiEx) == PilotOperationFailureKind.PayloadMismatch;

    private static bool IsRetryableApiException(Pencil2ApiException apiEx) =>
        ClassifyApiException(apiEx) == PilotOperationFailureKind.Retryable;

    /// <summary>
    /// Shared classification for pilot write failures. Desktop import screens
    /// that call a gateway directly (outside <see cref="ExecuteAsync"/>) use
    /// the same rules to decide whether a pending operation id is retained
    /// for a replay, cleared because the id was reused for a different
    /// payload, or cleared after a definitive permanent failure.
    /// </summary>
    internal static PilotOperationFailureKind ClassifyApiException(Pencil2ApiException apiEx)
    {
        ArgumentNullException.ThrowIfNull(apiEx);

        if (apiEx.StatusCode == HttpStatusCode.Conflict
            && string.Equals(apiEx.ErrorCode, "OPERATION_ID_PAYLOAD_MISMATCH", StringComparison.OrdinalIgnoreCase))
        {
            return PilotOperationFailureKind.PayloadMismatch;
        }

        // A 2xx response with a JSON null may follow a committed write. Keep its operation ID.
        if (((int)apiEx.StatusCode is >= 200 and < 300 && apiEx.ErrorCode == "EMPTY_RESPONSE")
            || (int)apiEx.StatusCode is >= 500 and < 600
            || apiEx.StatusCode == HttpStatusCode.RequestTimeout
            || (apiEx.StatusCode == HttpStatusCode.Conflict
                && string.Equals(apiEx.ErrorCode, "OPERATION_IN_FLIGHT", StringComparison.OrdinalIgnoreCase))
            || string.Equals(apiEx.ErrorCode, "DB_BUSY", StringComparison.OrdinalIgnoreCase))
        {
            return PilotOperationFailureKind.Retryable;
        }

        return PilotOperationFailureKind.Permanent;
    }

    internal static bool IsTransientTransportException(Exception ex, bool callerCancelled) =>
        ex is HttpRequestException
        || (ex is TaskCanceledException && !callerCancelled)
        || ex is TimeoutException;

    /// <summary>
    /// The server outcome is not known, so the pending operation id must stay with the original payload.
    /// A JSON null success body stays in this group via <c>EMPTY_RESPONSE</c>.
    /// </summary>
    internal static bool IsUnresolvedOutcome(Exception ex, bool callerCancelled)
    {
        ArgumentNullException.ThrowIfNull(ex);
        if (ex is OperationCanceledException)
        {
            return true;
        }

        if (ex is JsonException)
        {
            return true;
        }

        if (ex is Pencil2ApiException apiEx)
        {
            return ClassifyApiException(apiEx) == PilotOperationFailureKind.Retryable;
        }

        return IsTransientTransportException(ex, callerCancelled);
    }

    private static bool IsTransientTransportException(Exception ex, CancellationToken callerCt) =>
        IsTransientTransportException(ex, callerCt.IsCancellationRequested);

    private async Task DelayAsync(CancellationToken ct)
    {
        if (_retryDelay <= TimeSpan.Zero)
        {
            return;
        }

        await Task.Delay(_retryDelay, _clock, ct).ConfigureAwait(false);
    }

    private sealed class PendingOperation(string fingerprint, string operationId)
    {
        private readonly object _sync = new();
        private Task<object>? _preparation;

        public string Fingerprint { get; } = fingerprint;
        public string OperationId { get; } = operationId;

        public async Task<TCommand> PrepareOnceAsync<TCommand>(
            Func<CancellationToken, Task<TCommand>> prepareAsync, CancellationToken ct) where TCommand : class
        {
            Task<object> preparation;
            lock (_sync)
            {
                if (_preparation is null || _preparation.IsCanceled || _preparation.IsFaulted)
                {
                    _preparation = PrepareAsync();
                }

                preparation = _preparation;
            }

            return (TCommand)await preparation.WaitAsync(ct).ConfigureAwait(false);

            async Task<object> PrepareAsync() => await prepareAsync(ct).ConfigureAwait(false);
        }
    }
}
