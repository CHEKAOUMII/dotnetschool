using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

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
            .WithMetadata(new IdempotencyMetadata("calendar.year-transition", Capability.SchoolSettingsWrite))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapGet("/settings/bootstrap", GetSettingsBootstrapAsync);
        group.MapGet("/settings/school-identity", GetSchoolIdentityAsync);
        group.MapPut("/settings/school-identity", SaveSchoolIdentityAsync)
            .WithMetadata(new IdempotencyMetadata("settings.school-identity", Capability.SchoolSettingsWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapPost("/admin/users/{userId:long}/revoke-sessions", RevokeUserSessionsAsync);
        group.MapGet("/admin/users", GetUserDirectoryAsync);
        group.MapPost("/admin/users", CreateUserAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.create", Capability.UserAdmin, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPut("/admin/users/{userId:long}/role", SetUserRoleAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.role", Capability.UserAdmin, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPut("/admin/users/{userId:long}/disabled", SetUserDisabledAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.disabled", Capability.UserAdmin, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPut("/admin/users/{userId:long}/cycles", SetUserCycleAccessAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.cycles", Capability.UserAdmin, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/admin/users/{userId:long}/reset-password", ResetUserPasswordAsync)
            .WithMetadata(new IdempotencyMetadata("admin.users.reset-password", Capability.UserAdmin, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapGet("/settings/kv/{key}", GetSettingValueAsync);
        group.MapPut("/settings/kv/{key}", SetSettingValueAsync)
            .WithMetadata(new IdempotencyMetadata("settings.kv.set", Capability.SchoolSettingsWrite, IdempotencyTransactionMode.AfterHandler))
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
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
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
        ISchoolCalendar calendar,
        SchoolCalendarService calendarService,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        RequireActiveContext(requestContextAccessor);

        string unescapedYear = Uri.UnescapeDataString(year ?? string.Empty);
        string normalizedYear;
        try
        {
            normalizedYear = SchoolYearCalendar.ValidateSchoolYear(unescapedYear);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(httpContext, "INVALID_SCHOOL_YEAR", ex.Message);
        }

        if (request is null || string.IsNullOrWhiteSpace(request.TargetState))
        {
            return BadRequest(httpContext, "INVALID_INPUT", "TargetState is required.");
        }

        if (!TryParseTargetState(request.TargetState, out SchoolYearState targetState))
        {
            return BadRequest(
                httpContext,
                "INVALID_TARGET_STATE",
                $"Unsupported target state '{request.TargetState.Trim()}'.");
        }

        TimeProvider clock = httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        DateTimeOffset localNow = clock.GetLocalNow();

        // Read authoritative current state directly from the database (not potentially stale local cache).
        IDbContextFactory<Pencil2DbContext> dbFactory =
            httpContext.RequestServices.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        SchoolYearCalendar? persistedCalendar = await ReadAuthoritativeYearAsync(dbFactory, normalizedYear, ct)
            .ConfigureAwait(false);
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

                await calendarService
                    .ReopenYearAsync(normalizedYear, request.Reason ?? string.Empty, until: null, ct)
                    .ConfigureAwait(false);
                break;

            case SchoolYearState.Closed:
                AccessPolicy.Require(actorProvider.Current, Capability.SchoolSettingsWrite);
                await calendarService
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

                await calendarService
                    .UpdateYearDatesAsync(normalizedYear, effectiveStart, currentCalendar.EndDate, ct)
                    .ConfigureAwait(false);
                break;

            default:
                return BadRequest(
                    httpContext,
                    "INVALID_TARGET_STATE",
                    $"Unsupported target state '{request.TargetState.Trim()}'.");
        }

        // The transition has already committed in the database: do not fail the HTTP response (which would
        // cause IdempotencyEndpointFilter to abandon the claim and allow duplicate execution) if local
        // cache refresh or config-version bump hits a transient error.
        SchoolYearState currentState = targetState;
        try
        {
            await calendar.RefreshAsync(ct).ConfigureAwait(false);
            currentState = calendar.Snapshot.GetState(normalizedYear, clock.GetLocalNow());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Serilog.Log.Warning(ex, "Post-commit SchoolCalendar.RefreshAsync failed for year {SchoolYear}.", normalizedYear);
        }

        long updatedConfigVersion;
        try
        {
            updatedConfigVersion = configVersion.Bump();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Serilog.Log.Warning(ex, "Post-commit ConfigVersion.Bump failed for year {SchoolYear}.", normalizedYear);
            updatedConfigVersion = 0;
        }

        return Results.Ok(new CalendarYearTransitionResponse(
            normalizedYear,
            FormatState(previousState),
            FormatState(currentState),
            updatedConfigVersion));
    }

    private static async Task<IResult> GetSettingsBootstrapAsync(
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthenticatedContext(requestContextAccessor);
        string cycleCode = requestContext.ActiveCycleCode?.Trim() ?? string.Empty;
        string resolvedRole = Roles.ResolveRole(requestContext.Session.Role);

        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var identityRows = await db.SchoolIdentity
            .AsNoTracking()
            .Where(r => r.Key == SchoolIdentityKeys.SchoolName
                || r.Key == SchoolIdentityKeys.Academy
                || r.Key == SchoolIdentityKeys.Directorate
                || r.Key == SchoolIdentityKeys.SchoolCode)
            .Select(r => new { r.Key, r.Value })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var pageAccessRows = await db.PageRoleAccess
            .AsNoTracking()
            .Select(r => new { r.PageKey, r.Role, r.Allowed })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        string? schoolName = null;
        string? academyName = null;
        string? provinceName = null;
        string? schoolCode = null;
        Dictionary<string, HashSet<string>> pageOverrides = new(StringComparer.OrdinalIgnoreCase);

        foreach (var row in identityRows)
        {
            string? normalizedValue = NullIfWhiteSpace(row.Value);
            switch (row.Key)
            {
                case SchoolIdentityKeys.SchoolName:
                    schoolName = normalizedValue;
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

        foreach (var row in pageAccessRows)
        {
            string pageKey = PageAccess.NormalizePageKey(row.PageKey);
            if (pageKey.Length == 0)
            {
                continue;
            }

            if (!pageOverrides.TryGetValue(pageKey, out HashSet<string>? allowedRoles))
            {
                allowedRoles = new HashSet<string>(StringComparer.Ordinal);
                pageOverrides[pageKey] = allowedRoles;
            }

            if (row.Allowed)
            {
                allowedRoles.Add(Roles.ResolveRole(row.Role));
            }
        }

        IReadOnlyList<string> allowedPages = ResolveAllowedPages(resolvedRole, pageOverrides);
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
            schoolCode,
            allowedPages,
            grantedCapabilities)
        {
            SupportsTimetableRoomScope = true,
            SupportsTimetableWorkspace = true,
            SupportsFullStudentProfile = true,
            SupportsTeacherManagement = true,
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
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ISchoolIdentityStore identityStore,
        CancellationToken ct)
    {
        ServerRequestContext context = RequireAuthenticatedContext(requestContextAccessor);
        await ServerPageAccessGuard.RequirePageAccessAsync(dbFactory, context.Session.Role, "settings-school", ct)
            .ConfigureAwait(false);
        SchoolIdentity identity = await identityStore.GetAsync(ct).ConfigureAwait(false);
        return Results.Ok(ToSchoolIdentityResponse(identity));
    }

    private static async Task<IResult> SaveSchoolIdentityAsync(
        SchoolIdentityUpdateRequest request, HttpContext httpContext, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, AmbientDbScope dbScope, ISchoolIdentityService identityService,
        IConfigVersionService configVersion, CancellationToken ct)
    {
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        await ServerPageAccessGuard.RequirePageAccessAsync(dbFactory, context.Session.Role, "settings-school", ct)
            .ConfigureAwait(false);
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

        SchoolIdentity saved = await identityService.SaveAsync(request.Change, ct).ConfigureAwait(false);
        configVersion.Bump();
        return Results.Ok(ToSchoolIdentityResponse(saved));
    }

    private static SchoolIdentityResponse ToSchoolIdentityResponse(SchoolIdentity identity) =>
        new(identity, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity.ToMap()))));

    private static async Task<IResult> GetUserDirectoryAsync(ServerRequestContextAccessor accessor,
        IActorProvider actor, IDbContextFactory<Pencil2DbContext> dbFactory, IUserAdminStore users, CancellationToken ct)
    {
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        AccessPolicy.Require(actor.Current, Capability.UserAdmin);
        await ServerPageAccessGuard.RequirePageAccessAsync(dbFactory, context.Session.Role, "settings-users", ct).ConfigureAwait(false);
        return Results.Ok(await users.ListAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> CreateUserAsync(
        CreateUserRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        UserAdminService userAdmin, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        await ServerPageAccessGuard.RequirePageAccessAsync(dbFactory, context.Session.Role, "settings-users", ct).ConfigureAwait(false);
        long id = await userAdmin.CreateAsync(request, ct).ConfigureAwait(false);
        configVersion.Bump();
        return Results.Ok(new AdminCreateUserResponse(id));
    }

    private static async Task<IResult> SetUserRoleAsync(
        long userId, AdminSetRoleRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, UserAdminService userAdmin,
        IOpaqueSessionStore sessionStore, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        await ServerPageAccessGuard.RequirePageAccessAsync(dbFactory, context.Session.Role, "settings-users", ct).ConfigureAwait(false);
        await userAdmin.SetRoleAsync(userId, request.Role, ct).ConfigureAwait(false);
        await sessionStore.RevokeAllForUserAsync(userId, ct).ConfigureAwait(false);
        configVersion.Bump();
        return Results.Ok(true);
    }

    private static async Task<IResult> SetUserDisabledAsync(
        long userId, AdminSetDisabledRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, UserAdminService userAdmin,
        IOpaqueSessionStore sessionStore, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        await ServerPageAccessGuard.RequirePageAccessAsync(dbFactory, context.Session.Role, "settings-users", ct).ConfigureAwait(false);
        await userAdmin.SetDisabledAsync(userId, request.Disabled, ct).ConfigureAwait(false);
        if (request.Disabled)
        {
            await sessionStore.RevokeAllForUserAsync(userId, ct).ConfigureAwait(false);
        }

        configVersion.Bump();
        return Results.Ok(true);
    }

    private static async Task<IResult> SetUserCycleAccessAsync(
        long userId, AdminSetCycleAccessRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, UserAdminService userAdmin,
        IOpaqueSessionStore sessionStore, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        await ServerPageAccessGuard.RequirePageAccessAsync(dbFactory, context.Session.Role, "settings-users", ct).ConfigureAwait(false);
        await userAdmin.SetCycleAccessAsync(userId, request.CycleCodes, ct).ConfigureAwait(false);
        await sessionStore.RevokeAllForUserAsync(userId, ct).ConfigureAwait(false);
        configVersion.Bump();
        return Results.Ok(true);
    }

    private static async Task<IResult> ResetUserPasswordAsync(
        long userId, AdminResetPasswordRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, UserAdminService userAdmin,
        IOpaqueSessionStore sessionStore, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        await ServerPageAccessGuard.RequirePageAccessAsync(dbFactory, context.Session.Role, "settings-users", ct).ConfigureAwait(false);
        PasswordResetResult result = await userAdmin.ResetPasswordAsync(userId, request.NewPassword, ct).ConfigureAwait(false);
        await sessionStore.RevokeAllForUserAsync(userId, ct).ConfigureAwait(false);
        configVersion.Bump();
        return Results.Ok(result);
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
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IOpaqueSessionStore sessionStore,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        RequireAuthenticatedContext(requestContextAccessor);
        AccessPolicy.Require(actorProvider.Current, Capability.UserAdmin);

        if (userId <= 0)
        {
            return BadRequest(httpContext, "INVALID_USER_ID", "Target user ID must be a positive integer.");
        }

        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        bool userExists = await db.Users
            .AsNoTracking()
            .AnyAsync(u => u.Id == userId, ct)
            .ConfigureAwait(false);

        if (!userExists)
        {
            return Results.NotFound(new ApiErrorResponse(
                "USER_NOT_FOUND",
                $"User '{userId}' was not found.",
                "NotFound",
                httpContext.TraceIdentifier));
        }

        await sessionStore.RevokeAllForUserAsync(userId, ct).ConfigureAwait(false);
        long updatedConfigVersion = configVersion.Bump();

        TimeProvider clock = httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        DateTimeOffset revokedAtUtc = clock.GetUtcNow();

        return Results.Ok(new RevokeUserSessionsResponse(
            userId,
            updatedConfigVersion,
            revokedAtUtc));
    }

    private static ServerRequestContext RequireAuthenticatedContext(ServerRequestContextAccessor accessor)
    {
        return accessor.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
    }

    private static ServerRequestContext RequireActiveContext(ServerRequestContextAccessor accessor)
    {
        ServerRequestContext context = RequireAuthenticatedContext(accessor);
        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        return context;
    }

    private static IReadOnlyList<string> ResolveAllowedPages(
        string resolvedRole,
        Dictionary<string, HashSet<string>> pageOverrides)
    {
        HashSet<string> allPageIds = new(RoleCapabilities.PageIds, StringComparer.OrdinalIgnoreCase);
        foreach (string overridePageKey in pageOverrides.Keys)
        {
            allPageIds.Add(overridePageKey);
        }

        bool isBypassRole = string.Equals(resolvedRole, Roles.Developer, StringComparison.OrdinalIgnoreCase)
            || string.Equals(resolvedRole, Roles.Admin, StringComparison.OrdinalIgnoreCase);

        if (isBypassRole)
        {
            return allPageIds
                .OrderBy(static id => id, StringComparer.Ordinal)
                .ToArray();
        }

        List<string> allowed = [];
        foreach (string pageId in allPageIds)
        {
            bool isAllowed = pageOverrides.TryGetValue(pageId, out HashSet<string>? overrideRoles)
                ? overrideRoles.Contains(resolvedRole)
                : RoleCapabilities.CanViewPage(resolvedRole, pageId);

            if (isAllowed)
            {
                allowed.Add(pageId);
            }
        }

        allowed.Sort(StringComparer.Ordinal);
        return allowed;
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

    private static async Task<SchoolYearCalendar?> ReadAuthoritativeYearAsync(
        IDbContextFactory<Pencil2DbContext> dbFactory,
        string normalizedYear,
        CancellationToken ct)
    {
        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        SchoolYearRow? row = await db.SchoolYears
            .AsNoTracking()
            .FirstOrDefaultAsync(y => y.SchoolYear == normalizedYear, ct)
            .ConfigureAwait(false);
        return row is null
            ? null
            : new SchoolYearCalendar(
                SchoolYear: row.SchoolYear,
                StartDate: row.StartDate,
                EndDate: row.EndDate,
                ClosedAt: row.ClosedAt,
                ReopenedByUserId: row.ReopenedByUserId,
                ReopenedAt: row.ReopenedAt,
                ReopenUntil: row.ReopenUntil,
                ReopenReason: row.ReopenReason,
                Id: row.Id,
                PersistedState: row.State);
    }

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));
}
