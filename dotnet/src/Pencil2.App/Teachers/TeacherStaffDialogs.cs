// Slice 2 (staff detail/create/edit): staff-specific dialog contracts.
// Builders return ConfirmRequest records so views/VMs share one copy source;
// the Async helpers run them against IMessageService (null service = skip,
// matching TeachersViewModel.DeleteSelectedAsync).

using Pencil2.App.Services;

namespace Pencil2.App.Teachers;

public static class TeacherStaffDialogs
{
    /// <summary>Danger confirm before soft-deleting a teacher.</summary>
    public static ConfirmRequest DeleteTeacherRequest(string teacherName) => new(
        "حذف الأستاذ",
        $"هل تريد حذف «{teacherName}»؟",
        ConfirmType.Danger,
        Detail: "سيتم أرشفة الأستاذ مع الاحتفاظ بسجله في سجل التدقيق.");

    /// <summary>Warning confirm before removing a manual cycle affiliation.</summary>
    public static ConfirmRequest RemoveAffiliationRequest(string teacherName, string cycleCode) => new(
        "حذف الانتماء",
        $"هل تريد حذف انتماء «{teacherName}» إلى السلك «{cycleCode}»؟",
        ConfirmType.Warning);

    /// <summary>Notice shown when a ministry-owned affiliation cannot be removed.</summary>
    public static (string Title, string Message) MinistryAffiliationNotice() =>
        ("انتماء وزاري", "لا يمكن حذف انتماء وزاري يدويا. تتم إدارته عبر ملف الوزارة.");

    public static async Task<bool> ConfirmDeleteTeacherAsync(
        IMessageService messages, string teacherName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ConfirmResult answer = await messages
            .ConfirmAsync(DeleteTeacherRequest(teacherName), ct).ConfigureAwait(false);
        return answer.Confirmed;
    }

    public static async Task<bool> ConfirmRemoveAffiliationAsync(
        IMessageService messages, string teacherName, string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ConfirmResult answer = await messages
            .ConfirmAsync(RemoveAffiliationRequest(teacherName, cycleCode), ct).ConfigureAwait(false);
        return answer.Confirmed;
    }
}
