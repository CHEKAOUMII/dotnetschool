using Pencil2.App.Common.Documents;
using Pencil2.App.Correspondence;

namespace Pencil2.App.Absences.Documents;

public interface IAbsenceDocumentOutput
{
    Task<PreviewAdmission> PreviewWeeklyAsync(
        WeeklyAbsenceSheetData sheet,
        CancellationToken ct = default);

    Task<PreviewAdmission> PreviewWeeklyBatchAsync(
        IReadOnlyList<WeeklyAbsenceSheetData> sheets,
        CancellationToken ct = default);

    Task<bool> PrintWeeklyAsync(
        WeeklyAbsenceSheetData sheet,
        CancellationToken ct = default);

    Task<bool> PrintWeeklyBatchAsync(
        IReadOnlyList<WeeklyAbsenceSheetData> sheets,
        CancellationToken ct = default);

    Task<PreviewAdmission> PreviewCorrespondenceAsync(
        AbsenceCorrespondenceDocumentData batch,
        CancellationToken ct = default);

    Task<bool> PrintCorrespondenceAsync(
        AbsenceCorrespondenceDocumentData batch,
        CancellationToken ct = default);
}
