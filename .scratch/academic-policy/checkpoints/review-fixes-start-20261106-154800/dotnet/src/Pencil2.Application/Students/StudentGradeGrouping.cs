using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Students;

internal static class StudentGradeGrouping
{
    internal static List<GradeRecord> Deduplicate(IEnumerable<GradeRecord> entered)
    {
        Dictionary<string, GradeRecord> dedup = new(StringComparer.Ordinal);
        foreach (GradeRecord grade in entered)
        {
            dedup[$"{(grade.Subject ?? string.Empty).Trim()}||{grade.Semester ?? string.Empty}"] = grade;
        }
        return dedup.Values.ToList();
    }

    internal static Dictionary<string, List<GradeRecord>> GroupBySubject(IEnumerable<GradeRecord> grades)
    {
        Dictionary<string, List<GradeRecord>> groups = new(StringComparer.Ordinal);
        foreach (GradeRecord grade in grades)
        {
            string subject = SubjectAveraging.NormalizeSubjectName(grade.Subject);
            if (subject.Length == 0)
            {
                subject = "غير محدد";
            }
            if (!groups.TryGetValue(subject, out List<GradeRecord>? list))
            {
                list = [];
                groups[subject] = list;
            }
            list.Add(grade);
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
                     .GroupBy(g => (g.Semester ?? string.Empty).Trim(), StringComparer.Ordinal)
                     .OrderBy(g => SemesterOrder(g.Key), StringComparer.Ordinal))
        {
            int exam = 0;
            List<StudentCardGradeChip> chips = [];
            foreach (GradeRecord grade in semester)
            {
                bool activity = SubjectAveraging.IsActivity(grade.Subject);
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
            .Select(g => (g.Semester ?? string.Empty).Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return keys.Count > 1 || (keys.Count == 1 && keys[0] is not "" and not "0");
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
