using System.Collections.Frozen;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Coarse daily absences screen, save, historical correction, analytics, and correction-prepare endpoints.
/// </summary>
public static class DailyAbsencesEndpoints
{
    /// <summary>
    /// Capability names accepted by correction-prepare, taken from the fixed catalog
    /// so a new capability is decodable without a second list to keep in step.
    /// </summary>
    private static readonly FrozenDictionary<string, Capability> NamedCapabilities =
        RoleCapabilities.AllFixed.ToFrozenDictionary(static capability => capability.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Maps daily absences, historical correction, and correction-prepare routes under <c>/api/v1</c>.</summary>
    public static RouteGroupBuilder MapDailyAbsencesEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1");

        group.MapGet("/absences/daily-screen", GetDailyScreenAsync);

        // Checked clients use a route that older servers cannot accept without applying the slot changes.
        foreach (string route in new[] { "/absences/daily-save", "/absences/daily-save-checked" })
        {
            group.MapPost(route, SaveDailyAbsencesAsync)
                .WithMetadata(new IdempotencyMetadata("absences.daily-save", Capability.AbsencesWrite, IdempotencyTransactionMode.Filter))
                .AddEndpointFilter<IdempotencyEndpointFilter>();
        }

        group.MapGet("/absences/historical-snapshot", GetHistoricalSnapshotAsync);
        group.MapPost("/absences/historical-correct", CorrectHistoricalDayAsync)
            .WithMetadata(new IdempotencyMetadata("absences.historical-correct", Capability.AbsencesWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapGet("/absences/analytics", GetAnalyticsAsync);

        group.MapPost("/corrections/prepare", PrepareCorrection);

        return group;
    }

    private static async Task<IResult> GetDailyScreenAsync(
        HttpContext httpContext,
        string? schoolYear,
        string? section,
        string? date,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository studentRepository,
        IAbsenceRepository absenceRepository,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            "absence-daily");

        string cycleCode = requestContext.ActiveCycleCode!.Trim();
        string? resolvedSchoolYear = ResolveSchoolYear(schoolYear, requestContext);
        if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
        {
            return BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The schoolYear query parameter is required.");
        }

        if (requestContext.SelectedSchoolYear is { } sessionYear && sessionYear != resolvedSchoolYear)
        {
            return BadRequest(httpContext, "ABSENCE_SCOPE_MISMATCH",
                "The absence school year must match the session school year.");
        }

        if (string.IsNullOrWhiteSpace(section))
        {
            return BadRequest(httpContext, "SECTION_REQUIRED", "The section query parameter is required.");
        }

        if (string.IsNullOrWhiteSpace(date)
            || !DateOnly.TryParseExact(
                date.Trim(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateOnly absenceDate))
        {
            return BadRequest(httpContext, "INVALID_DATE", "The date query parameter must be formatted as yyyy-MM-dd.");
        }

        string normalizedSection = section.Trim();
        IHolidayProvider? holidayProvider = httpContext.RequestServices.GetService<IHolidayProvider>();
        AmbientDbScope? ambientDbScope = httpContext.RequestServices.GetService<AmbientDbScope>();

        (IReadOnlyList<Student> students,
            IReadOnlyList<AbsenceDay> absenceDays,
            IReadOnlyList<ClassSessionStatus> sessionStatuses,
            bool isHoliday) = ambientDbScope is not null
            ? await ambientDbScope.ReadAsync(
                    token => LoadScreenDataAsync(
                        studentRepository,
                        absenceRepository,
                        holidayProvider,
                        resolvedSchoolYear,
                        cycleCode,
                        normalizedSection,
                        absenceDate,
                        token),
                    ct)
                .ConfigureAwait(false)
            : await LoadScreenDataAsync(
                    studentRepository,
                    absenceRepository,
                    holidayProvider,
                    resolvedSchoolYear,
                    cycleCode,
                    normalizedSection,
                    absenceDate,
                    ct)
                .ConfigureAwait(false);

        List<DailyAbsenceStudentDto> studentDtos = students
            .Select(student => new DailyAbsenceStudentDto(
                student.Id,
                student.Code,
                student.FullName,
                student.Section,
                StudentStatusCodes.ToCode(student.Status)))
            .ToList();

        List<DailyAbsenceRowDto> absenceDayDtos = absenceDays
            .Select(day => new DailyAbsenceRowDto(
                day.StudentCode,
                AbsenceTypeText.ToText(day.AbsenceType),
                day.Hours,
                day.IsFullDay,
                string.IsNullOrWhiteSpace(day.Slots) ? null : day.Slots,
                day.Reason))
            .ToList();

        List<DailySessionStatusDto> sessionStatusDtos = sessionStatuses
            .Select(status => new DailySessionStatusDto(
                status.Slot,
                status.Status))
            .ToList();

        DailyAbsencesScreenResponse response = new(
            resolvedSchoolYear,
            cycleCode,
            normalizedSection,
            absenceDate,
            isHoliday,
            HolidayName: null,
            studentDtos,
            absenceDayDtos,
            sessionStatusDtos);

        return Results.Ok(response);
    }

    private static async Task<(
        IReadOnlyList<Student> Students,
        IReadOnlyList<AbsenceDay> AbsenceDays,
        IReadOnlyList<ClassSessionStatus> SessionStatuses,
        bool IsHoliday)> LoadScreenDataAsync(
        IStudentRepository studentRepository,
        IAbsenceRepository absenceRepository,
        IHolidayProvider? holidayProvider,
        string schoolYear,
        string cycleCode,
        string section,
        DateOnly absenceDate,
        CancellationToken ct)
    {
        IReadOnlyList<Student> students = await studentRepository
            .SearchAsync(schoolYear, cycleCode, string.Empty, section, string.Empty, ct)
            .ConfigureAwait(false);

        IReadOnlyList<AbsenceDay> absenceDays = await absenceRepository
            .ListDaysAsync(schoolYear, cycleCode, section, absenceDate, ct)
            .ConfigureAwait(false);

        IReadOnlyList<ClassSessionStatus> sessionStatuses = await absenceRepository
            .GetSessionStatusesAsync(schoolYear, cycleCode, section, absenceDate, ct)
            .ConfigureAwait(false);

        bool isHoliday = holidayProvider?.IsHoliday(absenceDate) ?? false;

        return (students, absenceDays, sessionStatuses, isHoliday);
    }

    private static async Task<IResult> SaveDailyAbsencesAsync(
        HttpContext httpContext,
        SaveDailyAbsencesRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository studentRepository,
        AbsenceService absenceService,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            "absence-daily");
        string cycleCode = requestContext.ActiveCycleCode!.Trim();

        if (request.ConfirmedCorrection is not null)
        {
            return BadRequest(
                httpContext,
                "USE_HISTORICAL_CORRECTION_ENDPOINT",
                "Historical absence corrections must be submitted to POST /api/v1/absences/historical-correct.");
        }

        if (string.IsNullOrWhiteSpace(request.SchoolYear) || string.IsNullOrWhiteSpace(request.Section))
        {
            return BadRequest(httpContext, "INVALID_INPUT", "SchoolYear and Section are required.");
        }

        string schoolYear = request.SchoolYear.Trim();
        string section = request.Section.Trim();

        // Validate that the submitted absence date belongs to the supplied data school year.
        string derivedYear;
        try
        {
            SchoolYearCalendar.ValidateSchoolYear(schoolYear);
            derivedYear = SchoolYearCalendar.FromDate(request.AbsenceDate);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(httpContext, "INVALID_SCHOOL_YEAR", ex.Message);
        }

        if (!string.Equals(derivedYear, schoolYear, StringComparison.Ordinal))
        {
            return BadRequest(
                httpContext,
                "DATE_SCHOOL_YEAR_MISMATCH",
                $"Absence date {request.AbsenceDate:yyyy-MM-dd} belongs to school year '{derivedYear}', not '{schoolYear}'.");
        }

        if (request.CycleCode is { } requestCycle && requestCycle != cycleCode
            || requestContext.SelectedSchoolYear is { } sessionYear && sessionYear != schoolYear)
        {
            return BadRequest(httpContext, "ABSENCE_SCOPE_MISMATCH",
                "The absence destination must match the active cycle and session school year.");
        }

        if (!TryMapDayRows(request.DayRows ?? [], schoolYear, cycleCode, request.AbsenceDate, out List<AbsenceDay> dayRows, out string? rowError))
        {
            return BadRequest(httpContext, "INVALID_ABSENCE_ROW", rowError!);
        }

        List<string> deleteCodes = (request.DeleteStudentCodes ?? [])
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .ToList();

        if (!TryMapSessionStatuses(request.SessionStatuses, schoolYear, cycleCode, section, request.AbsenceDate, out List<ClassSessionStatus>? sessionStatuses, out string? statusError))
        {
            return BadRequest(httpContext, "INVALID_SESSION_STATUS", statusError!);
        }

        List<ClassSessionStatusChange>? sessionStatusChanges = null;
        if (request.SessionStatusChanges is { } changes)
        {
            if (sessionStatuses is not null || !TryMapSessionStatusChanges(changes, out sessionStatusChanges))
            {
                return BadRequest(httpContext, "INVALID_SESSION_STATUS",
                    "Send either a full replacement or one valid change per session slot.");
            }
        }

        // Verify all targeted students belong to the submitted section in (schoolYear, cycleCode).
        HashSet<string> affectedCodes = new(StringComparer.Ordinal);
        foreach (AbsenceDay row in dayRows)
        {
            affectedCodes.Add(row.StudentCode);
        }

        foreach (string code in deleteCodes)
        {
            affectedCodes.Add(code);
        }

        if (affectedCodes.Count > 0)
        {
            IReadOnlyList<Student> sectionStudents = await studentRepository
                .SearchAsync(schoolYear, cycleCode, string.Empty, section, string.Empty, ct)
                .ConfigureAwait(false);
            HashSet<string> sectionMemberCodes = new(
                sectionStudents
                    .Where(s => string.Equals(s.Section?.Trim(), section, StringComparison.Ordinal))
                    .Select(s => s.Code.Trim()),
                StringComparer.Ordinal);

            foreach (string code in affectedCodes)
            {
                if (!sectionMemberCodes.Contains(code))
                {
                    return BadRequest(
                        httpContext,
                        "STUDENT_SECTION_MISMATCH",
                        $"Student '{code}' does not belong to section '{section}' in '{schoolYear}' ({cycleCode}).");
                }
            }
        }

        List<AbsenceDay>? expectedDays = null;
        if (request.ExpectedDayRows is { } opened)
        {
            if (!TryMapDayRows(opened, schoolYear, cycleCode, request.AbsenceDate, out expectedDays, out string? error))
            {
                return BadRequest(httpContext, "INVALID_ABSENCE_BASELINE", error!);
            }

            if (expectedDays.Any(row => !affectedCodes.Contains(row.StudentCode)) ||
                expectedDays.Select(row => row.StudentCode).Distinct(StringComparer.Ordinal).Count() != expectedDays.Count ||
                affectedCodes.Count != dayRows.Count + deleteCodes.Count)
            {
                return BadRequest(httpContext, "INVALID_ABSENCE_BASELINE", "Expected one change per targeted student.");
            }
        }

        int savedCount = await absenceService.RecordDailySaveAsync(
                schoolYear,
                section,
                request.AbsenceDate,
                dayRows,
                deleteCodes,
                sessionStatuses,
                expectedDays,
                ct,
                sessionStatusChanges)
            .ConfigureAwait(false);

        string operationId = ResolveOperationId(httpContext, requestContext);
        return Results.Ok(new SaveDailyAbsencesResponse(savedCount, operationId, configVersion.CurrentVersion));
    }

    private static async Task<IResult> GetHistoricalSnapshotAsync(
        HttpContext httpContext,
        long studentId,
        string schoolYear,
        DateOnly date,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        AbsenceService absenceService,
        CancellationToken ct)
    {
        ServerRequestContext context = RequireActiveContext(requestContextAccessor);
        ServerPageAccessGuard.RequirePageAccess(
            context.Session.Role,
            "absence-daily");
        if (studentId <= 0 || string.IsNullOrWhiteSpace(schoolYear))
        {
            return BadRequest(httpContext, "INVALID_INPUT", "A student ID and school year are required.");
        }

        httpContext.Response.Headers.CacheControl = "no-store";
        AbsenceCorrectionSnapshot? snapshot = await absenceService.GetHistoricalCorrectionSnapshotAsync(
            studentId, schoolYear, date, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return Results.NotFound(new ApiErrorResponse("ABSENCE_CORRECTION_STUDENT_NOT_FOUND",
                "The student was not found in the selected academic scope.", "Validation", httpContext.TraceIdentifier));
        }

        // Keep the authoritative fingerprint while projecting only active rows in the selected cycle.
        HistoricalAbsenceDayStateDto[] otherDays = snapshot.MonthDayRows
            .Where(row => row.DeletedAt is null && row.CycleCode == snapshot.CycleCode && row.AbsenceDate != date)
            .Select(row => ToHistoricalDayState(row) with { Reason = null }).ToArray();
        HistoricalAbsenceMonthlyStateDto[] totals = snapshot.MonthlyRows
            .Where(row => row.DeletedAt is null && row.CycleCode == snapshot.CycleCode)
            .Select(row => new HistoricalAbsenceMonthlyStateDto(row.Id, row.StudentId, row.AbsenceDate,
                row.Month, AbsenceTypeText.ToText(row.AbsenceType), row.Hours, row.Days, row.CreatedAt)).ToArray();
        return Results.Ok(new HistoricalAbsenceSnapshotDto(
            snapshot.StudentId, snapshot.StudentCode, snapshot.StudentName, snapshot.Section,
            snapshot.SchoolYear, snapshot.CycleCode, snapshot.AbsenceDate,
            snapshot.Day is { } day ? ToHistoricalDayState(day) : null, otherDays, totals, snapshot.StateHash));
    }

    private static HistoricalAbsenceDayStateDto ToHistoricalDayState(AbsenceDayCorrectionState row) => new(
        row.Id, row.StudentId, row.AbsenceDate, row.IsFullDay, row.Slots, row.Hours,
        AbsenceTypeText.ToText(row.AbsenceType), row.Reason, row.Source, row.CreatedAt);

    private static async Task<IResult> CorrectHistoricalDayAsync(
        HttpContext httpContext,
        HistoricalAbsenceCorrectRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        AbsenceService absenceService,
        IServerCorrectionTokenService correctionTokenService,
        IConfigVersionService configVersion,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            "absence-daily");
        string cycleCode = requestContext.ActiveCycleCode!.Trim();

        if (request.ConfirmedCorrection is null)
        {
            return BadRequest(httpContext, "CORRECTION_CONFIRMATION_REQUIRED", "A confirmed correction envelope is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ConfirmedCorrection.Reason))
        {
            return BadRequest(httpContext, "CORRECTION_REASON_REQUIRED", "A non-empty correction reason is required.");
        }

        List<AbsenceMonthlyImpact> impacts = [];
        foreach (HistoricalAbsenceMonthlyImpactDto dto in request.ExpectedImpact ?? [])
        {
            if (!TryParseStrictAbsenceType(dto.AbsenceType, out AbsenceType impactType))
            {
                return BadRequest(httpContext, "INVALID_ABSENCE_TYPE", $"Unsupported absence type '{dto.AbsenceType}'.");
            }

            impacts.Add(new AbsenceMonthlyImpact(impactType, dto.OldHours, dto.OldDays, dto.NewHours, dto.NewDays));
        }

        AbsenceDayCorrectionProposal? proposal = null;
        if (request.ProposedDay is { } prop)
        {
            if (!TryParseStrictAbsenceType(prop.AbsenceType, out AbsenceType propType))
            {
                return BadRequest(httpContext, "INVALID_ABSENCE_TYPE", $"Unsupported absence type '{prop.AbsenceType}'.");
            }

            proposal = new AbsenceDayCorrectionProposal(
                prop.IsFullDay,
                prop.Slots ?? string.Empty,
                prop.Hours,
                propType,
                prop.Reason);
        }

        AbsenceCorrectionRequest correctionRequest = new(
            StudentId: request.StudentId,
            StudentCode: request.StudentCode?.Trim() ?? string.Empty,
            SchoolYear: request.SchoolYear?.Trim() ?? string.Empty,
            CycleCode: cycleCode,
            Section: request.Section?.Trim() ?? string.Empty,
            AbsenceDate: request.AbsenceDate,
            ExpectedDayId: request.ExpectedDayId,
            ExpectedStateHash: request.ExpectedStateHash?.Trim() ?? string.Empty,
            ExpectedImpact: impacts,
            ProposedDay: proposal,
            Reason: request.ConfirmedCorrection.Reason.Trim());

        // Compute the authoritative operation (including student-ID/date target & full SHA-256 input digest) server-side.
        CorrectionOperation expectedOperation = AbsenceCorrection.For(correctionRequest);

        string operationId = ResolveOperationId(httpContext, requestContext);
        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Historical absence corrections require an idempotency claim.");
        return await correctionTokenService.ExecuteWithConfirmedCorrectionAsync(request.ConfirmedCorrection, expectedOperation,
            async correctionCt =>
            {
                try
                {
                    return await unitOfWork.ExecuteAsync(async writeCt =>
                    {
                        await absenceService.CorrectHistoricalDayAsync(correctionRequest, writeCt).ConfigureAwait(false);
                        IResult response = Results.Ok(new HistoricalAbsenceCorrectResponse(operationId, configVersion.CurrentVersion));
                        await writeOutcome(response, writeCt).ConfigureAwait(false);
                        return response;
                    }, correctionCt).ConfigureAwait(false);
                }
                catch
                {
                    if (unitOfWork is IDataTransactionObservation { LastDataTransactionRolledBack: true })
                    {
                        requestContext.RestoreCorrectionOnRollback?.Invoke();
                    }

                    throw;
                }
                finally
                {
                    requestContext.RestoreCorrectionOnRollback = null;
                }
            }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> GetAnalyticsAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IAbsenceRepository absenceRepository,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            "absence-analytics");

        string cycleCode = requestContext.ActiveCycleCode!.Trim();
        string? resolvedSchoolYear = ResolveSchoolYear(schoolYear, requestContext);
        if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
        {
            return BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The schoolYear query parameter is required.");
        }

        AbsenceAnalyticsDto analytics = await absenceRepository
            .GetAnalyticsAsync(resolvedSchoolYear, cycleCode, ct)
            .ConfigureAwait(false);
        AbsenceStatsDto stats = analytics.Stats;
        return Results.Ok(new AbsenceAnalyticsResponse(
            analytics.TotalRecords,
            stats.TotalHours,
            analytics.TotalDays,
            analytics.StudentAbsenceHours.OrderByDescending(hours => hours).ToArray())
        {
            Details = new AbsenceAnalyticsDetailsDto(
                stats.BySection.Select(row => new AbsenceAnalyticsSectionDto(
                    row.Section, row.TotalHours, row.StudentsCount)).ToArray(),
                stats.ByMonth.Select(row => new AbsenceAnalyticsMonthDto(row.Month, row.TotalHours)).ToArray(),
                stats.TopAbsentees.Select(row => new AbsenceAnalyticsStudentDto(
                    row.StudentId, row.StudentCode, row.FullName, row.Section, row.TotalHours)).ToArray()),
        });
    }

    private static IResult PrepareCorrection(
        HttpContext httpContext,
        CorrectionPrepareRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IServerCorrectionTokenService correctionTokenService)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireActiveContext(requestContextAccessor);

        if (string.IsNullOrWhiteSpace(request.OperationName)
            || string.IsNullOrWhiteSpace(request.SchoolYear)
            || string.IsNullOrWhiteSpace(request.CycleCode)
            || string.IsNullOrWhiteSpace(request.CapabilityName)
            || string.IsNullOrWhiteSpace(request.EntityType)
            || string.IsNullOrWhiteSpace(request.EntityId))
        {
            return BadRequest(
                httpContext,
                "INVALID_INPUT",
                "OperationName, SchoolYear, CycleCode, CapabilityName, EntityType, and EntityId are required.");
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return BadRequest(httpContext, "CORRECTION_REASON_REQUIRED", "A non-empty correction reason is required.");
        }

        if (!TryParseCapability(request.CapabilityName, out Capability capability))
        {
            return BadRequest(httpContext, "INVALID_CAPABILITY", $"Unknown capability '{request.CapabilityName}'.");
        }

        CorrectionOperation operation = new(
            request.OperationName.Trim(),
            request.SchoolYear.Trim(),
            request.CycleCode.Trim(),
            capability,
            new CorrectionTarget(
                request.EntityType.Trim(),
                request.EntityId.Trim(),
                string.IsNullOrWhiteSpace(request.RelatedSection) ? null : request.RelatedSection.Trim(),
                string.IsNullOrWhiteSpace(request.InputDigest) ? null : request.InputDigest.Trim(),
                request.SectionSpecified));

        CorrectionPrepareResponse response = correctionTokenService.Prepare(operation, request.Reason);
        return Results.Ok(response);
    }

    private static ServerRequestContext RequireActiveContext(ServerRequestContextAccessor accessor)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        return context;
    }

    private static string? ResolveSchoolYear(string? requestedSchoolYear, ServerRequestContext requestContext)
    {
        string? sessionYear = string.IsNullOrWhiteSpace(requestContext.SelectedSchoolYear)
            ? null
            : requestContext.SelectedSchoolYear.Trim();
        string? explicitYear = string.IsNullOrWhiteSpace(requestedSchoolYear)
            ? null
            : requestedSchoolYear.Trim();
        if (sessionYear is not null
            && explicitYear is not null
            && !string.Equals(sessionYear, explicitYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "The requested school year does not match the selected session school year.",
                "SESSION_SCHOOL_YEAR_MISMATCH");
        }

        return explicitYear ?? sessionYear;
    }

    private static string ResolveOperationId(HttpContext httpContext, ServerRequestContext requestContext) =>
        !string.IsNullOrWhiteSpace(requestContext.OperationId)
            ? requestContext.OperationId
            : httpContext.Request.Headers[Pencil2HttpHeaders.OperationId].FirstOrDefault()?.Trim() ?? string.Empty;

    private static bool TryParseStrictAbsenceType(string? raw, out AbsenceType parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (string.Equals(trimmed, AbsenceTypeText.Justified, StringComparison.OrdinalIgnoreCase))
        {
            parsed = AbsenceType.Justified;
            return true;
        }

        if (string.Equals(trimmed, AbsenceTypeText.Unjustified, StringComparison.OrdinalIgnoreCase))
        {
            parsed = AbsenceType.Unjustified;
            return true;
        }

        return false;
    }

    private static bool TryMapDayRows(
        IReadOnlyList<DailyAbsenceRowDto> rows,
        string schoolYear,
        string cycleCode,
        DateOnly absenceDate,
        out List<AbsenceDay> mapped,
        out string? error)
    {
        mapped = new List<AbsenceDay>(rows.Count);
        error = null;

        for (int i = 0; i < rows.Count; i++)
        {
            DailyAbsenceRowDto row = rows[i];
            if (row is null || string.IsNullOrWhiteSpace(row.StudentCode))
            {
                error = $"DayRows[{i}]: StudentCode is required.";
                return false;
            }

            if (!TryParseStrictAbsenceType(row.AbsenceType, out AbsenceType absenceType))
            {
                error = $"DayRows[{i}]: Unsupported AbsenceType '{row.AbsenceType}'. Expected 'justified' or 'unjustified'.";
                return false;
            }

            if (double.IsNaN(row.Hours) || double.IsInfinity(row.Hours) || row.Hours < 0.0 || row.Hours > 24.0)
            {
                error = $"DayRows[{i}]: Hours must be a finite value between 0 and 24.";
                return false;
            }

            string? reason = !string.IsNullOrWhiteSpace(row.Justification)
                ? row.Justification.Trim()
                : string.IsNullOrWhiteSpace(row.Note)
                    ? null
                    : row.Note.Trim();

            mapped.Add(new AbsenceDay
            {
                StudentCode = row.StudentCode.Trim(),
                AbsenceDate = absenceDate,
                IsFullDay = row.IsFullDay,
                Slots = row.IsFullDay || string.IsNullOrWhiteSpace(row.SlotKey) ? string.Empty : row.SlotKey.Trim(),
                Hours = row.Hours,
                AbsenceType = absenceType,
                Reason = reason,
                Source = "manual",
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
            });
        }

        return true;
    }

    private static bool TryMapSessionStatuses(
        IReadOnlyList<DailySessionStatusDto>? statuses,
        string schoolYear,
        string cycleCode,
        string section,
        DateOnly absenceDate,
        out List<ClassSessionStatus>? mapped,
        out string? error)
    {
        mapped = null;
        error = null;
        if (statuses is null)
        {
            return true;
        }

        mapped = new List<ClassSessionStatus>(statuses.Count);
        for (int i = 0; i < statuses.Count; i++)
        {
            DailySessionStatusDto dto = statuses[i];
            if (dto is null || string.IsNullOrWhiteSpace(dto.SlotKey))
            {
                error = $"SessionStatuses[{i}]: SlotKey is required.";
                return false;
            }

            string normalizedStatus = (dto.Status ?? string.Empty).Trim();
            if (!string.Equals(normalizedStatus, ClassSessionStatus.NotHeld, StringComparison.Ordinal)
                && !string.Equals(normalizedStatus, ClassSessionStatus.NoAbsence, StringComparison.Ordinal))
            {
                error = $"SessionStatuses[{i}]: Unsupported Status '{dto.Status}'. Expected '{ClassSessionStatus.NotHeld}' or '{ClassSessionStatus.NoAbsence}'.";
                return false;
            }

            mapped.Add(new ClassSessionStatus
            {
                Section = section,
                SessionDate = absenceDate,
                Slot = dto.SlotKey.Trim(),
                Status = normalizedStatus,
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
            });
        }

        return true;
    }

    private static bool TryMapSessionStatusChanges(
        IReadOnlyList<DailySessionStatusChangeDto> changes, out List<ClassSessionStatusChange> mapped)
    {
        mapped = new List<ClassSessionStatusChange>(changes.Count);
        HashSet<string> slots = new(StringComparer.Ordinal);
        foreach (DailySessionStatusChangeDto change in changes)
        {
            if (change is null || string.IsNullOrWhiteSpace(change.SlotKey))
            {
                return false;
            }

            string slot = change.SlotKey.Trim();
            string? expected = change.ExpectedStatus?.Trim();
            string? proposed = change.Status?.Trim();
            if (!slots.Add(slot) || !IsOptionalSessionStatus(expected) || !IsOptionalSessionStatus(proposed))
            {
                return false;
            }

            mapped.Add(new ClassSessionStatusChange(slot, expected, proposed));
        }

        return true;
    }

    private static bool IsOptionalSessionStatus(string? status) =>
        status is null or ClassSessionStatus.NotHeld or ClassSessionStatus.NoAbsence;

    private static bool TryParseCapability(string capabilityName, out Capability capability)
    {
        string trimmed = capabilityName.Trim();
        if (NamedCapabilities.TryGetValue(trimmed, out capability))
        {
            return true;
        }

        foreach (Capability candidate in NamedCapabilities.Values)
        {
            if (string.Equals(candidate.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                capability = candidate;
                return true;
            }
        }

        capability = default;
        return false;
    }

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));
}
