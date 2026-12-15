// Stages 14+15 integration: trusted, explicit, default-OFF lifecycle worker
// options. This worker is a separate process mode (single run, driven by an
// OS scheduler), never a web-host registration: the privileged lifecycle
// connection (PENCIL2_LIFECYCLE_CS, contracts section 2) exists only here and
// is never added to the normal HTTP runtime composition.
using Microsoft.Extensions.Configuration;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Configuration for one director-lifecycle worker run. Every setting is
/// default-OFF / fail-closed: no section, no enable flag, no lifecycle
/// connection string, or a purge-execution request all refuse to run rather
/// than degrade into a simulated success.
/// </summary>
internal sealed record DirectorLifecycleOptions(
    bool Enabled,
    string LifecycleConnectionString,
    int MaxTransfersPerRun,
    TimeSpan CommandTimeout)
{
    internal const string SectionName = "DirectorLicensing:Lifecycle";
    internal const string EnabledConfigurationKey = SectionName + ":Enabled";
    internal const string MaxTransfersConfigurationKey = SectionName + ":MaxTransfersPerRun";
    internal const string CommandTimeoutConfigurationKey = SectionName + ":CommandTimeoutSeconds";

    /// <summary>Environment variable holding the lifecycle connection string (secret material, supplied by the operator's secret store, never from appsettings or clients).</summary>
    internal const string LifecycleConnectionEnvironmentVariable = "PENCIL2_LIFECYCLE_CS";

    /// <summary>The archive unit's purge-execution switch. This worker never composes a purge executor, so requesting it is a validation error, not a silent enable.</summary>
    internal const string PurgeExecutionConfigurationKey = "DirectorLicensing:Archives:PurgeExecutionEnabled";

    internal const int DefaultMaxTransfersPerRun = 100;
    internal const int MaxTransfersPerRunLimit = 1000;
    internal const int DefaultCommandTimeoutSeconds = 300;
    internal const int CommandTimeoutSecondsLimit = 3600;

    /// <summary>Stable secret-free refusal/validation codes written to the worker output.</summary>
    internal static class ErrorCodes
    {
        internal const string Disabled = "LifecycleDisabled";
        internal const string MissingConnection = "LifecycleConnectionMissing";
        internal const string PurgeExecutionNotComposed = "PurgeExecutionNotComposed";
        internal const string InvalidMaxTransfers = "InvalidMaxTransfersPerRun";
        internal const string InvalidCommandTimeout = "InvalidCommandTimeoutSeconds";
        internal const string SchoolCredentialResolverMissing = "SchoolCredentialResolverMissing";
        internal const string RequiredTablesMissing = "RequiredTablesMissing";
        internal const string DependencyUnavailable = "DependencyUnavailable";
        internal const string TimedOut = "CommandTimedOut";
        internal const string Usage = "Usage";
    }

    /// <summary>
    /// Builds options from configuration plus the process environment.
    /// Returns false (with a stable secret-free <paramref name="errorCode"/>)
    /// when the worker must refuse to run: disabled by default, missing
    /// lifecycle connection, purge execution requested (never composed here),
    /// or an out-of-range bound. The connection string is read from the
    /// environment reader (or a configuration key of the same name when the
    /// environment configuration provider supplies it) and is never echoed.
    /// </summary>
    internal static bool TryCreate(
        IConfiguration configuration,
        Func<string, string?> environmentReader,
        out DirectorLifecycleOptions? options,
        out string? errorCode)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environmentReader);
        options = null;
        errorCode = null;

        if (!configuration.GetValue(EnabledConfigurationKey, defaultValue: false))
        {
            errorCode = ErrorCodes.Disabled;
            return false;
        }

        if (configuration.GetValue(PurgeExecutionConfigurationKey, defaultValue: false))
        {
            // Non-destructive by construction: no executor and no external
            // proof verifier are composed by this worker, so an enabled purge
            // switch can only mean a misconfigured deployment. The archive
            // sweep then tracks PurgeOverdue instead of deleting anything.
            errorCode = ErrorCodes.PurgeExecutionNotComposed;
            return false;
        }

        int maxTransfers = configuration.GetValue(MaxTransfersConfigurationKey, DefaultMaxTransfersPerRun);
        if (maxTransfers is < 1 or > MaxTransfersPerRunLimit)
        {
            errorCode = ErrorCodes.InvalidMaxTransfers;
            return false;
        }

        int timeoutSeconds = configuration.GetValue(CommandTimeoutConfigurationKey, DefaultCommandTimeoutSeconds);
        if (timeoutSeconds is < 1 or > CommandTimeoutSecondsLimit)
        {
            errorCode = ErrorCodes.InvalidCommandTimeout;
            return false;
        }

        string? connectionString = environmentReader(LifecycleConnectionEnvironmentVariable) is { } fromEnvironment
            && !string.IsNullOrWhiteSpace(fromEnvironment)
                ? fromEnvironment.Trim()
                : configuration[LifecycleConnectionEnvironmentVariable]?.Trim();
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            errorCode = ErrorCodes.MissingConnection;
            return false;
        }

        options = new DirectorLifecycleOptions(
            Enabled: true,
            LifecycleConnectionString: connectionString,
            MaxTransfersPerRun: maxTransfers,
            CommandTimeout: TimeSpan.FromSeconds(timeoutSeconds));
        return true;
    }
}
