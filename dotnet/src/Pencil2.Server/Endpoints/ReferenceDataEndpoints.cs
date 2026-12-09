using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.StageRules;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class ReferenceDataEndpoints
{
    public const string PageId = "settings-defaults";

    public static void MapReferenceDataEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/v1/settings/stage-rules/{section}", GetSectionAsync);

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
