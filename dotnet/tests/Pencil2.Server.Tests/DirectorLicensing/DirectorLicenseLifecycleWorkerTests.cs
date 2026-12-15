// Stages 14+15 integration: synthetic tests for the trusted lifecycle
// worker (DirectorLifecycleCommand / DirectorLifecycleRunner /
// DirectorLifecycleOptions). No database and no production configuration are
// touched: orchestration uses fake legs returning the real service result
// shapes, options/command gates use in-memory configuration and a fake
// environment reader, and the unreachable-dependency cases use a closed
// loopback port so the worker must fail honestly instead of simulating
// success. The real PostgreSQL journeys are covered by the stage-14/15
// suites; this file pins the worker contract around them: default-OFF,
// transfers before archive sweep, independent legs, purge never composed.
using Microsoft.Extensions.Configuration;
using Pencil2.Server.DirectorLicensing;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

public sealed class DirectorLicenseLifecycleWorkerTests
{
    private const string SyntheticConnectionString =
        "Host=127.0.0.1;Port=1;Database=synthetic_lifecycle;Username=synthetic;Password=synthetic;Connection Timeout=1;Pooling=false";

    private static readonly DateTimeOffset SyntheticNow = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------ runner orchestration

    [Fact]
    public async Task RunnerRunsDueTransfersBeforeArchiveSweepAndPassesRealCountsThrough()
    {
        var order = new List<string>();
        var runner = new DirectorLifecycleRunner(
            ct =>
            {
                order.Add("transfers");
                return Task.FromResult<IReadOnlyList<DirectorTransferRecord>>([SyntheticTransfer(), SyntheticTransfer()]);
            },
            ct =>
            {
                order.Add("archives");
                return Task.FromResult(new DirectorArchiveSweepResult(BecamePurgePending: 2, BecamePurgeOverdue: 1));
            });

        DirectorLifecycleRunResult result = await runner.RunOnceAsync(CancellationToken.None);

        Assert.Equal(["transfers", "archives"], order);
        Assert.Equal(DirectorLifecycleRunner.ExitOk, result.ExitCode);
        Assert.Equal(2, result.TransfersProcessed);
        Assert.Equal(2, result.ArchivesBecamePurgePending);
        Assert.Equal(1, result.ArchivesBecamePurgeOverdue);
        Assert.Null(result.ErrorCode);
    }

    [Fact]
    public async Task RunnerTransferLegFailureStillSweepsArchivesAndExitsNonZero()
    {
        bool swept = false;
        var runner = new DirectorLifecycleRunner(
            ct => throw new InvalidOperationException("synthetic transfer leg failure"),
            ct =>
            {
                swept = true;
                return Task.FromResult(new DirectorArchiveSweepResult(BecamePurgePending: 0, BecamePurgeOverdue: 3));
            });

        DirectorLifecycleRunResult result = await runner.RunOnceAsync(CancellationToken.None);

        Assert.True(swept);
        Assert.Equal(DirectorLifecycleRunner.ExitDependencyFailure, result.ExitCode);
        Assert.Equal(DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable, result.ErrorCode);
        Assert.Equal(3, result.ArchivesBecamePurgeOverdue);
    }

    [Fact]
    public async Task RunnerArchiveLegFailureReportsFailureWithTransferCounts()
    {
        var runner = new DirectorLifecycleRunner(
            ct => Task.FromResult<IReadOnlyList<DirectorTransferRecord>>([SyntheticTransfer()]),
            ct => throw new InvalidOperationException("synthetic archive leg failure"));

        DirectorLifecycleRunResult result = await runner.RunOnceAsync(CancellationToken.None);

        Assert.Equal(DirectorLifecycleRunner.ExitDependencyFailure, result.ExitCode);
        Assert.Equal(1, result.TransfersProcessed);
        Assert.Equal(DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable, result.ErrorCode);
    }

    // ------------------------------------------------------------------ options gates

    [Fact]
    public void OptionsAreDefaultOffWhenNothingIsConfigured()
    {
        bool created = DirectorLifecycleOptions.TryCreate(
            EmptyConfiguration(),
            static _ => SyntheticConnectionString,
            out DirectorLifecycleOptions? options,
            out string? errorCode);

        Assert.False(created);
        Assert.Null(options);
        Assert.Equal(DirectorLifecycleOptions.ErrorCodes.Disabled, errorCode);
    }

    [Fact]
    public void OptionsEnabledWithoutLifecycleConnectionIsRefused()
    {
        bool created = DirectorLifecycleOptions.TryCreate(
            ConfigurationWith((DirectorLifecycleOptions.EnabledConfigurationKey, "true")),
            static _ => null,
            out _,
            out string? errorCode);

        Assert.False(created);
        Assert.Equal(DirectorLifecycleOptions.ErrorCodes.MissingConnection, errorCode);
    }

    [Fact]
    public void OptionsPurgeExecutionRequestedIsRefusedBecauseWorkerNeverComposesIt()
    {
        bool created = DirectorLifecycleOptions.TryCreate(
            ConfigurationWith(
                (DirectorLifecycleOptions.EnabledConfigurationKey, "true"),
                (DirectorLifecycleOptions.PurgeExecutionConfigurationKey, "true")),
            static name => name == DirectorLifecycleOptions.LifecycleConnectionEnvironmentVariable
                ? SyntheticConnectionString
                : null,
            out _,
            out string? errorCode);

        Assert.False(created);
        Assert.Equal(DirectorLifecycleOptions.ErrorCodes.PurgeExecutionNotComposed, errorCode);
    }

    [Fact]
    public void OptionsEnabledWithConnectionCreatesBoundedOptions()
    {
        bool created = DirectorLifecycleOptions.TryCreate(
            ConfigurationWith(
                (DirectorLifecycleOptions.EnabledConfigurationKey, "true"),
                (DirectorLifecycleOptions.MaxTransfersConfigurationKey, "7")),
            static name => name == DirectorLifecycleOptions.LifecycleConnectionEnvironmentVariable
                ? SyntheticConnectionString
                : null,
            out DirectorLifecycleOptions? options,
            out string? errorCode);

        Assert.True(created);
        Assert.Null(errorCode);
        Assert.NotNull(options);
        Assert.True(options!.Enabled);
        Assert.Equal(7, options.MaxTransfersPerRun);
        Assert.Equal(TimeSpan.FromSeconds(DirectorLifecycleOptions.DefaultCommandTimeoutSeconds), options.CommandTimeout);
    }

    [Fact]
    public void OptionsOutOfRangeBoundsAreRefused()
    {
        Assert.False(DirectorLifecycleOptions.TryCreate(
            ConfigurationWith(
                (DirectorLifecycleOptions.EnabledConfigurationKey, "true"),
                (DirectorLifecycleOptions.MaxTransfersConfigurationKey, "0")),
            static _ => SyntheticConnectionString,
            out _,
            out string? maxError));
        Assert.Equal(DirectorLifecycleOptions.ErrorCodes.InvalidMaxTransfers, maxError);

        Assert.False(DirectorLifecycleOptions.TryCreate(
            ConfigurationWith(
                (DirectorLifecycleOptions.EnabledConfigurationKey, "true"),
                (DirectorLifecycleOptions.CommandTimeoutConfigurationKey, "99999")),
            static _ => SyntheticConnectionString,
            out _,
            out string? timeoutError));
        Assert.Equal(DirectorLifecycleOptions.ErrorCodes.InvalidCommandTimeout, timeoutError);
    }

    // ------------------------------------------------------------------ command gates

    [Fact]
    public async Task CommandWithoutFlagIsRefusedAndTouchesNothing()
    {
        (int exitCode, _, StringWriter stderr) = await RunCommandAsync(
            ["--server"], EmptyConfiguration(), static _ => null);

        Assert.Equal(DirectorLifecycleRunner.ExitRefused, exitCode);
        Assert.Contains("Usage:", stderr.ToString());
    }

    [Fact]
    public async Task CommandHelpIsAvailableEvenWhileDisabled()
    {
        (int exitCode, StringWriter stdout, _) = await RunCommandAsync(
            ["--director-lifecycle", "--help"], EmptyConfiguration(), static _ => null);

        Assert.Equal(DirectorLifecycleRunner.ExitOk, exitCode);
        Assert.Contains("run-once", stdout.ToString());
    }

    [Fact]
    public async Task CommandRunOnceWhileDisabledIsRefusedWithStableCode()
    {
        (int exitCode, _, StringWriter stderr) = await RunCommandAsync(
            ["--director-lifecycle", "run-once"],
            EmptyConfiguration(),
            static _ => SyntheticConnectionString);

        Assert.Equal(DirectorLifecycleRunner.ExitRefused, exitCode);
        Assert.Contains($"error={DirectorLifecycleOptions.ErrorCodes.Disabled}", stderr.ToString());
    }

    [Fact]
    public async Task CommandEqualsFormFlagIsParsedAndEnabledMissingConnectionIsRefused()
    {
        (int exitCode, _, StringWriter stderr) = await RunCommandAsync(
            ["--director-lifecycle=validate"],
            ConfigurationWith((DirectorLifecycleOptions.EnabledConfigurationKey, "true")),
            static _ => null);

        Assert.Equal(DirectorLifecycleRunner.ExitRefused, exitCode);
        Assert.Contains($"error={DirectorLifecycleOptions.ErrorCodes.MissingConnection}", stderr.ToString());
    }

    [Fact]
    public async Task CommandUnknownTokenIsUsageRefusal()
    {
        (int exitCode, _, StringWriter stderr) = await RunCommandAsync(
            ["--director-lifecycle", "run-once", "--purge-now"],
            ConfigurationWith((DirectorLifecycleOptions.EnabledConfigurationKey, "true")),
            static _ => SyntheticConnectionString);

        Assert.Equal(DirectorLifecycleRunner.ExitRefused, exitCode);
        Assert.Contains($"error={DirectorLifecycleOptions.ErrorCodes.Usage}", stderr.ToString());
    }

    [Fact]
    public async Task CommandUnreachableLifecycleDatabaseFailsHonestlyWithoutSimulatedSuccess()
    {
        IConfiguration configuration = ConfigurationWith((DirectorLifecycleOptions.EnabledConfigurationKey, "true"));

        (int runExit, StringWriter runStdout, StringWriter runStderr) = await RunCommandAsync(
            ["--director-lifecycle", "run-once"],
            configuration,
            static name => name == DirectorLifecycleOptions.LifecycleConnectionEnvironmentVariable
                ? SyntheticConnectionString
                : null);
        Assert.Equal(DirectorLifecycleRunner.ExitDependencyFailure, runExit);
        Assert.DoesNotContain("result=ok", runStdout.ToString());
        Assert.Contains("result=failed", runStderr.ToString());

        (int validateExit, _, StringWriter validateStderr) = await RunCommandAsync(
            ["--director-lifecycle", "validate"],
            configuration,
            static name => name == DirectorLifecycleOptions.LifecycleConnectionEnvironmentVariable
                ? SyntheticConnectionString
                : null);
        Assert.Equal(DirectorLifecycleRunner.ExitDependencyFailure, validateExit);
        Assert.Contains("result=failed", validateStderr.ToString());
    }

    // ------------------------------------------------------------------ helpers

    private static DirectorTransferRecord SyntheticTransfer() => new(
        Guid.NewGuid(),
        Guid.NewGuid(),
        Guid.NewGuid(),
        Guid.NewGuid(),
        TargetTenantId: null,
        TargetAssignmentId: null,
        Status: DirectorTransferStatuses.Scheduled,
        Revision: 1,
        CutoffUtc: SyntheticNow,
        PurgeAtUtc: SyntheticNow.AddDays(90),
        ArchiveId: null,
        ArchiveGeneration: null,
        Reason: null,
        SourceAssignmentVersion: 1,
        CreatedAt: SyntheticNow,
        UpdatedAt: SyntheticNow);

    private static IConfiguration EmptyConfiguration() =>
        new ConfigurationBuilder().AddInMemoryCollection([]).Build();

    private static IConfiguration ConfigurationWith(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(entry => entry.Key, entry => (string?)entry.Value))
            .Build();

    private static async Task<(int ExitCode, StringWriter Stdout, StringWriter Stderr)> RunCommandAsync(
        string[] args,
        IConfiguration configuration,
        Func<string, string?> environmentReader)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int exitCode = await DirectorLifecycleCommand.RunAsync(
            args,
            environmentReader,
            TimeProvider.System,
            stdout,
            stderr,
            configuration);
        return (exitCode, stdout, stderr);
    }
}
