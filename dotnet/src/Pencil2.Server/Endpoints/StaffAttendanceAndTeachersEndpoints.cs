using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class StaffAttendanceAndTeachersEndpoints
{
    public const string StaffAttendancePageId = "staff-attendance";
    public const string TeachersListPageId = "teachers-list";

    public static void MapStaffAttendanceAndTeachersEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder attendance = app.MapGroup("/api/v1/staff/attendance");
        attendance.MapPost("/query", QueryAttendanceAsync);
        attendance.MapGet("/stats", GetAttendanceStatsAsync);
        attendance.MapGet("/teacher-options", GetTeacherOptionsAsync);
        attendance.MapGet("/subject-options", GetSubjectOptionsAsync);
        attendance.MapGet("/has-timetable", HasTimetableDataAsync);
        attendance.MapPost("/affected-sections", GetAffectedSectionsAsync);
        attendance.MapPost("/schedule", GetScheduleAsync);
        attendance.MapPost("/schedulable-dates", GetSchedulableDatesAsync);
        attendance.MapPost("/impact", PreviewAbsenceImpactAsync);
        attendance.MapPost("/save", SaveAttendanceAsync)
            .WithMetadata(new IdempotencyMetadata("staff.attendance.save", Capability.StaffWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        attendance.MapPut("/update", UpdateAttendanceAsync)
            .WithMetadata(new IdempotencyMetadata("staff.attendance.update", Capability.StaffWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        attendance.MapDelete("/{id:int}", DeleteAttendanceAsync)
            .WithMetadata(new IdempotencyMetadata("staff.attendance.delete", Capability.StaffWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        RouteGroupBuilder teachers = app.MapGroup("/api/v1/teachers/manage");
        teachers.MapGet("/list", ListTeachersRawAsync);
        teachers.MapGet("/list-cycle", ListActiveTeachersForCycleAsync);
        teachers.MapGet("/{id:int}", FindTeacherByIdAsync);
        teachers.MapPost("/add", AddTeacherAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.add", Capability.TeachersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapPut("/update", UpdateTeacherAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.update", Capability.TeachersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapDelete("/{id:int}", SoftDeleteTeacherAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.delete", Capability.TeachersDelete, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapPost("/delete-year", SoftDeleteTeachersByYearAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.delete-year", Capability.TeachersDelete, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapGet("/roster-sections", ListTeacherRosterSectionsAsync);
        teachers.MapGet("/profile/{teacherId:int}", GetTeacherProfileDetailsAsync);
        teachers.MapPut("/profile", SaveTeacherProfileDetailsAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.profile.save", Capability.TeachersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapGet("/affiliations/{teacherId:int}", ListTeacherAffiliationsAsync);
        teachers.MapGet("/affiliations/find", FindTeacherAffiliationAsync);
        teachers.MapGet("/affiliations/cycle-status", GetAffiliationCycleStatusAsync);
        teachers.MapPost("/affiliations/upsert", UpsertTeacherAffiliationAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.affiliations.upsert", Capability.TeachersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapDelete("/affiliations", DeleteManualTeacherAffiliationAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.affiliations.delete", Capability.TeachersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapPost("/affiliations/audit", AuditTeacherAffiliationAsync);
        teachers.MapGet("/assignments/teacher/{teacherId:int}", ListTeacherAssignmentsAsync);
        teachers.MapGet("/assignments/queue", ListAssignmentReviewQueueAsync);
        teachers.MapGet("/assignments/{id:int}", FindAssignmentReviewAsync);
        teachers.MapPut("/assignments/decision", UpdateAssignmentDecisionAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.assignments.decision", Capability.TeachersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapPost("/assignments/suggestions", AddAssignmentSuggestionsAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.assignments.suggestions", Capability.TeachersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
    }

    // ── Staff Attendance ──

    private static async Task<IResult> QueryAttendanceAsync(
        StaffAttendanceEntryFilter filter, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        return Results.Ok(await service.QueryAsync(filter, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetAttendanceStatsAsync(
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IStaffAttendanceService service, CancellationToken ct)
    {
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        return Results.Ok(await service.GetStatsAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetTeacherOptionsAsync(
        string? subject, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IStaffAttendanceService service, CancellationToken ct)
    {
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        return Results.Ok(await service.GetTeacherOptionsAsync(subject, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetSubjectOptionsAsync(
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IStaffAttendanceService service, CancellationToken ct)
    {
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        return Results.Ok(await service.GetSubjectOptionsAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> HasTimetableDataAsync(
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IStaffAttendanceService service, CancellationToken ct)
    {
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        return Results.Ok(await service.HasTimetableDataAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetAffectedSectionsAsync(
        StaffAttendanceScheduleQueryRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        return Results.Ok(await service.GetAffectedSectionsAsync(
            request.TeacherId, request.TeacherName, request.Day, request.Period, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetScheduleAsync(
        StaffAttendanceScheduleQueryRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        return Results.Ok(await service.GetScheduleAsync(
            request.TeacherId, request.TeacherName, request.Day, request.Period, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetSchedulableDatesAsync(
        StaffAttendanceRangeQueryRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        return Results.Ok(await service.GetSchedulableDatesAsync(
            request.TeacherId, request.TeacherName, request.From, request.Through, request.Period, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> PreviewAbsenceImpactAsync(
        StaffAttendanceRangeQueryRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        return Results.Ok(await service.PreviewAbsenceImpactAsync(
            request.TeacherId, request.TeacherName, request.From, request.Through, request.Period, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SaveAttendanceAsync(
        StaffAttendanceSaveRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        return Results.Ok(await service.SaveAsync(request, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> UpdateAttendanceAsync(
        StaffAttendanceSaveRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        await service.UpdateAsync(request, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static async Task<IResult> DeleteAttendanceAsync(
        int id, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IStaffAttendanceService service, CancellationToken ct)
    {
        await RequireStaffAttendanceAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        await service.DeleteAsync(id, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    // ── Teachers Management ──

    private static async Task<IResult> ListTeachersRawAsync(
        string schoolYear, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        ITeacherRepository repo, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        return Results.Ok(repo.ListActiveForCycle(
            context.SelectedSchoolYear!, context.ActiveCycleCode!, ct));
    }

    private static async Task<IResult> ListActiveTeachersForCycleAsync(
        string schoolYear, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        ITeacherRepository repo, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        return Results.Ok(repo.ListActiveForCycle(context.SelectedSchoolYear!, context.ActiveCycleCode!, ct));
    }

    private static async Task<IResult> FindTeacherByIdAsync(
        int id, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        ITeacherRepository repo, IAffiliationRepository affiliations, CancellationToken ct)
    {
        ServerRequestContext context =
            await RequireTeachersPageAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        if (!await IsTeacherInScopeAsync(id, context, repo, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        Teacher? found = repo.Find(id, ct);
        return found is null ? Results.NotFound() : Results.Ok(found);
    }

    private static async Task<IResult> AddTeacherAsync(
        Teacher teacher, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor, IAcademicWriteGuard guard, ITeacherRepository repo,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            teacher.SchoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        teacher.SchoolYear = context.SelectedSchoolYear!;
        int id = repo.Add(teacher, ct);
        await affiliations.UpsertAsync(new TeacherCycleAffiliation
        {
            TeacherId = id,
            SchoolYear = context.SelectedSchoolYear!,
            CycleCode = context.ActiveCycleCode!,
            Source = AffiliationSource.Manual,
            IsActive = true,
        }, ct).ConfigureAwait(false);
        return Results.Ok(new TeacherAddResponse(id));
    }

    private static async Task<IResult> UpdateTeacherAsync(
        TeacherUpdateRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor, IAcademicWriteGuard guard, ITeacherRepository repo,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Teacher);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.Teacher.SchoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        if (!await RequireWritableTeacherAsync(
                request.Teacher.Id, context, actor, repo, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        request.Teacher.SchoolYear = context.SelectedSchoolYear!;
        if (request.ExpectedUpdatedAt.HasValue)
        {
            repo.Update(request.Teacher, request.ExpectedUpdatedAt, ct);
        }
        else
        {
            repo.Update(request.Teacher, ct);
        }

        return Results.Ok(true);
    }

    private static async Task<IResult> SoftDeleteTeacherAsync(
        int id, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor, IAcademicWriteGuard guard, ITeacherRepository repo,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ServerRequestContext context = await RequireTeachersPageAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersDelete);
        if (!string.IsNullOrWhiteSpace(context.SelectedSchoolYear))
        {
            guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersDelete, context.SelectedSchoolYear));
        }

        if (!await RequireWritableTeacherAsync(id, context, actor, repo, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        repo.SoftDelete(id, ct);
        return Results.Ok(true);
    }

    private static async Task<IResult> SoftDeleteTeachersByYearAsync(
        TeacherDeleteYearRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor, IAcademicWriteGuard guard, ITeacherRepository repo,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersDelete);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersDelete, context.SelectedSchoolYear!));
        IReadOnlyList<Teacher> scoped = repo.ListActiveForCycle(
            context.SelectedSchoolYear!, context.ActiveCycleCode!, ct);
        foreach (Teacher teacher in scoped)
        {
            await RequireWritableTeacherAsync(
                teacher.Id, context, actor, repo, affiliations, ct).ConfigureAwait(false);
        }

        int count = 0;
        foreach (Teacher teacher in scoped)
        {
            repo.SoftDelete(teacher.Id, ct);
            count++;
        }

        return Results.Ok(new TeacherDeleteYearResponse(count));
    }

    private static async Task<IResult> ListTeacherRosterSectionsAsync(
        string schoolYear, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        ITeacherRosterQuery query, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        return Results.Ok(await query.ListSectionsAsync(context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetTeacherProfileDetailsAsync(
        int teacherId, string schoolYear, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        ITeacherProfileDetailsRepository repo, ITeacherRepository teachers,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        if (!await IsTeacherInScopeAsync(teacherId, context, teachers, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        TeacherProfileDetailsSnapshot? snapshot = await repo.GetAsync(teacherId, context.SelectedSchoolYear!, ct).ConfigureAwait(false);
        return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
    }

    private static async Task<IResult> SaveTeacherProfileDetailsAsync(
        TeacherProfileSaveRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor, IAcademicWriteGuard guard, ITeacherProfileDetailsRepository repo,
        ITeacherRepository teachers, IAffiliationRepository affiliations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        if (!await RequireWritableTeacherAsync(
                request.TeacherId, context, actor, teachers, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        TeacherProfileDetailsSnapshot saved = await repo.SaveAsync(request with { SchoolYear = context.SelectedSchoolYear! }, ct).ConfigureAwait(false);
        return Results.Ok(saved);
    }

    private static async Task<IResult> ListTeacherAffiliationsAsync(
        int teacherId, string schoolYear, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IAffiliationRepository repo, ITeacherRepository teachers, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        if (!await IsTeacherInScopeAsync(teacherId, context, teachers, repo, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        IReadOnlyList<TeacherCycleAffiliation> rows =
            await repo.ListForTeacherAsync(teacherId, context.SelectedSchoolYear!, ct).ConfigureAwait(false);
        return Results.Ok(rows.Where(row =>
            string.Equals(row.CycleCode, context.ActiveCycleCode, StringComparison.Ordinal)).ToList());
    }

    private static async Task<IResult> FindTeacherAffiliationAsync(
        int teacherId, string schoolYear, string cycleCode, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IAffiliationRepository repo, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        if (!string.Equals(cycleCode, context.ActiveCycleCode, StringComparison.Ordinal))
        {
            return Results.NotFound();
        }

        TeacherCycleAffiliation? found =
            await repo.FindAsync(teacherId, context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false);
        return found is null ? Results.NotFound() : Results.Ok(found);
    }

    private static async Task<IResult> GetAffiliationCycleStatusAsync(
        string cycleCode, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IAffiliationRepository repo, CancellationToken ct)
    {
        ServerRequestContext context = accessor.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        ServerPageAccessGuard.RequirePageAccess(
            context.Session.Role,
            TeachersListPageId);
        bool known = await repo.IsKnownCycleAsync(cycleCode, ct).ConfigureAwait(false);
        bool inst = await repo.IsInstitutionCycleAsync(cycleCode, ct).ConfigureAwait(false);
        return Results.Ok(new AffiliationCycleStatusResponse(known, inst));
    }

    private static async Task<IResult> UpsertTeacherAffiliationAsync(
        TeacherCycleAffiliation affiliation, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor, IAcademicWriteGuard guard, IUnitOfWork unitOfWork, IAffiliationRepository repo,
        ITeacherRepository teachers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(affiliation);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            affiliation.SchoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        if (!string.Equals(affiliation.CycleCode, context.ActiveCycleCode, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("لا يمكن تعديل ارتباط خارج السلك الحالي.", AuthorizationErrorCodes.Forbidden);
        }

        Teacher? teacher = teachers.Find(affiliation.TeacherId, ct);
        if (teacher is null || !string.Equals(teacher.SchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal))
        {
            return Results.NotFound();
        }

        await unitOfWork.ExecuteAsync(async token =>
        {
            await repo.UpsertAsync(new TeacherCycleAffiliation
            {
                TeacherId = affiliation.TeacherId,
                SchoolYear = context.SelectedSchoolYear!,
                CycleCode = context.ActiveCycleCode!,
                Source = affiliation.Source,
                IsActive = affiliation.IsActive,
                Reason = affiliation.Reason,
                Note = affiliation.Note,
            }, token).ConfigureAwait(false);
            if (affiliation.Source == AffiliationSource.Manual)
            {
                await repo.AuditAsync(
                    "manual_upsert",
                    affiliation.TeacherId,
                    context.SelectedSchoolYear!,
                    "manual",
                    [context.ActiveCycleCode!],
                    token).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static async Task<IResult> DeleteManualTeacherAffiliationAsync(
        int teacherId, string schoolYear, string cycleCode, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IActorProvider actor, IAcademicWriteGuard guard,
        IUnitOfWork unitOfWork, IAffiliationRepository repo, ITeacherRepository teachers, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        if (!string.Equals(cycleCode, context.ActiveCycleCode, StringComparison.Ordinal))
        {
            return Results.NotFound();
        }

        if (!await IsTeacherInScopeAsync(teacherId, context, teachers, repo, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        TeacherCycleAffiliation? existing = await repo.FindAsync(
            teacherId, context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false);
        await unitOfWork.ExecuteAsync(async token =>
        {
            await repo.DeleteManualAsync(
                teacherId, context.SelectedSchoolYear!, context.ActiveCycleCode!, token).ConfigureAwait(false);
            if (existing?.Source == AffiliationSource.Manual)
            {
                await repo.AuditAsync(
                    "manual_delete",
                    teacherId,
                    context.SelectedSchoolYear!,
                    "manual",
                    [context.ActiveCycleCode!],
                    token).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static async Task<IResult> AuditTeacherAffiliationAsync(
        AffiliationAuditRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor, IAcademicWriteGuard guard, IAffiliationRepository repo, ITeacherRepository teachers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context =
            await RequireTeachersPageAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        if (!string.Equals(request.SchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("السنة المطلوبة لا تطابق سنة الجلسة.", "SESSION_SCHOOL_YEAR_MISMATCH");
        }

        Teacher? teacher = teachers.Find(request.TeacherId, ct);
        if (teacher is null || !string.Equals(teacher.SchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal))
        {
            return Results.NotFound();
        }

        string[] cycles = (request.Cycles ?? [])
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (cycles.Length == 0)
        {
            throw new BusinessRuleException("يجب تحديد سلك واحد على الأقل.", "INVALID_AFFILIATION_CYCLES");
        }

        foreach (string cycle in cycles)
        {
            CycleAccess.RequireActorCycle(actor.Current, cycle);
        }

        // The legacy client calls this after the mutation. Manual rows are already
        // audited by the upsert or delete that changed them, so a second call must
        // not append a client-authored row. Ministry import still records its
        // summary here, and only for cycles the teacher actually has.
        if (request.Kind is "manual_upsert" or "manual_delete")
        {
            return Results.Ok(true);
        }

        if (!string.Equals(request.Kind, "ministry_import", StringComparison.Ordinal))
        {
            throw new BusinessRuleException("نوع أثر الارتباط غير مقبول.", "INVALID_AFFILIATION_AUDIT");
        }

        foreach (string cycle in cycles)
        {
            TeacherCycleAffiliation? row = await repo.FindAsync(
                request.TeacherId, context.SelectedSchoolYear!, cycle, ct).ConfigureAwait(false);
            if (row is null || row.Source != AffiliationSource.Ministry)
            {
                return Results.NotFound();
            }
        }

        if (!await AffiliationAuditAlreadyRecordedAsync(
                dbFactory, request.TeacherId, request.Kind, context.SelectedSchoolYear!, request.Source, cycles, ct)
            .ConfigureAwait(false))
        {
            await repo.AuditAsync(
                request.Kind, request.TeacherId, context.SelectedSchoolYear!, request.Source, cycles, ct)
                .ConfigureAwait(false);
        }

        return Results.Ok(true);
    }

    private static async Task<bool> AffiliationAuditAlreadyRecordedAsync(
        IDbContextFactory<Pencil2DbContext> dbFactory, int teacherId, string kind, string schoolYear,
        string source, string[] cycles, CancellationToken ct)
    {
        string expectedJson = JsonSerializer.Serialize(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schoolYear"] = schoolYear,
            ["source"] = source,
            ["cycles"] = cycles,
        });
        string entityId = teacherId.ToString(CultureInfo.InvariantCulture);
        string? cycleCode = cycles.Length == 1 ? cycles[0] : null;
        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.AuditLog.AsNoTracking().AnyAsync(entry =>
            entry.EntityType == "TeacherCycleAffiliation"
            && entry.EntityId == entityId
            && entry.Action == AuditAction.Updated
            && entry.Reason == kind
            && entry.CycleCode == cycleCode
            && entry.AfterJson == expectedJson, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> ListTeacherAssignmentsAsync(
        int teacherId, string schoolYear, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IAssignmentReviewRepository repo, ITeacherRepository teachers,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        if (!await IsTeacherInScopeAsync(teacherId, context, teachers, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        IReadOnlyList<AssignmentReviewRow> rows =
            await repo.ListForTeacherAsync(teacherId, context.SelectedSchoolYear!, ct).ConfigureAwait(false);
        return Results.Ok(rows.Where(row =>
            string.Equals(row.Assignment.CycleCode, context.ActiveCycleCode, StringComparison.Ordinal)).ToList());
    }

    private static async Task<IResult> ListAssignmentReviewQueueAsync(
        string schoolYear, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IAssignmentReviewRepository repo, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        return Results.Ok(await repo.ListReviewQueueAsync(context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> FindAssignmentReviewAsync(
        int id, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IAssignmentReviewRepository repo, CancellationToken ct)
    {
        ServerRequestContext context =
            await RequireTeachersPageAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        AssignmentReviewRow? found = await repo.FindAsync(id, ct).ConfigureAwait(false);
        return IsAssignmentInScope(found, context) ? Results.Ok(found) : Results.NotFound();
    }

    private static async Task<IResult> UpdateAssignmentDecisionAsync(
        AssignmentUpdateDecisionRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actor, IAssignmentReviewRepository repo, AssignmentReviewService review, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context =
            await RequireTeachersPageAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        AssignmentReviewRow? current = await repo.FindAsync(request.Id, ct).ConfigureAwait(false);
        if (!IsAssignmentInScope(current, context))
        {
            return Results.NotFound();
        }

        AssignmentReviewResult result = await review.ReviewAsync(
            new AssignmentDecisionRequest(request.Id, request.Confidence, request.TargetCycleCode), ct)
            .ConfigureAwait(false);
        if (result.Error is not null)
        {
            throw new BusinessRuleException(result.Error, "INVALID_ASSIGNMENT_DECISION");
        }

        return Results.Ok(true);
    }

    private static async Task<IResult> AddAssignmentSuggestionsAsync(
        IReadOnlyList<TeacherTeachingAssignment> suggestions, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IActorProvider actor,
        IAssignmentReviewRepository repo, ITeacherRepository teachers,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        ServerRequestContext context =
            await RequireTeachersPageAccessAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        if (!AssignmentReviewService.IsManager(actor.Current))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden, "لا تملك صلاحية إضافة تعيينات الأساتذة");
        }

        foreach (TeacherTeachingAssignment suggestion in suggestions)
        {
            if (!await IsTeacherInScopeAsync(
                    suggestion.TeacherId, context, teachers, affiliations, ct).ConfigureAwait(false))
            {
                return Results.NotFound();
            }
        }

        IReadOnlyList<TeacherTeachingAssignment> scoped = suggestions.Select(suggestion =>
            new TeacherTeachingAssignment
            {
                TeacherId = suggestion.TeacherId,
                SchoolYear = context.SelectedSchoolYear!,
                CycleCode = context.ActiveCycleCode!,
                LevelCode = suggestion.LevelCode,
                Section = suggestion.Section,
                SubjectCode = suggestion.SubjectCode,
                SubjectLabel = suggestion.SubjectLabel,
                Source = suggestion.Source,
                SourceFileName = suggestion.SourceFileName,
                DecisionSource = AssignmentDecisionSource.ImportSuggestion,
                Confidence = AssignmentConfidence.ReviewRequired,
                IsActive = true,
            }).ToList();
        int count = await repo.AddSuggestionsAsync(scoped, ct).ConfigureAwait(false);
        return Results.Ok(new AssignmentAddSuggestionsResponse(count));
    }

    private static async Task<ServerRequestContext> RequireStaffAttendanceAccessAsync(
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory, CancellationToken ct)
    {
        ServerRequestContext context = accessor.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, StaffAttendancePageId);
        return context;
    }

    private static async Task<ServerRequestContext> RequireTeachersPageAccessAsync(
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory, CancellationToken ct)
    {
        ServerRequestContext context = accessor.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        if (string.IsNullOrWhiteSpace(context.SelectedSchoolYear))
        {
            throw new BusinessRuleException("يجب تحديد السنة الدراسية.", "SCHOOL_YEAR_REQUIRED");
        }

        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, TeachersListPageId);
        return context;
    }

    private static async Task<bool> IsTeacherInScopeAsync(
        int teacherId, ServerRequestContext context, ITeacherRepository teachers,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        Teacher? teacher = teachers.Find(teacherId, ct);
        return teacher is not null
            && teacher.Active
            && teacher.ArchivedAt is null
            && string.Equals(teacher.SchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal)
            && await affiliations.FindAsync(
                    teacherId, context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false)
                is not null;
    }

    private static async Task<bool> RequireWritableTeacherAsync(
        int teacherId, ServerRequestContext context, IActorProvider actor,
        ITeacherRepository teachers, IAffiliationRepository affiliations, CancellationToken ct)
    {
        if (!await IsTeacherInScopeAsync(
                teacherId, context, teachers, affiliations, ct).ConfigureAwait(false))
        {
            return false;
        }

        IReadOnlyList<TeacherCycleAffiliation> rows =
            await affiliations.ListForTeacherAsync(teacherId, context.SelectedSchoolYear!, ct).ConfigureAwait(false);
        foreach (string cycle in rows
                     .Where(row => row.IsActive)
                     .Select(row => row.CycleCode)
                     .Where(code => !string.IsNullOrWhiteSpace(code))
                     .Distinct(StringComparer.Ordinal))
        {
            CycleAccess.RequireActorCycle(actor.Current, cycle);
        }

        return true;
    }

    private static bool IsAssignmentInScope(
        AssignmentReviewRow? row, ServerRequestContext context) =>
        row is not null
        && string.Equals(row.Assignment.SchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal)
        && string.Equals(row.Assignment.CycleCode, context.ActiveCycleCode, StringComparison.Ordinal);
}
