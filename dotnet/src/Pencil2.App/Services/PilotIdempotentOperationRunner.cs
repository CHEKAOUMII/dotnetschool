using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Contracts.Client;

namespace Pencil2.App.Services;

/// <summary>
/// Coordinates <c>X-Operation-Id</c> stability and safe bounded retries for idempotent
/// server writes. Reuses the same <c>OperationId</c> across transient/ambiguous failures
/// when the payload and academic scope are unchanged, and rotates it when the payload changes.
/// </summary>
public sealed class PilotIdempotentOperationRunner
{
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

        string fingerprint = ComputeFingerprint(operationKey, cycleCode, schoolYear, payload);
        PendingOperation pending = GetOrRotateOperation(operationKey, fingerprint);

        int attempt = 0;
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
                    if (attempt < _maxTransientRetries)
                    {
                        attempt++;
                        await DelayAsync(ct).ConfigureAwait(false);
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
                if (attempt < _maxTransientRetries)
                {
                    attempt++;
                    await DelayAsync(ct).ConfigureAwait(false);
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
        apiEx.StatusCode == HttpStatusCode.Conflict
        && string.Equals(apiEx.ErrorCode, "OPERATION_ID_PAYLOAD_MISMATCH", StringComparison.OrdinalIgnoreCase);

    private static bool IsRetryableApiException(Pencil2ApiException apiEx) =>
        (int)apiEx.StatusCode is >= 500 and < 600
        || apiEx.StatusCode == HttpStatusCode.RequestTimeout
        || (apiEx.StatusCode == HttpStatusCode.Conflict
            && string.Equals(apiEx.ErrorCode, "OPERATION_IN_FLIGHT", StringComparison.OrdinalIgnoreCase))
        || string.Equals(apiEx.ErrorCode, "DB_BUSY", StringComparison.OrdinalIgnoreCase);

    private static bool IsTransientTransportException(Exception ex, CancellationToken callerCt) =>
        ex is HttpRequestException
        || (ex is TaskCanceledException && !callerCt.IsCancellationRequested)
        || ex is TimeoutException;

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
