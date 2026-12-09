using Pencil2.Application.Auth;
using Pencil2.Application.Grades;

namespace Pencil2.App.Services.Pilot;

internal sealed class PilotExamPaperTracking(
    PilotSessionState session, IAcademicWriteGuard guard, PilotIdempotentOperationRunner operations) : IExamPaperTracking
{
    public AcademicWriteDecision EvaluateWriteAccess(string schoolYear) =>
        guard.Evaluate(AcademicWriteIntent.ForYear(Capability.ExamPaperReceiptWrite, schoolYear));

    public async Task<ExamPaperTrackingViewResult> LoadAsync(ExamPaperTrackingFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, filter.SchoolYear, filter.CycleCode);
        ExamPaperTrackingViewResult screen = await session.ExecuteAsync(scope,
            (client, token) => client.GetExamPaperTrackingAsync(filter, token), ct).ConfigureAwait(false);
        PilotAcademicScope.RequireMatch(scope, screen.SchoolYear, screen.CycleCode);
        return screen;
    }

    public Task<ExamPaperReceiptMutationResult> RecordReceiptAsync(
        RecordExamPaperReceiptRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, request.SchoolYear);
        return operations.ExecuteAsync("exam-paper-tracking.record", scope.CycleCode!, request.SchoolYear, request,
            (operationId, token) => session.ExecuteAsync(scope,
                (client, requestToken) => client.RecordExamPaperReceiptAsync(request, operationId, requestToken), token), ct);
    }

    public Task<ExamPaperReceiptMutationResult> CorrectReceiptAsync(
        CorrectExamPaperReceiptRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(session, request.SchoolYear);
        return operations.ExecuteAsync("exam-paper-tracking.correct", scope.CycleCode!, request.SchoolYear, request,
            (operationId, token) => session.ExecuteAsync(scope,
                (client, requestToken) => client.CorrectExamPaperReceiptAsync(request, operationId, requestToken), token), ct);
    }
}
