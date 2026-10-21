using System.Reflection;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.Application.Tests.Architecture;

/// <summary>
/// Task 12 guard: a public Application service with a write-verb method must resolve the
/// actor from <see cref="IActorProvider"/>. The only remaining entries are pipeline steps
/// that the already-authorized import pipeline invokes.
/// </summary>
public sealed class ApplicationAuthorizationArchitectureTests
{
    private static readonly string[] WriteVerbs =
    [
        "Add", "Create", "Update", "Delete", "Set", "Save", "Upsert", "Reset", "Commit",
        "Import", "Apply", "Remove", "Assign", "Enable", "Disable", "Restore", "Provision",
        "Retire", "Archive", "Toggle", "Mark", "Publish",
    ];

    /// <summary>
    /// Justified remaining entries: commit steps are only reachable through
    /// <see cref="Pencil2.Application.ImportCenter.ImportPipeline"/>, which enforces
    /// <see cref="Permission.ImportWrite"/> before invoking them.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Justified =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Pencil2.Application.ImportCenter.StudentsCommitter"] =
                "Pipeline-owned commit step; ImportPipeline checks ImportWrite before calling it.",
            ["Pencil2.Application.ImportCenter.StudentStatusCommitter"] =
                "Pipeline-owned commit step; ImportPipeline checks ImportWrite before calling it.",
        };

    [Fact]
    public void EveryWriteServiceEitherInjectsTheActorProviderOrIsJustified()
    {
        List<Type> writers = WriteServices();
        Assert.NotEmpty(writers);

        string[] unconverted = writers
            .Where(type => !HasActorProvider(type) && !Justified.ContainsKey(type.FullName ?? type.Name))
            .Select(type => type.FullName ?? type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.True(
            unconverted.Length == 0,
            "Convert these write services to IActorProvider or justify them in the allowlist: "
                + string.Join(", ", unconverted));

        string[] stale = Justified.Keys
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
