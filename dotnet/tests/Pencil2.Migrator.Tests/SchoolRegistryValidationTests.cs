using Pencil2.Migrator.Schools.Registry;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Pure validation proof for the school registry (no database): login-code
/// normalization identical to <c>Pencil2.Contracts.Tenancy.LoginCode</c>,
/// school-code normalization, error-slug validation, exception/detail
/// sanitization, step catalogue ordering, and the guarantee that malformed
/// requests are rejected before any connection is opened (bogus connection
/// string used throughout the argument tests).
/// </summary>
public sealed class SchoolRegistryValidationTests
{
    private const string BogusConnectionString = "Host=127.0.0.1;Database=pencil2_unused_registry;Pooling=false";

    [Theory]
    [InlineData("demo-a", "DEMO-A")]
    [InlineData("  demo-a  ", "DEMO-A")]
    [InlineData("\tdemo-a\t", "DEMO-A")]
    [InlineData("DEMO-A", "DEMO-A")]
    [InlineData("a", "A")]
    [InlineData("0", "0")]
    [InlineData("A1-B2", "A1-B2")]
    [InlineData("abc-123-def", "ABC-123-DEF")]
    [InlineData("demo-١٢٣", "DEMO-123")]
    [InlineData("demo-۱۲۳", "DEMO-123")]
    [InlineData("١٢٣", "123")]
    public void NormalizeLoginCodeAcceptsApprovedSpellings(string input, string expected)
    {
        Assert.Equal(expected, SchoolRegistryValidation.NormalizeLoginCode(input));
        Assert.Equal(expected, SchoolRegistryValidation.NormalizeLoginCode(expected));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-")]
    [InlineData("--")]
    [InlineData("-DEMO")]
    [InlineData("DEMO-")]
    [InlineData("DEMO--A")]
    [InlineData("DEM O-A")]
    [InlineData("DEMO -A")]
    [InlineData("DEMO- A")]
    [InlineData("DEMO.A")]
    [InlineData("DEMO/A")]
    [InlineData("DEMO_A")]
    [InlineData("DEMO-A!")]
    [InlineData("DEMO-Ä")]
    [InlineData("DEMO\tA")]
    [InlineData("مدرسة-أ")]
    public void NormalizeLoginCodeRejectsUnapprovedSpellings(string? input)
    {
        Assert.Throws<ArgumentException>(() => SchoolRegistryValidation.NormalizeLoginCode(input));
    }

    [Fact]
    public void NormalizeLoginCodeInvalidMessageDoesNotEchoInput()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => SchoolRegistryValidation.NormalizeLoginCode("DISTINCTIVE-SECRET_CODE"));
        Assert.DoesNotContain("DISTINCTIVE-SECRET_CODE", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DISTINCTIVE-SECRET_CODE", ex.ParamName ?? string.Empty, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(" sch-001 ", "SCH-001")]
    [InlineData("SCH-001", "SCH-001")]
    public void NormalizeSchoolCodeTrimsUppersAndMapsBlankToAbsent(string? input, string? expected)
    {
        Assert.Equal(expected, SchoolRegistryValidation.NormalizeSchoolCode(input));
    }

    [Theory]
    [InlineData("database-create-failed", true)]
    [InlineData("a", true)]
    [InlineData("postgres-23505", true)]
    [InlineData("step.already-running", true)]
    [InlineData("a_b-c.d9", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("Database-Failed", false)]
    [InlineData("1abc", false)]
    [InlineData("-abc", false)]
    [InlineData("has space", false)]
    [InlineData("has/slash", false)]
    public void ErrorCodeValidationMatchesStoredSlugShape(string? code, bool expected)
    {
        Assert.Equal(expected, SchoolRegistryErrors.IsValidErrorCode(code));
    }

    [Fact]
    public void ErrorCodeValidationRejectsOverlongSlugs()
    {
        Assert.False(SchoolRegistryErrors.IsValidErrorCode(new string('a', 65)));
        Assert.True(SchoolRegistryErrors.IsValidErrorCode(new string('a', 64)));
    }

    [Fact]
    public void SanitizeExceptionNeverEchoesMessageText()
    {
        (string code, string detail) = SchoolRegistryErrors.Sanitize(
            new InvalidOperationException("password=hunter2-secret-value"));
        Assert.Equal("error-invalidoperation", code);
        Assert.Equal("InvalidOperationException.", detail);
        Assert.DoesNotContain("hunter2", code + detail, StringComparison.Ordinal);
        Assert.DoesNotContain("password", code + detail, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeDetailCollapsesControlsTrimsAndTruncates()
    {
        Assert.Null(SchoolRegistryErrors.SanitizeDetail(" \n\t "));
        Assert.Equal(
            "CREATE DATABASE failed now",
            SchoolRegistryErrors.SanitizeDetail("  CREATE\nDATABASE\t failed  now  "));
        string? longDetail = SchoolRegistryErrors.SanitizeDetail(new string('x', 600));
        Assert.Equal(500, longDetail!.Length);
    }

    [Fact]
    public void StepCatalogueIsOrderedAndActivationRequirementsExcludeBookends()
    {
        Assert.Equal(
            [
                SchoolProvisioningStep.Reserve,
                SchoolProvisioningStep.CreateDatabase,
                SchoolProvisioningStep.ApplySchema,
                SchoolProvisioningStep.StampIdentity,
                SchoolProvisioningStep.SeedReferenceData,
                SchoolProvisioningStep.FirstDirecteur,
                SchoolProvisioningStep.Verify,
                SchoolProvisioningStep.Activate,
            ],
            SchoolProvisioningSteps.Ordered);
        Assert.DoesNotContain(SchoolProvisioningStep.Reserve, SchoolProvisioningSteps.RequiredForActivation);
        Assert.DoesNotContain(SchoolProvisioningStep.Activate, SchoolProvisioningSteps.RequiredForActivation);
        Assert.Equal(6, SchoolProvisioningSteps.RequiredForActivation.Count);
    }

    [Fact]
    public void ConstructorRejectsBlankConnectionString()
    {
        Assert.Throws<ArgumentException>(() => new SchoolRegistry(" "));
        Assert.Throws<ArgumentNullException>(() => new SchoolRegistry(null!));
    }

    [Fact]
    public async Task ReserveValidationFailuresHappenBeforeAnyConnection()
    {
        SchoolRegistry registry = new SchoolRegistry(BogusConnectionString);

        await Assert.ThrowsAsync<ArgumentException>(() => registry.ReserveAsync(new SchoolReserveRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = Guid.Empty,
            LoginCode = "DEMO-A",
            TenantKind = SchoolTenantKind.Trial,
            DisplayName = "Synthetic",
            ClusterId = "cluster",
            DatabaseName = "school_a",
            CredentialRef = "vault://synthetic",
            Actor = "operator",
            Reason = "test",
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => registry.ReserveAsync(new SchoolReserveRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            LoginCode = "DEMO-A",
            TenantKind = SchoolTenantKind.Production,
            DisplayName = "Synthetic",
            ClusterId = "cluster",
            DatabaseName = "school_a",
            CredentialRef = "vault://synthetic",
            Actor = "operator",
            Reason = "test",
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => registry.ReserveAsync(new SchoolReserveRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            LoginCode = "bad code!",
            TenantKind = SchoolTenantKind.Trial,
            DisplayName = "Synthetic",
            ClusterId = "cluster",
            DatabaseName = "school_a",
            CredentialRef = "vault://synthetic",
            Actor = "operator",
            Reason = "test",
        }));
    }

    [Fact]
    public async Task StepAndResumeValidationFailuresHappenBeforeAnyConnection()
    {
        SchoolRegistry registry = new SchoolRegistry(BogusConnectionString);

        await Assert.ThrowsAsync<ArgumentException>(() => registry.BeginStepAsync(new SchoolStepExecutionRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Step = (SchoolProvisioningStep)99,
            Actor = "operator",
            Reason = "test",
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => registry.FailStepAsync(new SchoolStepFailureRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Step = SchoolProvisioningStep.CreateDatabase,
            Actor = "operator",
            Reason = "test",
            ErrorCode = "Bad Code!",
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => registry.ResumeAsync(new SchoolResumeRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            LoginCode = "DEMO-A",
            Actor = "operator",
            Reason = "test",
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => registry.ResumeAsync(new SchoolResumeRequest
        {
            OperationId = Guid.NewGuid(),
            Actor = "operator",
            Reason = "test",
        }));
    }

    [Fact]
    public async Task ActivationDeliveryValidationHappensBeforeAnyConnection()
    {
        SchoolRegistry registry = new SchoolRegistry(BogusConnectionString);

        await Assert.ThrowsAsync<ArgumentException>(() => registry.ActivateAsync(new SchoolActivationRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Actor = "operator",
            Reason = "test",
            Delivery = new SchoolDeliveryConfirmation(
                "delegate", SchoolDeliveryChannel.InPerson, DateTimeOffset.UtcNow.AddDays(1)),
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => registry.ActivateAsync(new SchoolActivationRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Actor = "operator",
            Reason = "test",
            Delivery = new SchoolDeliveryConfirmation(
                "  ", SchoolDeliveryChannel.InPerson, DateTimeOffset.UtcNow.AddMinutes(-1)),
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => registry.ActivateAsync(new SchoolActivationRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Actor = "operator",
            Reason = "test",
            Delivery = new SchoolDeliveryConfirmation(
                "delegate", SchoolDeliveryChannel.InPerson, DateTimeOffset.UtcNow.AddMinutes(-1)),
            SchemaVersion = "0008-test",
        }));
    }
}
