using Pencil2.Application.Grades;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotPeriodicGradeSheetQuery(PilotSessionState session) : IPeriodicGradeSheetQuery
{
    public async Task<PeriodicGradeSheetOptions> LoadOptionsAsync(string schoolYear, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, schoolYear);
        PeriodicGradeSheetOptions options = await session.ExecuteAsync(scope,
            (client, token) => client.GetPeriodicGradeSheetOptionsAsync(schoolYear, token), ct).ConfigureAwait(false);
        PilotAcademicScope.RequireMatch(scope, options.SchoolYear, options.CycleCode);
        return options;
    }

    public Task<PeriodicExamCountSuggestion> SuggestExamCountAsync(
        string schoolYear, string section, string? subjectCodeOrLabel, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, schoolYear);
        return session.ExecuteAsync(scope,
            (client, token) => client.GetPeriodicExamCountSuggestionAsync(schoolYear, section, subjectCodeOrLabel, token), ct);
    }

    public async Task<PeriodicGradeSheetDocumentData> BuildSheetAsync(
        PeriodicGradeSheetRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, request.SchoolYear, request.CycleCode);
        PeriodicGradeSheetDocumentData document = await session.ExecuteAsync(scope,
            (client, token) => client.BuildPeriodicGradeSheetAsync(request, token), ct).ConfigureAwait(false);
        PilotAcademicScope.RequireMatch(scope, document.SchoolYear, document.CycleCode);
        return document;
    }
}
