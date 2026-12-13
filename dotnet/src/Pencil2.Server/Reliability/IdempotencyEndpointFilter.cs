using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Data;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Reliability;

/// <summary>
/// Declares the canonical idempotency operation key and required write capability for an endpoint.
/// Authorizes the active actor and academic scope BEFORE returning any cached replay.
/// </summary>
public sealed record IdempotencyMetadata(string CanonicalOperation, Capability RequiredCapability,
    IdempotencyTransactionMode TransactionMode, bool Immediate = false, string? RequiredPage = null);

public enum IdempotencyTransactionMode
{
    Filter,
    Handler,
}

public sealed class IdempotencyEndpointFilter(
    IOperationIdempotencyStore store,
    ServerRequestContextAccessor requestContext,
    IActorProvider actorProvider,
    TimeProvider clock,
    IUnitOfWork unitOfWork,
    AmbientDbScope ambient) : IEndpointFilter
{
    private static readonly Meter Meter = new("Pencil2.Server.Idempotency");
    private static readonly Counter<long> Lookups = Meter.CreateCounter<long>("pencil2.idempotency.lookups");
    private const int MaxOperationIdLength = 128;
    private const string JsonContentType = "application/json";

    private readonly IOperationIdempotencyStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ServerRequestContextAccessor _requestContext = requestContext ?? throw new ArgumentNullException(nameof(requestContext));
    private readonly IActorProvider _actorProvider = actorProvider ?? throw new ArgumentNullException(nameof(actorProvider));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IUnitOfWork _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    private readonly AmbientDbScope _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));

    public ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        IdempotencyMetadata metadata = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IdempotencyMetadata>()
            ?? throw new InvalidOperationException("A protected write must declare its operation and transaction mode.");
        return metadata.TransactionMode == IdempotencyTransactionMode.Filter
            ? new ValueTask<object?>(ExecuteAtomicAsync(context, next, metadata))
            : InvokeCoreAsync(context, next, metadata);
    }

    private async Task<object?> ExecuteAtomicAsync(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next, IdempotencyMetadata metadata)
    {
        try
        {
            async Task<object?> WriteAsync(CancellationToken _)
            {
                object? result = await InvokeCoreAsync(context, next, metadata).ConfigureAwait(false);
                return ResolveStatusCode(result) is >= 200 and < 300 ? result : throw new RejectedWrite(result);
            }

            CancellationToken ct = context.HttpContext.RequestAborted;
            return metadata.Immediate
                ? await _unitOfWork.ExecuteImmediateAsync(WriteAsync, ct).ConfigureAwait(false)
                : await _unitOfWork.ExecuteAsync(WriteAsync, ct).ConfigureAwait(false);
        }
        catch (RejectedWrite rejected)
        {
            return rejected.Result;
        }
    }

    private async ValueTask<object?> InvokeCoreAsync(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next, IdempotencyMetadata metadata)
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

        AccessPolicy.Require(_actorProvider.Current, metadata.RequiredCapability);
        if (metadata.RequiredPage is { } page)
        {
            ServerPageAccessGuard.RequirePageAccess(activeRequest.Session.Role, page);
        }

        long userId = activeRequest.Session.UserId;
        string routeKey = metadata.CanonicalOperation;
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

        // Only bounded labels. Never record identifiers, query values, bodies or hashes.
        Lookups.Add(1, new("operation", routeKey),
            new("result", claim.Status.ToString()));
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
                return Unconfirmed();
        }

        bool writeOutcomeInHandler = metadata.TransactionMode == IdempotencyTransactionMode.Handler;
        bool writtenInHandler = false;
        bool invalidHandlerTransaction = false;
        if (writeOutcomeInHandler)
        {
            activeRequest.WriteIdempotencyOutcome = async (response, token) =>
            {
                if (!_ambient.HasActiveUnit || ResolveStatusCode(response) is < 200 or >= 300)
                {
                    invalidHandlerTransaction = true;
                    throw new InvalidOperationException("A successful outcome requires an active data transaction.");
                }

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
                    return Unconfirmed();
                }
            }
            else if (statusCode is >= 400 and < 500 &&
                writeOutcomeInHandler && !invalidHandlerTransaction)
            {
                await _store.AbandonAsync(operationId, userId, routeKey, CancellationToken.None).ConfigureAwait(false);
            }

            return result;
        }
        catch when (writeOutcomeInHandler && !invalidHandlerTransaction)
        {
            await _store.AbandonAsync(operationId, userId, routeKey, CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        finally
        {
            activeRequest.WriteIdempotencyOutcome = null;
        }

        IResult Unconfirmed() => Results.Conflict(new ApiErrorResponse(
            "OPERATION_IN_FLIGHT",
            "This operation is still running or its result is unconfirmed. Retry only with the same operation ID.",
            "Conflict",
            GetTraceId(httpContext)));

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

    private static async Task<string> ComputeRequestHashAsync(
        string canonicalOperation,
        ServerRequestContext activeRequest,
        EndpointFilterInvocationContext context,
        CancellationToken cancellationToken)
    {
        // Use the bound body, never the endpoint's injected services.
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

        // Some writes bind the data school year from the query. Keep repeated values
        // ordered, distinguish them from route parameters, and preserve query-free receipts.
        foreach (var parameter in context.HttpContext.Request.Query)
        {
            routeValues["?" + parameter.Key.ToLowerInvariant()] = JsonSerializer.Serialize(parameter.Value.ToArray());
        }

        return OperationDigest.Compute(canonicalOperation, activeRequest.ActiveCycleCode,
            activeRequest.SelectedSchoolYear, commandJson, routeValues);
    }

    private static object? FindCommandContractArgument(EndpointFilterInvocationContext context)
    {
        // Minimal APIs consume the stream before endpoint filters run. The inferred
        // body type also covers commands declared in Domain and Application.
        Type? body = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType;
        return body is null ? null : context.Arguments.FirstOrDefault(body.IsInstanceOfType);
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
