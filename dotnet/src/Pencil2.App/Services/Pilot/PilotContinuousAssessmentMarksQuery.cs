using Pencil2.Application.Grades;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotContinuousAssessmentMarksQuery(PilotSessionState session) : IContinuousAssessmentMarksQuery
{
    public async Task<ContinuousAssessmentMarksCatalog> GetCatalogAsync(
        string schoolYear, string? sectionKey, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, schoolYear);
        ContinuousAssessmentMarksCatalog catalog = await session.ExecuteAsync(scope,
            (client, token) => client.GetContinuousAssessmentCatalogAsync(schoolYear, sectionKey, token), ct)
            .ConfigureAwait(false);
        PilotAcademicScope.RequireMatch(scope, catalog.SchoolYear, catalog.CycleCode);
        return catalog;
    }

    public Task<ContinuousAssessmentMarksSheet> GetSheetAsync(
        ContinuousAssessmentMarksRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, request.SchoolYear, request.RequestedCycleCode);
        return session.ExecuteAsync(scope,
            (client, token) => client.GetContinuousAssessmentSheetAsync(request, token), ct);
    }

}
