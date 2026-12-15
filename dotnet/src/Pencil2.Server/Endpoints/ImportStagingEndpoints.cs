using System.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Server-side staged upload and durable import lease endpoints (ADR-0002 PostgreSQL Addendum).
/// </summary>
public static class ImportStagingEndpoints
{
    /// <summary>Maps import staging and lease endpoints under <c>/api/v1/imports</c>.</summary>
    public static RouteGroupBuilder MapImportStagingEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/imports");

        group.MapPost("/stage", StageUploadAsync)
            .DisableAntiforgery();

        group.MapPost("/leases/acquire", AcquireLeaseAsync);
        group.MapPost("/leases/heartbeat", HeartbeatLeaseAsync);
        group.MapPost("/leases/release", ReleaseLeaseAsync);

        return group;
    }

    private static async Task<IResult> StageUploadAsync(
        HttpContext httpContext,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IServerStagedUploadStore uploadStore,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        string cycleCode = requestContext.ActiveCycleCode!.Trim();

        StagedUploadOptions stagedOptions = httpContext.RequestServices
            .GetService<IOptions<StagedUploadOptions>>()?
            .Value ?? new StagedUploadOptions();

        IHttpMaxRequestBodySizeFeature? bodySizeFeature = httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodySizeFeature is { IsReadOnly: false })
        {
            // Bound total request body size to MaxFileSizeBytes + 1 MiB multipart framing overhead (prevents DoS disk spill).
            bodySizeFeature.MaxRequestBodySize = stagedOptions.MaxFileSizeBytes + (1024L * 1024L);
        }

        try
        {
            if (httpContext.Request.HasFormContentType)
            {
                IFormCollection form;
                try
                {
                    form = await httpContext.Request.ReadFormAsync(ct).ConfigureAwait(false);
                }
                catch (InvalidDataException ex)
                {
                    return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_MULTIPART_UPLOAD", ex.Message);
                }
                catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
                {
                    return PayloadTooLarge(httpContext, StagedUploadTooLargeException.FileTooLargeErrorCode, ex.Message);
                }

                if (form.Files.Count > 1)
                {
                    return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "TOO_MANY_FILES", "Only a single uploaded file is permitted per stage request.");
                }

                IFormFile? file = form.Files.GetFile("file") ?? (form.Files.Count == 1 ? form.Files[0] : null);
                if (file is null)
                {
                    return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "FILE_REQUIRED", "A multipart form file named 'file' is required.");
                }

                string? resolvedSchoolYear = ReadQueryOrForm(httpContext.Request.Query, form, "schoolYear")
                    ?? NormalizeOptional(requestContext.SelectedSchoolYear);
                if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
                {
                    return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "SCHOOL_YEAR_REQUIRED", "SchoolYear is required.");
                }

                string? resolvedTargetKind = ReadQueryOrForm(httpContext.Request.Query, form, "targetKind");
                if (string.IsNullOrWhiteSpace(resolvedTargetKind))
                {
                    return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "TARGET_KIND_REQUIRED", "TargetKind is required.");
                }

                string originalFileName = !string.IsNullOrWhiteSpace(file.FileName)
                    ? file.FileName
                    : ReadQueryOrForm(httpContext.Request.Query, form, "fileName") ?? "upload.bin";

                await using Stream fileStream = file.OpenReadStream();
                ImportStagedUploadResponse response = await uploadStore.StageAsync(
                        fileStream,
                        originalFileName,
                        requestContext.Session.UserId,
                        requestContext.Session.TokenHash,
                        cycleCode,
                        resolvedSchoolYear,
                        resolvedTargetKind,
                        ct)
                    .ConfigureAwait(false);

                return Results.Ok(response);
            }
            else
            {
                string? resolvedSchoolYear = ReadQueryValue(httpContext.Request.Query, "schoolYear")
                    ?? NormalizeOptional(requestContext.SelectedSchoolYear);
                if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
                {
                    return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "SCHOOL_YEAR_REQUIRED", "SchoolYear is required.");
                }

                string? resolvedTargetKind = ReadQueryValue(httpContext.Request.Query, "targetKind");
                if (string.IsNullOrWhiteSpace(resolvedTargetKind))
                {
                    return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "TARGET_KIND_REQUIRED", "TargetKind is required.");
                }

                if (httpContext.Request.ContentLength is long contentLength
                    && contentLength > stagedOptions.MaxFileSizeBytes)
                {
                    return PayloadTooLarge(
                        httpContext,
                        StagedUploadTooLargeException.FileTooLargeErrorCode,
                        $"Upload exceeds the maximum allowed file size of {stagedOptions.MaxFileSizeBytes} bytes.");
                }

                if (!httpContext.Request.Body.CanRead)
                {
                    return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "FILE_REQUIRED", "A readable request body stream is required.");
                }

                string originalFileName = ReadQueryValue(httpContext.Request.Query, "fileName")
                    ?? TryExtractContentDispositionFileName(httpContext.Request)
                    ?? "upload.bin";

                ImportStagedUploadResponse response = await uploadStore.StageAsync(
                        httpContext.Request.Body,
                        originalFileName,
                        requestContext.Session.UserId,
                        requestContext.Session.TokenHash,
                        cycleCode,
                        resolvedSchoolYear,
                        resolvedTargetKind,
                        ct)
                    .ConfigureAwait(false);

                return Results.Ok(response);
            }
        }
        catch (StagedUploadTooLargeException ex)
        {
            return PayloadTooLarge(httpContext, ex.ErrorCode, ex.Message);
        }
        catch (StagedUploadAccessException ex)
        {
            return StagedAccessError(httpContext, ex);
        }
    }

    private static async Task<IResult> AcquireLeaseAsync(
        HttpContext httpContext,
        ImportLeaseAcquireRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IImportLeaseManager leaseManager,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        string cycleCode = requestContext.ActiveCycleCode!.Trim();

        if (request is null)
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (request.AttemptId <= 0)
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_ATTEMPT_ID", "AttemptId must be a positive integer.");
        }

        string? resolvedSchoolYear = NormalizeOptional(request.SchoolYear)
            ?? NormalizeOptional(requestContext.SelectedSchoolYear);
        if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "SCHOOL_YEAR_REQUIRED", "SchoolYear is required.");
        }

        if (string.IsNullOrWhiteSpace(request.TargetKind))
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "TARGET_KIND_REQUIRED", "TargetKind is required.");
        }

        if (request.LeaseDurationSeconds < DbImportLeaseManager.MinLeaseDurationSeconds
            || request.LeaseDurationSeconds > DbImportLeaseManager.MaxLeaseDurationSeconds)
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(
                httpContext,
                "INVALID_LEASE_DURATION",
                $"LeaseDurationSeconds must be between {DbImportLeaseManager.MinLeaseDurationSeconds} and {DbImportLeaseManager.MaxLeaseDurationSeconds}.");
        }

        try
        {
            ImportLeaseResponse response = await leaseManager.AcquireLeaseAsync(
                    request.AttemptId,
                    requestContext.Session.UserId,
                    cycleCode,
                    resolvedSchoolYear,
                    request.TargetKind.Trim(),
                    TimeSpan.FromSeconds(request.LeaseDurationSeconds),
                    ct)
                .ConfigureAwait(false);

            return Results.Ok(response);
        }
        catch (ImportLeaseConflictException ex)
        {
            return Conflict(httpContext, ex.ErrorCode, ex.Message);
        }
    }

    private static async Task<IResult> HeartbeatLeaseAsync(
        HttpContext httpContext,
        ImportLeaseHeartbeatRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IImportLeaseManager leaseManager,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);

        if (request is null)
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (string.IsNullOrWhiteSpace(request.LeaseId))
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "LEASE_ID_REQUIRED", "LeaseId is required.");
        }

        if (request.FencingToken <= 0)
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_FENCING_TOKEN", "FencingToken must be a positive integer.");
        }

        if (request.ExtensionSeconds < DbImportLeaseManager.MinLeaseDurationSeconds
            || request.ExtensionSeconds > DbImportLeaseManager.MaxLeaseDurationSeconds)
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(
                httpContext,
                "INVALID_LEASE_DURATION",
                $"ExtensionSeconds must be between {DbImportLeaseManager.MinLeaseDurationSeconds} and {DbImportLeaseManager.MaxLeaseDurationSeconds}.");
        }

        try
        {
            ImportLeaseResponse response = await leaseManager.HeartbeatAsync(
                    request.LeaseId.Trim(),
                    request.FencingToken,
                    requestContext.Session.UserId,
                    TimeSpan.FromSeconds(request.ExtensionSeconds),
                    ct)
                .ConfigureAwait(false);

            return Results.Ok(response);
        }
        catch (ImportLeaseFencedException ex)
        {
            return Conflict(httpContext, ImportLeaseFencedException.DefaultErrorCode, ex.Message);
        }
        catch (ImportLeaseConflictException ex)
        {
            return Conflict(httpContext, ex.ErrorCode, ex.Message);
        }
    }

    private static async Task<IResult> ReleaseLeaseAsync(
        HttpContext httpContext,
        ImportLeaseReleaseRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IImportLeaseManager leaseManager,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);

        if (request is null)
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (string.IsNullOrWhiteSpace(request.LeaseId))
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "LEASE_ID_REQUIRED", "LeaseId is required.");
        }

        if (request.FencingToken <= 0)
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_FENCING_TOKEN", "FencingToken must be a positive integer.");
        }

        try
        {
            await leaseManager.ReleaseLeaseAsync(
                    request.LeaseId.Trim(),
                    request.FencingToken,
                    requestContext.Session.UserId,
                    ct)
                .ConfigureAwait(false);

            return Results.NoContent();
        }
        catch (ImportLeaseFencedException ex)
        {
            return Conflict(httpContext, ImportLeaseFencedException.DefaultErrorCode, ex.Message);
        }
        catch (ImportLeaseConflictException ex)
        {
            return Conflict(httpContext, ex.ErrorCode, ex.Message);
        }
    }

    private static ServerRequestContext RequireAuthorizedImportContext(
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        AccessPolicy.Require(actorProvider.Current, Capability.ImportWrite);

        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        return context;
    }

    private static string? ReadQueryOrForm(IQueryCollection query, IFormCollection form, string key) =>
        ReadQueryValue(query, key) ?? ReadFormValue(form, key);

    private static string? ReadQueryValue(IQueryCollection query, string key)
    {
        if (!query.TryGetValue(key, out StringValues values))
        {
            return null;
        }

        return FirstNonEmpty(values);
    }

    private static string? ReadFormValue(IFormCollection form, string key)
    {
        if (!form.TryGetValue(key, out StringValues values))
        {
            return null;
        }

        return FirstNonEmpty(values);
    }

    private static string? FirstNonEmpty(StringValues values)
    {
        for (int i = 0; i < values.Count; i++)
        {
            string? value = values[i];
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? TryExtractContentDispositionFileName(HttpRequest request)
    {
        if (!request.Headers.TryGetValue(HeaderNames.ContentDisposition, out StringValues values))
        {
            return null;
        }

        string? raw = FirstNonEmpty(values);
        if (raw is null || !ContentDispositionHeaderValue.TryParse(raw, out ContentDispositionHeaderValue? parsed))
        {
            return null;
        }

        string? candidate = parsed.FileNameStar.HasValue
            ? parsed.FileNameStar.Value
            : parsed.FileName.Value;

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        return candidate.Trim().Trim('"');
    }

    private static IResult Conflict(HttpContext httpContext, string code, string message) =>
        Results.Conflict(new ApiErrorResponse(code, message, "Conflict", GetTraceId(httpContext)));

    private static IResult PayloadTooLarge(HttpContext httpContext, string code, string message) =>
        Results.Json(
            new ApiErrorResponse(code, message, "PayloadTooLarge", GetTraceId(httpContext)),
            statusCode: StatusCodes.Status413PayloadTooLarge);

    private static IResult StagedAccessError(HttpContext httpContext, StagedUploadAccessException ex)
    {
        string failureKind = ex.StatusCode == StatusCodes.Status404NotFound ? "NotFound" : "Forbidden";
        return Results.Json(
            new ApiErrorResponse(ex.ErrorCode, ex.Message, failureKind, GetTraceId(httpContext)),
            statusCode: ex.StatusCode);
    }

    private static string GetTraceId(HttpContext httpContext) =>
        Activity.Current?.Id ?? httpContext.TraceIdentifier;
}
