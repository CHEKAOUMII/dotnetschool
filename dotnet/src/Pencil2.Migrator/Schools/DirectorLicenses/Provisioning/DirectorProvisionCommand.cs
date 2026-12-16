using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Npgsql;
using Pencil2.Migrator.Schools;
using Pencil2.Migrator.Schools.DirectorLicenses.Provisioning;

namespace Pencil2.Migrator;

/// <summary>
/// Secret-free receipt for one director invitation code delivery. The
/// plaintext code is never a property of this type and <see cref="ToString"/>
/// cannot reveal it.
/// </summary>
internal sealed record DirectorCodeDeliveryReceipt(
    Guid TenantId,
    Guid InvitationId,
    DateTimeOffset? ExpiresAtUtc,
    string ChannelKind,
    string DeliveryFileName)
{
    public override string ToString() =>
        $"DirectorCodeDeliveryReceipt(Invitation={InvitationId:D}, Tenant={TenantId:D}, Channel={ChannelKind}, Code=<redacted>)";
}

/// <summary>
/// Delivers a newly issued director invitation code exactly once into an
/// operator-private directory: an exclusive <c>CreateNew</c> file, owner-only
/// on Windows (protected ACL for the current user) or mode 0600 elsewhere,
/// written through to disk. The code never reaches stdout, stderr, JSON or a
/// log. A second delivery of the same invitation is refused; the operator
/// must reissue to obtain a new code.
/// </summary>
internal static class DirectorInvitationCodeDelivery
{
    internal const string ChannelKind = "protected-single-use-file";
    internal const string DeliveryUnavailableCode = "provisioning-delivery-unavailable";

    internal static DirectorCodeDeliveryReceipt DeliverOnce(
        string deliveryDirectory, DirectorSchoolProvisioningResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        RequireDirectory(deliveryDirectory);
        if (result.InvitationId is not Guid invitationId || string.IsNullOrEmpty(result.PlaintextCode))
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.InvalidRequest,
                "A newly issued invitation code is required for delivery.");
        }

        string fileName = string.Create(
            CultureInfo.InvariantCulture,
            $"{result.TenantId:N}.{invitationId:N}.director-invitation");
        string path = Path.Combine(deliveryDirectory, fileName);
        byte[] bytes = Encoding.UTF8.GetBytes(result.PlaintextCode);
        bool created = false;
        try
        {
            using FileStream stream = CreatePrivateFile(path);
            created = true;
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (created)
            {
                TryDelete(path);
            }

            throw new DirectorProvisioningException(
                DeliveryUnavailableCode,
                "The one-time director invitation file could not be created; reissue the invitation to deliver a new code.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }

        return new DirectorCodeDeliveryReceipt(
            result.TenantId, invitationId, result.InvitationExpiresAtUtc, ChannelKind, fileName);
    }

    internal static void RequireDirectory(string? deliveryDirectory)
    {
        if (string.IsNullOrWhiteSpace(deliveryDirectory)
            || !Path.IsPathFullyQualified(deliveryDirectory)
            || !Directory.Exists(deliveryDirectory)
            || HasReparsePoint(deliveryDirectory))
        {
            throw new DirectorProvisioningException(
                DeliveryUnavailableCode,
                "The delivery directory must be a fully qualified existing directory without links.");
        }
    }

    internal static bool IsUsableDirectory(string? deliveryDirectory)
    {
        try
        {
            RequireDirectory(deliveryDirectory);
            return true;
        }
        catch (DirectorProvisioningException)
        {
            return false;
        }
    }

    private static FileStream CreatePrivateFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var owner = identity.User ?? throw new UnauthorizedAccessException();
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));
            return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write,
                FileShare.None, 256, FileOptions.WriteThrough, security);
        }

        return new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.WriteThrough,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The invitation row stands; a later reissue supersedes it. A
            // leftover path is never reported with its contents.
        }
    }

    private static bool HasReparsePoint(string path)
    {
        for (DirectoryInfo? current = new(Path.GetFullPath(path)); current is not null; current = current.Parent)
        {
            if (current.LinkTarget is not null
                || (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Manual, explicit-opt-in CLI wiring for the stage-07 trusted director school
/// provisioner (<c>director-provision</c>). Parent wiring in
/// <c>Program.cs</c>: route the <c>director-provision</c> command token to
/// <see cref="RunAsync(string[])"/> with the remaining arguments.
/// <para>
/// Contract:
/// <code>
/// director-provision --school-request &lt;guid&gt; --execute
///   [--postgres-env &lt;ENV&gt;] [--tenant-postgres-env &lt;ENV&gt;] [--tenant &lt;guid&gt;]
///   [--cluster &lt;id&gt;] [--database &lt;name&gt;] [--credential-ref &lt;ref&gt;]
///   [--credential-version &lt;long&gt;] [--lifetime-hours &lt;1..720&gt;]
///   [--delivery-dir &lt;dir&gt;] [--reissue]
/// director-provision --school-request &lt;guid&gt; --status [--postgres-env &lt;ENV&gt;]
/// </code>
/// </para>
/// <para>
/// Exit codes: 0 = invitation ready (code delivered to the protected file when
/// newly issued) or completed, or a successful <c>--status</c> read; 1 = the
/// operation parked in <c>WaitingForCredential</c> (resumable, JSON on stdout)
/// or failed with a secret-free error code on stderr; 2 = usage/configuration
/// error before any database write. Without <c>--execute</c> or
/// <c>--status</c> nothing is provisioned. With <c>--execute</c> but without a
/// resolvable tenant connection (absent <c>--tenant-postgres-env</c> or a blank
/// variable) the real <see cref="DirectorSchoolProvisioner"/> is called with no
/// tenant provisioner at all, so the approved request parks in
/// <c>WaitingForCredential</c> instead of guessing a destination. When the
/// tenant connection resolves, <see cref="DirectorPreprovisionedTenantAdapter"/>
/// proves the registry route and the pre-provisioned database identity before
/// any invitation exists. This command never activates the school tenant and
/// never prints a code or a connection value; a newly issued code goes only to
/// the exclusive OS-protected one-time file in <c>--delivery-dir</c>.
/// </para>
/// </summary>
internal static class DirectorProvisionCommand
{
    internal const string CommandName = "director-provision";
    internal const string DefaultRegistryEnvironmentVariable = "PENCIL2_LIFECYCLE_CS";
    internal const string RegistryConnectionMissingCode = "provisioning-registry-connection-missing";

    private const string Usage = """
        Usage:
          director-provision --school-request <guid> --execute [--postgres-env <ENV>] [--tenant-postgres-env <ENV>] [--tenant <guid>] [--cluster <id>] [--database <name>] [--credential-ref <ref>] [--credential-version <long>] [--lifetime-hours <1..720>] [--delivery-dir <dir>] [--reissue]
          director-provision --school-request <guid> --status [--postgres-env <ENV>]
        --postgres-env names the environment variable holding the lifecycle registry connection string (default PENCIL2_LIFECYCLE_CS).
        --tenant-postgres-env names the environment variable holding the approved pre-provisioned tenant connection string; absent or blank parks in WaitingForCredential.
        --execute is the manual opt-in to run provisioning; without --execute or --status nothing is provisioned.
        A newly issued invitation code is delivered only to an exclusive protected one-time file under --delivery-dir, never to stdout, stderr or JSON.
        Exit codes: 0 ready/completed/status, 1 parked or failed, 2 usage/configuration error.
        """;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--school-request",
        "--postgres-env",
        "--tenant-postgres-env",
        "--tenant",
        "--cluster",
        "--database",
        "--credential-ref",
        "--credential-version",
        "--lifetime-hours",
        "--delivery-dir",
    };

    private static readonly HashSet<string> FlagOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--execute",
        "--status",
        "--reissue",
    };

    private static readonly HashSet<string> ReservedDatabaseNames = new(StringComparer.Ordinal)
    {
        "postgres",
        "template0",
        "template1",
        "public",
    };

    internal static Task<int> RunAsync(string[] args) =>
        RunAsync(args, Console.Out, Console.Error, Environment.GetEnvironmentVariable, TimeProvider.System, CancellationToken.None);

    internal static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        Func<string, string?> environmentReader,
        TimeProvider? clock = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(environmentReader);

        if (args.Length == 1 && IsHelpArg(args[0]))
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        if (!TryParse(args, out DirectorProvisionArguments? parsed, out string? parseError) || parsed is null)
        {
            await error.WriteLineAsync($"Error: {parseError}").ConfigureAwait(false);
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        string? registryRaw = environmentReader(parsed.RegistryEnvironmentVariable)?.Trim();
        if (string.IsNullOrWhiteSpace(registryRaw))
        {
            await error.WriteLineAsync(
                $"director-provision refused ({RegistryConnectionMissingCode}).").ConfigureAwait(false);
            return 2;
        }

        string registryConnectionString;
        try
        {
            registryConnectionString = new NpgsqlConnectionStringBuilder(registryRaw)
            {
                IncludeErrorDetail = false,
                PersistSecurityInfo = false,
            }.ConnectionString;
        }
        catch (ArgumentException)
        {
            // Parser messages may echo the supplied material; never chain them.
            await error.WriteLineAsync(
                $"director-provision refused ({RegistryConnectionMissingCode}).").ConfigureAwait(false);
            return 2;
        }

        await using NpgsqlDataSource registry = SchoolConnections.CreateDataSource(registryConnectionString);
        var provisioner = new DirectorSchoolProvisioner(
            registry,
            clock ?? TimeProvider.System,
            parsed.Execute ? BuildTenantProvisioner(parsed, registry, environmentReader) : null);

        DirectorSchoolProvisioningResult result;
        try
        {
            result = parsed.StatusOnly
                ? await provisioner.GetStatusAsync(parsed.SchoolRequestId, ct).ConfigureAwait(false)
                : await provisioner.ProvisionAsync(new DirectorSchoolProvisioningRequest
                {
                    SchoolRequestId = parsed.SchoolRequestId,
                    TenantId = parsed.TenantId,
                    ClusterId = parsed.ClusterId,
                    DatabaseName = parsed.DatabaseName,
                    CredentialRef = parsed.CredentialRef,
                    InvitationLifetime = TimeSpan.FromHours(parsed.LifetimeHours),
                    ReissueInvitation = parsed.Reissue,
                }, ct).ConfigureAwait(false);
        }
        catch (DirectorProvisioningException ex)
        {
            await error.WriteLineAsync($"director-provision failed ({ex.ErrorCode}).").ConfigureAwait(false);
            return 1;
        }
        catch (PostgresException ex)
        {
            await error.WriteLineAsync($"director-provision failed (PG_{ex.SqlState}).").ConfigureAwait(false);
            return 1;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Driver messages can contain connection material; report the type only.
            await error.WriteLineAsync($"director-provision failed ({ex.GetType().Name}).").ConfigureAwait(false);
            return 1;
        }

        DirectorCodeDeliveryReceipt? delivery = null;
        if (!parsed.StatusOnly && result.PlaintextCode is not null)
        {
            try
            {
                delivery = DirectorInvitationCodeDelivery.DeliverOnce(parsed.DeliveryDirectory!, result);
            }
            catch (DirectorProvisioningException ex)
            {
                await error.WriteLineAsync($"director-provision failed ({ex.ErrorCode}).").ConfigureAwait(false);
                await error.WriteLineAsync(
                    "The invitation was issued but its code was not delivered; reissue to deliver a new code.")
                    .ConfigureAwait(false);
                return 1;
            }
        }

        await WriteResultAsync(output, result, delivery).ConfigureAwait(false);
        if (parsed.StatusOnly)
        {
            return 0;
        }

        return result.Status is DirectorProvisioningStatuses.InvitationReady
            or DirectorProvisioningStatuses.Completed
            ? 0
            : 1;
    }

    private static DirectorPreprovisionedTenantAdapter? BuildTenantProvisioner(
        DirectorProvisionArguments parsed,
        NpgsqlDataSource registry,
        Func<string, string?> environmentReader)
    {
        // Absent parameters disable the feature: with no tenant connection
        // variable named, or the named variable blank, no adapter is built and
        // DirectorSchoolProvisioner parks the request in WaitingForCredential.
        // No value is guessed and no fallback database is ever contacted.
        if (parsed.TenantPostgresEnvironmentVariable is null
            || string.IsNullOrWhiteSpace(environmentReader(parsed.TenantPostgresEnvironmentVariable)))
        {
            return null;
        }

        string tenantEnvironmentVariable = parsed.TenantPostgresEnvironmentVariable;
        return new DirectorPreprovisionedTenantAdapter(
            registry,
            _ => environmentReader(tenantEnvironmentVariable),
            parsed.CredentialVersion);
    }

    private static async Task WriteResultAsync(
        TextWriter output, DirectorSchoolProvisioningResult result, DirectorCodeDeliveryReceipt? delivery)
    {
        string json = JsonSerializer.Serialize(new
        {
            Command = CommandName,
            result.SchoolRequestId,
            result.OperationId,
            result.TenantId,
            result.Status,
            result.CurrentStep,
            result.InvitationId,
            result.InvitationExpiresAtUtc,
            result.AssignmentId,
            CodeDelivered = delivery is not null,
            DeliveryChannel = delivery?.ChannelKind,
            delivery?.DeliveryFileName,
        }, JsonOptions);
        await output.WriteLineAsync(json).ConfigureAwait(false);
    }

    private sealed record DirectorProvisionArguments(
        Guid SchoolRequestId,
        Guid? TenantId,
        string? ClusterId,
        string? DatabaseName,
        string? CredentialRef,
        long? CredentialVersion,
        int LifetimeHours,
        string? DeliveryDirectory,
        string RegistryEnvironmentVariable,
        string? TenantPostgresEnvironmentVariable,
        bool Execute,
        bool StatusOnly,
        bool Reissue);

    private static bool TryParse(string[] args, out DirectorProvisionArguments? parsed, out string? error)
    {
        parsed = null;
        error = null;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            string current = args[i];
            if (FlagOptions.Contains(current))
            {
                if (!flags.Add(current))
                {
                    error = $"Option '{current}' must not be repeated.";
                    return false;
                }

                continue;
            }

            if (!ValueOptions.Contains(current))
            {
                error = $"Unknown or malformed option '{current}'.";
                return false;
            }

            if (values.ContainsKey(current))
            {
                error = $"Option '{current}' must not be repeated.";
                return false;
            }

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Option '{current}' requires a value.";
                return false;
            }

            values[current] = args[++i];
        }

        if (!values.TryGetValue("--school-request", out string? schoolRequestRaw)
            || !Guid.TryParse(schoolRequestRaw, out Guid schoolRequestId)
            || schoolRequestId == Guid.Empty)
        {
            error = "--school-request <guid> is required and must be a non-empty GUID.";
            return false;
        }

        Guid? tenantId = null;
        if (values.TryGetValue("--tenant", out string? tenantRaw))
        {
            if (!Guid.TryParse(tenantRaw, out Guid parsedTenant) || parsedTenant == Guid.Empty)
            {
                error = "--tenant must be a non-empty GUID.";
                return false;
            }

            tenantId = parsedTenant;
        }

        string? clusterId = GetTrimmed(values, "--cluster");
        if (clusterId is not null && !IsClusterToken(clusterId))
        {
            error = "--cluster contains unsupported characters.";
            return false;
        }

        string? databaseName = GetTrimmed(values, "--database");
        if (databaseName is not null && !IsSafeDatabaseName(databaseName))
        {
            error = "--database must be a lowercase PostgreSQL identifier and not a reserved name.";
            return false;
        }

        string? credentialRef = GetTrimmed(values, "--credential-ref");
        if (credentialRef is not null
            && (credentialRef.Length > 160
                || credentialRef.Any(char.IsControl)
                || credentialRef.Contains(';', StringComparison.Ordinal)
                || credentialRef.Contains("Password=", StringComparison.OrdinalIgnoreCase)))
        {
            error = "--credential-ref is not a valid opaque reference.";
            return false;
        }

        long? credentialVersion = null;
        if (values.TryGetValue("--credential-version", out string? versionRaw))
        {
            if (!long.TryParse(versionRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedVersion)
                || parsedVersion < 1)
            {
                error = "--credential-version must be a positive integer.";
                return false;
            }

            credentialVersion = parsedVersion;
        }

        int lifetimeHours = 72;
        if (values.TryGetValue("--lifetime-hours", out string? lifetimeRaw))
        {
            if (!int.TryParse(lifetimeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedLifetime)
                || parsedLifetime is < 1 or > 720)
            {
                error = "--lifetime-hours must be an integer in [1,720].";
                return false;
            }

            lifetimeHours = parsedLifetime;
        }

        string registryEnvironmentVariable = DefaultRegistryEnvironmentVariable;
        if (values.TryGetValue("--postgres-env", out string? registryEnvRaw))
        {
            if (!IsValidEnvironmentVariableName(registryEnvRaw))
            {
                error = "--postgres-env must be a valid environment variable name.";
                return false;
            }

            registryEnvironmentVariable = registryEnvRaw.Trim();
        }

        string? tenantEnvironmentVariable = null;
        if (values.TryGetValue("--tenant-postgres-env", out string? tenantEnvRaw))
        {
            if (!IsValidEnvironmentVariableName(tenantEnvRaw))
            {
                error = "--tenant-postgres-env must be a valid environment variable name.";
                return false;
            }

            tenantEnvironmentVariable = tenantEnvRaw.Trim();
        }

        bool execute = flags.Contains("--execute");
        bool statusOnly = flags.Contains("--status");
        bool reissue = flags.Contains("--reissue");
        if (execute == statusOnly)
        {
            error = execute
                ? "--execute and --status must not be combined."
                : "Exactly one of --execute or --status is required; nothing is provisioned without --execute.";
            return false;
        }

        if (reissue && !execute)
        {
            error = "--reissue requires --execute.";
            return false;
        }

        string? deliveryDirectory = GetTrimmed(values, "--delivery-dir");
        if (execute && deliveryDirectory is null)
        {
            error = "--delivery-dir is required with --execute so a new code can be delivered to a protected one-time file.";
            return false;
        }

        if (statusOnly && deliveryDirectory is not null)
        {
            error = "--delivery-dir must not be combined with --status.";
            return false;
        }

        if (execute && !DirectorInvitationCodeDelivery.IsUsableDirectory(deliveryDirectory))
        {
            error = "--delivery-dir must be a fully qualified existing directory without links.";
            return false;
        }

        parsed = new DirectorProvisionArguments(
            schoolRequestId,
            tenantId,
            clusterId,
            databaseName,
            credentialRef,
            credentialVersion,
            lifetimeHours,
            deliveryDirectory,
            registryEnvironmentVariable,
            tenantEnvironmentVariable,
            execute,
            statusOnly,
            reissue);
        return true;
    }

    private static string? GetTrimmed(Dictionary<string, string> values, string name)
    {
        if (!values.TryGetValue(name, out string? raw))
        {
            return null;
        }

        string trimmed = raw.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static bool IsHelpArg(string arg) =>
        string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidEnvironmentVariableName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        string trimmed = name.Trim();
        if (trimmed.Length != name.Length || trimmed.Length == 0)
        {
            return false;
        }

        if (!char.IsAsciiLetter(trimmed[0]) && trimmed[0] != '_')
        {
            return false;
        }

        return trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }

    private static bool IsClusterToken(string value) =>
        value.Length is >= 1 and <= 64
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    private static bool IsSafeDatabaseName(string value)
    {
        if (value.Length is < 1 or > 63 || ReservedDatabaseNames.Contains(value))
        {
            return false;
        }

        char first = value[0];
        if (first is not (>= 'a' and <= 'z' or '_'))
        {
            return false;
        }

        foreach (char c in value)
        {
            if (c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
            {
                return false;
            }
        }

        return true;
    }
}
