using Pencil2.Application.Students;
using Pencil2.Contracts;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotStudentAccessOutputAudit(PilotSessionState session, PilotIdempotentOperationRunner operations)
    : IStudentAccessOutputAudit
{
    public async Task RecordAcceptedAsync(IReadOnlyList<StudentAccessOutputEvent> events, CancellationToken ct = default)
    {
        if (events.Count == 0)
        {
            return;
        }

        PilotSessionState.RequestScope scope = session.CaptureScope();
        PilotAcademicScope.RequireMatch(scope, scope.SchoolYear ?? string.Empty, scope.CycleCode);
        var notices = events.Select(item => new StudentAccessOutputNotice(item.SchoolYear, item.CycleCode, item.StudentCount, item.Format)).ToArray();
        var acceptedOutput = new { Id = Guid.NewGuid(), Notices = notices };
        await operations.ExecuteAsync("students.access-codes.audit", scope.CycleCode!, scope.SchoolYear!, acceptedOutput,
            (operationId, token) => session.ExecuteAsync(scope,
                (client, requestToken) => client.RecordStudentAccessOutputAsync(notices, operationId, requestToken), token), ct).ConfigureAwait(false);
    }
}
