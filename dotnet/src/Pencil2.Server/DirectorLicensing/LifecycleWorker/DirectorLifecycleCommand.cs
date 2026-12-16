// Stages 14+15 integration: the single-run lifecycle worker entry point.
// The parent host wires exactly one top-level branch in Program.cs ahead of
// the web builder, e.g.:
//
//   if (args.Contains(DirectorLifecycleCommand.Flag, StringComparer.Ordinal))
//   {
//       Environment.ExitCode = await DirectorLifecycleCommand.RunAsync(args);
//       return;
//   }
//
// Until that branch exists (or the flag is absent), nothing in this folder
// runs: there is no hosted service, no timer and no web registration. An OS
// scheduler invokes the process per run; each invocation performs one
// stateless pass (due transfers, then archive overdue sweep) and exits, so
// recovery after a restart or a missed schedule is just the next run
// resuming from durable step/ledger state. Exit codes: 0 = ran/validated,
// 1 = a dependency or leg failed (reported, never simulated as success),
// 2 = refused (usage, disabled, or not configured).
using Microsoft.Extensions.Configuration;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Command-line entry for the director licensing lifecycle worker (stages 14+15).</summary>
internal static class DirectorLifecycleCommand
{
    internal const string Flag = "--director-lifecycle";
    internal const string VerbRunOnce = "run-once";
    internal const string VerbValidate = "validate";

    private const string UsageText = """
        Usage: --director-lifecycle <run-once|validate>
          run-once   Run due director transfers, then the archive overdue sweep, once and exit (OS scheduler mode).
          validate   Check worker configuration, school credential resolution and required tables without writing.
        Requires DirectorLicensing:Lifecycle:Enabled=true and PENCIL2_LIFECYCLE_CS in the environment.
        Purge execution is never composed by this worker; overdue archives are tracked, not deleted.
        """;

    /// <summary>Runs the worker for the supplied process arguments. Safe to call only behind the explicit flag branch; without the flag or verb it refuses (exit 2) and touches nothing.</summary>
    public static Task<int> RunAsync(string[] args) =>
        RunAsync(
            args,
            static name => Environment.GetEnvironmentVariable(name),
            TimeProvider.System,
            Console.Out,
            Console.Error,
            configuration: null);

    internal static async Task<int> RunAsync(
        string[] args,
        Func<string, string?> environmentReader,
        TimeProvider clock,
        TextWriter stdout,
        TextWriter stderr,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(environmentReader);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (!TryParseArgs(args, out string? verb, out bool help))
        {
            stderr.WriteLine(UsageText);
            stderr.WriteLine($"director-lifecycle result=refused error={DirectorLifecycleOptions.ErrorCodes.Usage}");
            return DirectorLifecycleRunner.ExitRefused;
        }

        if (help)
        {
            stdout.WriteLine(UsageText);
            return DirectorLifecycleRunner.ExitOk;
        }

        configuration ??= BuildConfiguration();

        if (!DirectorLifecycleOptions.TryCreate(configuration, environmentReader, out DirectorLifecycleOptions? options, out string? errorCode))
        {
            stderr.WriteLine($"director-lifecycle result=refused error={errorCode}");
            return DirectorLifecycleRunner.ExitRefused;
        }

        if (!DirectorLifecycleComposition.TryCreate(options!, configuration, clock, out DirectorLifecycleComposition? composition, out errorCode))
        {
            stderr.WriteLine($"director-lifecycle result=failed error={errorCode}");
            return DirectorLifecycleRunner.ExitDependencyFailure;
        }

        await using DirectorLifecycleComposition activeComposition = composition!;
        using var timeout = new CancellationTokenSource(options!.CommandTimeout);
        try
        {
            if (string.Equals(verb, VerbValidate, StringComparison.Ordinal))
            {
                string? validationError = await activeComposition.ValidateAsync(timeout.Token).ConfigureAwait(false)
                    ?? (activeComposition.DependencyWarnings.Count > 0 ? activeComposition.DependencyWarnings[0] : null);
                if (validationError is not null)
                {
                    stderr.WriteLine($"director-lifecycle validate result=failed error={validationError}");
                    return DirectorLifecycleRunner.ExitDependencyFailure;
                }

                stdout.WriteLine("director-lifecycle validate result=ok");
                return DirectorLifecycleRunner.ExitOk;
            }

            foreach (string warning in activeComposition.DependencyWarnings)
            {
                stderr.WriteLine($"director-lifecycle run-once warning={warning}");
            }

            DirectorLifecycleRunResult result = await activeComposition.Runner.RunOnceAsync(timeout.Token).ConfigureAwait(false);
            if (result.ExitCode != DirectorLifecycleRunner.ExitOk)
            {
                stderr.WriteLine(
                    $"director-lifecycle run-once result=failed error={result.ErrorCode} transfers={result.TransfersProcessed} sealed={result.ArchivesSealed} reserved={result.ArchivesReserved} held={result.ArchivesHeld} purge_pending={result.ArchivesBecamePurgePending} purge_overdue={result.ArchivesBecamePurgeOverdue} existing_activated={result.ExistingSchoolsActivated} ledger_written={result.ExternalLedgerEntriesWritten}");
                return result.ExitCode;
            }

            if (activeComposition.DependencyWarnings.Count > 0)
            {
                // The non-destructive legs ran for real, but a missing
                // dependency means the pass is incomplete: report failure
                // rather than a simulated success.
                stderr.WriteLine(
                    $"director-lifecycle run-once result=incomplete error={activeComposition.DependencyWarnings[0]} transfers={result.TransfersProcessed} sealed={result.ArchivesSealed} reserved={result.ArchivesReserved} held={result.ArchivesHeld} purge_pending={result.ArchivesBecamePurgePending} purge_overdue={result.ArchivesBecamePurgeOverdue} existing_activated={result.ExistingSchoolsActivated} ledger_written={result.ExternalLedgerEntriesWritten}");
                return DirectorLifecycleRunner.ExitDependencyFailure;
            }

            stdout.WriteLine(
                $"director-lifecycle run-once result=ok transfers={result.TransfersProcessed} sealed={result.ArchivesSealed} reserved={result.ArchivesReserved} held={result.ArchivesHeld} purge_pending={result.ArchivesBecamePurgePending} purge_overdue={result.ArchivesBecamePurgeOverdue} existing_activated={result.ExistingSchoolsActivated} ledger_written={result.ExternalLedgerEntriesWritten}");
            return DirectorLifecycleRunner.ExitOk;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            stderr.WriteLine($"director-lifecycle result=failed error={DirectorLifecycleOptions.ErrorCodes.TimedOut}");
            return DirectorLifecycleRunner.ExitDependencyFailure;
        }
    }

    private static bool TryParseArgs(string[] args, out string? verb, out bool help)
    {
        verb = null;
        help = false;
        bool sawFlag = false;
        string? pendingVerb = null;

        foreach (string? token in args)
        {
            if (string.IsNullOrEmpty(token))
            {
                return false;
            }

            if (string.Equals(token, Flag, StringComparison.Ordinal))
            {
                sawFlag = true;
                continue;
            }

            if (token.StartsWith(Flag + "=", StringComparison.Ordinal))
            {
                sawFlag = true;
                pendingVerb = token[(Flag.Length + 1)..];
                continue;
            }

            if (string.Equals(token, "--help", StringComparison.Ordinal)
                || string.Equals(token, "-h", StringComparison.Ordinal))
            {
                help = true;
                continue;
            }

            if (string.Equals(token, VerbRunOnce, StringComparison.Ordinal)
                || string.Equals(token, VerbValidate, StringComparison.Ordinal))
            {
                pendingVerb = token;
                continue;
            }

            return false;
        }

        if (!sawFlag)
        {
            return false;
        }

        if (help)
        {
            return true;
        }

        if (pendingVerb is not (VerbRunOnce or VerbValidate))
        {
            return false;
        }

        verb = pendingVerb;
        return true;
    }

    /// <summary>
    /// Worker configuration: the copied appsettings.json beside the server
    /// binary (non-secret reference settings such as MultiSchool tenant
    /// credential references), overridden by environment variables (which
    /// also carry DirectorLicensing__Lifecycle__* settings). Secrets such as
    /// PENCIL2_LIFECYCLE_CS are read from the environment only.
    /// </summary>
    private static IConfiguration BuildConfiguration()
    {
        var builder = new ConfigurationBuilder();
        builder.AddJsonFile(
            Path.Combine(AppContext.BaseDirectory, "appsettings.json"),
            optional: true,
            reloadOnChange: false);
        builder.AddEnvironmentVariables();
        return builder.Build();
    }
}
