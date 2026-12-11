using Pencil2.Application.Staff;
using Pencil2.Contracts;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotInspectorService(PilotSessionState session, PilotIdempotentOperationRunner operations) : IInspectorService
{
    public Task<InspectorPage> QueryAsync(InspectorFilter filter, CancellationToken ct = default) =>
        session.ExecuteAsync(PilotAcademicScope.Capture(session, filter.SchoolYear),
            (client, token) => client.QueryInspectorsAsync(filter, token), ct);

    public Task<InspectorStats> GetStatsAsync(CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = CaptureCurrentScope();
        return session.ExecuteAsync(scope, (client, token) => client.GetInspectorStatsAsync(scope.SchoolYear!, token), ct);
    }

    public Task<IReadOnlyList<string>> GetSpecialtyOptionsAsync(CancellationToken ct = default) =>
        Task.FromResult(InspectorService.SanitizeSpecialties(Pencil2.Domain.Grading.SubjectCatalog.CodeToLabel.Values));

    public Task<IReadOnlyList<string>> GetFilterSpecialtiesAsync(CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = CaptureCurrentScope();
        return session.ExecuteAsync(scope, (client, token) => client.GetInspectorSpecialtiesAsync(scope.SchoolYear!, token), ct);
    }

    public Task<InspectorSaveResult> AddAsync(Inspector inspector, CancellationToken ct = default) => SaveAsync(inspector, ct);

    public Task<InspectorSaveResult> UpdateAsync(Inspector inspector, CancellationToken ct = default) => SaveAsync(inspector, ct);

    public Task DeleteAsync(int id, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = CaptureCurrentScope();
        var request = new InspectorRemoveRequest(scope.SchoolYear!, id);
        return operations.ExecuteAsync("inspectors.remove", scope.CycleCode!, request.SchoolYear, request,
            (operationId, token) => session.ExecuteAsync(scope,
                (client, requestToken) => client.RemoveInspectorAsync(request, operationId, requestToken), token), ct);
    }

    private Task<InspectorSaveResult> SaveAsync(Inspector inspector, CancellationToken ct)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, inspector.SchoolYear);
        return operations.ExecuteAsync("inspectors.save", scope.CycleCode!, inspector.SchoolYear, inspector,
            (operationId, token) => session.ExecuteAsync(scope,
                (client, requestToken) => client.SaveInspectorAsync(inspector, operationId, requestToken), token), ct);
    }

    private PilotSessionState.RequestScope CaptureCurrentScope()
    {
        PilotSessionState.RequestScope scope = session.CaptureScope();
        PilotAcademicScope.RequireMatch(scope, scope.SchoolYear ?? string.Empty, scope.CycleCode);
        return scope;
    }
}
