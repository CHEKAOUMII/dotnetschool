using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

internal static class PilotAcademicScope
{
    public static PilotSessionState.RequestScope Capture(
        PilotSessionState session, string schoolYear, string? requestedCycle = null)
    {
        PilotSessionState.RequestScope scope = session.CaptureScope();
        RequireMatch(scope, schoolYear, requestedCycle ?? scope.CycleCode);
        return scope;
    }

    public static void RequireMatch(PilotSessionState.RequestScope scope, string schoolYear, string? cycleCode)
    {
        if (scope.SchoolYear != schoolYear || string.IsNullOrWhiteSpace(cycleCode) || scope.CycleCode != cycleCode)
        {
            throw new BusinessRuleException("نطاق المعطيات المطلوبة لا يطابق سنة الجلسة أو السلك.", "PILOT_SCOPE_MISMATCH");
        }
    }
}
