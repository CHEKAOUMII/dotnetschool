using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.Application.Tests.Architecture;

/// <summary>
/// Task 12 guard: a public Application service with a write-verb method must resolve the
/// actor from <see cref="IActorProvider"/>. D-RF2 guard: every authorization call names a
/// specific <see cref="Capability"/>; there is no generic Write permission left.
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
    /// <see cref="Capability.ImportWrite"/> before invoking them.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Justified =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Pencil2.Application.ImportCenter.StudentsCommitter"] =
                "Pipeline-owned commit step; ImportPipeline checks Capability.ImportWrite before calling it.",
            ["Pencil2.Application.ImportCenter.StudentStatusCommitter"] =
                "Pipeline-owned commit step; ImportPipeline checks Capability.ImportWrite before calling it.",
            ["Pencil2.Application.ImportCenter.GradesCommitter"] =
                "Pipeline-owned commit step; ImportPipeline checks Capability.ImportWrite and GradeService checks Capability.GradesWrite.",
            ["Pencil2.Application.ImportCenter.Ppr.PprTeachersCommitter"] =
                "Pipeline-owned commit step; ImportPipeline checks Capability.ImportWrite before calling it.",
            ["Pencil2.Application.ImportCenter.Fet.FetTimetableCommitter"] =
                "Pipeline-owned commit step; ImportPipeline checks Capability.ImportWrite before calling it.",
            ["Pencil2.Application.ImportCenter.Absences.AbsencesCommitter"] =
                "Pipeline-owned commit step; ImportPipeline checks Capability.ImportWrite and AbsenceService checks Capability.AbsencesWrite.",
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

    [Fact]
    public void EveryAuthorizationCallNamesASpecificCapability()
    {
        List<string> offenders = [];
        int calls = 0;
        Regex call = new(@"AccessPolicy\.(Require|IsAllowed)\s*\(", RegexOptions.CultureInvariant);
        foreach (string file in SourceFiles())
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!call.IsMatch(lines[i]))
                {
                    continue;
                }

                calls++;
                if (!lines[i].Contains("Capability.", StringComparison.Ordinal))
                {
                    offenders.Add($"{Relative(file)}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(calls >= 30, $"Expected the authorization scan to find every write boundary, found {calls} calls.");
        Assert.True(
            offenders.Count == 0,
            "Every AccessPolicy call must name a specific Capability:" + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryWriteServiceSourceNamesACapability()
    {
        string[] sources = SourceFiles().ToArray();
        string[] missing = WriteServices()
            .Where(type => !Justified.ContainsKey(type.FullName ?? type.Name))
            .Where(type =>
            {
                string? source = SourceFor(type, sources);
                return source is null || !source.Contains("Capability.", StringComparison.Ordinal);
            })
            .Select(type => type.FullName ?? type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            missing.Length == 0,
            "These write services do not name a specific Capability: " + string.Join(", ", missing));
    }

    [Fact]
    public void TheGenericPermissionEnumIsGone()
    {
        Assert.DoesNotContain(
            typeof(AccessPolicy).Assembly.GetTypes(),
            type => string.Equals(type.Name, "Permission", StringComparison.Ordinal));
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

    private static string? SourceFor(Type type, IEnumerable<string> sources)
    {
        string? file = sources.FirstOrDefault(file =>
            File.ReadAllText(file).Contains($"class {type.Name}", StringComparison.Ordinal));
        return file is null ? null : File.ReadAllText(file);
    }

    private static IEnumerable<string> SourceFiles()
    {
        string root = Path.Combine(SolutionRoot(), "src");
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .OrderBy(file => file, StringComparer.Ordinal);
    }

    private static string Relative(string file) =>
        Path.GetRelativePath(SolutionRoot(), file).Replace('\\', '/');

    private static string SolutionRoot([CallerFilePath] string callerFile = "")
    {
        DirectoryInfo? directory = new(Path.GetDirectoryName(callerFile)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Pencil2.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException($"Could not find Pencil2.sln above {callerFile}.");
    }
}
