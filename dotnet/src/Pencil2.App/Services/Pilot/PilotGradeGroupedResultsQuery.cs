using Pencil2.Application.Grades;
using Pencil2.Contracts;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotGradeGroupedResultsQuery(PilotSessionState session) : IGradeGroupedResultsQuery
{
    public async Task<ClassResultsOutput> ComputeGradeGroupedResultsAsync(
        ClassResultsQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, query.SchoolYear, query.CycleCode);
        ClassResultsScreenResponse response = await session.ExecuteAsync(scope,
            (client, token) => client.GetClassResultsAsync(query, token), ct).ConfigureAwait(false);
        PilotAcademicScope.RequireMatch(scope, response.SchoolYear, response.CycleCode);

        return new ClassResultsOutput(response.Rows, response.ReferenceDateSelection, response.ReferenceDateLabel,
            response.IsInvalidReferenceDate, response.RulesAvailable, response.PolicyAvailable, response.OfficialExportBlocked,
            response.RuleSet,
            response.StudentLookupIncomplete ? new BusinessRuleException("تعذر تحميل بعض بيانات التلاميذ.") : null,
            response.GradeReadIncomplete ? new BusinessRuleException("تعذر تحميل جميع النقط.") : null)
        {
            SectionLevels = response.SectionLevels,
            ComparisonRoster = response.ComparisonRoster,
            SectionLevelReadException = response.SectionLevelReadIncomplete
                ? new BusinessRuleException("تعذر تحديد مستويات الأقسام.") : null,
        };
    }
}
