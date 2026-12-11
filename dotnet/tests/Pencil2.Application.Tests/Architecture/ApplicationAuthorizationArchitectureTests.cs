using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.Application.Tests.Architecture;

/// <summary>
/// Task 4 / Task 12 guard: write-by-default scanning across Application services.
/// Every public method is a write unless it matches the read prefix allowlist
/// (Get, List, Count, Find, Load, Preview, Validate, Search) or carries [ReadOnlyOperation].
/// Every write method must call AccessPolicy.Require, AcademicWriteGuard.Require, or an
/// allowed private helper.
/// </summary>
public sealed class ApplicationAuthorizationArchitectureTests
{
    private static readonly string[] ReadPrefixes =
    [
        "Get", "List", "Count", "Find", "Load", "Preview", "Validate", "Search",
    ];

    private static readonly HashSet<string> PrivateGuardHelpers = new(StringComparer.Ordinal)
    {
        "RequireWriteCycle",
        "RequireLetterWriteScope",
        "BindRecords",
        "GetWritableDestinationAsync",
        // Established correction capture guards: RequireCorrectionActor checks
        // YearReopen + the write capability + cycle for a previous year, and
        // GetReadableDestinationAsync is the read counterpart of the already
        // allowed writable destination (it checks the settings-imports page).
        // EveryPrivateGuardHelperCallsAccessPolicyOrAcademicWriteGuard verifies
        // each definition in src still calls AccessPolicy.
        "RequireCorrectionActor",
        "GetReadableDestinationAsync",
    };

    private static readonly HashSet<string> AllowedGuardHelpers = new(StringComparer.Ordinal)
    {
        "RequireWriteCycle",
        "RequireLetterWriteScope",
        "BindRecords",
        "GetWritableDestinationAsync",
        "RequireCorrectionActor",
        "GetReadableDestinationAsync",
        "RecordDailySaveAsync",
        "ExecuteWriteAsync",
        "AddWithResult",
        "UpdateWithResult",
    };

    private static readonly string[] GuardCalls =
    [
        "AccessPolicy.Require",
        "AcademicWriteGuard.Require",
        "AccessPolicy.IsAllowed",
        "_guard.Require",
        "_writeGuard.Require",
        "guard.Require",
        "CorrectionEligibility.RequireHistoricalCorrectionActor",
    ];

    /// <summary>
    /// Documented exceptions to the write-by-default / IActorProvider rule.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Justified =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Pencil2.Application.Auth.LoginService"] =
                "Authentication entry points for unauthenticated callers before session creation.",
            ["Pencil2.Application.Auth.SessionContext"] =
                "In-memory session state holder for the signed-in desktop user.",
            ["Pencil2.Application.ImportCenter.ImportAttemptRecovery"] =
                "Startup maintenance under exclusive executor ownership before login; reconciles the attempt ledger without writing academic data.",
            ["Pencil2.Application.ImportCenter.StudentTransferImport"] =
                "Pipeline-owned import; the committer also enforces StudentsWrite on the data year through the academic write guard.",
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
            ["Pencil2.Application.ImportCenter.ImportStageStore"] =
                "In-memory preview stage repository.",
            ["Pencil2.Application.ImportCenter.ImportPipeline"] =
                "DiscardStage is in-memory cleanup; RegisterStageForTesting is a test seam.",
            ["Pencil2.Application.Timetable.MergedBlock"] =
                "Timetable slot data model helper.",
            ["Pencil2.Application.Timetable.TimetableDocument"] =
                "Pure document identity resolution and cloning; no persistence or external writes.",
            ["Pencil2.Application.Timetable.OtherCycleOccupancy"] =
                "Immutable availability evidence and pure joint-activity predicates; no writes.",
            ["Pencil2.Application.Timetable.TimetableWorkspace"] =
                "Session-owned draft/history; every persistent save delegates to TimetableSaveService, which checks actor, capability, cycle, rules and calendar.",
            ["Pencil2.Application.Timetable.TimetableWorkspaceSession"] =
                "In-memory draft coordination; exit Save delegates through the guarded workspace save service. It never writes the repository directly.",
            ["Pencil2.Application.Timetable.GradeReassignmentParticipantFactory"] =
                "Constructs a transaction participant only. TimetableSaveService owns authorization; the participant also checks GradesWrite and term locks using the trusted transaction actor.",
            ["Pencil2.Application.Timetable.GradeReassignmentReviewService"] =
                "Read-only grade preview with an explicit actor; checks GradesWrite and term locks, performs no writes.",
            ["Pencil2.Application.Timetable.GradeReassignmentSaveParticipant"] =
                "Runs inside guarded TimetableSaveService with its trusted actor context, checks GradesWrite and term locks before grade metadata updates.",
            ["Pencil2.Application.Auth.AcademicWriteGuard"] =
                "The write guard implementation itself; provides the authorization and write-guard boundary.",
            ["Pencil2.Application.Calendar.PermissiveSchoolYearCalendarSnapshot"] =
                "Permissive calendar snapshot for tests and default service fallbacks; reports no year closed and performs no writes.",
            ["Pencil2.Application.Teachers.AssignmentReviewService"] =
                "Uses legacy IsManager role check; scheduled for migration in Tasks 14-15.",
            ["Pencil2.Application.Auth.PendingCorrection"] =
                "Authorization machinery token: internal constructor only callable from CorrectionExecution, holds the ICorrectionSession and the prepared operation, Confirm delegates to ConfirmedCorrection.RequireValid; performs no persistence writes itself.",
            ["Pencil2.Application.Auth.ConfirmedCorrection"] =
                "Authorization machinery token: internal constructor only callable from PendingCorrection.Confirm, RequireValid re-checks session actor, cycle, stamp, closed state, YearReopen and the operation capability, Matches/ExecuteAsync call RequireValid, Dispose only marks closed; performs no persistence writes itself.",
            ["Pencil2.Application.ImportCenter.Fet.NullFetMappingCorrectionPlanScope"] =
                "Null in-memory plan scope for unit tests outside EF: EnterTeacherPlan/EnterSectionPlan return a no-op scope, ExecuteAtomicallyAsync runs the supplied operation, RequireCompletedAsync is already completed; never touches persistence.",
            ["Pencil2.Application.Staff.StaffMinutesService"] =
                "Enforces Capability.TeachersWrite and school-year write boundaries via IAcademicWriteGuard, which resolves the actor from IActorProvider.",
            ["Pencil2.Application.Staff.WorkCertificateService"] =
                "Enforces Capability.TeachersWrite and school-year write boundaries via IAcademicWriteGuard, which resolves the actor from IActorProvider.",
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
                if (!NamesSpecificCapability(lines[i]))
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
    public void EveryApplicationWriteMethodCallsAuthorizationGuardOrIsJustified()
    {
        string[] sources = ApplicationSourceFiles().ToArray();
        List<string> offenders = [];

        foreach (Type type in WriteServices())
        {
            if (Justified.ContainsKey(type.FullName ?? type.Name))
            {
                continue;
            }

            string? source = SourceFor(type, sources);
            if (source is null)
            {
                continue;
            }

            MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(IsWriteMethod)
                .ToArray();

            foreach (MethodInfo method in methods)
            {
                string methodBody = ExtractMethodBody(source, method.Name, type.Name);
                if (string.IsNullOrWhiteSpace(methodBody))
                {
                    continue;
                }

                bool guarded = GuardCalls.Any(g => methodBody.Contains(g, StringComparison.Ordinal));
                bool callsAllowedHelper = AllowedGuardHelpers.Any(h => methodBody.Contains(h, StringComparison.Ordinal));

                if (!guarded && !callsAllowedHelper)
                {
                    offenders.Add($"{type.Name}.{method.Name}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Every Application write method must call AccessPolicy.Require, AcademicWriteGuard.Require, "
                + "or an allowed private helper:" + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryPrivateGuardHelperCallsAccessPolicyOrAcademicWriteGuard()
    {
        string[] sources = ApplicationSourceFiles().ToArray();
        List<string> offenders = [];

        foreach (string helperName in PrivateGuardHelpers)
        {
            foreach (string file in sources)
            {
                string content = File.ReadAllText(file);
                if (!content.Contains($" {helperName}(", StringComparison.Ordinal))
                {
                    continue;
                }

                string body = ExtractMethodBody(content, helperName);
                if (string.IsNullOrWhiteSpace(body))
                {
                    continue;
                }

                bool guarded = GuardCalls.Any(g => body.Contains(g, StringComparison.Ordinal));
                if (!guarded)
                {
                    offenders.Add($"{Path.GetFileName(file)}::{helperName}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Every allowed private guard helper must call AccessPolicy.Require or AcademicWriteGuard.Require:"
                + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void ScannerFailsOnUnguardedMethodInGuardedService()
    {
        const string sampleSource =
            """
            namespace Pencil2.Application.Sample;

            public sealed class SampleService
            {
                private readonly IActorProvider _actor;

                public SampleService(IActorProvider actor)
                {
                    _actor = actor;
                }

                public void SaveRecord()
                {
                    AccessPolicy.Require(_actor.Current, Capability.StudentsWrite);
                }

                public void DeleteRecord()
                {
                    // Unguarded write method
                }
            }
            """;

        List<string> offenders = ScanSampleSource(sampleSource);
        Assert.Single(offenders);
        Assert.Contains("SampleService.DeleteRecord", offenders[0], StringComparison.Ordinal);
    }

    [Fact]
    public void ScannerFailsOnWriteMethodWithUnknownPrefix()
    {
        const string sampleSource =
            """
            namespace Pencil2.Application.Sample;

            public sealed class SampleCalendarService
            {
                private readonly IActorProvider _actor;

                public SampleCalendarService(IActorProvider actor)
                {
                    _actor = actor;
                }

                public void CloseYearAsync()
                {
                    // Unknown prefix, treated as write by default, lacks guard
                }

                public void ReopenTermAsync()
                {
                    // Unknown prefix, treated as write by default, lacks guard
                }
            }
            """;

        List<string> offenders = ScanSampleSource(sampleSource);
        Assert.Equal(2, offenders.Count);
        Assert.Contains("SampleCalendarService.CloseYearAsync", offenders[0], StringComparison.Ordinal);
        Assert.Contains("SampleCalendarService.ReopenTermAsync", offenders[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ScannerPassesOnValidGuardedAndReadOnlySources()
    {
        const string sampleSource =
            """
            namespace Pencil2.Application.Sample;

            public sealed class ValidService
            {
                private readonly IActorProvider _actor;

                public ValidService(IActorProvider actor)
                {
                    _actor = actor;
                }

                public int GetCount() => 10;

                public List<string> ListAll() => [];

                [ReadOnlyOperation]
                public string BuildSummary() => "summary";

                public void SaveRecord()
                {
                    AccessPolicy.Require(_actor.Current, Capability.StudentsWrite);
                }

                public void SaveMany()
                {
                    BindRecords();
                }

                private void BindRecords()
                {
                    AccessPolicy.Require(_actor.Current, Capability.StudentsWrite);
                }
            }
            """;

        List<string> offenders = ScanSampleSource(sampleSource);
        Assert.Empty(offenders);
    }

    [Fact]
    public void ScannerPassesOnEstablishedCorrectionGuardHelpersAndSnapshotRead()
    {
        const string sampleSource =
            """
            namespace Pencil2.Application.Sample;

            public sealed class CorrectionCaptureService
            {
                private readonly IActorProvider _actor;

                public CorrectionCaptureService(IActorProvider actor)
                {
                    _actor = actor;
                }

                public string CaptureCorrectionAsync()
                {
                    RequireCorrectionActor("2025/2026");
                    return "captured";
                }

                public string CaptureMappingAsync()
                {
                    GetReadableDestinationAsync();
                    return "captured";
                }

                [ReadOnlyOperation]
                public string ReadSnapshotAsync() => "snapshot";

                public string ReadAnythingElse() => "not exempt";

                private void RequireCorrectionActor(string year)
                {
                    AccessPolicy.Require(_actor.Current, Capability.YearReopen);
                }

                private void GetReadableDestinationAsync()
                {
                    AccessPolicy.Require(_actor.Current, Capability.ImportWrite);
                }
            }
            """;

        List<string> offenders = ScanSampleSource(sampleSource);
        Assert.Single(offenders);
        Assert.Contains("CorrectionCaptureService.ReadAnythingElse", offenders[0], StringComparison.Ordinal);
    }

    [Fact]
    public void ScannerAcceptsOperationCapabilityButRejectsGenericCapability()
    {
        Assert.True(NamesSpecificCapability("AccessPolicy.Require(actor, Capability.StudentsWrite);"));
        Assert.True(NamesSpecificCapability("AccessPolicy.Require(actor, operation.Capability);"));
        Assert.True(NamesSpecificCapability("if (!AccessPolicy.IsAllowed(actor, Operation.Capability))"));
        Assert.False(NamesSpecificCapability("AccessPolicy.Require(actor, capability);"));
        Assert.False(NamesSpecificCapability("AccessPolicy.Require(actor, someEnum);"));
        Assert.False(NamesSpecificCapability("AccessPolicy.Require(actor, arbitrary.Capability);"));
        Assert.False(NamesSpecificCapability("AccessPolicy.Require(actor, operation.CapabilityFallback);"));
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
            .Where(IsServiceClass)
            .Where(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Any(IsWriteMethod))
            .ToList();

    private static bool IsServiceClass(Type type)
    {
        if (!type.IsClass || type.IsAbstract)
        {
            return false;
        }

        if (typeof(Exception).IsAssignableFrom(type)
            || typeof(Attribute).IsAssignableFrom(type)
            || typeof(Delegate).IsAssignableFrom(type))
        {
            return false;
        }

        // C# records and DTOs
        if (type.GetMethod("<Clone>$") is not null
            || type.GetProperty("EqualityContract", BindingFlags.NonPublic | BindingFlags.Instance) is not null)
        {
            return false;
        }

        return true;
    }

    public static bool HasReadPrefix(string name) =>
        ReadPrefixes.Any(p =>
            name.StartsWith(p, StringComparison.Ordinal)
            && (name.Length == p.Length || char.IsUpper(name[p.Length]) || name[p.Length] == '_'));

    private static bool IsReadMethod(MethodInfo method)
    {
        if (method.GetCustomAttribute<ReadOnlyOperationAttribute>() is not null)
        {
            return true;
        }

        return HasReadPrefix(method.Name);
    }

    // A call names a specific capability either as a literal
    // (Capability.StudentsWrite) or as the typed Capability member carried by
    // an already-built operation/intent (operation.Capability,
    // Operation.Capability, intent.Capability). The latter is the established
    // delegation used by CorrectionExecution and AcademicWriteGuard: the
    // operation is constructed with a literal Capability at its call site, so
    // the member access is a specific capability, not a generic permission.
    // A call naming neither (for example a bare enum variable) still fails.
    private static bool NamesSpecificCapability(string line) =>
        line.Contains("Capability.", StringComparison.Ordinal)
        || Regex.IsMatch(line, @"\b(?:operation|Operation|intent)\.Capability\b", RegexOptions.CultureInvariant);

    private static bool IsWriteMethod(MethodInfo method)
    {
        if (method.IsSpecialName)
        {
            return false;
        }

        if (method.Name is "<Clone>$" or "Equals" or "GetHashCode" or "ToString" or "Deconstruct")
        {
            return false;
        }

        if (method.GetBaseDefinition().DeclaringType == typeof(object))
        {
            return false;
        }

        return !IsReadMethod(method);
    }

    // ICorrectionSession extends IActorProvider, so a constructor taking the
    // session (CorrectionExecution) resolves the actor from the provider just
    // as a direct IActorProvider parameter does.
    private static bool HasActorProvider(Type type) =>
        type.GetConstructors()
            .Any(ctor => ctor.GetParameters()
                .Any(parameter => parameter.ParameterType == typeof(IActorProvider)
                    || parameter.ParameterType == typeof(ICorrectionSession)));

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

    private static IEnumerable<string> ApplicationSourceFiles()
    {
        string root = Path.Combine(SolutionRoot(), "src", "Pencil2.Application");
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .OrderBy(file => file, StringComparer.Ordinal);
    }

    private static string ExtractMethodBody(string source, string methodName, string? className = null)
    {
        int searchStart = 0;
        if (!string.IsNullOrEmpty(className))
        {
            int classIdx = source.IndexOf($"class {className}", StringComparison.Ordinal);
            if (classIdx >= 0)
            {
                searchStart = classIdx;
            }
        }

        string sourceToSearch = source[searchStart..];
        Regex methodSignature = new(
            $@"\b(?:private|internal|protected|public)\s+(?:async\s+)?(?:static\s+)?(?:[\w<>\[\],\?]+\s+)+{Regex.Escape(methodName)}\s*\((?:[^()]*|\([^()]*\))*\)\s*(?:where\s+[^{{;]+)?(?<body>\{{|=>)",
            RegexOptions.CultureInvariant);

        Match match = methodSignature.Match(sourceToSearch);
        if (!match.Success)
        {
            return string.Empty;
        }

        int start = searchStart + match.Index + match.Length;
        if (match.Groups["body"].Value == "=>")
        {
            int semicolon = source.IndexOf(';', start);
            return semicolon >= 0 ? source[start..semicolon] : source[start..];
        }

        int depth = 1;
        int current = start;
        while (current < source.Length && depth > 0)
        {
            char c = source[current];
            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
            }

            current++;
        }

        return source[start..Math.Max(start, current - 1)];
    }

    private static List<string> ScanSampleSource(string source)
    {
        List<string> offenders = [];
        Regex classMatch = new(@"class\s+(\w+)", RegexOptions.CultureInvariant);
        Match cm = classMatch.Match(source);
        string className = cm.Success ? cm.Groups[1].Value : "SampleClass";

        Regex methodPattern = new(
            @"(?<attr>(?:\[[^\]]+\]\s*)*)public\s+(?:async\s+)?(?:[\w<>\[\],\?]+\s+)+(?<name>[A-Za-z0-9_]+)\s*\([^)]*\)\s*(?:where\s+[^{;]+)?(?<body>\{|=>)",
            RegexOptions.CultureInvariant);

        foreach (Match m in methodPattern.Matches(source))
        {
            string name = m.Groups["name"].Value;
            if (name == className)
            {
                continue;
            }

            string attr = m.Groups["attr"].Value;
            bool isReadOnly = attr.Contains("[ReadOnlyOperation]", StringComparison.Ordinal)
                || HasReadPrefix(name);
            if (isReadOnly)
            {
                continue;
            }

            string body = ExtractMethodBody(source, name);
            bool guarded = GuardCalls.Any(g => body.Contains(g, StringComparison.Ordinal))
                || AllowedGuardHelpers.Any(h => body.Contains(h, StringComparison.Ordinal));

            if (!guarded)
            {
                offenders.Add($"{className}.{name}");
            }
        }

        return offenders;
    }
}
