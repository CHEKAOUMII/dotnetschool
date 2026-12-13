using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Server.Reliability;
using Xunit;

namespace Pencil2.Server.Tests;

/// <summary>
/// Source-level protection inventory for the student management split
/// (technical-debt track 3). The behavioral suite
/// <see cref="StudentManagementEndpointsTests"/> proves responses; these
/// checks prove the move itself cannot silently drop a route, an
/// idempotency operation/capability, a page guard, a capability check, or
/// the confirmed-correction rollback while handlers live in split files.
/// </summary>
public sealed class StudentManagementEndpointProtectionTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private const string RegistrationFileName = "StudentManagementEndpoints.cs";
    private const string SupportFileName = "StudentManagementEndpointSupport.cs";

    private static readonly string[] HandlerFileNames =
    [
        "StudentRegisterEndpoints.cs",
        "StudentMovementEndpoints.cs",
        "StudentStatusEndpoints.cs",
        "StudentFileEndpoints.cs",
    ];

    // method -> HTTP verb, path, handler type
    private static readonly (string Verb, string Path, string Handler)[] ExpectedRoutes =
    [
        ("MapGet", "/register/detail", "StudentRegisterEndpoints.GetRegisterDetailAsync"),
        ("MapGet", "/register/code-index", "StudentRegisterEndpoints.GetCodeIndexAsync"),
        ("MapPost", "/register/code-cycle-lookup", "StudentRegisterEndpoints.GetCodeCycleLookupAsync"),
        ("MapPost", "/register/save", "StudentRegisterEndpoints.SaveStudentAsync"),
        ("MapPost", "/register/delete", "StudentRegisterEndpoints.DeleteStudentAsync"),
        ("MapGet", "/movements", "StudentMovementEndpoints.GetMovementsAsync"),
        ("MapGet", "/movements/sections", "StudentMovementEndpoints.GetMovementSectionsAsync"),
        ("MapPost", "/movements/record", "StudentMovementEndpoints.RecordMovementAsync"),
        ("MapGet", "/movements/{movementId:long}/correction-snapshot", "StudentMovementEndpoints.GetMovementCorrectionSnapshotAsync"),
        ("MapPost", "/movements/correct", "StudentMovementEndpoints.CorrectMovementAsync"),
        ("MapPost", "/status/query", "StudentStatusEndpoints.QueryStatusAsync"),
        ("MapPost", "/status/bulk-update", "StudentStatusEndpoints.BulkUpdateStatusAsync"),
        ("MapGet", "/files", "StudentFileEndpoints.GetFilesAsync"),
        ("MapPost", "/files/toggle", "StudentFileEndpoints.ToggleFileAsync"),
        ("MapPost", "/files/bulk", "StudentFileEndpoints.BulkUpsertFilesAsync"),
        ("MapGet", "/files/correction-snapshot", "StudentFileEndpoints.GetFileCorrectionSnapshotAsync"),
        ("MapPost", "/files/correct", "StudentFileEndpoints.CorrectFileAsync"),
    ];

    // operation -> capability (Handler transaction mode for every write)
    private static readonly (string Path, string Operation, Capability Permission)[] ExpectedIdempotentWrites =
    [
        ("/register/save", "students.register.save", Capability.StudentsWrite),
        ("/register/delete", "students.register.delete", Capability.StudentsWrite),
        ("/movements/record", "students.movements.record", Capability.StudentsWrite),
        ("/movements/correct", "students.movements.correct", Capability.StudentsWrite),
        ("/status/bulk-update", "students.status.bulk-update", Capability.StudentsWrite),
        ("/files/toggle", "students.files.toggle", Capability.StudentFilesWrite),
        ("/files/bulk", "students.files.bulk", Capability.StudentFilesWrite),
        ("/files/correct", "students.files.correct", Capability.StudentFilesWrite),
    ];

    private sealed record HandlerExpectation(
        string FileName,
        string MethodName,
        string PageIdConstant,
        string[] Capabilities,
        string[] RequiredFragments,
        bool CapabilityBeforePageGuard);

    private static readonly HandlerExpectation[] ExpectedHandlers =
    [
        new("StudentRegisterEndpoints.cs", "GetRegisterDetailAsync", "RegisterPageId", [], [], false),
        new("StudentRegisterEndpoints.cs", "GetCodeIndexAsync", "RegisterPageId", [], [], false),
        new("StudentRegisterEndpoints.cs", "GetCodeCycleLookupAsync", "RegisterPageId", [], [], false),
        new(
            "StudentRegisterEndpoints.cs", "SaveStudentAsync", "RegisterPageId",
            ["Capability.StudentsWrite", "Capability.YearReopen"],
            ["ExecuteWithConfirmedCorrectionAsync", "InCorrectionTransactionAsync", "RequireIdempotencyClaim"],
            true),
        new(
            "StudentRegisterEndpoints.cs", "DeleteStudentAsync", "RegisterPageId",
            ["Capability.StudentsWrite"],
            ["RequireIdempotencyClaim", "RequireRecordInSessionYear"],
            true),
        new("StudentMovementEndpoints.cs", "GetMovementsAsync", "MovementPageId", [], [], false),
        new("StudentMovementEndpoints.cs", "GetMovementSectionsAsync", "MovementPageId", [], [], false),
        new(
            "StudentMovementEndpoints.cs", "RecordMovementAsync", "MovementPageId",
            ["Capability.StudentsWrite"],
            ["RequireIdempotencyClaim"],
            true),
        new(
            "StudentMovementEndpoints.cs", "GetMovementCorrectionSnapshotAsync", "MovementPageId",
            ["Capability.StudentsWrite", "Capability.YearReopen"],
            ["PreventResponseCaching"],
            true),
        new(
            "StudentMovementEndpoints.cs", "CorrectMovementAsync", "MovementPageId",
            ["Capability.StudentsWrite", "Capability.YearReopen"],
            ["RequireRequestedCycle", "MissingConfirmedCorrection", "ExecuteWithConfirmedCorrectionAsync", "InCorrectionTransactionAsync", "RequireIdempotencyClaim"],
            true),
        new(
            "StudentStatusEndpoints.cs", "QueryStatusAsync", "StatusPageId",
            [],
            ["RejectDifferentCycleWhenSpecified"],
            false),
        new(
            "StudentStatusEndpoints.cs", "BulkUpdateStatusAsync", "StatusPageId",
            ["Capability.StudentsWrite"],
            ["RequireIdempotencyClaim", "RequireRecordInSessionYear"],
            true),
        new("StudentFileEndpoints.cs", "GetFilesAsync", "FilesPageId", [], [], false),
        new(
            "StudentFileEndpoints.cs", "ToggleFileAsync", "FilesPageId",
            ["Capability.StudentFilesWrite"],
            ["RequireIdempotencyClaim"],
            true),
        new(
            "StudentFileEndpoints.cs", "BulkUpsertFilesAsync", "FilesPageId",
            ["Capability.StudentFilesWrite"],
            ["RequireIdempotencyClaim", "RequireRecordInSessionYear"],
            true),
        new(
            "StudentFileEndpoints.cs", "GetFileCorrectionSnapshotAsync", "FilesPageId",
            ["Capability.StudentFilesWrite", "Capability.YearReopen"],
            ["PreventResponseCaching"],
            true),
        new(
            "StudentFileEndpoints.cs", "CorrectFileAsync", "FilesPageId",
            ["Capability.StudentFilesWrite", "Capability.YearReopen"],
            ["RequireRequestedCycle", "MissingConfirmedCorrection", "ExecuteWithConfirmedCorrectionAsync", "InCorrectionTransactionAsync", "RequireIdempotencyClaim"],
            true),
    ];

    [Fact]
    public void RegistrationKeepsAllSeventeenRoutesWithExactHandlers()
    {
        string registration = ReadEndpointFile(RegistrationFileName);

        Assert.Equal(ExpectedRoutes.Length, CountOccurrences(registration, "group.Map"));
        foreach ((string verb, string path, string handler) in ExpectedRoutes)
        {
            Assert.Contains($"group.{verb}(\"{path}\", {handler})", registration);
        }

        foreach (string handlerFile in HandlerFileNames)
        {
            string source = ReadEndpointFile(handlerFile);
            Assert.DoesNotContain(".MapGet(", source);
            Assert.DoesNotContain(".MapPost(", source);
        }
    }

    [Fact]
    public void RegistrationKeepsEveryIdempotencyOperationCapabilityFilterAndMode()
    {
        string registration = ReadEndpointFile(RegistrationFileName);

        Assert.Equal(8, CountOccurrences(registration, "new IdempotencyMetadata("));
        Assert.Equal(8, CountOccurrences(registration, ".AddEndpointFilter<IdempotencyEndpointFilter>()"));

        using var client = factory.CreateClient();
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        foreach ((string path, string operation, Capability permission) in ExpectedIdempotentWrites)
        {
            var endpoint = Assert.Single(routes, route => route.RoutePattern.RawText == "/api/v1/students" + path
                && route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("POST") == true);
            var metadata = Assert.Single(endpoint.Metadata.GetOrderedMetadata<IdempotencyMetadata>());
            Assert.Equal(operation, metadata.CanonicalOperation);
            Assert.Equal(permission, metadata.RequiredCapability);
            Assert.Equal(IdempotencyTransactionMode.Handler, metadata.TransactionMode);
        }
    }

    [Fact]
    public void RegistrationKeepsTheFourPageIdsUsedByOtherEndpoints()
    {
        string registration = ReadEndpointFile(RegistrationFileName);

        Assert.Contains("public const string RegisterPageId = \"students-register\";", registration);
        Assert.Contains("public const string MovementPageId = \"students-movement\";", registration);
        Assert.Contains("public const string StatusPageId = \"students-status\";", registration);
        Assert.Contains("public const string FilesPageId = \"students-files\";", registration);
    }

    [Fact]
    public void EveryHandlerKeepsItsPageGuardCapabilitiesAndWriteProtections()
    {
        Dictionary<string, string> sources = HandlerFileNames.ToDictionary(
            fileName => fileName,
            ReadEndpointFile,
            StringComparer.Ordinal);

        foreach (HandlerExpectation expected in ExpectedHandlers)
        {
            string body = ExtractMethodBody(sources[expected.FileName], expected.MethodName);
            Assert.False(
                string.IsNullOrWhiteSpace(body),
                $"{expected.FileName}::{expected.MethodName} handler body was not found.");

            Assert.Contains("RequireAcademicPageAsync", body);
            Assert.Contains($"StudentManagementEndpoints.{expected.PageIdConstant}", body);

            foreach (string capability in expected.Capabilities)
            {
                Assert.Contains($"AccessPolicy.Require(actorProvider.Current, {capability})", body);
            }

            foreach (string fragment in expected.RequiredFragments)
            {
                Assert.Contains(fragment, body);
            }

            if (expected.CapabilityBeforePageGuard)
            {
                int firstCapability = body.IndexOf("AccessPolicy.Require(", StringComparison.Ordinal);
                int pageGuard = body.IndexOf("RequireAcademicPageAsync", StringComparison.Ordinal);
                Assert.True(
                    firstCapability >= 0 && pageGuard > firstCapability,
                    $"{expected.MethodName} must check its capability before the page guard.");
            }
        }
    }

    [Fact]
    public void EachHandlerIsDefinedExactlyOnceInItsSplitFileAndNeverInRegistrationOrSupport()
    {
        Dictionary<string, string> allSources = new(StringComparer.Ordinal)
        {
            [RegistrationFileName] = ReadEndpointFile(RegistrationFileName),
            [SupportFileName] = ReadEndpointFile(SupportFileName),
        };
        foreach (string handlerFile in HandlerFileNames)
        {
            allSources[handlerFile] = ReadEndpointFile(handlerFile);
        }

        foreach ((string _, string _, string handler) in ExpectedRoutes)
        {
            string methodName = handler[(handler.IndexOf('.') + 1)..];
            string definition = $"Task<IResult> {methodName}(";
            int total = allSources.Values.Sum(source => CountOccurrences(source, definition));
            Assert.Equal(1, total);
            Assert.Equal(0, CountOccurrences(allSources[RegistrationFileName], definition));
            Assert.Equal(0, CountOccurrences(allSources[SupportFileName], definition));
        }

        Assert.DoesNotContain("async Task<IResult>", allSources[RegistrationFileName]);
    }

    [Fact]
    public void SharedSupportKeepsCorrectionRollbackSessionYearAndNoStoreProtections()
    {
        string support = ReadEndpointFile(SupportFileName);

        Assert.Contains("LastDataTransactionRolledBack", support);
        Assert.Contains("RestoreCorrectionOnRollback?.Invoke()", support);
        Assert.Contains("RestoreCorrectionOnRollback = null", support);
        Assert.Contains("\"SESSION_SCHOOL_YEAR_MISMATCH\"", support);
        Assert.Contains("\"CORRECTION_CONFIRMATION_REQUIRED\"", support);
        Assert.Contains("\"CORRECTION_REASON_REQUIRED\"", support);
        Assert.Contains("\"no-store\"", support);
        Assert.Contains("The requested cycle differs from the active session cycle.", support);
        Assert.Contains("AuthorizationErrorCodes.Forbidden", support);
    }

    [Fact]
    public void SharedSupportDoesNotAbsorbPerHandlerCapabilityChecks()
    {
        string support = ReadEndpointFile(SupportFileName);

        // Capabilities stay named at each handler (see the support file's own
        // summary); abstracting them into the shared helper would hide which
        // capability each moved route requires.
        Assert.DoesNotContain("AccessPolicy.Require", support);
    }

    private static string ReadEndpointFile(string fileName)
    {
        string directory = FindEndpointsDirectory();
        string path = Path.Combine(directory, fileName);
        Assert.True(File.Exists(path), $"Expected endpoint source file at {path}.");
        return File.ReadAllText(path);
    }

    private static string FindEndpointsDirectory()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            DirectoryInfo? current = new(start);
            while (current is not null)
            {
                string candidate = Path.Combine(
                    current.FullName, "src", "Pencil2.Server", "Endpoints");
                if (File.Exists(Path.Combine(candidate, RegistrationFileName)))
                {
                    return candidate;
                }

                current = current.Parent;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate src/Pencil2.Server/Endpoints above the test output or working directory.");
    }

    private static string ExtractMethodBody(string source, string methodName)
    {
        int signature = source.IndexOf($"{methodName}(", StringComparison.Ordinal);
        if (signature < 0)
        {
            return string.Empty;
        }

        int openBrace = source.IndexOf('{', signature);
        if (openBrace < 0)
        {
            return string.Empty;
        }

        int depth = 1;
        int current = openBrace + 1;
        while (current < source.Length && depth > 0)
        {
            if (source[current] == '{')
            {
                depth++;
            }
            else if (source[current] == '}')
            {
                depth--;
            }

            current++;
        }

        return source[openBrace..current];
    }

    private static int CountOccurrences(string source, string fragment)
    {
        int count = 0;
        int index = 0;
        while ((index = source.IndexOf(fragment, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += fragment.Length;
        }

        return count;
    }
}
