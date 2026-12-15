using System.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy;

internal readonly record struct OfficeBindingHeaderParseResult(
    bool IsValid,
    bool HasToken,
    Guid BindingId,
    string Secret,
    string ErrorCode,
    string ErrorMessage);

/// <summary>
/// Request-pipeline helper wired from <see cref="TenantAuthentication"/> to
/// validate <c>X-Office-Binding</c> headers, route pre-session office-binding
/// enrollment paths without exposing a school directory oracle, and bind the
/// verified <see cref="OfficeBindingRequestContext"/> for the remainder of the request.
/// </summary>
internal static class OfficeBindingRequestGuard
{
    internal const string BaseAuthPath = "/api/v1/auth/office-bindings";
    internal const string BindDirecteurPath = BaseAuthPath + "/bind-directeur";
    internal const string RedeemPath = BaseAuthPath + "/redeem";
    internal const string CurrentPath = BaseAuthPath + "/current";

    internal const string InvalidCredentialsMessage = "اسم المستخدم أو كلمة المرور غير صحيحة";
    internal const string InvalidBindingMessage = "بيانات ربط المكتب غير صالحة أو غير مطابقة.";
    internal const string RevokedBindingMessage = "تم إلغاء ربط هذا المكتب من الخادم. يرجى إعادة ربط المكتب.";
    internal const string RequiredBindingMessage = "يجب ربط هذا المكتب بالمؤسسة قبل تسجيل الدخول.";
    internal const string InvalidEnrollmentMessage = "رمز ربط المكتب غير صالح أو منتهي الصلاحية.";

    internal static bool IsBindDirecteurPath(PathString path) =>
        path.Equals(BindDirecteurPath, StringComparison.OrdinalIgnoreCase);

    internal static bool IsRedeemPath(PathString path) =>
        path.Equals(RedeemPath, StringComparison.OrdinalIgnoreCase);

    internal static bool IsCurrentPath(PathString path) =>
        path.Equals(CurrentPath, StringComparison.OrdinalIgnoreCase);

    internal static bool IsEnrollmentPath(PathString path) =>
        IsBindDirecteurPath(path) || IsRedeemPath(path);

    internal static bool IsPreSessionOfficeBindingPath(PathString path) =>
        IsEnrollmentPath(path) || IsCurrentPath(path);

    internal static OfficeBindingHeaderParseResult ParseHeader(IHeaderDictionary headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        if (!headers.TryGetValue(Pencil2HttpHeaders.OfficeBinding, out StringValues values) || values.Count == 0)
        {
            return new(IsValid: true, HasToken: false, Guid.Empty, string.Empty, string.Empty, string.Empty);
        }

        List<string> nonEmpty = [];
        for (int i = 0; i < values.Count; i++)
        {
            string? raw = values[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                nonEmpty.Add(part);
            }
        }

        if (nonEmpty.Count == 0)
        {
            return new(IsValid: true, HasToken: false, Guid.Empty, string.Empty, string.Empty, string.Empty);
        }

        if (nonEmpty.Count > 1 || values.Count != 1 || values.ToString().Contains(',', StringComparison.Ordinal))
        {
            return new(
                IsValid: false,
                HasToken: false,
                Guid.Empty,
                string.Empty,
                OfficeBindingErrorCodes.OfficeBindingInvalid,
                $"Header '{Pencil2HttpHeaders.OfficeBinding}' must be supplied at most once.");
        }

        if (!OfficeBindingToken.TryParse(nonEmpty[0], out Guid bindingId, out string secret))
        {
            return new(
                IsValid: false,
                HasToken: false,
                Guid.Empty,
                string.Empty,
                OfficeBindingErrorCodes.OfficeBindingInvalid,
                $"Header '{Pencil2HttpHeaders.OfficeBinding}' is malformed.");
        }

        return new(IsValid: true, HasToken: true, bindingId, secret, string.Empty, string.Empty);
    }

    internal static void AttachUniformTimingFloorOn401(HttpContext context)
    {
        long started = Stopwatch.GetTimestamp();
        context.Response.OnStarting(() =>
        {
            if (context.Response.StatusCode != StatusCodes.Status401Unauthorized)
            {
                return Task.CompletedTask;
            }

            TimeSpan remaining = TimeSpan.FromMilliseconds(400) - Stopwatch.GetElapsedTime(started);
            return remaining > TimeSpan.Zero
                ? Task.Delay(remaining, context.RequestAborted)
                : Task.CompletedTask;
        });
    }

    internal static async Task<bool> HandlePreSessionEnrollmentAsync(
        HttpContext context,
        RequestDelegate next,
        string normalizedLoginCode,
        TenantOperations operations,
        TenantOperationScope scope,
        Action<HttpContext> padTiming,
        Func<HttpContext, int, string, string, string, Task> writeErrorAsync)
    {
        if (!IsEnrollmentPath(context.Request.Path))
        {
            return false;
        }

        AttachUniformTimingFloorOn401(context);

        async Task<bool> RunInScope(CancellationToken ct)
        {
            TenantDestination destination = scope.RequireCurrent();
            context.SetTenantBinding(new TenantRequestBinding(
                destination.TenantId,
                normalizedLoginCode,
                destination.AccessGeneration,
                destination.TenantKind));
            await next(context).ConfigureAwait(false);
            return true;
        }

        try
        {
            await (IsBindDirecteurPath(context.Request.Path)
                ? operations.RunForCredentialAsync(normalizedLoginCode, RunInScope, context.RequestAborted)
                : operations.RunAsync(normalizedLoginCode, RunInScope, context.RequestAborted)).ConfigureAwait(false);
        }
        catch (TenantNotFoundException)
        {
            padTiming(context);
            await WriteUniformEnrollmentFailureAsync(context, writeErrorAsync).ConfigureAwait(false);
        }
        catch (TenantNotActiveException)
        {
            padTiming(context);
            await WriteUniformEnrollmentFailureAsync(context, writeErrorAsync).ConfigureAwait(false);
        }
        catch (TenantRegistryUnavailableException)
        {
            await writeErrorAsync(
                context,
                TenantRegistryUnavailableException.HttpStatusCode,
                TenantRegistryUnavailableException.DefaultErrorCode,
                "Tenant registry is unavailable.",
                "Routing").ConfigureAwait(false);
        }
        catch (TenantCredentialResolutionException)
        {
            await writeErrorAsync(
                context,
                TenantCredentialResolutionException.HttpStatusCode,
                TenantCredentialResolutionException.DefaultErrorCode,
                "Tenant credentials are unavailable.",
                "Routing").ConfigureAwait(false);
        }
        catch (TenantDestinationVerificationException)
        {
            await writeErrorAsync(
                context,
                TenantDestinationVerificationException.HttpStatusCode,
                TenantDestinationVerificationException.DefaultErrorCode,
                "Tenant destination could not be verified.",
                "Routing").ConfigureAwait(false);
        }

        return true;
    }

    internal static async Task<bool> TryAuthorizeInTenantScopeAsync(
        HttpContext context,
        TenantDestination destination,
        OfficeBindingHeaderParseResult headerState,
        bool isCredentialPath,
        Action<HttpContext> padTiming,
        Func<HttpContext, int, string, string, string, Task> writeErrorAsync)
    {
        bool isCurrentPath = IsCurrentPath(context.Request.Path);
        if (!headerState.HasToken)
        {
            if (isCurrentPath)
            {
                await writeErrorAsync(
                    context,
                    StatusCodes.Status401Unauthorized,
                    OfficeBindingErrorCodes.OfficeBindingRequired,
                    RequiredBindingMessage,
                    "Authentication").ConfigureAwait(false);
                return false;
            }

            if (isCredentialPath && IsBindingRequired(context))
            {
                await writeErrorAsync(
                    context,
                    StatusCodes.Status401Unauthorized,
                    OfficeBindingErrorCodes.OfficeBindingRequired,
                    RequiredBindingMessage,
                    "Authentication").ConfigureAwait(false);
                return false;
            }

            return true;
        }

        OfficeBindingStore store = context.RequestServices.GetRequiredService<OfficeBindingStore>();
        OfficeBindingValidationResult validation = await store.ValidateBindingAsync(
            destination.TenantId,
            headerState.BindingId,
            headerState.Secret,
            includeSchoolIdentity: isCurrentPath,
            context.RequestAborted).ConfigureAwait(false);

        if (validation.Status == OfficeBindingValidationStatus.Invalid)
        {
            if (isCredentialPath)
            {
                padTiming(context);
            }

            await writeErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                OfficeBindingErrorCodes.OfficeBindingInvalid,
                InvalidBindingMessage,
                "Authentication").ConfigureAwait(false);
            return false;
        }

        if (validation.Status == OfficeBindingValidationStatus.Revoked)
        {
            await writeErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                OfficeBindingErrorCodes.OfficeBindingRevoked,
                RevokedBindingMessage,
                "Authentication").ConfigureAwait(false);
            return false;
        }

        context.SetOfficeBindingResult(validation);
        return true;
    }

    internal static bool IsBindingRequired(HttpContext context) =>
        context.RequestServices.GetService<IOptions<OfficeBindingOptions>>()?.Value.RequireOfficeBinding == true;

    private static Task WriteUniformEnrollmentFailureAsync(
        HttpContext context,
        Func<HttpContext, int, string, string, string, Task> writeErrorAsync)
    {
        if (IsBindDirecteurPath(context.Request.Path))
        {
            return writeErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "INVALID_CREDENTIALS",
                InvalidCredentialsMessage,
                "Authentication");
        }

        return writeErrorAsync(
            context,
            StatusCodes.Status401Unauthorized,
            OfficeBindingErrorCodes.EnrollmentInvalid,
            InvalidEnrollmentMessage,
            "Authentication");
    }

    private const string ValidationResultItemKey = "Pencil2.OfficeBindingValidation";

    internal static void SetOfficeBindingResult(this HttpContext context, OfficeBindingValidationResult validation)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Items[ValidationResultItemKey] = validation;
    }

    internal static OfficeBindingValidationResult? GetOfficeBindingResult(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items.TryGetValue(ValidationResultItemKey, out object? value)
            ? value as OfficeBindingValidationResult
            : null;
    }
}
