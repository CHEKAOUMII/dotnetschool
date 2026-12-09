using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Ppr;

internal static class PprTeacherIndex
{
    // A present key with a null value identifies a conflict in the stored roster.
    public static Dictionary<string, Teacher?> Create(IEnumerable<Teacher> teachers)
    {
        var indexed = new Dictionary<string, Teacher?>(StringComparer.Ordinal);
        foreach (Teacher teacher in teachers.Where(teacher => teacher.DeletedAt is null))
        {
            if (PprNormalizer.NormalizeOptional(teacher.Ppr) is { } ppr && !indexed.TryAdd(ppr, teacher))
            {
                indexed[ppr] = null;
            }
        }

        return indexed;
    }

    public static string ConflictMessage(string ppr) =>
        $"رقم التأجير PPR ({ppr}) يطابق أكثر من أستاذ في السنة الدراسية. صحّح الأرقام في قائمة الأساتذة قبل الاستيراد.";
}
