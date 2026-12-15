namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>
/// Operator entry point for <c>school invite</c> (wave-11, spec 5.1).
/// Issues exactly one first-director invitation through the existing
/// <see cref="RegistryInvitationStore"/>; superseding a previous outstanding
/// invitation is the store's documented behaviour. The lifetime must be
/// supplied explicitly by the operator environment — there is intentionally
/// no default (the spec-proposed 24h is unapproved pending D05). The caller
/// (SchoolCommand) prints the plaintext token once for the operator
/// hand-off; it is never written to the registry audit log or any file here.
/// D05 must decide the real delivery channel before any production use.
/// SchoolEnvironment already confines this tool to loopback synthetic
/// registries, so this entry point cannot reach production today.
/// </summary>
internal static class SchoolInviteOperator
{
    internal const string LifetimeHoursVariable = "PENCIL2_SCHOOL_INVITE_LIFETIME_HOURS";

    internal static async Task<RegistryInvitationIssuance> IssueAsync(
        SchoolEnvironment settings, SchoolManifest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(request);

        string? raw = Environment.GetEnvironmentVariable(LifetimeHoursVariable);
        if (!int.TryParse(raw, out int hours) || hours is < 1 or > 720)
        {
            throw new InvalidOperationException(
                $"{LifetimeHoursVariable} must be an integer in [1,720].");
        }

        // Prefer the least-privilege activation-role connection when the
        // operator environment provides one; the synthetic-lab registry
        // connection is the fallback only because SchoolEnvironment already
        // confines this tool to loopback synthetic registries.
        string connection =
            Environment.GetEnvironmentVariable("PENCIL2_SCHOOL_INVITATION_REGISTRY")
            ?? settings.Registry;

        var store = new RegistryInvitationStore(connection);
        return await store.IssueAsync(
            tenantId: request.TenantId,
            schoolDisplayName: request.Name,
            // The manifest has no delegator field yet; the operator actor
            // stands in for the synthetic lab. Production use needs the
            // delegation reference from the manifest/registry (owner/D01).
            delegatorReference: request.Actor,
            purpose: "first-director-invitation",
            lifetime: TimeSpan.FromHours(hours),
            nowUtc: DateTimeOffset.UtcNow,
            operationId: request.OperationId.ToString("D"),
            actor: request.Actor,
            ct).ConfigureAwait(false);
    }
}
