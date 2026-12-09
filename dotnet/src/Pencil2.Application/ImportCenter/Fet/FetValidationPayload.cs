using Pencil2.Domain.Lookups;

namespace Pencil2.Application.ImportCenter.Fet;

internal sealed record FetValidationPayload(
    FetTeacherDirectory TeacherDirectory,
    IReadOnlyDictionary<string, FetTeacherResolution> TeacherResolutions,
    IReadOnlyList<SubjectAlias>? SubjectAliases) : IImportValidationPayload
{
    public FetTeacherResolution ResolveTeacher(string name) =>
        TeacherResolutions.TryGetValue(name, out FetTeacherResolution? resolution)
            ? resolution
            : TeacherDirectory.Resolve(name);
}
