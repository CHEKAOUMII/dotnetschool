using Pencil2.Application.ImportCenter;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel
{
    public bool HasStudentRosterExclusions =>
        SelectedCard?.Kind == ImportKind.MassarStudents
        && ReviewHasStudentRosterExclusions(Review);

    public IReadOnlyList<string> StudentRosterExclusionMessages
    {
        get
        {
            ImportReviewReport? review = Review;
            if (SelectedCard?.Kind != ImportKind.MassarStudents
                || review?.Kind != ImportKind.MassarStudents
                || review.StudentRosterScope?.ExcludedCycles is not { Count: > 0 } exclusions)
            {
                return [];
            }

            return exclusions
                .Select(exclusion => _localizer.GetString(
                    "Import_StudentRoster_ExcludedCycle",
                    GetStudentRosterCycleLabel(exclusion.CycleCode),
                    exclusion.RowCount,
                    exclusion.SectionCount))
                .ToArray();
        }
    }

    private string GetStudentRosterCycleLabel(string cycleCode) =>
        EducationCycles.CanonicalizeCycleCode(cycleCode) switch
        {
            CycleCodes.Collegial => _localizer.GetString("Import_StudentRoster_Cycle_Collegial"),
            CycleCodes.Qualifiant => _localizer.GetString("Import_StudentRoster_Cycle_Qualifiant"),
            CycleCodes.Primary => _localizer.GetString("Import_StudentRoster_Cycle_Primary"),
            _ => string.IsNullOrWhiteSpace(cycleCode)
                ? _localizer.GetString("Import_StudentRoster_Cycle_Unknown")
                : cycleCode.Trim(),
        };

    private void NotifyStudentRosterScopeChanged()
    {
        OnPropertyChanged(nameof(HasStudentRosterExclusions));
        OnPropertyChanged(nameof(StudentRosterExclusionMessages));
    }

    private static bool ReviewHasStudentRosterExclusions(ImportReviewReport? review) =>
        review?.Kind == ImportKind.MassarStudents
        && review.StudentRosterScope?.ExcludedCycles is { Count: > 0 };
}
