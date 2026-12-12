using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Data;
using Pencil2.Contracts;
using Pencil2.Server.Security;

namespace Pencil2.Server.Reliability;

/// <summary>
/// Declares the canonical idempotency operation key and required write capability for an endpoint.
/// Authorizes the active actor and academic scope BEFORE returning any cached replay.
/// </summary>
public sealed record IdempotencyMetadata(string CanonicalOperation, Capability RequiredCapability,
    IdempotencyTransactionMode TransactionMode = IdempotencyTransactionMode.AfterHandler);

public enum IdempotencyTransactionMode
{
    AfterHandler,
    Filter,
    Handler,
}

public sealed class IdempotencyEndpointFilter(
    IOperationIdempotencyStore store,
    ServerRequestContextAccessor requestContext,
    IActorProvider actorProvider,
    TimeProvider clock,
    IUnitOfWork unitOfWork) : IEndpointFilter
{
    private const int MaxOperationIdLength = 128;
    private const string JsonContentType = "application/json";

    private readonly IOperationIdempotencyStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ServerRequestContextAccessor _requestContext = requestContext ?? throw new ArgumentNullException(nameof(requestContext));
    private readonly IActorProvider _actorProvider = actorProvider ?? throw new ArgumentNullException(nameof(actorProvider));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IUnitOfWork _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));

    public ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        IdempotencyMetadata? metadata = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IdempotencyMetadata>();
        return metadata is { TransactionMode: IdempotencyTransactionMode.Filter }
            ? new ValueTask<object?>(ExecuteAtomicAsync(context, next, metadata))
            : InvokeCoreAsync(context, next, metadata);
    }

    private async Task<object?> ExecuteAtomicAsync(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next, IdempotencyMetadata metadata)
    {
        try
        {
            return await _unitOfWork.ExecuteAsync(async _ =>
            {
                object? result = await InvokeCoreAsync(context, next, metadata).ConfigureAwait(false);
                return ResolveStatusCode(result) is >= 200 and < 300 ? result : throw new RejectedWrite(result);
            }, context.HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (RejectedWrite rejected)
        {
            return rejected.Result;
        }
    }

    private async ValueTask<object?> InvokeCoreAsync(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next, IdempotencyMetadata? metadata)
    {
        HttpContext httpContext = context.HttpContext;
        HttpRequest request = httpContext.Request;

        if (!TryReadOperationId(request, out string operationId))
        {
            return Results.BadRequest(new ApiErrorResponse(
                "OPERATION_ID_REQUIRED",
                "A non-empty X-Operation-Id header (maximum 128 characters) is required.",
                "Validation",
                GetTraceId(httpContext)));
        }

        ServerRequestContext activeRequest = _requestContext.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");

        if (string.IsNullOrWhiteSpace(activeRequest.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        if (metadata is not null)
        {
            // Authorize capability BEFORE returning any cached replay so revoked roles cannot replay cached responses.
            AccessPolicy.Require(_actorProvider.Current, metadata.RequiredCapability);
        }

        long userId = activeRequest.Session.UserId;
        string routeKey = metadata?.CanonicalOperation ?? BuildFallbackRouteKey(request);
        string requestHash = await ComputeRequestHashAsync(
            routeKey,
            activeRequest,
            context,
            httpContext.RequestAborted).ConfigureAwait(false);

        IdempotencyClaimResult claim = await _store.TryBeginAsync(
            operationId,
            userId,
            routeKey,
            requestHash,
            httpContext.RequestAborted).ConfigureAwait(false);

        switch (claim.Status)
        {
            case IdempotencyLookupStatus.Hit when claim.Outcome is not null:
                return Results.Content(
                    claim.Outcome.ResponseBodyJson,
                    claim.Outcome.ContentType,
                    Encoding.UTF8,
                    claim.Outcome.StatusCode);

            case IdempotencyLookupStatus.PayloadMismatch:
                return Results.Conflict(new ApiErrorResponse(
                    "OPERATION_ID_PAYLOAD_MISMATCH",
                    "The X-Operation-Id header has already been used with a different request payload or academic scope.",
                    "Conflict",
                    GetTraceId(httpContext)));

            case IdempotencyLookupStatus.InFlight:
                return Results.Conflict(new ApiErrorResponse(
                    "OPERATION_IN_FLIGHT",
                    "An operation with this X-Operation-Id is currently in flight.",
                    "Conflict",
                    GetTraceId(httpContext)));
        }

        bool writeOutcomeInHandler = metadata?.TransactionMode == IdempotencyTransactionMode.Handler;
        bool writtenInHandler = false;
        if (writeOutcomeInHandler)
        {
            activeRequest.WriteIdempotencyOutcome = async (response, token) =>
            {
                await CompleteAsync(response, token).ConfigureAwait(false);
                writtenInHandler = true;
            };
        }

        try
        {
            object? result = await next(context).ConfigureAwait(false);
            int statusCode = ResolveStatusCode(result);
            if (statusCode is >= 200 and < 300)
            {
                if (!writeOutcomeInHandler)
                {
                    await CompleteAsync(result, CancellationToken.None).ConfigureAwait(false);
                }
                else if (!writtenInHandler)
                {
                    throw new InvalidOperationException("The handler did not record its idempotent response.");
                }
            }
            else if (metadata?.TransactionMode != IdempotencyTransactionMode.Filter)
            {
                await _store.AbandonAsync(operationId, userId, routeKey, CancellationToken.None).ConfigureAwait(false);
            }

            return result;
        }
        catch when (metadata?.TransactionMode != IdempotencyTransactionMode.Filter)
        {
            await _store.AbandonAsync(operationId, userId, routeKey, CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        finally
        {
            activeRequest.WriteIdempotencyOutcome = null;
        }

        Task CompleteAsync(object? result, CancellationToken token)
        {
            StoredIdempotentOutcome outcome = new(
                operationId,
                userId,
                routeKey,
                requestHash,
                ResolveStatusCode(result),
                JsonContentType,
                SerializeResponseBody(result),
                _clock.GetUtcNow());

            return _store.CompleteAsync(operationId, userId, routeKey, outcome, token);
        }
    }

    private static bool TryReadOperationId(HttpRequest request, out string operationId)
    {
        operationId = string.Empty;
        if (!request.Headers.TryGetValue(Pencil2HttpHeaders.OperationId, out StringValues values)
            || values.Count != 1)
        {
            return false;
        }

        string? raw = values[0];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.Length > MaxOperationIdLength)
        {
            return false;
        }

        operationId = trimmed;
        return true;
    }

    private static string BuildFallbackRouteKey(HttpRequest request) =>
        string.Concat(
            request.Method.ToUpperInvariant(),
            " ",
            request.PathBase.Value,
            request.Path.Value,
            request.QueryString.Value);

    private static async Task<string> ComputeRequestHashAsync(
        string canonicalOperation,
        ServerRequestContext activeRequest,
        EndpointFilterInvocationContext context,
        CancellationToken cancellationToken)
    {
        // Explicitly fingerprint ONLY canonical operation, academic scope (cycle + selected year),
        // and the explicit request command DTO (never DI service instances).
        object? commandDto = FindCommandContractArgument(context);
        string commandJson = commandDto is not null
            ? JsonSerializer.Serialize(commandDto, JsonSerializerOptions.Web)
            : Encoding.UTF8.GetString(await ReadBufferedRequestBodyAsync(context.HttpContext.Request, cancellationToken).ConfigureAwait(false));

        SortedDictionary<string, string> routeValues = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, object?> kv in context.HttpContext.Request.RouteValues)
        {
            if (kv.Value is not null)
            {
                string rawValue = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                routeValues[kv.Key] = Uri.UnescapeDataString(rawValue).Trim();
            }
        }

        byte[] envelopeBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Operation = canonicalOperation,
            CycleCode = activeRequest.ActiveCycleCode?.Trim() ?? string.Empty,
            SelectedSchoolYear = activeRequest.SelectedSchoolYear?.Trim() ?? string.Empty,
            RouteValues = routeValues,
            CommandJson = commandJson,
        }, JsonSerializerOptions.Web);

        return Convert.ToHexStringLower(SHA256.HashData(envelopeBytes));
    }

    private static object? FindCommandContractArgument(EndpointFilterInvocationContext context)
    {
        for (int i = 0; i < context.Arguments.Count; i++)
        {
            object? arg = context.Arguments[i];
            // User commands live in Application. The request stream may already
            // be consumed by model binding, so hash the bound command directly.
            if (arg is CreateUserRequest or UpdateUserProfileRequest or ChangeUserRoleRequest
                or SetUserDisabledRequest or ResetUserPasswordRequest
                || arg is not null && arg.GetType().Assembly == typeof(Pencil2HttpHeaders).Assembly)
            {
                return arg;
            }
        }

        return null;
    }

    private static async Task<byte[]> ReadBufferedRequestBodyAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.Body.CanRead)
        {
            return [];
        }

        request.EnableBuffering();
        if (request.Body.CanSeek)
        {
            request.Body.Position = 0;
        }

        using MemoryStream buffer = new();
        try
        {
            await request.Body.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (request.Body.CanSeek)
            {
                request.Body.Position = 0;
            }
        }

        return buffer.ToArray();
    }

    private static int ResolveStatusCode(object? result) =>
        result is IStatusCodeHttpResult statusCodeResult && statusCodeResult.StatusCode.HasValue
            ? statusCodeResult.StatusCode.Value
            : StatusCodes.Status200OK;

    private static string SerializeResponseBody(object? result)
    {
        if (result is IValueHttpResult valueResult)
        {
            return JsonSerializer.Serialize(valueResult.Value, JsonSerializerOptions.Web);
        }

        if (result is IResult)
        {
            return string.Empty;
        }

        return result is not null
            ? JsonSerializer.Serialize(result, JsonSerializerOptions.Web)
            : string.Empty;
    }

    private static string GetTraceId(HttpContext httpContext) =>
        Activity.Current?.Id ?? httpContext.TraceIdentifier;

    private sealed class RejectedWrite(object? result) : Exception
    {
        public object? Result { get; } = result;
    }
}
