using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

public static class StaffOperationsEndpoints
{
    private const int MaxPageSize = 200;
    private const int MaxToggleBatchSize = 200;
    private const int MaxCertificateRemoveBatchSize = 500;

    private static readonly StaffMinutesKind[] RosterMinutesKinds =
    [
        StaffMinutesKind.TeachingEntry,
        StaffMinutesKind.AdministrationEntry,
        StaffMinutesKind.TeachingExit,
        StaffMinutesKind.AdministrationExit,
    ];

    public static RouteGroupBuilder MapStaffOperationsEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/staff");

        // 1. compensation-tracking
        group.MapGet("/compensation", GetCompensationAsync);
        group.MapPost("/compensation/seed", SeedCompensationAsync)
            .WithMetadata(new IdempotencyMetadata(
                "staff.compensation.seed",
                Capability.StaffWrite,
                IdempotencyTransactionMode.Filter,
                RequiredPage: StaffOperationsClient.CompensationPageId))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/compensation/toggle", ToggleCompensationAsync)
            .WithMetadata(new IdempotencyMetadata(
                "staff.compensation.toggle",
                Capability.StaffWrite,
                IdempotencyTransactionMode.Filter,
                RequiredPage: StaffOperationsClient.CompensationPageId))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        // 2. staff-daily-report
        group.MapGet("/daily-report", GetDailyReportAsync);
        group.MapGet("/daily-report/mentions", GetDailyReportMentionsAsync);
        group.MapPost("/daily-report/notes", CreateDailyReportNoteAsync)
            .WithMetadata(new IdempotencyMetadata(
                "staff.daily-report.notes.create",
                Capability.StaffWrite,
                IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPut("/daily-report/notes/{noteKey}", UpdateDailyReportNoteAsync)
            .WithMetadata(new IdempotencyMetadata(
                "staff.daily-report.notes.update",
                Capability.StaffWrite,
                IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapDelete("/daily-report/notes/{noteKey}", DeleteDailyReportNoteAsync)
            .WithMetadata(new IdempotencyMetadata(
                "staff.daily-report.notes.delete",
                Capability.StaffWrite,
                IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        // 3. staff-work-certificates
        group.MapGet("/work-certificates", GetWorkCertificatesAsync);
        group.MapPost("/work-certificates/issue", IssueWorkCertificateAsync)
            .WithMetadata(new IdempotencyMetadata(
                "staff.work-certificates.issue",
                Capability.StaffWrite,
                IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/work-certificates/remove", RemoveWorkCertificatesAsync)
            .WithMetadata(new IdempotencyMetadata(
                "staff.work-certificates.remove",
                Capability.StaffWrite,
                IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        // 4. staff-minutes
        group.MapGet("/minutes", GetStaffMinutesAsync);
        group.MapPut("/minutes/layout", SaveStaffMinutesLayoutAsync)
            .WithMetadata(new IdempotencyMetadata(
                "staff.minutes.layout.save",
                Capability.StaffWrite,
                IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        // 5. tracking-teachers-performance
        group.MapGet("/teacher-performance", GetTeacherPerformanceAsync);

        return group;
    }

    // ── 1. compensation-tracking ──

    private static async Task<IResult> GetCompensationAsync(
        HttpContext httpContext,
        string schoolYear,
        string? from,
        string? to,
        string? section,
        string? subject,
        string? teacherName,
        int? teacherId,
        string? status,
        string? search,
        int? page,
        int? pageSize,
        ServerRequestContextAccessor accessor,
        ICompensationService compensationService,
        ITeacherRepository teachers,
        IAcademicWriteGuard guard,
        TimeProvider clock,
        CancellationToken ct)
    {
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            StaffOperationsClient.CompensationPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        string cycle = scope.ActiveCycleCode!.Trim();

        DateOnly today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        DateOnly parsedFrom = today.AddDays(-30);
        DateOnly parsedTo = today;
        if (!string.IsNullOrWhiteSpace(from) && !TryParseDate(from, out parsedFrom))
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_DATE", "The 'from' query parameter must be formatted as yyyy-MM-dd.");
        }

        if (!string.IsNullOrWhiteSpace(to) && !TryParseDate(to, out parsedTo))
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_DATE", "The 'to' query parameter must be formatted as yyyy-MM-dd.");
        }

        if (parsedTo < parsedFrom)
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_DATE_RANGE", "The 'to' date must be on or after 'from'.");
        }

        bool? doneFilter;
        switch (status?.Trim().ToLowerInvariant())
        {
            case null or "" or "pending":
                doneFilter = status is null or "" ? null : false;
                break;
            case "done":
                doneFilter = true;
                break;
            case "all":
                doneFilter = null;
                break;
            default:
                return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_STATUS", "Status must be 'pending', 'done', or 'all'.");
        }

        string? resolvedTeacherName = NullIfBlank(teacherName) ?? NullIfBlank(search);
        if (resolvedTeacherName is null && teacherId is > 0)
        {
            Teacher? teacher = teachers.Find(teacherId.Value, ct);
            if (teacher is null || !string.Equals(teacher.SchoolYear, year, StringComparison.Ordinal))
            {
                resolvedTeacherName = "__nonexistent_teacher__";
            }
            else
            {
                resolvedTeacherName = teacher.FullName;
            }
        }

        AcademicWriteDecision writeDecision = guard.Evaluate(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));

        CompensationFilterOptions filterOptions = await compensationService
            .GetFilterOptionsAsync(parsedFrom, parsedTo, ct).ConfigureAwait(false);
        CompensationStats stats = await compensationService
            .GetStatsAsync(parsedFrom, parsedTo, ct).ConfigureAwait(false);
        IReadOnlyList<CompensationTopItem> topTeachers = await compensationService
            .TopPendingTeachersAsync(parsedFrom, parsedTo, ct).ConfigureAwait(false);
        IReadOnlyList<CompensationTopItem> topSections = await compensationService
            .TopPendingSectionsAsync(parsedFrom, parsedTo, ct).ConfigureAwait(false);

        CompensationFilter filter = new(
            SchoolYear: year,
            From: parsedFrom,
            To: parsedTo,
            Section: NullIfBlank(section),
            Subject: NullIfBlank(subject),
            TeacherName: resolvedTeacherName,
            Done: doneFilter,
            Page: Math.Max(1, page ?? 1),
            PageSize: Math.Clamp(pageSize ?? 20, 1, MaxPageSize));

        CompensationPage pageResult = await compensationService.QueryAsync(filter, ct).ConfigureAwait(false);

        return Results.Ok(new CompensationScreenResponse(
            cycle,
            year,
            filterOptions,
            stats,
            topTeachers,
            topSections,
            pageResult,
            ToWriteDecisionDto(writeDecision)));
    }

    private static async Task<IResult> SeedCompensationAsync(
        HttpContext httpContext,
        CompensationSeedRequest request,
        ServerRequestContextAccessor accessor,
        ICompensationService compensationService,
        IActorProvider actor,
        IAcademicWriteGuard guard,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            StaffOperationsClient.CompensationPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        AccessPolicy.Require(actor.Current, Capability.StaffWrite);
        string cycle = guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));

        if (request.From == default || request.Through == default)
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_DATE", "Both 'from' and 'through' dates are required.");
        }

        if (request.Through < request.From)
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_DATE_RANGE", "The 'through' date must be on or after 'from'.");
        }

        CompensationSeedOutcome outcome = await compensationService
            .SeedFromAttendanceAsync(request.From, request.Through, ct)
            .ConfigureAwait(false);

        return Results.Ok(new CompensationSeedResponse(cycle, year, outcome));
    }

    private static async Task<IResult> ToggleCompensationAsync(
        CompensationToggleRequest request,
        ServerRequestContextAccessor accessor,
        AmbientDbScope dbScope,
        ICompensationService compensationService,
        IActorProvider actor,
        IAcademicWriteGuard guard,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            StaffOperationsClient.CompensationPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        AccessPolicy.Require(actor.Current, Capability.StaffWrite);
        string cycle = guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));

        if (request.Ids is null || request.Ids.Count == 0 || request.Ids.Count > MaxToggleBatchSize)
        {
            throw new BusinessRuleException("حدد حصة تعويضية واحدة على الأقل (حد أقصى 200).", "INVALID_COMPENSATION_IDS");
        }

        int[] distinctIds = request.Ids.Distinct().ToArray();
        if (distinctIds.Any(id => id <= 0))
        {
            throw new BusinessRuleException("معرّف الحصة التعويضية غير صالح.", "INVALID_COMPENSATION_IDS");
        }

        await using (DbContextLease lease = dbScope.Lease())
        {
            List<CompensationSession> matched = await lease.Context.CompensationSessions
                .AsNoTracking()
                .Where(c => distinctIds.Contains(c.Id)
                    && c.SchoolYear == year
                    && (c.CycleCode == null || c.CycleCode == cycle))
                .ToListAsync(ct)
                .ConfigureAwait(false);

            if (matched.Count != distinctIds.Length)
            {
                throw new BusinessRuleException(
                    "الحصة التعويضية المطلوبة غير موجودة في السنة الدراسية أو السلك الحالي.",
                    "COMPENSATION_NOT_FOUND");
            }
        }

        await compensationService.SetDoneAsync(distinctIds, request.Done, ct).ConfigureAwait(false);
        return Results.Ok(new CompensationToggleResponse(distinctIds.Length, request.Done));
    }

    // ── 2. staff-daily-report ──

    private static async Task<IResult> GetDailyReportAsync(
        HttpContext httpContext,
        string schoolYear,
        string date,
        bool? isAdministrative,
        ServerRequestContextAccessor accessor,
        IDailyReportService dailyReportService,
        IAcademicWriteGuard guard,
        CancellationToken ct)
    {
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            StaffOperationsClient.DailyReportPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        string cycle = scope.ActiveCycleCode!.Trim();

        if (!TryParseDate(date, out DateOnly day))
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_DATE", "The 'date' query parameter must be formatted as yyyy-MM-dd.");
        }

        DailyReportDto report = await dailyReportService
            .BuildAsync(day, isAdministrative ?? false, ct).ConfigureAwait(false);
        AcademicWriteDecision decision = guard.Evaluate(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));

        return Results.Ok(new DailyReportScreenResponse(cycle, year, report, ToWriteDecisionDto(decision)));
    }

    private static async Task<IResult> GetDailyReportMentionsAsync(
        HttpContext httpContext,
        string schoolYear,
        string? query,
        string? type,
        int? limit,
        ServerRequestContextAccessor accessor,
        IMentionIndex mentionIndex,
        CancellationToken ct)
    {
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            StaffOperationsClient.DailyReportPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        string cycle = scope.ActiveCycleCode!.Trim();

        string searchText = query ?? string.Empty;
        List<MentionCandidate> candidates = [];
        string? trimmedType = NullIfBlank(type);
        if (trimmedType is not null)
        {
            if (trimmedType is not (MentionIndex.Teacher or MentionIndex.Inspector
                or MentionIndex.Student or MentionIndex.Subject or MentionIndex.Section))
            {
                return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_MENTION_TYPE", "Unknown mention entity type.");
            }

            int clampedLimit = limit is > 0 ? Math.Clamp(limit.Value, 1, 200) : 20;
            candidates.AddRange(await mentionIndex
                .SearchAsync(searchText, trimmedType, clampedLimit, ct).ConfigureAwait(false));
        }
        else
        {
            candidates.AddRange(await mentionIndex
                .SearchAsync(searchText, MentionIndex.Teacher, MentionLimits.Teachers, ct).ConfigureAwait(false));
            candidates.AddRange(await mentionIndex
                .SearchAsync(searchText, MentionIndex.Inspector, MentionLimits.Inspectors, ct).ConfigureAwait(false));
            candidates.AddRange(await mentionIndex
                .SearchAsync(searchText, MentionIndex.Student, MentionLimits.Students, ct).ConfigureAwait(false));
            candidates.AddRange(await mentionIndex
                .SearchAsync(searchText, MentionIndex.Subject, MentionLimits.Subjects, ct).ConfigureAwait(false));
            candidates.AddRange(await mentionIndex
                .SearchAsync(searchText, MentionIndex.Section, MentionLimits.Sections, ct).ConfigureAwait(false));
        }

        return Results.Ok(new DailyReportMentionsResponse(cycle, year, candidates));
    }

    private static async Task<IResult> CreateDailyReportNoteAsync(
        DailyReportNoteSaveHttpRequest request,
        ServerRequestContextAccessor accessor,
        ITagNoteService tagNoteService,
        IActorProvider actor,
        IAcademicWriteGuard guard,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            StaffOperationsClient.DailyReportPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        AccessPolicy.Require(actor.Current, Capability.StaffWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));

        await tagNoteService.SaveAsync(
            new TagNoteSaveRequest(request.Date, request.TagKey, request.EventTime, request.Title, request.NoteText),
            ct).ConfigureAwait(false);
        return Results.Ok(new DailyReportNoteOperationResponse(true));
    }

    private static async Task<IResult> UpdateDailyReportNoteAsync(
        string noteKey,
        DailyReportNoteSaveHttpRequest request,
        ServerRequestContextAccessor accessor,
        AmbientDbScope dbScope,
        ITagNoteService tagNoteService,
        IActorProvider actor,
        IAcademicWriteGuard guard,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            StaffOperationsClient.DailyReportPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        AccessPolicy.Require(actor.Current, Capability.StaffWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));

        string noteGroup = await ResolveNoteGroupInYearAsync(dbScope, noteKey, year, ensureGroupAssigned: true, ct)
            .ConfigureAwait(false);
        await tagNoteService.UpdateAsync(
            noteGroup,
            new TagNoteSaveRequest(request.Date, request.TagKey, request.EventTime, request.Title, request.NoteText),
            ct).ConfigureAwait(false);
        return Results.Ok(new DailyReportNoteOperationResponse(true));
    }

    private static async Task<IResult> DeleteDailyReportNoteAsync(
        string noteKey,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        AmbientDbScope dbScope,
        ITagNoteService tagNoteService,
        IActorProvider actor,
        IAcademicWriteGuard guard,
        CancellationToken ct)
    {
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            StaffOperationsClient.DailyReportPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        AccessPolicy.Require(actor.Current, Capability.StaffWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));

        string noteGroup = await ResolveNoteGroupInYearAsync(dbScope, noteKey, year, ensureGroupAssigned: true, ct)
            .ConfigureAwait(false);
        await tagNoteService.DeleteAsync(noteGroup, ct).ConfigureAwait(false);
        return Results.Ok(new DailyReportNoteOperationResponse(true));
    }

    // ── 3. staff-work-certificates ──

    private static async Task<IResult> GetWorkCertificatesAsync(
        string schoolYear,
        ServerRequestContextAccessor accessor,
        WorkCertificateService service,
        CancellationToken ct)
    {
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            StaffOperationsClient.WorkCertificatesPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        string cycle = scope.ActiveCycleCode!.Trim();

        IReadOnlyList<Teacher> employees = await service.ListEmployeesAsync(year, ct).ConfigureAwait(false);
        IReadOnlyList<Domain.Staff.WorkCertificate> certificates =
            await service.ListCertificatesAsync(year, ct).ConfigureAwait(false);
        int nextNumber = await service.NextCertificateNumberAsync(year, ct).ConfigureAwait(false);
        AcademicWriteDecision decision = service.GetWriteDecision(year);

        return Results.Ok(new WorkCertificatesScreenResponse(
            cycle,
            year,
            employees.Select(ToEmployeeDto).ToArray(),
            certificates,
            nextNumber,
            ToWriteDecisionDto(decision)));
    }

    private static async Task<IResult> IssueWorkCertificateAsync(
        WorkCertificateIssueHttpRequest request,
        ServerRequestContextAccessor accessor,
        WorkCertificateService service,
        IActorProvider actor,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            StaffOperationsClient.WorkCertificatesPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        AccessPolicy.Require(actor.Current, Capability.StaffWrite);

        Domain.Staff.WorkCertificate issued = await service.IssueCertificateAsync(
            new IssueWorkCertificateRequest(
                year,
                request.TeacherId,
                request.Number,
                request.IssueDate,
                request.Language,
                request.FrenchDetails),
            ct).ConfigureAwait(false);

        return Results.Ok(issued);
    }

    private static async Task<IResult> RemoveWorkCertificatesAsync(
        WorkCertificateRemoveHttpRequest request,
        ServerRequestContextAccessor accessor,
        WorkCertificateService service,
        IActorProvider actor,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            StaffOperationsClient.WorkCertificatesPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        AccessPolicy.Require(actor.Current, Capability.StaffWrite);

        if (request.Ids is null || request.Ids.Count == 0 || request.Ids.Count > MaxCertificateRemoveBatchSize)
        {
            throw new BusinessRuleException("حدد شهادة واحدة على الأقل للحذف.", "INVALID_CERTIFICATE_IDS");
        }

        int[] distinctIds = request.Ids.Distinct().ToArray();
        if (distinctIds.Any(id => id <= 0))
        {
            throw new BusinessRuleException("معرّف شهادة العمل غير صالح.", "INVALID_CERTIFICATE_IDS");
        }

        await service.RemoveCertificatesAsync(year, distinctIds, ct).ConfigureAwait(false);
        return Results.Ok(new WorkCertificateRemoveResponse(distinctIds.Length));
    }

    // ── 4. staff-minutes ──

    private static async Task<IResult> GetStaffMinutesAsync(
        HttpContext httpContext,
        string schoolYear,
        string? kind,
        ServerRequestContextAccessor accessor,
        StaffMinutesService service,
        CancellationToken ct)
    {
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            StaffOperationsClient.StaffMinutesPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        string cycle = scope.ActiveCycleCode!.Trim();

        StaffMinutesKind[] targetKinds;
        if (string.IsNullOrWhiteSpace(kind))
        {
            targetKinds = RosterMinutesKinds;
        }
        else
        {
            if (!Enum.TryParse(kind.Trim(), ignoreCase: true, out StaffMinutesKind parsedKind)
                || !RosterMinutesKinds.Contains(parsedKind))
            {
                return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_MINUTES_KIND", "Unknown staff minutes kind.");
            }

            targetKinds = [parsedKind];
        }

        Dictionary<StaffMinutesKind, StaffMinutesLayout?> layouts = new(targetKinds.Length);
        foreach (StaffMinutesKind targetKind in targetKinds)
        {
            layouts[targetKind] = await service.LoadLayoutAsync(targetKind, ct).ConfigureAwait(false);
        }

        IReadOnlyList<Teacher> employees = await service.ListEmployeesAsync(year, ct).ConfigureAwait(false);
        AcademicWriteDecision decision = service.GetWriteDecision(year);

        return Results.Ok(new StaffMinutesScreenResponse(
            cycle,
            year,
            employees.Select(ToEmployeeDto).ToArray(),
            layouts,
            ToWriteDecisionDto(decision)));
    }

    private static async Task<IResult> SaveStaffMinutesLayoutAsync(
        StaffMinutesSaveLayoutHttpRequest request,
        ServerRequestContextAccessor accessor,
        StaffMinutesService service,
        IActorProvider actor,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            StaffOperationsClient.StaffMinutesPageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        AccessPolicy.Require(actor.Current, Capability.StaffWrite);

        if (!RosterMinutesKinds.Contains(request.Kind))
        {
            throw new BusinessRuleException("نوع المحضر لا يدعم تخصيص الأعمدة.", "INVALID_MINUTES_KIND");
        }

        if (request.Layout is null)
        {
            throw new BusinessRuleException("بيانات ترتيب الأعمدة مطلوبة.", "INVALID_MINUTES_LAYOUT");
        }

        await service.SaveLayoutAsync(year, request.Kind, request.Layout, ct).ConfigureAwait(false);
        return Results.Ok(request.Layout);
    }

    // ── 5. tracking-teachers-performance ──

    private static async Task<IResult> GetTeacherPerformanceAsync(
        string schoolYear,
        string? subject,
        string? semester,
        string? teacherKey,
        string? teacherId,
        ServerRequestContextAccessor accessor,
        ITeacherPerformanceService performanceService,
        CancellationToken ct)
    {
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            StaffOperationsClient.PerformancePageId,
            ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        string cycle = scope.ActiveCycleCode!.Trim();

        IReadOnlyList<string> subjects = await performanceService
            .GetSubjectOptionsAsync(year, cycle, ct).ConfigureAwait(false);
        string? effectiveSubject = NullIfBlank(subject);
        if (effectiveSubject is not null && !subjects.Contains(effectiveSubject, StringComparer.Ordinal))
        {
            effectiveSubject = null;
        }

        IReadOnlyList<string> semesters = await performanceService
            .GetSemesterOptionsAsync(year, cycle, effectiveSubject, ct).ConfigureAwait(false);
        string? effectiveSemester = NullIfBlank(semester);
        if (effectiveSemester is not null && !semesters.Contains(effectiveSemester, StringComparer.Ordinal))
        {
            effectiveSemester = null;
        }

        string? resolvedTeacherKey = NullIfBlank(teacherKey);
        if (resolvedTeacherKey is null && NullIfBlank(teacherId) is { } rawTeacherId)
        {
            resolvedTeacherKey = int.TryParse(rawTeacherId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)
                ? $"id:{id.ToString(CultureInfo.InvariantCulture)}"
                : rawTeacherId;
        }

        IReadOnlyList<PerformanceTeacherOption> teacherOptions = await performanceService
            .GetTeacherOptionsAsync(new PerformanceInputs(year, cycle, effectiveSubject, effectiveSemester, resolvedTeacherKey), ct)
            .ConfigureAwait(false);

        string? effectiveTeacherKey = resolvedTeacherKey is not null
            && teacherOptions.Any(option => string.Equals(option.Key, resolvedTeacherKey, StringComparison.Ordinal))
            ? resolvedTeacherKey
            : null;

        PerformanceAnalysis analysis = await performanceService
            .AnalyzeAsync(new PerformanceInputs(year, cycle, effectiveSubject, effectiveSemester, effectiveTeacherKey), ct)
            .ConfigureAwait(false);

        return Results.Ok(new TeacherPerformanceScreenResponse(
            cycle,
            year,
            subjects,
            semesters,
            teacherOptions,
            effectiveSubject,
            effectiveSemester,
            effectiveTeacherKey,
            analysis));
    }

    // ── Helpers ──

    private static async Task<string> ResolveNoteGroupInYearAsync(
        AmbientDbScope dbScope,
        string noteKey,
        string year,
        bool ensureGroupAssigned,
        CancellationToken ct)
    {
        string trimmed = noteKey?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new BusinessRuleException("معرّف الملاحظة مطلوب.", "TAG_NOTE_NOT_FOUND");
        }

        await using DbContextLease lease = dbScope.Lease();
        Pencil2DbContext db = lease.Context;

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numericId))
        {
            SystemTag? byId = await db.SystemTags
                .FirstOrDefaultAsync(t => t.Id == numericId && t.SchoolYear == year, ct)
                .ConfigureAwait(false);
            if (byId is null)
            {
                throw new BusinessRuleException("الملاحظة غير موجودة في السنة الدراسية المحددة.", "TAG_NOTE_NOT_FOUND");
            }

            if (string.IsNullOrWhiteSpace(byId.NoteGroup))
            {
                if (!ensureGroupAssigned)
                {
                    return string.Concat("tag-", byId.Id);
                }

                byId.NoteGroup = Guid.NewGuid().ToString();
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return byId.NoteGroup!;
        }

        if (trimmed.StartsWith("tag-", StringComparison.Ordinal)
            && int.TryParse(trimmed.AsSpan(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out int syntheticId))
        {
            SystemTag? syntheticRow = await db.SystemTags
                .FirstOrDefaultAsync(t => t.Id == syntheticId && t.SchoolYear == year, ct)
                .ConfigureAwait(false);
            if (syntheticRow is null)
            {
                throw new BusinessRuleException("الملاحظة غير موجودة في السنة الدراسية المحددة.", "TAG_NOTE_NOT_FOUND");
            }

            if (string.IsNullOrWhiteSpace(syntheticRow.NoteGroup))
            {
                syntheticRow.NoteGroup = Guid.NewGuid().ToString();
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return syntheticRow.NoteGroup!;
        }

        bool exists = await db.SystemTags
            .AsNoTracking()
            .AnyAsync(t => t.NoteGroup == trimmed && t.SchoolYear == year, ct)
            .ConfigureAwait(false);
        if (!exists)
        {
            throw new BusinessRuleException("الملاحظة غير موجودة في السنة الدراسية المحددة.", "TAG_NOTE_NOT_FOUND");
        }

        return trimmed;
    }

    private static StaffEmployeeDto ToEmployeeDto(Teacher teacher) =>
        new(
            teacher.Id,
            teacher.SchoolYear,
            teacher.FullName,
            teacher.FullNameFr,
            teacher.Ppr,
            teacher.Cin,
            teacher.Gender,
            teacher.Cadre,
            teacher.Grade,
            teacher.FunctionTitle,
            teacher.FunctionCode,
            teacher.ScopeType,
            teacher.SpecialtySubject,
            teacher.Subject,
            teacher.Address,
            teacher.Phone,
            teacher.HireDate,
            teacher.Active);

    private static StaffWriteDecisionDto ToWriteDecisionDto(AcademicWriteDecision decision) =>
        new(decision.IsAllowed, decision.Code, decision.Reason);

    private static bool TryParseDate(string? value, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return DateOnly.TryParseExact(
            value.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
