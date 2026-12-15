using System.Text.Json;
using Pencil2.Migrator.Schools.Invitations;
using System.Text.Json.Nodes;
using Npgsql;
using Pencil2.Migrator.Schools.Registry;

namespace Pencil2.Migrator.Schools;

internal static class SchoolCommand
{
    private static readonly JsonSerializerOptions PreviewJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error,
        CancellationToken ct = default)
    {
        if (args.Contains("--production", StringComparer.Ordinal))
        {
            return await RunProductionAsync(args, output, error, ct).ConfigureAwait(false);
        }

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
            || action is not ("plan" or "provision" or "resume" or "verify" or "suspend" or "reactivate" or "reissue" or "fleet-plan" or "adopt" or "invite"
                or SchoolOperator.ProvisionAwaitingActivationAction or SchoolOperator.ResumeAwaitingActivationAction))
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
                    activationLink = issuance.ToOneTimeDeliveryHandoff().ActivationLink,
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

    private static async Task<int> RunProductionAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken ct)
    {
        if (!TryParseProductionArgs(
                args,
                out string action,
                out string? manifestPath,
                out bool isPlan,
                out string? previewOutPath,
                out string? previewReportPath,
                out bool writesOpened,
                out string? commandError))
        {
            await error.WriteLineAsync(commandError!).ConfigureAwait(false);
            return 2;
        }

        if (action is SchoolOperator.ProvisionAwaitingActivationAction
            or SchoolOperator.ResumeAwaitingActivationAction
            or "invite" or "reissue")
        {
            return await RunProductionProvisionAsync(
                action, manifestPath!, isPlan, previewOutPath, previewReportPath, output, error, ct)
                .ConfigureAwait(false);
        }

        ProductionAdoptionManifest manifest;
        try
        {
            if (new FileInfo(manifestPath!).Length > 32768) { throw new InvalidDataException(); }
            string json = await File.ReadAllTextAsync(manifestPath!, ct).ConfigureAwait(false);
            manifest = ProductionAdoptionManifest.Parse(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or JsonException or InvalidDataException or NotSupportedException)
        {
            await error.WriteLineAsync("SCHOOL_INVALID_MANIFEST").ConfigureAwait(false);
            return 2;
        }

        try
        {
            bool requiresRuntime = action is "verify" or "activate" or "reactivate";
            ProductionSchoolEnvironment env = ProductionSchoolEnvironment.Read(manifest, requiresRuntime);

            string schoolProvisioningCs = AdoptionConnection(env.Maintenance, manifest.DatabaseName, manifest.OwnerRole);
            var service = new Adoption.SchoolProductionAdoptionService(
                env.Registry,
                schoolProvisioningCs);

            var adoptionRequest = new Adoption.SchoolAdoptionRequest
            {
                OperationId = manifest.OperationId,
                TenantId = manifest.TenantId,
                LoginCode = manifest.Code,
                TenantKind = SchoolTenantKind.Production,
                SchoolCode = manifest.SchoolCode,
                SchoolCodeVerifiedAtUtc = manifest.SchoolCodeVerifiedAtUtc,
                DisplayName = manifest.Name,
                ClusterId = manifest.ClusterId,
                DatabaseName = manifest.DatabaseName,
                CredentialRef = manifest.CredentialRef,
                Actor = manifest.Actor,
                Reason = manifest.Reason,
                ExpectedOwnerRole = manifest.OwnerRole,
                ExpectedRuntimeRole = manifest.RuntimeRole,
                ExpectedDirectorUsername = manifest.Director,
                StorageRoot = env.Storage,
                SchoolYear = manifest.Year,
                DraftsUsed = manifest.DraftsUsed,
                LegacyDraftInstitutionId = manifest.DraftInstitutionId,
                RequireExplicitDraftIdentityCheck = true,
                RequireStrictProductionChecks = true,
            };

            var prodRequest = new Adoption.SchoolProductionAdoptionRequest
            {
                Adoption = adoptionRequest,
                RuntimeConnectionString = env.RuntimeConnectionString,
                BackupEvidencePath = env.BackupEvidencePath,
            };

            switch (action)
            {
                case "adopt" when isPlan:
                {
                    Adoption.SchoolAdoptionPlanResult preview = await service
                        .PreviewAsync(prodRequest, ct)
                        .ConfigureAwait(false);
                    string previewJson = JsonSerializer.Serialize(preview);
                    if (!string.IsNullOrWhiteSpace(previewOutPath))
                    {
                        if (string.Equals(
                                Path.GetFullPath(previewOutPath),
                                Path.GetFullPath(manifestPath!),
                                StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException();
                        }

                        string? directory = Path.GetDirectoryName(Path.GetFullPath(previewOutPath));
                        if (!string.IsNullOrWhiteSpace(directory))
                        {
                            Directory.CreateDirectory(directory);
                        }

                        await File.WriteAllTextAsync(previewOutPath, previewJson, ct).ConfigureAwait(false);
                    }

                    await output.WriteLineAsync(previewJson).ConfigureAwait(false);
                    return preview.CanAdopt ? 0 : 1;
                }
                case "adopt":
                case "resume":
                {
                    Adoption.SchoolAdoptionPlanResult approvedPreview =
                        await ReadApprovedPreviewAsync(previewReportPath, ct).ConfigureAwait(false);
                    Adoption.SchoolAdoptionResult adopted = await service
                        .AdoptWithPreviewAsync(prodRequest, approvedPreview, ct)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        manifest.TenantId,
                        manifest.OperationId,
                        action,
                        outcome = adopted.Status,
                        adopted.IsReplay,
                        databaseName = manifest.DatabaseName,
                        draftsUsed = manifest.DraftsUsed,
                        schoolCode = manifest.SchoolCode,
                    })).ConfigureAwait(false);
                    return 0;
                }
                case "verify":
                {
                    Adoption.SchoolAdoptionVerifyResult verified = await service
                        .VerifyAdoptedAsync(prodRequest, ct: ct)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(JsonSerializer.Serialize(verified)).ConfigureAwait(false);
                    return verified.Passed ? 0 : 1;
                }
                case "activate":
                {
                    Adoption.SchoolAdoptionActivateResult activated = await service
                        .ActivateAdoptedAsync(prodRequest, ct: ct)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        activated.TenantId,
                        activated.OperationId,
                        action,
                        outcome = activated.Status,
                        activated.IsReplay,
                        activated.RegistryRevision,
                        activated.AccessGeneration,
                        activated.SchemaVersion,
                        activated.TotalUsers,
                        activated.ActiveDirecteurs,
                    })).ConfigureAwait(false);
                    return 0;
                }
                case "rollback":
                {
                    Adoption.SchoolAdoptionRollbackResult rolledBack = await service
                        .RollbackBeforeWritesAsync(prodRequest, writesOpened, ct: ct)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(JsonSerializer.Serialize(rolledBack)).ConfigureAwait(false);
                    return 0;
                }
                case "suspend":
                {
                    SchoolOperationResult suspended = await service
                        .SuspendAdoptedAsync(prodRequest, ct: ct)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        manifest.TenantId,
                        suspended.OperationId,
                        action,
                        outcome = suspended.Tenant.Status,
                        suspended.IsReplay,
                        suspended.Tenant.AccessGeneration,
                    })).ConfigureAwait(false);
                    return 0;
                }
                case "reactivate":
                {
                    SchoolOperationResult reactivated = await service
                        .ReactivateAdoptedAsync(prodRequest, ct: ct)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        manifest.TenantId,
                        reactivated.OperationId,
                        action,
                        outcome = reactivated.Tenant.Status,
                        reactivated.IsReplay,
                        reactivated.Tenant.AccessGeneration,
                    })).ConfigureAwait(false);
                    return 0;
                }
                case "rotate-credential":
                {
                    if (string.IsNullOrWhiteSpace(manifest.NewCredentialRef))
                    {
                        throw new Adoption.SchoolAdoptionException(
                            Adoption.SchoolAdoptionErrorCodes.InvalidRequest,
                            "NewCredentialRef is required in the manifest for rotate-credential.");
                    }

                    SchoolRotateCredentialResult rotated = await service
                        .RotateCredentialAsync(prodRequest, manifest.NewCredentialRef, ct: ct)
                        .ConfigureAwait(false);
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        manifest.TenantId,
                        rotated.OperationId,
                        action,
                        outcome = "Succeeded",
                        rotated.NewCredentialRef,
                        rotated.CredentialVersion,
                        rotated.AccessGeneration,
                        rotated.IsReplay,
                    })).ConfigureAwait(false);
                    return 0;
                }
                default:
                    await error.WriteLineAsync("SCHOOL_PRODUCTION_ACTION_FORBIDDEN").ConfigureAwait(false);
                    return 2;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string code = ex switch
            {
                Adoption.SchoolAdoptionException adoption => adoption.ErrorCode,
                SchoolRegistryException reg => reg.ErrorCode,
                PostgresException pg => "PG_" + pg.SqlState,
                NpgsqlException => "DATABASE_UNAVAILABLE",
                IOException => "STORAGE_UNAVAILABLE",
                _ => "SCHOOL_OPERATION_REFUSED",
            };
            await error.WriteLineAsync(JsonSerializer.Serialize(new
            {
                manifest.TenantId,
                manifest.OperationId,
                action,
                code,
            })).ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<int> RunProductionProvisionAsync(
        string action,
        string manifestPath,
        bool isPlan,
        string? previewOutPath,
        string? previewReportPath,
        TextWriter output,
        TextWriter error,
        CancellationToken ct)
    {
        ProductionProvisionManifest manifest;
        try
        {
            if (new FileInfo(manifestPath).Length > 32768) { throw new InvalidDataException(); }
            string json = await File.ReadAllTextAsync(manifestPath, ct).ConfigureAwait(false);
            manifest = ProductionProvisionManifest.Parse(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or JsonException or InvalidDataException or NotSupportedException)
        {
            await error.WriteLineAsync("SCHOOL_INVALID_MANIFEST").ConfigureAwait(false);
            return 2;
        }

        try
        {
            bool requiresRuntime = action != SchoolOperator.ProvisionAwaitingActivationAction || !isPlan;
            ProductionSchoolEnvironment env = ProductionSchoolEnvironment.Read(
                manifest.DatabaseName, manifest.OwnerRole, manifest.RuntimeRole, requiresRuntime);
            string? runtimePassword = null;
            if (!string.IsNullOrWhiteSpace(env.RuntimeConnectionString))
            {
                runtimePassword = new NpgsqlConnectionStringBuilder(env.RuntimeConnectionString).Password;
            }

            var service = new SchoolProductionProvisionService(
                env.Registry,
                env.Maintenance,
                runtimePassword,
                env.Storage,
                env.BackupEvidencePath,
                env.RuntimeConnectionString);
            var request = new SchoolProvisionRequest
            {
                OperationId = manifest.OperationId,
                TenantId = manifest.TenantId,
                LoginCode = manifest.Code,
                SchoolCode = manifest.SchoolCode,
                SchoolCodeVerifiedAtUtc = manifest.SchoolCodeVerifiedAtUtc,
                DisplayName = manifest.Name,
                SchoolYear = manifest.Year,
                ClusterId = manifest.ClusterId,
                DatabaseName = manifest.DatabaseName,
                OwnerRole = manifest.OwnerRole,
                RuntimeRole = manifest.RuntimeRole,
                CredentialRef = manifest.CredentialRef,
                Actor = manifest.Actor,
                Reason = manifest.Reason,
            };

            if (action == SchoolOperator.ProvisionAwaitingActivationAction && isPlan)
            {
                SchoolProvisionPlanResult preview = await service.PreviewAsync(request, ct).ConfigureAwait(false);
                string previewJson = JsonSerializer.Serialize(preview);
                if (!string.IsNullOrWhiteSpace(previewOutPath))
                {
                    if (string.Equals(
                            Path.GetFullPath(previewOutPath),
                            Path.GetFullPath(manifestPath),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException();
                    }

                    string? directory = Path.GetDirectoryName(Path.GetFullPath(previewOutPath));
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    await File.WriteAllTextAsync(previewOutPath, previewJson, ct).ConfigureAwait(false);
                }

                await output.WriteLineAsync(previewJson).ConfigureAwait(false);
                return preview.CanProvision ? 0 : 1;
            }

            SchoolProvisionPlanResult approved = await ReadApprovedProvisionPreviewAsync(previewReportPath, ct)
                .ConfigureAwait(false);
            switch (action)
            {
                case SchoolOperator.ProvisionAwaitingActivationAction:
                case SchoolOperator.ResumeAwaitingActivationAction:
                {
                    SchoolProvisionResult result = action == SchoolOperator.ResumeAwaitingActivationAction
                        ? await service.ResumeAwaitingAsync(request, approved, ct).ConfigureAwait(false)
                        : await service.ProvisionAwaitingAsync(request, approved, ct).ConfigureAwait(false);
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        manifest.TenantId,
                        manifest.OperationId,
                        action,
                        outcome = result.Status,
                        result.IsReplay,
                        databaseName = manifest.DatabaseName,
                        schoolCode = manifest.SchoolCode,
                        result.UserCount,
                        result.BackupVerified,
                        result.GrantsVerified,
                    })).ConfigureAwait(false);
                    return 0;
                }
                case "invite":
                case "reissue":
                {
                    int hours = ProtectedSingleUseInvitationDelivery.ReadLifetimeHours();
                    string? deliveryDirectory = Environment.GetEnvironmentVariable(
                        ProtectedSingleUseInvitationDelivery.DirectoryVariable);
                    ProtectedInvitationDeliveryReceipt receipt = await service.IssueInvitationAsync(
                        request,
                        approved,
                        hours,
                        deliveryDirectory ?? string.Empty,
                        reissue: action == "reissue",
                        ct).ConfigureAwait(false);
                    await output.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        manifest.TenantId,
                        manifest.OperationId,
                        action,
                        receipt.InvitationId,
                        receipt.ExpiresAtUtc,
                        receipt.ActivationLink,
                        receipt.ChannelKind,
                        receipt.DeliveryFileName,
                        receipt.SupersededPrevious,
                    })).ConfigureAwait(false);
                    return 0;
                }
                default:
                    await error.WriteLineAsync("SCHOOL_PRODUCTION_ACTION_FORBIDDEN").ConfigureAwait(false);
                    return 2;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string code = ex switch
            {
                SchoolProvisionException provision => provision.ErrorCode,
                Adoption.SchoolAdoptionException adoption => adoption.ErrorCode,
                SchoolRegistryException reg => reg.ErrorCode,
                PostgresException pg => "PG_" + pg.SqlState,
                NpgsqlException => "DATABASE_UNAVAILABLE",
                IOException => "STORAGE_UNAVAILABLE",
                _ => "SCHOOL_OPERATION_REFUSED",
            };
            await error.WriteLineAsync(JsonSerializer.Serialize(new
            {
                manifest.TenantId,
                manifest.OperationId,
                action,
                code,
            })).ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<SchoolProvisionPlanResult> ReadApprovedProvisionPreviewAsync(
        string? previewReportPath,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(previewReportPath))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.PreviewRequired,
                "Production provision requires an approved --preview-report produced by provision-awaiting --plan --production.");
        }

        try
        {
            var info = new FileInfo(previewReportPath);
            if (!info.Exists || info.Length > 1024 * 1024)
            {
                throw new SchoolProvisionException(
                    SchoolProvisionErrorCodes.PreviewMismatch,
                    "The supplied preview report file does not exist or exceeds the size limit.");
            }

            string json = await File.ReadAllTextAsync(previewReportPath, ct).ConfigureAwait(false);
            SchoolProvisionPlanResult? parsed = JsonSerializer.Deserialize<SchoolProvisionPlanResult>(
                json,
                PreviewJsonOptions);
            if (parsed is null || parsed.Blockers is null || parsed.CompletedSteps is null)
            {
                throw new SchoolProvisionException(
                    SchoolProvisionErrorCodes.PreviewMismatch,
                    "The supplied preview report could not be parsed.");
            }

            return parsed;
        }
        catch (SchoolProvisionException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.PreviewMismatch,
                "The supplied preview report could not be read.");
        }
    }

    private static string AdoptionConnection(string maintenanceConnectionString, string databaseName, string ownerRole) =>
        new NpgsqlConnectionStringBuilder(maintenanceConnectionString)
        {
            Database = databaseName,
            Pooling = false,
            Options = $"-c role={ownerRole}",
        }.ConnectionString;

    private static async Task<Adoption.SchoolAdoptionPlanResult> ReadApprovedPreviewAsync(
        string? previewReportPath,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(previewReportPath))
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.PreviewRequired,
                "Production adoption requires an approved --preview-report produced by adopt --plan --production.");
        }

        try
        {
            var info = new FileInfo(previewReportPath);
            if (!info.Exists || info.Length > 1024 * 1024)
            {
                throw new Adoption.SchoolAdoptionException(
                    Adoption.SchoolAdoptionErrorCodes.PreviewMismatch,
                    "The supplied preview report file does not exist or exceeds the size limit.");
            }

            string json = await File.ReadAllTextAsync(previewReportPath, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<Adoption.SchoolAdoptionPlanResult>(json)
                ?? throw new Adoption.SchoolAdoptionException(
                    Adoption.SchoolAdoptionErrorCodes.PreviewMismatch,
                    "The supplied preview report could not be parsed.");
        }
        catch (Adoption.SchoolAdoptionException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.PreviewMismatch,
                "The supplied preview report could not be read.");
        }
    }

    private static bool TryParseProductionArgs(
        string[] args,
        out string action,
        out string? manifestPath,
        out bool isPlan,
        out string? previewOutPath,
        out string? previewReportPath,
        out bool writesOpened,
        out string? errorCode)
    {
        action = string.Empty;
        manifestPath = null;
        isPlan = false;
        previewOutPath = null;
        previewReportPath = null;
        writesOpened = false;
        errorCode = "SCHOOL_INVALID_COMMAND";

        if (args.Length < 4)
        {
            return false;
        }

        action = args[0];
        if (action is "plan" or "provision" or "fleet-plan")
        {
            errorCode = "SCHOOL_PRODUCTION_ACTION_FORBIDDEN";
            return false;
        }

        if (action is not ("adopt" or "resume" or "verify" or "activate" or "rollback" or "suspend"
            or "reactivate" or "rotate-credential"
            or "provision-awaiting" or "resume-awaiting" or "invite" or "reissue"))
        {
            errorCode = "SCHOOL_INVALID_COMMAND";
            return false;
        }

        bool sawProduction = false;
        bool writesConfirmedClosed = false;
        for (int i = 1; i < args.Length; i++)
        {
            string flag = args[i];
            switch (flag)
            {
                case "--production":
                    if (sawProduction) { return false; }
                    sawProduction = true;
                    break;
                case "--manifest":
                    if (manifestPath is not null || i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        return false;
                    }
                    manifestPath = args[++i];
                    break;
                case "--plan":
                    if (isPlan || action is not ("adopt" or "provision-awaiting")) { return false; }
                    isPlan = true;
                    break;
                case "--preview-out":
                    if (previewOutPath is not null || action is not ("adopt" or "provision-awaiting") || i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        return false;
                    }
                    previewOutPath = args[++i];
                    break;
                case "--preview-report":
                    if (previewReportPath is not null
                        || action is not ("adopt" or "resume" or "provision-awaiting" or "resume-awaiting" or "invite" or "reissue")
                        || i + 1 >= args.Length
                        || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        return false;
                    }
                    previewReportPath = args[++i];
                    break;
                case "--confirm-writes-closed":
                    if (writesOpened || writesConfirmedClosed || action != "rollback") { return false; }
                    writesConfirmedClosed = true;
                    break;
                case "--writes-opened":
                    if (writesOpened || writesConfirmedClosed || action != "rollback") { return false; }
                    writesOpened = true;
                    break;
                default:
                    return false;
            }
        }

        if (action == "rollback" && !writesConfirmedClosed && !writesOpened)
        {
            errorCode = "SCHOOL_ROLLBACK_CONFIRMATION_REQUIRED";
            return false;
        }

        if (!sawProduction || string.IsNullOrWhiteSpace(manifestPath))
        {
            return false;
        }

        if (previewOutPath is not null && !isPlan)
        {
            return false;
        }

        if (isPlan && previewReportPath is not null)
        {
            return false;
        }

        errorCode = null;
        return true;
    }
}

internal sealed class SchoolEnvironment
{
    internal required string Registry { get; init; }
    internal required string Maintenance { get; init; }
    internal required string RuntimePassword { get; init; }
    internal required string Storage { get; init; }

    /// <summary>
    /// Fully qualified path to this tenant's backup evidence (a backup output
    /// directory or a .dump.age.meta.json sidecar), from
    /// <c>PENCIL2_SCHOOL_BACKUP_EVIDENCE</c>. Null when unset: step 7 then
    /// fails closed and activation is refused until a trial backup of the
    /// tenant succeeds and the path is configured. Existence is intentionally
    /// not required here — evidence is produced by the backup job during
    /// provisioning, after the schema exists — the readiness check verifies
    /// it at activation time.
    /// </summary>
    internal string? BackupEvidencePath { get; init; }

    internal static SchoolEnvironment Read()
    {
        static string Require(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException();

        var registry = new NpgsqlConnectionStringBuilder(Require("PENCIL2_SCHOOL_REGISTRY")) { Pooling = false };
        var admin = new NpgsqlConnectionStringBuilder(Require("PENCIL2_SCHOOL_MAINTENANCE")) { Pooling = false };
        string storage = Require("PENCIL2_SCHOOL_STORAGE");
        string password = Require("PENCIL2_SCHOOL_RUNTIME_PASSWORD");
        string? backupEvidence = Environment.GetEnvironmentVariable("PENCIL2_SCHOOL_BACKUP_EVIDENCE");
        if (Require("PENCIL2_SCHOOL_MODE") != "Synthetic" ||
            admin.Host != "127.0.0.1" || registry.Host != admin.Host || admin.Port != registry.Port ||
            admin.Database != "postgres" || registry.Database?.StartsWith("p2_test_registry_", StringComparison.Ordinal) != true ||
            !Path.IsPathFullyQualified(storage) || !Directory.Exists(storage) || password.Length < 24 ||
            (!string.IsNullOrWhiteSpace(backupEvidence) && !Path.IsPathFullyQualified(backupEvidence.Trim())))
        {
            throw new InvalidOperationException();
        }

        return new SchoolEnvironment
        {
            Registry = registry.ConnectionString, Maintenance = admin.ConnectionString,
            RuntimePassword = password, Storage = storage,
            BackupEvidencePath = string.IsNullOrWhiteSpace(backupEvidence) ? null : backupEvidence.Trim(),
        };
    }
}

/// <summary>
/// Environment reader for the separate production adoption path. Closed by
/// default: requires <c>PENCIL2_SCHOOL_PRODUCTION_ENABLED=true</c> AND
/// <c>PENCIL2_SCHOOL_MODE=Production</c>, rejects synthetic test registries,
/// and enforces separation of operator (registry), migrator (maintenance),
/// and runtime roles.
/// </summary>
internal sealed class ProductionSchoolEnvironment
{
    internal required string Registry { get; init; }
    internal required string Maintenance { get; init; }
    internal required string Storage { get; init; }
    internal string? RuntimeConnectionString { get; init; }
    internal string? BackupEvidencePath { get; init; }

    internal static ProductionSchoolEnvironment Read(ProductionAdoptionManifest manifest, bool requiresRuntimeConnection) =>
        Read(manifest.DatabaseName, manifest.OwnerRole, manifest.RuntimeRole, requiresRuntimeConnection);

    internal static ProductionSchoolEnvironment Read(
        string databaseName,
        string ownerRole,
        string runtimeRole,
        bool requiresRuntimeConnection)
    {
        string? enabled = Environment.GetEnvironmentVariable("PENCIL2_SCHOOL_PRODUCTION_ENABLED");
        if (!string.Equals(enabled?.Trim(), "true", StringComparison.Ordinal))
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.ProductionDisabled,
                "Production adoption path is closed by default (PENCIL2_SCHOOL_PRODUCTION_ENABLED=true is required).");
        }

        string? mode = Environment.GetEnvironmentVariable("PENCIL2_SCHOOL_MODE");
        if (!string.Equals(mode?.Trim(), "Production", StringComparison.Ordinal))
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.ProductionModeMismatch,
                "Production commands cannot run under synthetic/test settings (PENCIL2_SCHOOL_MODE=Production is required).");
        }

        static string Require(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value.Trim()
            : throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.InvalidRequest,
                $"Required environment variable '{key}' is missing.");

        NpgsqlConnectionStringBuilder registry;
        NpgsqlConnectionStringBuilder maintenance;
        try
        {
            registry = new NpgsqlConnectionStringBuilder(Require("PENCIL2_SCHOOL_REGISTRY")) { Pooling = false };
            maintenance = new NpgsqlConnectionStringBuilder(Require("PENCIL2_SCHOOL_MAINTENANCE")) { Pooling = false };
        }
        catch (ArgumentException)
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.InvalidRequest,
                "Registry or maintenance connection string is invalid.");
        }

        if (string.IsNullOrWhiteSpace(registry.Database)
            || string.Equals(registry.Database, "postgres", StringComparison.OrdinalIgnoreCase)
            || registry.Database.StartsWith("p2_test_registry_", StringComparison.OrdinalIgnoreCase)
            || string.Equals(registry.Database, databaseName, StringComparison.OrdinalIgnoreCase))
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.InvalidRequest,
                "Production registry database must be a dedicated non-test registry database.");
        }

        if (string.IsNullOrWhiteSpace(registry.Username) || string.IsNullOrWhiteSpace(maintenance.Username))
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.RoleSeparationViolation,
                "Operator (registry) and migrator (maintenance) database usernames are required.");
        }

        if (string.Equals(registry.Username, maintenance.Username, StringComparison.OrdinalIgnoreCase)
            || string.Equals(registry.Username, runtimeRole, StringComparison.OrdinalIgnoreCase)
            || string.Equals(maintenance.Username, runtimeRole, StringComparison.OrdinalIgnoreCase)
            || string.Equals(ownerRole, runtimeRole, StringComparison.OrdinalIgnoreCase))
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.RoleSeparationViolation,
                "Operator (registry), migrator (maintenance), owner, and runtime roles must be strictly separated.");
        }

        string storage = Require("PENCIL2_SCHOOL_STORAGE");
        if (!Path.IsPathFullyQualified(storage) || !Directory.Exists(storage) || HasReparsePoint(storage))
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.StorageInvalid,
                "Operator storage root must be a fully qualified existing directory without links.");
        }

        string? runtimeCsEnv = Environment.GetEnvironmentVariable("PENCIL2_SCHOOL_RUNTIME_CS");
        string? runtimePasswordEnv = Environment.GetEnvironmentVariable("PENCIL2_SCHOOL_RUNTIME_PASSWORD");
        string? runtimeConnectionString = null;

        if (!string.IsNullOrWhiteSpace(runtimeCsEnv))
        {
            NpgsqlConnectionStringBuilder runtimeBuilder;
            try
            {
                runtimeBuilder = new NpgsqlConnectionStringBuilder(runtimeCsEnv.Trim()) { Pooling = false };
            }
            catch (ArgumentException)
            {
                throw new Adoption.SchoolAdoptionException(
                    Adoption.SchoolAdoptionErrorCodes.InvalidRequest,
                    "PENCIL2_SCHOOL_RUNTIME_CS is not a valid PostgreSQL connection string.");
            }

            if (!string.Equals(runtimeBuilder.Username, runtimeRole, StringComparison.Ordinal)
                || !string.Equals(runtimeBuilder.Database, databaseName, StringComparison.Ordinal)
                || !string.Equals(runtimeBuilder.Host, maintenance.Host, StringComparison.OrdinalIgnoreCase)
                || runtimeBuilder.Port != maintenance.Port)
            {
                throw new Adoption.SchoolAdoptionException(
                    Adoption.SchoolAdoptionErrorCodes.RoleSeparationViolation,
                    "Runtime connection must target the manifest database/host as the manifest RuntimeRole.");
            }

            runtimeConnectionString = runtimeBuilder.ConnectionString;
        }
        else if (!string.IsNullOrWhiteSpace(runtimePasswordEnv))
        {
            string password = runtimePasswordEnv.Trim();
            if (password.Length < 24)
            {
                throw new Adoption.SchoolAdoptionException(
                    Adoption.SchoolAdoptionErrorCodes.InvalidRequest,
                    "Runtime password does not meet the minimum length requirement.");
            }

            runtimeConnectionString = new NpgsqlConnectionStringBuilder(maintenance.ConnectionString)
            {
                Database = databaseName,
                Username = runtimeRole,
                Password = password,
                Options = null,
                Pooling = false,
            }.ConnectionString;
        }
        else if (requiresRuntimeConnection)
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.GrantsVerifyFailed,
                "Runtime connection credentials (PENCIL2_SCHOOL_RUNTIME_CS or PENCIL2_SCHOOL_RUNTIME_PASSWORD) are required for verification/activation.");
        }

        string? backupEvidence = Environment.GetEnvironmentVariable("PENCIL2_SCHOOL_BACKUP_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(backupEvidence) && !Path.IsPathFullyQualified(backupEvidence.Trim()))
        {
            throw new Adoption.SchoolAdoptionException(
                Adoption.SchoolAdoptionErrorCodes.BackupVerifyFailed,
                "PENCIL2_SCHOOL_BACKUP_EVIDENCE must be a fully qualified path.");
        }

        return new ProductionSchoolEnvironment
        {
            Registry = registry.ConnectionString,
            Maintenance = maintenance.ConnectionString,
            Storage = storage,
            RuntimeConnectionString = runtimeConnectionString,
            BackupEvidencePath = string.IsNullOrWhiteSpace(backupEvidence) ? null : backupEvidence.Trim(),
        };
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
