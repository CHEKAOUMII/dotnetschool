using Pencil2.Migrator.Schools.Setup;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>Fixed clock shared by the SchoolSetup test files (single definition, same assembly).</summary>
internal sealed class SchoolSetupFixedClock(DateTimeOffset now) : TimeProvider
{
    public static SchoolSetupFixedClock At(int year, int month, int day) =>
        new(new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero));

    public override DateTimeOffset GetUtcNow() => now;
}

public sealed class SchoolSetupPlanAndLayoutTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly SchoolSetupFixedClock Clock = SchoolSetupFixedClock.At(2026, 9, 15);

    private static SchoolSetupPlan ValidPlan(
        Guid? tenantId = null,
        string? expectedDatabaseName = "pencil2_school_demo",
        string? provisioningConnectionString = "Host=unused;Database=unused;Username=unused;Password=unused",
        string? schoolName = "Demo School",
        string? storageRoot = null,
        string? schoolOfficialCode = "DEMO-001",
        string? schoolYear = "2026/2027",
        string tenantKind = "Production") =>
        new(
            TenantId: tenantId ?? TenantId,
            ExpectedDatabaseName: expectedDatabaseName!,
            ProvisioningConnectionString: provisioningConnectionString!,
            SchoolName: schoolName!,
            StorageRoot: storageRoot ?? Path.GetFullPath(Path.Combine(Path.GetTempPath(), "pencil2-school-setup-tests")),
            SchoolOfficialCode: schoolOfficialCode,
            SchoolYear: schoolYear,
            TenantKind: tenantKind);

    [Fact]
    public void ValidProductionPlanPassesValidation()
    {
        Assert.Empty(ValidPlan().Validate(Clock));
    }

    [Fact]
    public void EmptyTenantIdIsRejected()
    {
        Assert.Contains(
            ValidPlan(tenantId: Guid.Empty).Validate(Clock),
            problem => problem.Contains("TenantId", StringComparison.Ordinal));
    }

    [Fact]
    public void ProductionWithoutOfficialCodeIsRejectedButDemoWithoutCodePasses()
    {
        Assert.Contains(
            ValidPlan(schoolOfficialCode: null).Validate(Clock),
            problem => problem.Contains("official school code", StringComparison.Ordinal));

        Assert.Empty(ValidPlan(schoolOfficialCode: null, tenantKind: "Demo").Validate(Clock));
    }

    [Fact]
    public void RelativeStorageRootAndInvalidYearAreRejected()
    {
        IReadOnlyList<string> rootProblems = ValidPlan(storageRoot: "relative/root").Validate(Clock);
        Assert.Contains(rootProblems, problem => problem.Contains("StorageRoot", StringComparison.Ordinal));

        IReadOnlyList<string> yearProblems = ValidPlan(schoolYear: "2026-2027").Validate(Clock);
        Assert.NotEmpty(yearProblems);
    }

    [Fact]
    public void UnknownTenantKindIsRejected()
    {
        Assert.Contains(
            ValidPlan(tenantKind: "Partner").Validate(Clock),
            problem => problem.Contains("TenantKind", StringComparison.Ordinal));
    }

    [Fact]
    public void SeedingValidationDoesNotRequireConnectionStringsOrStorageRoot()
    {
        SchoolSetupPlan plan = ValidPlan(
            expectedDatabaseName: "",
            provisioningConnectionString: "",
            storageRoot: "");

        Assert.Empty(plan.ValidateForSeeding(Clock));
        Assert.NotEmpty(plan.Validate(Clock));
    }

    [Theory]
    [InlineData(2026, 9, 15, "2026/2027")]
    [InlineData(2026, 8, 1, "2026/2027")]
    [InlineData(2026, 7, 31, "2025/2026")]
    [InlineData(2027, 7, 31, "2026/2027")]
    public void ResolveSchoolYearUsesAugustBoundary(int year, int month, int day, string expected)
    {
        SchoolSetupPlan plan = ValidPlan(schoolYear: null);
        Assert.Equal(expected, plan.ResolveSchoolYear(SchoolSetupFixedClock.At(year, month, day)));
    }

    [Fact]
    public void ExplicitSchoolYearWinsOverClock()
    {
        Assert.Equal("2025/2026", ValidPlan(schoolYear: "2025/2026").ResolveSchoolYear(Clock));
    }

    [Fact]
    public void OwnershipDecisionCoversInsertResumeConflictAndDatabaseMismatch()
    {
        Guid other = Guid.Parse("22222222-2222-2222-2222-222222222222");

        Assert.Equal(
            SchoolOwnershipRules.Decision.InsertIdentity,
            SchoolOwnershipRules.Decide("db_a", "db_a", [], TenantId));
        Assert.Equal(
            SchoolOwnershipRules.Decision.AlreadyPresent,
            SchoolOwnershipRules.Decide("db_a", "db_a", [TenantId], TenantId));
        Assert.Equal(
            SchoolOwnershipRules.Decision.Conflict,
            SchoolOwnershipRules.Decide("db_a", "db_a", [other], TenantId));
        Assert.Equal(
            SchoolOwnershipRules.Decision.Conflict,
            SchoolOwnershipRules.Decide("db_a", "db_a", [TenantId, other], TenantId));
        // A misdirected connection is refused even when the wrong database
        // happens to carry the planned identity.
        Assert.Equal(
            SchoolOwnershipRules.Decision.DatabaseMismatch,
            SchoolOwnershipRules.Decide("db_b", "db_a", [TenantId], TenantId));
        // Without an expected name the identity state decides.
        Assert.Equal(
            SchoolOwnershipRules.Decision.AlreadyPresent,
            SchoolOwnershipRules.Decide("anything", null, [TenantId], TenantId));
    }

    [Fact]
    public void ForeignDataGuardFlagsOnlyNonEmptyAcademicTables()
    {
        Dictionary<string, long> counts = new(StringComparer.Ordinal)
        {
            ["students"] = 0,
            ["sections"] = 4,
            ["cycles"] = 3,
        };

        IReadOnlyList<string> problems = SchoolReferenceRules.ForeignDataProblems(counts);

        string problem = Assert.Single(problems);
        Assert.Contains("sections", problem, StringComparison.Ordinal);
        Assert.Contains("4", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void SchemaAtHeadRequiresExactNonEmptySetEquality()
    {
        Assert.True(SchoolReadinessRules.IsSchemaAtHead(["a", "b"], ["b", "a"]));
        Assert.False(SchoolReadinessRules.IsSchemaAtHead(["a", "b"], ["b"]));
        Assert.False(SchoolReadinessRules.IsSchemaAtHead(["a", "b"], ["a", "b", "c"]));
        Assert.False(SchoolReadinessRules.IsSchemaAtHead([], []));
        Assert.False(SchoolReadinessRules.IsSchemaAtHead(["a"], []));
    }

    [Fact]
    public void FileLayoutDerivesTenantSegmentFromTenantIdOnlyAndEnsuresDirectories()
    {
        string root = Path.Combine(Path.GetTempPath(), "pencil2-layout-" + Guid.NewGuid().ToString("N"));
        try
        {
            SchoolFileLayout layout = new(root);
            string segment = TenantId.ToString("N");

            Assert.Equal(Path.Combine(root, segment), layout.TenantDirectory(TenantId));
            Assert.Equal(
                Path.Combine(root, segment, "staged-uploads"),
                layout.StagedUploadsDirectory(TenantId));
            Assert.Equal(
                Path.Combine(root, segment, "import-previews"),
                layout.ImportPreviewsDirectory(TenantId));
            Assert.Equal(
                Path.Combine(root, segment, "temp-outputs"),
                layout.TemporaryOutputsDirectory(TenantId));

            Assert.False(layout.TenantDirectoriesExist(TenantId));

            IReadOnlyList<string> ensured = layout.EnsureTenantDirectories(TenantId);

            Assert.Equal(3, ensured.Count);
            Assert.True(layout.TenantDirectoriesExist(TenantId));
            Assert.True(layout.IsPathUnderTenantDirectory(
                Path.Combine(layout.StagedUploadsDirectory(TenantId), "file.xlsx"), TenantId));
            Assert.False(layout.IsPathUnderTenantDirectory(
                Path.Combine(root, "another-tenant", "file.xlsx"), TenantId));

            Guid otherTenant = Guid.Parse("22222222-2222-2222-2222-222222222222");
            Assert.False(layout.TenantDirectoriesExist(otherTenant));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void FileLayoutRejectsEmptyTenantId()
    {
        SchoolFileLayout layout = new(Path.GetFullPath(Path.GetTempPath()));
        Assert.Throws<ArgumentException>(() => layout.TenantDirectory(Guid.Empty));
    }

    [Fact]
    public async Task ProvisioningRunStopsAtSchemaStepWhenPlanIsInvalid()
    {
        SchoolSetupService service = new(clock: Clock);
        SchoolSetupPlan invalid = ValidPlan(tenantId: Guid.Empty);

        SchoolProvisioningReport report = await service.RunStepsThroughReferencesAsync(invalid);

        Assert.False(report.Succeeded);
        Assert.Equal(SchoolSetupStep.Schema, report.FailedStep);
        Assert.NotNull(report.Schema);
        Assert.False(report.Schema!.Succeeded);
        Assert.Null(report.Ownership);
        Assert.Null(report.References);
        Assert.Contains(report.Errors, error => error.Contains(SchoolSetupErrorCodes.PlanInvalid, StringComparison.Ordinal));
    }
}
