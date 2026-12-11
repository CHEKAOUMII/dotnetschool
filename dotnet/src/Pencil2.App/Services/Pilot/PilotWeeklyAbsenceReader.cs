using Pencil2.Contracts;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

public sealed class PilotWeeklyAbsenceReader(PilotSessionState session)
{
    public async Task<IReadOnlyList<(string Section, string? Level)>> GetCatalogAsync(
        string year, string cycle, CancellationToken ct)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, year, cycle);
        WeeklyAbsenceCatalogResponse response = await session.ExecuteAsync(scope,
            (client, token) => client.GetWeeklyAbsenceCatalogAsync(year, token), ct).ConfigureAwait(false);
        PilotAcademicScope.RequireMatch(scope, response.SchoolYear, response.CycleCode);
        return response.Sections.Select(row => (row.Section, row.Level)).ToArray();
    }

    public async Task<WeeklyAbsenceSectionResponse> GetSectionAsync(
        string year, string cycle, string section, DateOnly weekStart, CancellationToken ct)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, year, cycle);
        WeeklyAbsenceSectionResponse response = await session.ExecuteAsync(scope,
            (client, token) => client.GetWeeklyAbsenceSectionAsync(year, section, weekStart, token), ct).ConfigureAwait(false);
        PilotAcademicScope.RequireMatch(scope, response.SchoolYear, response.CycleCode);
        if (response.Section != section || response.WeekStart != weekStart)
        {
            throw new BusinessRuleException("استجابة الخادم لا تطابق القسم أو الأسبوع المطلوب.", "PILOT_SCOPE_MISMATCH");
        }

        return response;
    }
}
