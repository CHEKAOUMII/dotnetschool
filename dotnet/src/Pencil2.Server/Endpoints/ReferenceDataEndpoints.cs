using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class ReferenceDataEndpoints
{
    public const string PageId = "settings-defaults";

    public static void MapReferenceDataEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/settings/stage-rules");
        group.MapGet("/{section}", GetSectionAsync);
        group.MapPost("/coefficients/upsert", UpsertCoefficientAsync)
            .WithMetadata(new IdempotencyMetadata("stage-rules.coeff.upsert", Capability.RuleEdit, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/exam-counts/upsert", UpsertExamCountAsync)
            .WithMetadata(new IdempotencyMetadata("stage-rules.exam-count.upsert", Capability.RuleEdit, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/weights/upsert", UpsertWeightAsync)
            .WithMetadata(new IdempotencyMetadata("stage-rules.weight.upsert", Capability.RuleEdit, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/coefficients/reset", ResetCoefficientAsync)
            .WithMetadata(new IdempotencyMetadata("stage-rules.coeff.reset", Capability.RuleEdit, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/exam-counts/reset", ResetExamCountAsync)
            .WithMetadata(new IdempotencyMetadata("stage-rules.exam-count.reset", Capability.RuleEdit, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/weights/reset", ResetWeightAsync)
            .WithMetadata(new IdempotencyMetadata("stage-rules.weight.reset", Capability.RuleEdit, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/labels/update", UpdateLabelAsync)
            .WithMetadata(new IdempotencyMetadata("stage-rules.label.update", Capability.RuleEdit, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/labels/reset", ResetLabelAsync)
            .WithMetadata(new IdempotencyMetadata("stage-rules.label.reset", Capability.RuleEdit, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
    }

    private static async Task<IResult> UpsertCoefficientAsync(
        UpsertCoefficientRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IReferenceDataService referenceData, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, PageId, ct).ConfigureAwait(false);
        RuleEditResult result = await referenceData.UpsertCustomCoefficientAsync(
            request.SchoolYear, request.Edit, request.Reason, request.MemoRef, ct).ConfigureAwait(false);
        if (result.Ok) { configVersion.Bump(); }
        return Results.Ok(result);
    }

    private static async Task<IResult> UpsertExamCountAsync(
        UpsertExamCountRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IReferenceDataService referenceData, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, PageId, ct).ConfigureAwait(false);
        RuleEditResult result = await referenceData.UpsertCustomExamCountAsync(
            request.SchoolYear, request.Edit, request.Reason, request.MemoRef, ct).ConfigureAwait(false);
        if (result.Ok) { configVersion.Bump(); }
        return Results.Ok(result);
    }

    private static async Task<IResult> UpsertWeightAsync(
        UpsertWeightRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IReferenceDataService referenceData, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, PageId, ct).ConfigureAwait(false);
        RuleEditResult result = await referenceData.UpsertCustomWeightAsync(
            request.SchoolYear, request.Edit, request.Reason, request.MemoRef, ct).ConfigureAwait(false);
        if (result.Ok) { configVersion.Bump(); }
        return Results.Ok(result);
    }

    private static async Task<IResult> ResetCoefficientAsync(
        ResetCoefficientRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IReferenceDataService referenceData, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, PageId, ct).ConfigureAwait(false);
        RuleEditResult result = await referenceData.ResetCoefficientToOfficialAsync(
            request.SchoolYear, request.CycleCode, request.LevelCode, request.StreamCode, request.SubjectCode,
            request.Reason, request.MemoRef, ct).ConfigureAwait(false);
        if (result.Ok) { configVersion.Bump(); }
        return Results.Ok(result);
    }

    private static async Task<IResult> ResetExamCountAsync(
        ResetExamCountRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IReferenceDataService referenceData, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, PageId, ct).ConfigureAwait(false);
        RuleEditResult result = await referenceData.ResetExamCountToOfficialAsync(
            request.SchoolYear, request.CycleCode, request.LevelCode, request.SubjectCode,
            request.Reason, request.MemoRef, ct).ConfigureAwait(false);
        if (result.Ok) { configVersion.Bump(); }
        return Results.Ok(result);
    }

    private static async Task<IResult> ResetWeightAsync(
        ResetWeightRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IReferenceDataService referenceData, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, PageId, ct).ConfigureAwait(false);
        RuleEditResult result = await referenceData.ResetWeightToOfficialAsync(
            request.SchoolYear, request.CycleCode, request.LevelCode, request.SubjectCode,
            request.Reason, request.MemoRef, ct).ConfigureAwait(false);
        if (result.Ok) { configVersion.Bump(); }
        return Results.Ok(result);
    }

    private static async Task<IResult> UpdateLabelAsync(
        UpdateLabelRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IReferenceDataService referenceData, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, PageId, ct).ConfigureAwait(false);
        RuleEditResult result = await referenceData.UpdateLabelAsync(
            request.SchoolYear, request.TableName, request.Code, request.CycleCode, request.LabelAr,
            request.Reason, request.MemoRef, ct).ConfigureAwait(false);
        if (result.Ok) { configVersion.Bump(); }
        return Results.Ok(result);
    }

    private static async Task<IResult> ResetLabelAsync(
        ResetLabelRequest request, ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IReferenceDataService referenceData, IConfigVersionService configVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, PageId, ct).ConfigureAwait(false);
        RuleEditResult result = await referenceData.ResetLabelAsync(
            request.SchoolYear, request.TableName, request.Code, request.CycleCode,
            request.Reason, request.MemoRef, ct).ConfigureAwait(false);
        if (result.Ok) { configVersion.Bump(); }
        return Results.Ok(result);
    }

    private static async Task<IResult> GetSectionAsync(
        string section, string schoolYear, string? level, string? stream, int? limit,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> dbFactory,
        IReferenceDataService referenceData, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor, dbFactory, schoolYear, PageId, ct).ConfigureAwait(false);
        string cycle = context.ActiveCycleCode!;
        return section switch
        {
            "catalog" => Results.Ok(await referenceData.GetCatalogsAsync(cycle, ct).ConfigureAwait(false)),
            "coefficients" => Results.Ok(await referenceData.GetCoefficientsAsync(schoolYear, cycle, level, stream, ct).ConfigureAwait(false)),
            "exam-counts" => Results.Ok(await referenceData.GetExamCountsAsync(schoolYear, cycle, ct).ConfigureAwait(false)),
            "weights" => Results.Ok(await referenceData.GetWeightsAsync(schoolYear, cycle, ct).ConfigureAwait(false)),
            "missing" => Results.Ok(await referenceData.GetMissingRulesAsync(schoolYear, cycle, ct).ConfigureAwait(false)),
            "labels" => Results.Ok(await referenceData.GetLabelsAsync(cycle, ct).ConfigureAwait(false)),
            "history" => Results.Ok(await GetCycleHistoryAsync(referenceData, cycle, limit ?? 200, ct).ConfigureAwait(false)),
            _ => Results.NotFound(),
        };
    }

    private static async Task<IReadOnlyList<RuleChangeLogView>> GetCycleHistoryAsync(
        IReferenceDataService referenceData, string cycle, int limit, CancellationToken ct)
    {
        IReadOnlyList<RuleChangeLogView> history = await referenceData.GetChangeLogAsync(Math.Clamp(limit, 0, 200), ct)
            .ConfigureAwait(false);
        return history.Where(row => IsForCycle(row, cycle)).ToArray();
    }

    private static bool IsForCycle(RuleChangeLogView row, string cycle)
    {
        try
        {
            using JsonDocument key = JsonDocument.Parse(row.EntityKey);
            if (key.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            return key.RootElement.TryGetProperty("cycle_code", out JsonElement cycleCode)
                ? cycleCode.ValueKind == JsonValueKind.String && cycleCode.GetString() == cycle
                : row.TableName == ReferenceDataTables.Subjects;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
