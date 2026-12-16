using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Coarse screen facade endpoints for school calendar overview/transitions,
/// settings bootstrap, and admin session revocation.
/// </summary>
public static class CalendarAndSettingsEndpoints
{
    /// <summary>Maps calendar, settings bootstrap, and admin session revocation endpoints under <c>/api/v1</c>.</summary>
    public static RouteGroupBuilder MapCalendarAndSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1");

        group.MapGet("/calendar/years", GetCalendarYearsAsync);

        group.MapPost("/calendar/years/{year}/transition", TransitionSchoolYearAsync)
            .WithMetadata(new IdempotencyMetadata("calendar.year-transition", Capability.SchoolSettingsWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter(RefreshCalendarAfterCommitAsync)
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapGet("/settings/bootstrap", GetSettingsBootstrapAsync);
        group.MapGet("/settings/school-identity", GetSchoolIdentityAsync);
        group.MapPut("/settings/school-identity", SaveSchoolIdentityAsync)
            .WithMetadata(new IdempotencyMetadata("settings.school-identity", Capability.SchoolSettingsWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapPost("/admin/users/{userId:long}/revoke-sessions", RevokeUserSessionsAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.revoke-sessions", Capability.UserAdmin, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapGet("/admin/users", GetUserDirectoryAsync);
        group.MapGet("/admin/users/{userId:long}", GetUserByIdAsync);
        group.MapGet("/admin/users/{userId:long}/history", GetUserHistoryAsync);
        group.MapPost("/admin/users", CreateUserAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.create", Capability.UserAdmin, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPut("/admin/users/{userId:long}/profile", UpdateUserProfileAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.profile", Capability.UserAdmin, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPut("/admin/users/{userId:long}/role", SetUserRoleAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.role", Capability.UserAdmin, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPut("/admin/users/{userId:long}/disabled", SetUserDisabledAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.disabled", Capability.UserAdmin, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/admin/users/{userId:long}/reset-password", ResetUserPasswordAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.reset-password", Capability.UserAdmin, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapGet("/settings/kv/{key}", GetSettingValueAsync);
        group.MapPut("/settings/kv/{key}", SetSettingValueAsync)
            .WithMetadata(new IdempotencyMetadata("settings.kv.set", Capability.SchoolSettingsWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        return group;
    }

    private static async Task<IResult> GetCalendarYearsAsync(
        HttpContext httpContext,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = EndpointRequestHelpers.RequireActiveContext(requestContextAccessor);
        string cycleCode = requestContext.ActiveCycleCode!.Trim();

        // Always read authoritative school years and holidays directly from DB so we never pair a stale
        // in-memory snapshot with a newer database ConfigVersion across multi-instance deployments.
        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<SchoolYearRow> yearRows = await db.SchoolYears
            .AsNoTracking()
            .OrderBy(y => y.StartDate)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        IReadOnlyList<SchoolYearCalendar> years = yearRows
            .Select(static r => new SchoolYearCalendar(
                SchoolYear: r.SchoolYear,
                StartDate: r.StartDate,
                EndDate: r.EndDate,
                ClosedAt: r.ClosedAt,
                ReopenedByUserId: r.ReopenedByUserId,
                ReopenedAt: r.ReopenedAt,
                ReopenUntil: r.ReopenUntil,
                ReopenReason: r.ReopenReason,
                Id: r.Id,
                PersistedState: r.State))
            .ToList();

        List<SchoolHolidayRow> holidayRows = await db.SchoolHolidays
            .AsNoTracking()
            .OrderBy(h => h.HolidayDate)
            .ThenBy(h => h.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        TimeProvider clock = httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        DateTimeOffset localNow = clock.GetLocalNow();

        List<(SchoolYearCalendar Calendar, SchoolYearState EvaluatedState)> evaluatedYears = years
            .OrderBy(static y => y.StartDate)
            .ThenBy(static y => y.SchoolYear, StringComparer.Ordinal)
            .Select(y => (Calendar: y, EvaluatedState: SchoolYearStateEvaluator.EvaluateState(y, localNow)))
            .ToList();

        string? activeSchoolYear = evaluatedYears
            .Where(static y => y.EvaluatedState == SchoolYearState.Active)
            .OrderByDescending(static y => y.Calendar.StartDate)
            .Select(static y => y.Calendar.SchoolYear)
            .FirstOrDefault();

        List<SchoolYearSummaryDto> yearDtos = evaluatedYears
            .Select(y => new SchoolYearSummaryDto(
                y.Calendar.SchoolYear,
                FormatState(y.EvaluatedState),
                string.Equals(y.Calendar.SchoolYear, activeSchoolYear, StringComparison.OrdinalIgnoreCase),
                y.Calendar.StartDate,
                y.Calendar.EndDate))
            .ToList();

        List<CalendarHolidayDto> holidayDtos = holidayRows
            .Select(static h => new CalendarHolidayDto(
                h.Id,
                h.Label,
                h.HolidayDate,
                h.HolidayDate,
                string.IsNullOrWhiteSpace(h.SchoolYear) ? null : h.SchoolYear))
            .ToList();

        CalendarYearsOverviewResponse response = new(
            cycleCode,
            activeSchoolYear,
            configVersion.CurrentVersion,
            yearDtos,
            holidayDtos);

        return Results.Ok(response);
    }

    private static async Task<IResult> TransitionSchoolYearAsync(
        HttpContext httpContext,
        string year,
        CalendarYearTransitionRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        AmbientDbScope ambient,
        ISchoolYearCalendarRepository years,
        SchoolCalendarService calendarService,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        EndpointRequestHelpers.RequireActiveContext(requestContextAccessor);

        string unescapedYear = Uri.UnescapeDataString(year ?? string.Empty);
        string normalizedYear;
        try
        {
            normalizedYear = SchoolYearCalendar.ValidateSchoolYear(unescapedYear);
        }
        catch (ArgumentException ex)
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_SCHOOL_YEAR", ex.Message);
        }

        if (request is null || string.IsNullOrWhiteSpace(request.TargetState))
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_INPUT", "TargetState is required.");
        }

        if (!TryParseTargetState(request.TargetState, out SchoolYearState targetState))
        {
            return EndpointRequestHelpers.BadRequest(
                httpContext,
                "INVALID_TARGET_STATE",
                $"Unsupported target state '{request.TargetState.Trim()}'.");
        }

        TimeProvider clock = httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        DateTimeOffset localNow = clock.GetLocalNow();

        // Serialize decisions on the same year before reading its state. The filter
        // keeps the lock until the transition, version and receipt commit together.
        await using DbContextLease lease = ambient.Lease();
        await PostgresAdvisoryLocks.AcquireExclusiveYearLockAsync(lease.Context, normalizedYear, ct).ConfigureAwait(false);
        SchoolYearCalendar? persistedCalendar = await years.GetByYearAsync(normalizedYear, ct).ConfigureAwait(false);
        SchoolCalendarService changes = calendarService.WithDeferredRefresh();
        SchoolYearCalendar updated;
        SchoolYearState previousState = persistedCalendar is null
            ? SchoolYearStateEvaluator.EvaluateState(SchoolYearCalendar.CreateDefault(normalizedYear), localNow)
            : SchoolYearStateEvaluator.EvaluateState(persistedCalendar, localNow);

        switch (targetState)
        {
            case SchoolYearState.Reopened:
                AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);
                if (previousState is not (SchoolYearState.Closed or SchoolYearState.Reopened))
                {
                    return Results.Conflict(new ApiErrorResponse(
                        "INVALID_YEAR_TRANSITION",
                        $"School year '{normalizedYear}' is currently '{FormatState(previousState)}' and can only be reopened when closed or already reopened.",
                        "Conflict",
                        httpContext.TraceIdentifier));
                }

                updated = await changes
                    .ReopenYearAsync(normalizedYear, request.Reason ?? string.Empty, until: null, ct)
                    .ConfigureAwait(false);
                break;

            case SchoolYearState.Closed:
                AccessPolicy.Require(actorProvider.Current, Capability.SchoolSettingsWrite);
                updated = await changes
                    .CloseYearAsync(normalizedYear, ct)
                    .ConfigureAwait(false);
                break;

            case SchoolYearState.Active:
                AccessPolicy.Require(actorProvider.Current, Capability.SchoolSettingsWrite);
                if (previousState is SchoolYearState.Closed or SchoolYearState.Reopened)
                {
                    throw new BusinessRuleException(
                        "A closed school year cannot be activated directly; reopen it with a reason instead.",
                        AcademicWriteGuardErrorCodes.YearClosed);
                }

                SchoolYearCalendar currentCalendar = persistedCalendar
                    ?? SchoolYearCalendar.CreateDefault(normalizedYear);
                DateOnly today = DateOnly.FromDateTime(localNow.LocalDateTime);
                DateOnly effectiveStart = today < currentCalendar.StartDate ? today : currentCalendar.StartDate;

                updated = await changes
                    .UpdateYearDatesAsync(normalizedYear, effectiveStart, currentCalendar.EndDate, ct)
                    .ConfigureAwait(false);
                break;

            default:
                return EndpointRequestHelpers.BadRequest(
                    httpContext,
                    "INVALID_TARGET_STATE",
                    $"Unsupported target state '{request.TargetState.Trim()}'.");
        }

        SchoolYearState currentState = SchoolYearStateEvaluator.EvaluateState(updated, clock.GetLocalNow());
        return Results.Ok(new CalendarYearTransitionResponse(
            normalizedYear, FormatState(previousState), FormatState(currentState), configVersion.Bump()));
    }

    private static async ValueTask<object?> RefreshCalendarAfterCommitAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        object? result = await next(context).ConfigureAwait(false);
        if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
        {
            // The inner transaction has committed. Reload from the database even on
            // replay so an old response cannot replace a newer calendar snapshot.
            try
            {
                var calendar = context.HttpContext.RequestServices.GetRequiredService<ISchoolCalendar>();
                await calendar.RefreshAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Post-commit calendar refresh failed.");
            }
        }

        return result;
    }

    private static async Task<IResult> GetSettingsBootstrapAsync(
        HttpContext httpContext,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthenticatedContext(requestContextAccessor);
        string cycleCode = requestContext.ActiveCycleCode?.Trim() ?? string.Empty;
        string resolvedRole = Roles.Normalize(requestContext.Session.Role) ?? string.Empty;

        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var identityRows = await db.SchoolIdentity
            .AsNoTracking()
            .Where(r => r.Key == SchoolIdentityKeys.SchoolName
                || r.Key == SchoolIdentityKeys.SchoolNameProvisional
                || r.Key == SchoolIdentityKeys.Academy
                || r.Key == SchoolIdentityKeys.Directorate
                || r.Key == SchoolIdentityKeys.SchoolCode)
            .Select(r => new { r.Key, r.Value })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        string? schoolName = null;
        bool isSchoolNameProvisional = false;
        string? academyName = null;
        string? provinceName = null;
        string? schoolCode = null;

        foreach (var row in identityRows)
        {
            string? normalizedValue = NullIfWhiteSpace(row.Value);
            switch (row.Key)
            {
                case SchoolIdentityKeys.SchoolName:
                    string normalizedName = SchoolIdentity.NormalizeDocumentSchoolName(normalizedValue);
                    schoolName = string.IsNullOrEmpty(normalizedName) ? null : normalizedName;
                    break;
                case SchoolIdentityKeys.SchoolNameProvisional:
                    isSchoolNameProvisional = string.Equals(normalizedValue, "true", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(normalizedValue, "1", StringComparison.Ordinal);
                    break;
                case SchoolIdentityKeys.Academy:
                    academyName = normalizedValue;
                    break;
                case SchoolIdentityKeys.Directorate:
                    provinceName = normalizedValue;
                    break;
                case SchoolIdentityKeys.SchoolCode:
                    schoolCode = normalizedValue;
                    break;
            }
        }

        // The fixed matrix is the only page authority: legacy page_role_access rows
        // stay inert and can neither grant nor remove a page.
        IReadOnlyList<string> allowedPages = RoleCapabilities.AllowedPages(resolvedRole);
        IReadOnlyList<string> grantedCapabilities = RoleCapabilities.CapabilitiesFor(resolvedRole)
            .Select(static c => c.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();

        return Results.Ok(new SettingsBootstrapResponse(
            cycleCode,
            resolvedRole,
            configVersion.CurrentVersion,
            schoolName,
            academyName,
            provinceName,
            GetRegisteredSchoolCode(httpContext) ?? schoolCode,
            allowedPages,
            grantedCapabilities)
        {
            SupportsTimetableRoomScope = true,
            SupportsTimetableWorkspace = true,
            SupportsFullStudentProfile = true,
            SupportsTeacherManagement = true,
            IsSchoolNameProvisional = isSchoolNameProvisional,
            RoleLabels = Roles.Labels,
            SupportedPages =
            [
                "settings-school", ContinuousAssessmentMarksPage.Id, PeriodicGradeSheetConstants.PageId,
                "grades-results", ExamPaperTrackingService.PageId, ReferenceDataEndpoints.PageId, WeeklyAbsenceEndpoints.PageId,
                WeeklyAbsenceEndpoints.AnnualPageId,
                "students-arrivals", "students-departures", "school-file-request", "school-file-send",
                InspectorEndpoints.PageId,
                "settings-users",
                StudentAccessOutputEndpoints.PageId,
                "settings-imports",
                TimetableRedistributionEndpoints.RedistributionPageKey,
                StudentManagementEndpoints.RegisterPageId,
                StudentManagementEndpoints.MovementPageId,
                StudentManagementEndpoints.StatusPageId,
                StudentManagementEndpoints.FilesPageId,
                "compensation-tracking",
                "staff-daily-report",
                "staff-work-certificates",
                "staff-minutes",
                "tracking-teachers-performance",
            ],
        });
    }

    private static async Task<IResult> GetSchoolIdentityAsync(
        HttpContext httpContext,
        ServerRequestContextAccessor requestContextAccessor,
        ISchoolIdentityStore identityStore,
        CancellationToken ct)
    {
        ServerRequestContext context = RequireAuthenticatedContext(requestContextAccessor);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, "settings-school");
        SchoolIdentity identity = await identityStore.GetAsync(ct).ConfigureAwait(false);
        return Results.Ok(ToSchoolIdentityResponse(identity, GetRegisteredSchoolCode(httpContext)));
    }

    private static async Task<IResult> SaveSchoolIdentityAsync(
        SchoolIdentityUpdateRequest request, HttpContext httpContext, ServerRequestContextAccessor accessor,
        AmbientDbScope dbScope, ISchoolIdentityService identityService,
        IConfigVersionService configVersion, CancellationToken ct)
    {
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, "settings-school");
        await using DbContextLease lease = dbScope.Lease();
        if (lease.Context.Database.IsNpgsql())
        {
            await lease.Context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(134546, 1)", ct)
                .ConfigureAwait(false);
        }

        SchoolIdentity current = await identityService.GetAsync(ct).ConfigureAwait(false);
        if (ToSchoolIdentityResponse(current).Revision != request.ExpectedRevision)
        {
            return Results.Conflict(new ApiErrorResponse(
                "SCHOOL_IDENTITY_STALE", "تغيرت إعدادات المؤسسة منذ تحميلها. أعد فتح الصفحة ثم حررها من النسخة الجديدة.",
                "Conflict", httpContext.TraceIdentifier));
        }

        // Tenant mode: the official school code is owned by the central
        // registry, not by this editable identity. Refuse a change or removal
        // through the generic save before anything is persisted; unrelated
        // edits with the registered code intact proceed normally. Without an
        // entered tenant operation (single-school hosting) there is no
        // registered code and the save is unchanged.
        string? registeredSchoolCode = GetRegisteredSchoolCode(httpContext);
        if (request.Change is null)
        {
            return Results.BadRequest(new ApiErrorResponse(
                "INVALID_INPUT", "بيانات هوية المؤسسة مطلوبة.", "Validation", httpContext.TraceIdentifier));
        }
        if (IsRegisteredSchoolCodeChange(registeredSchoolCode, request.Change.SchoolCode))
        {
            return Results.Conflict(new ApiErrorResponse(
                SchoolIdentityService.RegisteredSchoolCodeErrorCode,
                "رمز المؤسسة الرسمي مسجّل في سجل المنصة ولا يمكن تغييره أو حذفه من إعدادات الهوية. أي تصحيح للرمز يمر عبر مراجعة سجل المنصة.",
                "Conflict", httpContext.TraceIdentifier));
        }

        SchoolIdentity saved = await identityService.SaveAsync(request.Change, ct).ConfigureAwait(false);
        configVersion.Bump();
        return Results.Ok(ToSchoolIdentityResponse(saved, registeredSchoolCode));
    }

    /// <summary>
    /// The registered official school code of the entered tenant operation, or
    /// <c>null</c> in single-school hosting and for tenants whose registry row
    /// carries no code. Never reads the editable identity row.
    /// </summary>
    internal static string? GetRegisteredSchoolCode(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        TenantOperationScope? tenantScope = httpContext.RequestServices.GetService<TenantOperationScope>();
        if (tenantScope is null)
        {
            return null;
        }

        string? registered;
        try
        {
            registered = tenantScope.RequireCurrent().RegisteredSchoolCode;
        }
        catch (InvalidOperationException)
        {
            // No entered tenant operation on this flow: single-school path.
            // Tenant data access itself still fails closed in the factories.
            return null;
        }

        string? trimmed = registered?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>True when a submitted code changes or clears a non-blank registered code.</summary>
    internal static bool IsRegisteredSchoolCodeChange(string? registeredSchoolCode, string? submittedSchoolCode)
    {
        string? registered = registeredSchoolCode?.Trim();
        if (string.IsNullOrEmpty(registered))
        {
            return false;
        }

        return !SchoolIdentityService.SchoolCodesMatch(submittedSchoolCode, registered);
    }

    private static SchoolIdentityResponse ToSchoolIdentityResponse(SchoolIdentity identity, string? registeredSchoolCode = null)
    {
        string? registered = registeredSchoolCode?.Trim();
        if (string.IsNullOrEmpty(registered))
        {
            registered = null;
        }

        return new SchoolIdentityResponse(
            registered is null ? identity : identity with { SchoolCode = registered },
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity.ToMap()))))
        {
            IsSchoolCodeReadOnly = registered is not null,
            RegisteredSchoolCode = registered,
            IsSchoolNameProvisional = identity.IsSchoolNameProvisional,
        };
    }

    private static async Task<IResult> GetUserDirectoryAsync(ServerRequestContextAccessor accessor,
        IActorProvider actor, IUserAdminOperations userAdmin, CancellationToken ct)
    {
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        AccessPolicy.Require(actor.Current, Capability.UserAdmin);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, "settings-users");
        return Results.Ok(await userAdmin.ListAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetUserByIdAsync(
        HttpContext httpContext,
        long userId, ServerRequestContextAccessor accessor,
        IActorProvider actor, IUserAdminOperations userAdmin, CancellationToken ct)
    {
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        AccessPolicy.Require(actor.Current, Capability.UserAdmin);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, "settings-users");
        UserAdminDto? user = await userAdmin.GetByIdAsync(userId, ct).ConfigureAwait(false);
        return user is null
            ? UserNotFound(httpContext, userId)
            : Results.Ok(user);
    }

    private static async Task<IResult> GetUserHistoryAsync(
        long userId, int? page, int? pageSize, ServerRequestContextAccessor accessor,
        IActorProvider actor, IUserAdminOperations userAdmin, CancellationToken ct)
    {
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        AccessPolicy.Require(actor.Current, Capability.UserAdmin);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, "settings-users");
        return Results.Ok(await userAdmin.GetHistoryAsync(
            userId,
            page ?? 1,
            pageSize ?? UserAdminService.DefaultHistoryPageSize,
            ct).ConfigureAwait(false));
    }

    private static async Task<IResult> CreateUserAsync(
        HttpContext httpContext, CreateUserRequest request, ServerRequestContextAccessor accessor,
        IUserAdminOperations userAdmin, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, "settings-users");
        try
        {
            if (GetFallbackDirectorPolicy(httpContext) is { } fallback
                && string.Equals(Roles.Normalize(request.Role), Roles.Directeur, StringComparison.Ordinal))
            {
                await fallback.EnsureLocalDirectorCreateAllowedAsync(ct).ConfigureAwait(false);
            }

            long id = await userAdmin.CreateAsync(request, ct).ConfigureAwait(false);
            configVersion.Bump();
            return Results.Ok(new AdminCreateUserResponse(id));
        }
        catch (LocalDirectorAdminUnavailableException)
        {
            return DirectorModeUnavailable(httpContext);
        }
    }

    private static async Task<IResult> UpdateUserProfileAsync(
        long userId, UpdateUserProfileRequest request, ServerRequestContextAccessor accessor,
        IUserAdminOperations userAdmin, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, "settings-users");

        UserAdminDto updated = await userAdmin.UpdateProfileAsync(userId, request, ct).ConfigureAwait(false);
        configVersion.Bump();
        return Results.Ok(updated);
    }

    private static async Task<IResult> SetUserRoleAsync(
        HttpContext httpContext, long userId, ChangeUserRoleRequest request, ServerRequestContextAccessor accessor,
        IUserAdminOperations userAdmin, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, "settings-users");
        try
        {
            if (GetFallbackDirectorPolicy(httpContext) is { } fallback)
            {
                await fallback.EnsureLocalDirectorRoleTransitionAllowedAsync(
                    userId, Roles.Normalize(request.Role) ?? request.Role, ct).ConfigureAwait(false);
            }

            UserAdminDto updated = await userAdmin.SetRoleAsync(userId, request, ct).ConfigureAwait(false);
            configVersion.Bump();
            return Results.Ok(updated);
        }
        catch (LocalDirectorAdminUnavailableException)
        {
            return DirectorModeUnavailable(httpContext);
        }
    }

    private static async Task<IResult> SetUserDisabledAsync(
        HttpContext httpContext, long userId, SetUserDisabledRequest request, ServerRequestContextAccessor accessor,
        IUserAdminOperations userAdmin, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, "settings-users");
        try
        {
            if (GetFallbackDirectorPolicy(httpContext) is { } fallback)
            {
                string targetRole = request.Disabled
                    ? string.Empty
                    : Roles.Normalize(request.Role) ?? request.Role ?? string.Empty;
                await fallback.EnsureLocalDirectorRoleTransitionAllowedAsync(userId, targetRole, ct)
                    .ConfigureAwait(false);
            }

            UserAdminDto updated = await userAdmin.SetDisabledAsync(userId, request, ct).ConfigureAwait(false);
            configVersion.Bump();
            return Results.Ok(updated);
        }
        catch (LocalDirectorAdminUnavailableException)
        {
            return DirectorModeUnavailable(httpContext);
        }
    }

    private static async Task<IResult> ResetUserPasswordAsync(
        HttpContext httpContext, long userId, ResetUserPasswordRequest request, ServerRequestContextAccessor accessor,
        IUserAdminOperations userAdmin, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, "settings-users");
        try
        {
            if (GetFallbackDirectorPolicy(httpContext) is { } fallback)
            {
                await fallback.EnsureLocalDirectorPasswordResetAllowedAsync(userId, ct).ConfigureAwait(false);
            }

            PasswordResetResult result = await userAdmin.ResetPasswordAsync(userId, request, ct).ConfigureAwait(false);
            configVersion.Bump();
            return Results.Ok(result);
        }
        catch (LocalDirectorAdminUnavailableException)
        {
            return DirectorModeUnavailable(httpContext);
        }
    }

    private static TenantLocalDirectorAdminPolicy? GetFallbackDirectorPolicy(HttpContext httpContext)
    {
        IServiceProvider services = httpContext.RequestServices;
        if (services.GetService<ILocalDirectorAdminPolicy>() is not null)
        {
            return null;
        }

        ISchoolSessionAssignmentValidator? validator = services.GetService<ISchoolSessionAssignmentValidator>();
        IDbContextFactory<Pencil2DbContext>? schoolFactory = services.GetService<IDbContextFactory<Pencil2DbContext>>();
        if (validator is null || schoolFactory is null || httpContext.GetTenantBinding() is not { } binding)
        {
            return null;
        }

        return new TenantLocalDirectorAdminPolicy(
            validator,
            schoolFactory,
            services.GetService<TenantOperationScope>(),
            new StaticHttpContextAccessor(httpContext));
    }

    private static IResult DirectorModeUnavailable(HttpContext httpContext) =>
        Results.Json(
            new ApiErrorResponse(
                SchoolSessionReasonCodes.Unavailable,
                "School entitlement mode could not be verified. Please retry.",
                "Availability",
                httpContext.TraceIdentifier),
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private sealed class StaticHttpContextAccessor(HttpContext httpContext) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = httpContext;
    }

    private static async Task<IResult> GetSettingValueAsync(
        string key, ServerRequestContextAccessor accessor, SettingsMinService settings, CancellationToken ct)
    {
        RequireAuthenticatedContext(accessor);
        string? value = await settings.GetAsync(key, ct).ConfigureAwait(false);
        return Results.Ok(new SettingKeyValueDto(key, value));
    }

    private static async Task<IResult> SetSettingValueAsync(
        string key, SettingKeyValueUpdateRequest request, ServerRequestContextAccessor accessor,
        SettingsMinService settings, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireAuthenticatedContext(accessor);
        await settings.SetAsync(key, request.Value, ct).ConfigureAwait(false);
        configVersion.Bump();
        return Results.Ok(new SettingKeyValueDto(key, request.Value));
    }

    private static async Task<IResult> RevokeUserSessionsAsync(
        HttpContext httpContext,
        long userId,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IUserAdminOperations userAdmin,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        RequireAuthenticatedContext(requestContextAccessor);
        AccessPolicy.Require(actorProvider.Current, Capability.UserAdmin);

        if (userId <= 0)
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_USER_ID", "Target user ID must be a positive integer.");
        }

        // The store re-reads the target under the account lock and throws
        // USER_NOT_FOUND if it vanished; this read only shapes the 404 response.
        UserAdminDto? target = await userAdmin.GetByIdAsync(userId, ct).ConfigureAwait(false);
        if (target is null)
        {
            return UserNotFound(httpContext, userId);
        }

        await userAdmin.RevokeSessionsAsync(userId, ct).ConfigureAwait(false);
        long updatedConfigVersion = configVersion.Bump();

        TimeProvider clock = httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        DateTimeOffset revokedAtUtc = clock.GetUtcNow();

        return Results.Ok(new RevokeUserSessionsResponse(
            userId,
            updatedConfigVersion,
            revokedAtUtc));
    }

    private static IResult UserNotFound(HttpContext httpContext, long userId) =>
        Results.NotFound(new ApiErrorResponse(
            UserAdminException.UserNotFoundCode,
            $"User '{userId}' was not found.",
            "NotFound",
            httpContext.TraceIdentifier));

    private static ServerRequestContext RequireAuthenticatedContext(ServerRequestContextAccessor accessor)
    {
        return accessor.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
    }

    private static bool TryParseTargetState(string rawState, out SchoolYearState targetState)
    {
        string normalized = rawState.Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "active":
            case "activate":
                targetState = SchoolYearState.Active;
                return true;

            case "closed":
            case "close":
                targetState = SchoolYearState.Closed;
                return true;

            case "reopened":
            case "reopen":
                targetState = SchoolYearState.Reopened;
                return true;

            default:
                targetState = default;
                return false;
        }
    }

    private static string FormatState(SchoolYearState state) => state switch
    {
        SchoolYearState.Preparing => "preparing",
        SchoolYearState.Active => "active",
        SchoolYearState.Closed => "closed",
        SchoolYearState.Reopened => "reopened",
        _ => "preparing",
    };

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
