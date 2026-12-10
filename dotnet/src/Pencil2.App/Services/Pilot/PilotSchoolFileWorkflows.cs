using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Students;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotSchoolFileWorkflows(
    PilotSessionState session, IAcademicWriteGuard guard, PilotIdempotentOperationRunner operations)
    : IStudentTransferOperations, ISchoolFileCorrespondence
{
    public bool CanWrite(string year, Capability capability)
    {
        if (string.IsNullOrWhiteSpace(year))
        {
            return false;
        }

        if (capability == Capability.ImportWrite)
        {
            SettingsBootstrapResponse? bootstrap = session.Bootstrap;
            bool importsSupported = bootstrap is not null
                && bootstrap.SupportedPages.Contains("settings-imports", StringComparer.OrdinalIgnoreCase)
                && bootstrap.AllowedPages.Contains("settings-imports", StringComparer.OrdinalIgnoreCase);
            if (!importsSupported)
            {
                return false;
            }
        }

        return !guard.Evaluate(AcademicWriteIntent.ForYear(capability, year)).IsRefused;
    }

    bool ISchoolFileCorrespondence.CanWrite(string schoolYear) => CanWrite(schoolYear, Capability.CorrespondenceWrite);

    Task<IReadOnlyList<StudentTransferRow>> IStudentTransferOperations.ListAsync(
        string year, MovementType direction, CancellationToken ct) =>
        session.ExecuteAsync(PilotAcademicScope.Capture(session, year),
            (client, token) => client.GetStudentTransfersAsync(year, direction, token), ct);

    Task<SchoolFileCorrespondenceRegister> ISchoolFileCorrespondence.ListAsync(
        string year, MovementType direction, CancellationToken ct) =>
        session.ExecuteAsync(PilotAcademicScope.Capture(session, year),
            (client, token) => client.GetSchoolFileRegisterAsync(year, direction, token), ct);

    public Task<int> LinkPendingAsync(string year, MovementType direction, CancellationToken ct) =>
        SendAsync("students.transfers.link", year, new StudentTransferLinkRequest(year, direction),
            static (client, request, id, token) => client.LinkStudentTransfersAsync(request, id, token), ct);

    public Task SaveDocumentsAsync(int id, string year, MovementType direction, StudentTransferDocuments documents, CancellationToken ct) =>
        SendAsync("students.transfers.documents", year, new StudentTransferDocumentsRequest(year, direction, id, documents),
            static (client, request, operationId, token) => client.SaveStudentTransferDocumentsAsync(request, operationId, token), ct);

    public Task<Guid> PrepareAsync(SchoolFileLetterRequest request, CancellationToken ct = default) =>
        SendAsync("school-files.prepare", request.SchoolYear, request,
            static (client, item, id, token) => client.PrepareSchoolFileAsync(item, id, token), ct);

    public Task<bool> AdoptUnresolvedAsync(string year, MovementType direction, int letterId, DateTime expectedUpdatedAt, CancellationToken ct = default) =>
        SendAsync("school-files.adopt", year, new SchoolFileAdoptionRequest(year, direction, letterId, expectedUpdatedAt),
            static (client, item, id, token) => client.AdoptSchoolFileAsync(item, id, token), ct);

    public Task<SchoolFileCorrectionResult> CorrectAsync(SchoolFileCorrectionRequest request, CancellationToken ct = default) =>
        SendAsync("school-files.correct", request.SchoolYear, request,
            static (client, item, id, token) => client.CorrectSchoolFileAsync(item, id, token), ct);

    public Task RecordDispatchAsync(string year, MovementType direction, Guid batchId, string reference, DateOnly dispatchDate, CancellationToken ct = default) =>
        SendAsync("school-files.dispatch", year, new SchoolFileDispatchRequest(year, direction, batchId, reference, dispatchDate),
            static (client, item, id, token) => client.DispatchSchoolFileAsync(item, id, token), ct);

    public Task RecordReceiptAsync(string year, int letterId, string? reference, DateOnly receiptDate, CancellationToken ct = default) =>
        SendAsync("school-files.receive", year, new SchoolFileReceiptRequest(year, letterId, reference, receiptDate),
            static (client, item, id, token) => client.ReceiveSchoolFileAsync(item, id, token), ct);

    private Task<TResult> SendAsync<TRequest, TResult>(string route, string year, TRequest request,
        Func<IPencil2PilotClient, TRequest, string, CancellationToken, Task<TResult>> send, CancellationToken ct)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, year);
        return operations.ExecuteAsync(route, scope.CycleCode!, year, request, (id, token) =>
            session.ExecuteAsync(scope, (client, requestToken) => send(client, request, id, requestToken), token), ct);
    }
}
