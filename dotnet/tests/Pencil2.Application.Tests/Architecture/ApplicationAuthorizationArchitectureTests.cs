using System.Reflection;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.Application.Tests.Architecture;

/// <summary>
/// Task 9 guard: a public Application service with a write-verb method must resolve the
/// actor from <see cref="IActorProvider"/> unless it is on the shrinking Task 12 allowlist.
/// </summary>
public sealed class ApplicationAuthorizationArchitectureTests
{
    private static readonly string[] WriteVerbs =
    [
        "Add", "Create", "Update", "Delete", "Set", "Save", "Upsert", "Reset", "Commit",
        "Import", "Apply", "Remove", "Assign", "Enable", "Disable", "Restore", "Provision",
        "Retire", "Archive", "Toggle", "Mark", "Publish",
    ];

    /// <summary>Every entry is removed by Task 12 when the remaining services are converted.</summary>
    private static readonly IReadOnlyDictionary<string, string> PendingTask12 =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Pencil2.Application.Absences.AbsenceService"] = "Task 11: async atomic authorized absence writes.",
            ["Pencil2.Application.Absences.CorrespondenceService"] = "Task 11: correspondence writes join the unit.",
            ["Pencil2.Application.ImportCenter.ImportPipeline"] = "Task 12: ImportContext.CanWrite is the current gate.",
            ["Pencil2.Application.ImportCenter.StudentsCommitter"] =
                "Called only by ImportPipeline after the ImportContext gate.",
            ["Pencil2.Application.ImportCenter.StudentStatusCommitter"] =
                "Called only by ImportPipeline after the ImportContext gate.",
            ["Pencil2.Application.Profile.ProfileTabService"] = "Task 12: profile writes.",
            ["Pencil2.Application.SettingsMin.SettingsMinService"] = "Task 12: settings writes.",
            ["Pencil2.Application.SettingsMin.UserAdminService"] = "Task 12: user administration writes.",
            ["Pencil2.Application.Teachers.AffiliationService"] = "Task 12: affiliation writes.",
            ["Pencil2.Application.Teachers.SmallDomainService"] = "Task 12: inspector/tag writes.",
            ["Pencil2.Application.Teachers.StaffRecordsService"] = "Task 12: staff record writes.",
            ["Pencil2.Application.Teachers.TeacherService"] = "Task 12: teacher writes.",
        };

    [Fact]
    public void EveryWriteServiceEitherInjectsTheActorProviderOrIsOnTheTask12Allowlist()
    {
        List<Type> writers = WriteServices();
        Assert.NotEmpty(writers);

        string[] unconverted = writers
            .Where(type => !HasActorProvider(type) && !PendingTask12.ContainsKey(type.FullName ?? type.Name))
            .Select(type => type.FullName ?? type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.True(
            unconverted.Length == 0,
            "Convert these write services to IActorProvider or justify them in the allowlist: "
                + string.Join(", ", unconverted));

        string[] stale = PendingTask12.Keys
            .Except(writers.Select(type => type.FullName ?? type.Name), StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.True(
            stale.Length == 0,
            "Remove these allowlist entries (service converted or renamed): " + string.Join(", ", stale));
    }

    [Fact]
    public void StudentServicesResolveTheActorFromTheProvider()
    {
        Assert.True(HasActorProvider(typeof(StudentCommandService)));
        Assert.True(HasActorProvider(typeof(StudentQueryService)));
        Assert.True(HasActorProvider(typeof(StudentListQueryService)));
        Assert.True(HasActorProvider(typeof(StudentCardQuery)));
    }

    private static List<Type> WriteServices() =>
        typeof(StudentCommandService).Assembly.GetExportedTypes()
            .Where(type => type.IsClass && (type.IsSealed || !type.IsAbstract))
            .Where(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Any(IsWriteMethod))
            .ToList();

    private static bool IsWriteMethod(MethodInfo method)
    {
        if (method.IsSpecialName)
        {
            return false;
        }

        string name = method.Name;
        return WriteVerbs.Any(verb =>
            name.StartsWith(verb, StringComparison.Ordinal)
            && (name.Length == verb.Length
                || char.IsUpper(name[verb.Length])
                || name[verb.Length] == '_'));
    }

    private static bool HasActorProvider(Type type) =>
        type.GetConstructors()
            .Any(ctor => ctor.GetParameters()
                .Any(parameter => parameter.ParameterType == typeof(IActorProvider)));
}
