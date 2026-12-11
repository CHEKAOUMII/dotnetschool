using Pencil2.Application.StageRules;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotReferenceDataReader(
    PilotSessionState session,
    PilotIdempotentOperationRunner operations) : IReferenceDataService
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

    public Task<RuleEditResult> UpsertCustomCoefficientAsync(
        string schoolYear, CoefficientEdit edit, string? reason, string? memoRef, CancellationToken ct = default) =>
        SendWriteAsync("stage-rules.coeff.upsert", schoolYear, edit.CycleCode,
            new UpsertCoefficientRequest(schoolYear, edit, reason, memoRef),
            static (client, req, id, token) => client.UpsertCoefficientRuleAsync(req, id, token), ct);

    public Task<RuleEditResult> UpsertCustomExamCountAsync(
        string schoolYear, ExamCountEdit edit, string? reason, string? memoRef, CancellationToken ct = default) =>
        SendWriteAsync("stage-rules.exam-count.upsert", schoolYear, edit.CycleCode,
            new UpsertExamCountRequest(schoolYear, edit, reason, memoRef),
            static (client, req, id, token) => client.UpsertExamCountRuleAsync(req, id, token), ct);

    public Task<RuleEditResult> UpsertCustomWeightAsync(
        string schoolYear, SubjectWeightEdit edit, string? reason, string? memoRef, CancellationToken ct = default) =>
        SendWriteAsync("stage-rules.weight.upsert", schoolYear, edit.CycleCode,
            new UpsertWeightRequest(schoolYear, edit, reason, memoRef),
            static (client, req, id, token) => client.UpsertWeightRuleAsync(req, id, token), ct);

    public Task<RuleEditResult> ResetCoefficientToOfficialAsync(
        string schoolYear, string cycleCode, string levelCode, string streamCode, string subjectCode,
        string? reason, string? memoRef, CancellationToken ct = default) =>
        SendWriteAsync("stage-rules.coeff.reset", schoolYear, cycleCode,
            new ResetCoefficientRequest(schoolYear, cycleCode, levelCode, streamCode, subjectCode, reason, memoRef),
            static (client, req, id, token) => client.ResetCoefficientRuleAsync(req, id, token), ct);

    public Task<RuleEditResult> ResetExamCountToOfficialAsync(
        string schoolYear, string cycleCode, string levelCode, string subjectCode,
        string? reason, string? memoRef, CancellationToken ct = default) =>
        SendWriteAsync("stage-rules.exam-count.reset", schoolYear, cycleCode,
            new ResetExamCountRequest(schoolYear, cycleCode, levelCode, subjectCode, reason, memoRef),
            static (client, req, id, token) => client.ResetExamCountRuleAsync(req, id, token), ct);

    public Task<RuleEditResult> ResetWeightToOfficialAsync(
        string schoolYear, string cycleCode, string levelCode, string subjectCode,
        string? reason, string? memoRef, CancellationToken ct = default) =>
        SendWriteAsync("stage-rules.weight.reset", schoolYear, cycleCode,
            new ResetWeightRequest(schoolYear, cycleCode, levelCode, subjectCode, reason, memoRef),
            static (client, req, id, token) => client.ResetWeightRuleAsync(req, id, token), ct);

    public Task<RuleEditResult> UpdateLabelAsync(
        string schoolYear, string tableName, string code, string? cycleCode, string labelAr,
        string? reason, string? memoRef, CancellationToken ct = default) =>
        SendWriteAsync("stage-rules.label.update", schoolYear, cycleCode,
            new UpdateLabelRequest(schoolYear, tableName, code, cycleCode, labelAr, reason, memoRef),
            static (client, req, id, token) => client.UpdateLabelRuleAsync(req, id, token), ct);

    public Task<RuleEditResult> ResetLabelAsync(
        string schoolYear, string tableName, string code, string? cycleCode,
        string? reason, string? memoRef, CancellationToken ct = default) =>
        SendWriteAsync("stage-rules.label.reset", schoolYear, cycleCode,
            new ResetLabelRequest(schoolYear, tableName, code, cycleCode, reason, memoRef),
            static (client, req, id, token) => client.ResetLabelRuleAsync(req, id, token), ct);

    private Task<T> ReadAsync<T>(string section, string schoolYear, string? cycle, string? level = null,
        string? stream = null, int? limit = null, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, schoolYear, cycle);
        return session.ExecuteAsync(scope,
            (client, token) => client.GetStageRulesSectionAsync<T>(section, schoolYear, level, stream, limit, token), ct);
    }

    private Task<RuleEditResult> SendWriteAsync<TRequest>(
        string operationKey, string schoolYear, string? cycleCode, TRequest payload,
        Func<Contracts.Client.IPencil2PilotClient, TRequest, string, CancellationToken, Task<RuleEditResult>> send,
        CancellationToken ct)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, schoolYear, cycleCode);
        return operations.ExecuteAsync(
            operationKey,
            scope.CycleCode!,
            schoolYear,
            payload,
            (operationId, token) => session.ExecuteAsync(
                scope, (client, innerCt) => send(client, payload, operationId, innerCt), token),
            ct);
    }

    private string RequireSessionYear() => session.CaptureScope().SchoolYear
        ?? throw new BusinessRuleException("اختر سنة الجلسة قبل فتح المعطيات المرجعية.", "SCHOOL_YEAR_REQUIRED");
}
