using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Students;

internal static class StudentGradeGrouping
{
    internal static List<GradeRecord> Deduplicate(IEnumerable<GradeRecord> entered)
        => StudentGradeIdentity.Deduplicate(entered);

    internal static Dictionary<string, List<GradeRecord>> GroupBySubject(IEnumerable<GradeRecord> grades)
    {
        Dictionary<string, List<GradeRecord>> groups = new(StringComparer.Ordinal);
        foreach (StudentGradeSubjectGroup group in StudentGradeIdentity.GroupBySubject(grades))
        {
            if (!groups.TryGetValue(group.Subject, out List<GradeRecord>? list))
            {
                list = [];
                groups[group.Subject] = list;
            }
            list.AddRange(group.Grades);
        }
        return groups;
    }

    /// <summary>
    /// Legacy semester layout: one column per semester, chips ordered as stored,
    /// exams numbered (فرض N), activities labeled (أنشطة مندمجة).
    /// </summary>
    internal static List<StudentCardSemesterGroup> BuildSemesterGroups(List<GradeRecord> grades)
    {
        bool showHeader = ShowSemesterHeaders(grades);
        List<StudentCardSemesterGroup> semesters = [];
        foreach (IGrouping<string, GradeRecord> semester in grades
                     .GroupBy(g => StudentGradeIdentity.NormalizeSemester(g.Semester), StringComparer.Ordinal)
                     .OrderBy(g => SemesterOrder(g.Key), StringComparer.Ordinal))
        {
            int exam = 0;
            List<StudentCardGradeChip> chips = [];
            foreach (GradeRecord grade in semester)
            {
                bool activity = SubjectAveraging.IsActivity(grade.Subject, grade.Assessment);
                string label = activity ? "أنشطة مندمجة" : $"فرض {++exam}";
                chips.Add(new StudentCardGradeChip(label, grade.Grade!.Value, activity));
            }

            semesters.Add(new StudentCardSemesterGroup(semester.Key, SemesterLabel(semester.Key), chips, showHeader));
        }

        return semesters;
    }

    /// <summary>
    /// Legacy flat layout: a single unlabeled semester renders without headers.
    /// </summary>
    internal static bool ShowSemesterHeaders(List<GradeRecord> grades)
    {
        List<string> keys = grades
            .Select(g => StudentGradeIdentity.NormalizeSemester(g.Semester))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return keys.Count > 1 || (keys.Count == 1 && keys[0] != "0");
    }

    private static string SemesterOrder(string key) =>
        key switch
        {
            "" or "0" => "0",
            "1" => "1",
            "2" => "2",
            _ => "9" + key,
        };

    private static string SemesterLabel(string key) => key switch
    {
        "1" => "الدورة الأولى",
        "2" => "الدورة الثانية",
        "" or "0" => "غير محددة",
        _ => $"الدورة {key}",
    };
}
