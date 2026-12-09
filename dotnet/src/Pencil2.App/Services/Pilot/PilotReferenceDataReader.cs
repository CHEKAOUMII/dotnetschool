using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotReferenceDataReader(PilotSessionState session) : IReferenceDataReader
{
    public Task<ReferenceDataCatalogs> GetCatalogsAsync(string cycleCode, CancellationToken ct = default) =>
        ReadAsync<ReferenceDataCatalogs>("catalog", RequireSessionYear(), cycleCode, ct: ct);

    public Task<IReadOnlyList<CoefficientRuleView>> GetCoefficientsAsync(
        string schoolYear, string cycleCode, string? levelCode, string? streamCode, CancellationToken ct = default) =>
        ReadAsync<IReadOnlyList<CoefficientRuleView>>("coefficients", schoolYear, cycleCode, levelCode, streamCode, ct: ct);

    public Task<IReadOnlyList<ExamCountRuleView>> GetExamCountsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        ReadAsync<IReadOnlyList<ExamCountRuleView>>("exam-counts", schoolYear, cycleCode, ct: ct);

    public Task<IReadOnlyList<SubjectWeightRuleView>> GetWeightsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        ReadAsync<IReadOnlyList<SubjectWeightRuleView>>("weights", schoolYear, cycleCode, ct: ct);

    public Task<IReadOnlyList<MissingRuleView>> GetMissingRulesAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        ReadAsync<IReadOnlyList<MissingRuleView>>("missing", schoolYear, cycleCode, ct: ct);

    public Task<IReadOnlyList<LookupLabelView>> GetLabelsAsync(string cycleCode, CancellationToken ct = default) =>
        ReadAsync<IReadOnlyList<LookupLabelView>>("labels", RequireSessionYear(), cycleCode, ct: ct);

    public Task<IReadOnlyList<RuleChangeLogView>> GetChangeLogAsync(int limit = 200, CancellationToken ct = default) =>
        ReadAsync<IReadOnlyList<RuleChangeLogView>>("history", RequireSessionYear(), null, limit: limit, ct: ct);

    private Task<T> ReadAsync<T>(string section, string schoolYear, string? cycle, string? level = null,
        string? stream = null, int? limit = null, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, schoolYear, cycle);
        return session.ExecuteAsync(scope,
            (client, token) => client.GetStageRulesSectionAsync<T>(section, schoolYear, level, stream, limit, token), ct);
    }

    private string RequireSessionYear() => session.CaptureScope().SchoolYear
        ?? throw new BusinessRuleException("اختر سنة الجلسة قبل فتح المعطيات المرجعية.", "SCHOOL_YEAR_REQUIRED");
}
