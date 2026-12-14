using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Pencil2.Migrator.Schools.Registry;

namespace Pencil2.Migrator.Schools;

internal static class SchoolCommand
{
    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error,
        CancellationToken ct = default)
    {
        // `school adopt --manifest <path> --plan` is the read-only adoption
        // preview; without `--plan` the same command executes/resumes the
        // adoption. Every other action keeps the exact historical shape.
        bool adoptPlan = false;
        string[] core = args;
        if (args.Length == 4 && args[0] == "adopt" && args[3] == "--plan")
        {
            adoptPlan = true;
            core = args[..3];
        }

        if (core is not [var action, "--manifest", var path]
            || action is not ("plan" or "provision" or "resume" or "verify" or "suspend" or "reactivate" or "reissue" or "fleet-plan" or "adopt" or "invite"))
        {
            await error.WriteLineAsync("SCHOOL_INVALID_COMMAND").ConfigureAwait(false);
            return 2;
        }

        SchoolManifest request;
        SchoolManifest[] targets;
        string? legacyDatabaseName = null;
        string? legacyOwnerRole = null;
        try
        {
            if (new FileInfo(path).Length > 32768) { throw new InvalidDataException(); }
            string json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            if (action == "adopt")
            {
                // `adopt` (only) may carry explicit legacy destination names
                // in the manifest: databaseName + ownerRole (aliases
                // legacyDatabaseName + legacyOwnerRole). They are stripped
                // before the strict SchoolManifest parse, which keeps its
                // derived p2_school_<tenant> / p2_owner_<tenant> defaults
                // for every other action. The names are never derived from
                // the login code.
                json = ExtractLegacyAdoptionNames(json, out legacyDatabaseName, out legacyOwnerRole);
            }
            if (action == "fleet-plan")
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Array) { throw new InvalidDataException(); }
                targets = document.RootElement.EnumerateArray().Select(item => SchoolManifest.Parse(item.GetRawText())).ToArray();
                if (targets.Length == 0) { throw new InvalidDataException(); }
                request = targets[0];
            }
            else
            {
                request = SchoolManifest.Parse(json);
                targets = [request];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or JsonException or InvalidDataException or NotSupportedException)
        {
            await error.WriteLineAsync("SCHOOL_INVALID_MANIFEST").ConfigureAwait(false);
            return 2;
        }

        if (action == "plan")
        {
            // No environment lookup, directory creation, migration or database access.
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                request.TenantId, request.OperationId, request.Code, request.Kind, request.DatabaseName,
                request.RuntimeRole, request.OwnerRole, request.Year, dryRun = true,
                steps = Registry.SchoolProvisioningSteps.Ordered.Select(step => step.ToString()),
            })).ConfigureAwait(false);
            return 0;
        }

        try
        {
            SchoolEnvironment settings = SchoolEnvironment.Read();
            if (action == "fleet-plan")
            {
                var report = await Fleet.SchoolFleetOperator.PlanAsync(settings, targets, ct).ConfigureAwait(false);
                await output.WriteLineAsync(JsonSerializer.Serialize(report)).ConfigureAwait(false);
                return report.Succeeded ? 0 : 1;
            }
            if (action == "invite")
            {
                // Wave-11: issue one first-director invitation for the
                // manifest tenant. The plaintext token is emitted once on
                // stdout for the operator hand-off; it is never written to
                // the registry audit log or any file here. Lifetime comes
                // explicitly from the operator environment (no default).
                var issuance = await Invitations.SchoolInviteOperator.IssueAsync(settings, request, ct).ConfigureAwait(false);
                await output.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    request.TenantId,
                    request.OperationId,
                    invitationId = issuance.Invitation.InvitationId,
                    issuance.Invitation.ExpiresAtUtc,
                    invitationToken = issuance.PlaintextToken,
                })).ConfigureAwait(false);
                return 0;
            }
            if (action == "adopt")
            {
                string effectiveDatabaseName = legacyDatabaseName ?? request.DatabaseName;
                string effectiveOwnerRole = legacyOwnerRole ?? request.OwnerRole;
                var adoption = new Adoption.SchoolAdoptionService(
                    settings.Registry, AdoptionConnection(settings, effectiveDatabaseName, effectiveOwnerRole));
                if (adoptPlan)
                {
                    var preview = await adoption.PlanAsync(
                        AdoptionRequest(settings, request, effectiveDatabaseName, effectiveOwnerRole), ct)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(JsonSerializer.Serialize(preview)).ConfigureAwait(false);
                    return preview.CanAdopt ? 0 : 1;
                }

                var adopted = await adoption.AdoptAsync(
                    AdoptionRequest(settings, request, effectiveDatabaseName, effectiveOwnerRole), ct)
                    .ConfigureAwait(false);
                await output.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    request.TenantId, request.OperationId, action, outcome = adopted.Status,
                    adopted.IsReplay, databaseName = effectiveDatabaseName,
                })).ConfigureAwait(false);
                return 0;
            }

            string outcome = await SchoolOperator.ExecuteAsync(action, request, settings, ct)
                .ConfigureAwait(false);
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                request.TenantId, request.OperationId, action, outcome,
            })).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Driver and IO exception messages can contain the original credentials.
            string code = ex switch
            {
                Adoption.SchoolAdoptionException adoption => adoption.ErrorCode,
                PostgresException pg => "PG_" + pg.SqlState,
                NpgsqlException => "DATABASE_UNAVAILABLE",
                IOException => "STORAGE_UNAVAILABLE",
                _ => "SCHOOL_OPERATION_REFUSED",
            };
            await error.WriteLineAsync(JsonSerializer.Serialize(new
            {
                request.TenantId, request.OperationId, action, code,
            })).ConfigureAwait(false);
            return 1;
        }
    }

    // Same maintenance-target shape as SchoolOperator: the maintenance
    // login assumes the destination owner role for this tenant's database.
    // Both names are the explicit legacy manifest names when supplied,
    // otherwise the SchoolManifest-derived defaults.
    private static string AdoptionConnection(SchoolEnvironment settings, string databaseName, string ownerRole) =>
        new NpgsqlConnectionStringBuilder(settings.Maintenance)
        {
            Database = databaseName, Pooling = false, Options = $"-c role={ownerRole}",
        }.ConnectionString;

    private static Adoption.SchoolAdoptionRequest AdoptionRequest(
        SchoolEnvironment settings, SchoolManifest request, string databaseName, string ownerRole) => new()
    {
        OperationId = request.OperationId,
        TenantId = request.TenantId,
        LoginCode = request.Code,
        TenantKind = Enum.Parse<SchoolTenantKind>(request.Kind),
        SchoolCode = request.SchoolCode,
        DisplayName = request.Name,
        ClusterId = "local-synthetic",
        DatabaseName = databaseName,
        CredentialRef = request.CredentialRef,
        Actor = request.Actor,
        Reason = request.Reason,
        ExpectedOwnerRole = ownerRole,
        StorageRoot = settings.Storage,
        SchoolYear = request.Year,
    };

    /// <summary>
    /// Extracts the optional explicit legacy destination names of an
    /// <c>adopt</c> manifest (<c>databaseName</c>/<c>ownerRole</c>, aliases
    /// <c>legacyDatabaseName</c>/<c>legacyOwnerRole</c>) and returns the
    /// manifest JSON with those properties removed, so
    /// <see cref="SchoolManifest.Parse"/> keeps rejecting every other
    /// unknown key. The pair is all-or-nothing: supplying exactly one
    /// name, conflicting alias values, duplicate properties or a value
    /// that is not a plain PostgreSQL identifier is an invalid manifest.
    /// Absent names return <see langword="null"/>s and the untouched JSON,
    /// preserving the derived-name behaviour for existing manifests.
    /// </summary>
    internal static string ExtractLegacyAdoptionNames(
        string json, out string? databaseName, out string? ownerRole)
    {
        databaseName = null;
        ownerRole = null;
        using JsonDocument document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return json;
        }

        var stripped = new JsonObject();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                throw new InvalidDataException();
            }

            bool isDatabase = property.Name.Equals("databaseName", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("legacyDatabaseName", StringComparison.OrdinalIgnoreCase);
            bool isOwner = property.Name.Equals("ownerRole", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("legacyOwnerRole", StringComparison.OrdinalIgnoreCase);
            if (!isDatabase && !isOwner)
            {
                stripped[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException();
            }

            string value = property.Value.GetString()!;
            if (!IsPlainIdentifier(value))
            {
                throw new InvalidDataException();
            }

            if (isDatabase)
            {
                if (databaseName is not null && !string.Equals(databaseName, value, StringComparison.Ordinal))
                {
                    throw new InvalidDataException();
                }

                databaseName = value;
            }
            else
            {
                if (ownerRole is not null && !string.Equals(ownerRole, value, StringComparison.Ordinal))
                {
                    throw new InvalidDataException();
                }

                ownerRole = value;
            }
        }

        if ((databaseName is null) != (ownerRole is null))
        {
            throw new InvalidDataException();
        }

        return databaseName is null ? json : stripped.ToJsonString();
    }

    private static bool IsPlainIdentifier(string value) =>
        value.Length is >= 1 and <= 63
        && value.All(static ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');
}

internal sealed class SchoolEnvironment
{
    internal required string Registry { get; init; }
    internal required string Maintenance { get; init; }
    internal required string RuntimePassword { get; init; }
    internal required string Storage { get; init; }

    internal static SchoolEnvironment Read()
    {
        static string Require(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException();

        var registry = new NpgsqlConnectionStringBuilder(Require("PENCIL2_SCHOOL_REGISTRY")) { Pooling = false };
        var admin = new NpgsqlConnectionStringBuilder(Require("PENCIL2_SCHOOL_MAINTENANCE")) { Pooling = false };
        string storage = Require("PENCIL2_SCHOOL_STORAGE");
        string password = Require("PENCIL2_SCHOOL_RUNTIME_PASSWORD");
        if (Require("PENCIL2_SCHOOL_MODE") != "Synthetic" ||
            admin.Host != "127.0.0.1" || registry.Host != admin.Host || admin.Port != registry.Port ||
            admin.Database != "postgres" || registry.Database?.StartsWith("p2_test_registry_", StringComparison.Ordinal) != true ||
            !Path.IsPathFullyQualified(storage) || !Directory.Exists(storage) || password.Length < 24)
        {
            throw new InvalidOperationException();
        }

        return new SchoolEnvironment
        {
            Registry = registry.ConnectionString, Maintenance = admin.ConnectionString,
            RuntimePassword = password, Storage = storage,
        };
    }
}
