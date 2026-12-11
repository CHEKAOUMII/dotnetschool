using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class GradeWorkflowEndpoints
{
    public static void MapGradeWorkflowEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/grades");
        group.MapGet("/marks/catalog", GetMarksCatalogAsync);
        group.MapGet("/marks/screen", GetMarksScreenAsync);
        group.MapGet("/periodic-sheets/scope", GetPeriodicSheetOptionsAsync);
        group.MapGet("/periodic-sheets/exam-count", GetPeriodicExamCountAsync);
        group.MapPost("/periodic-sheets/screen", BuildPeriodicSheetAsync);
        group.MapPost("/results/screen", GetClassResultsAsync);
        group.MapPost("/exam-paper-tracking/screen", GetExamPaperTrackingAsync);
        group.MapPost("/exam-paper-tracking/record", RecordExamPaperReceiptAsync)
            .WithMetadata(new IdempotencyMetadata("exam-paper-tracking.record", Capability.ExamPaperReceiptWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/exam-paper-tracking/correct", CorrectExamPaperReceiptAsync)
            .WithMetadata(new IdempotencyMetadata("exam-paper-tracking.correct", Capability.ExamPaperReceiptWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
    }

    private static async Task<IResult> GetMarksCatalogAsync(
        string schoolYear, string? section, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IContinuousAssessmentMarksQuery marks,
        CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, schoolYear, ContinuousAssessmentMarksPage.Id, ct)
            .ConfigureAwait(false);
        return Results.Ok(await marks.GetCatalogAsync(schoolYear, section, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetMarksScreenAsync(
        string schoolYear, string section, string semester, string subject,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IContinuousAssessmentMarksQuery marks, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor, dbFactory, schoolYear, ContinuousAssessmentMarksPage.Id, ct).ConfigureAwait(false);
        ContinuousAssessmentMarksRequest request = new(schoolYear, section, semester, subject, context.ActiveCycleCode);
        return Results.Ok(await marks.GetSheetAsync(request, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetPeriodicSheetOptionsAsync(
        string schoolYear, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IPeriodicGradeSheetQuery sheets, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, schoolYear, PeriodicGradeSheetConstants.PageId, ct)
            .ConfigureAwait(false);
        return Results.Ok(await sheets.LoadOptionsAsync(schoolYear, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetPeriodicExamCountAsync(
        string schoolYear, string section, string? subject, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IPeriodicGradeSheetQuery sheets, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, schoolYear, PeriodicGradeSheetConstants.PageId, ct)
            .ConfigureAwait(false);
        return Results.Ok(await sheets.SuggestExamCountAsync(schoolYear, section, subject, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> BuildPeriodicSheetAsync(
        PeriodicGradeSheetRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IPeriodicGradeSheetQuery sheets, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor, dbFactory, request.SchoolYear, PeriodicGradeSheetConstants.PageId, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(request.CycleCode) && request.CycleCode != context.ActiveCycleCode)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, "The requested cycle differs from the session cycle.");
        }

        return Results.Ok(await sheets.BuildSheetAsync(request, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetClassResultsAsync(
        ClassResultsQuery query, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IClassResultsCalculationService results, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, query.SchoolYear, "grades-results", ct)
            .ConfigureAwait(false);
        if (query.CycleCode != context.ActiveCycleCode)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, "The requested cycle differs from the session cycle.");
        }

        ClassResultsOutput output = await results.ComputeGradeGroupedResultsAsync(query, ct).ConfigureAwait(false);
        return Results.Ok(new ClassResultsScreenResponse(
            query.SchoolYear, query.CycleCode, output.Rows, output.ReferenceDateSelection, output.ReferenceDateLabel,
            output.IsInvalidReferenceDate, output.RulesAvailable, output.PolicyAvailable, output.OfficialExportBlocked,
            output.RuleSet, output.StudentLookupException is not null, output.GradeReadException is not null,
            output.SectionLevelReadException is not null, output.SectionLevels, output.ComparisonRoster));
    }

    private static async Task<IResult> GetExamPaperTrackingAsync(
        ExamPaperTrackingFilter filter, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IExamPaperTracking tracking, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, filter.SchoolYear, ExamPaperTrackingService.PageId, ct)
            .ConfigureAwait(false);
        return Results.Ok(await tracking.LoadAsync(filter, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> RecordExamPaperReceiptAsync(
        RecordExamPaperReceiptRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IExamPaperTracking tracking, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, ExamPaperTrackingService.PageId, ct)
            .ConfigureAwait(false);
        return Results.Ok(await tracking.RecordReceiptAsync(request, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> CorrectExamPaperReceiptAsync(
        CorrectExamPaperReceiptRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory, IExamPaperTracking tracking, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, ExamPaperTrackingService.PageId, ct)
            .ConfigureAwait(false);
        return Results.Ok(await tracking.CorrectReceiptAsync(request, ct).ConfigureAwait(false));
    }
}
