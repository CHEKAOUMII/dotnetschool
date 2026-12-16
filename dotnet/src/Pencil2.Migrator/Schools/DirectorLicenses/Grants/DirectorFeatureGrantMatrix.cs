namespace Pencil2.Migrator;

/// <summary>The four director-licensing runtime roles composed by DirectorLicenseHost.</summary>
internal enum DirectorFeatureRoleKind
{
    Identity,
    Owner,
    Entitlements,
    Reports,
}

/// <summary>One explicit table-level grant for one runtime role.</summary>
/// <param name="Role">Runtime role that receives the grant.</param>
/// <param name="Table">Unqualified <c>director</c> schema table name.</param>
/// <param name="Privileges">Comma-separated PostgreSQL table privileges (never TRUNCATE, never WITH GRANT OPTION).</param>
internal sealed record DirectorFeatureGrant(DirectorFeatureRoleKind Role, string Table, string Privileges);

/// <summary>
/// Least-privilege grant matrix for the <c>director.*</c> feature tables,
/// derived from the SQL each runtime data source actually executes in
/// Pencil2.Server DirectorLicensing (SELECT/INSERT/UPDATE/DELETE per
/// <c>DirectorDatabase</c> member, including SELECT ... FOR UPDATE locks,
/// which PostgreSQL requires UPDATE privilege for). Unit 02
/// (DirectorLicenseRegistrySchema) issued no runtime grants — only
/// PUBLIC revokes on the <c>registry</c>/<c>director</c> schemas — so
/// nothing here duplicates it. Tables written only by the Migrator
/// schema-owner connection (provisioning steps, entitlement cutover
/// marker) intentionally receive no runtime grant.
/// </summary>
internal static class DirectorFeatureGrantMatrix
{
    /// <summary>Every director feature table that must exist before grants are applied.</summary>
    internal static IReadOnlyList<string> Tables { get; } =
    [
        "account_closures",
        "accounts",
        "archive_claims",
        "archive_events",
        "archive_holds",
        "archive_purge_items",
        "archive_purge_records",
        "archives",
        "assignments",
        "contact_challenges",
        "director_devices",
        "director_sessions",
        "entitlement_rollovers",
        "entitlement_sources",
        "events",
        "identity_rate_limits",
        "invitations",
        "license_ledger",
        "licenses",
        "outbox",
        "owner_accounts",
        "owner_auth_attempts",
        "owner_decision_challenges",
        "owner_recovery_challenges",
        "owner_sessions",
        "provisioning_operations",
        "provisioning_steps",
        "recovery_requests",
        "school_profiles",
        "school_requests",
        "school_session_bindings",
        "subscription_request_events",
        "subscription_requests",
        "transfer_operations",
        "transfer_steps",
        "trial_destination_approvals",
        "trial_merge_operations",
        "trial_merge_previews",
        "trial_reviews",
        "trial_workspaces",
        "trials",
    ];

    /// <summary>
    /// History tables that are append-only by privilege design: no role
    /// receives UPDATE, DELETE or TRUNCATE on them (the ledger, events and
    /// rollovers are additionally trigger-guarded in the schema).
    /// </summary>
    internal static IReadOnlySet<string> AppendOnlyTables { get; } =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "archive_events",
            "entitlement_rollovers",
            "events",
            "license_ledger",
            "subscription_request_events",
        };

    /// <summary>Role kinds in deterministic statement order.</summary>
    internal static IReadOnlyList<DirectorFeatureRoleKind> RoleKinds { get; } =
    [
        DirectorFeatureRoleKind.Identity,
        DirectorFeatureRoleKind.Owner,
        DirectorFeatureRoleKind.Entitlements,
        DirectorFeatureRoleKind.Reports,
    ];

    /// <summary>Explicit per-table grants. Absence of an entry means no privilege.</summary>
    internal static IReadOnlyList<DirectorFeatureGrant> Grants { get; } =
    [
        // Identity (PENCIL2_IDENTITY_CS): director self-service, sessions,
        // personal requests, invitation redemption, trial open/review
        // request, trial-merge persistence (Identity data source) and the
        // notification worker (claim/deliver + licence/archive reads).
        new(DirectorFeatureRoleKind.Identity, "account_closures", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "accounts", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "assignments", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "archives", "SELECT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "contact_challenges", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "director_devices", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "director_sessions", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "events", "INSERT"),
        new(DirectorFeatureRoleKind.Identity, "identity_rate_limits", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "invitations", "SELECT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "licenses", "SELECT"),
        new(DirectorFeatureRoleKind.Identity, "outbox", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "provisioning_operations", "SELECT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "recovery_requests", "INSERT"),
        new(DirectorFeatureRoleKind.Identity, "school_profiles", "SELECT"),
        new(DirectorFeatureRoleKind.Identity, "school_requests", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "subscription_request_events", "INSERT"),
        new(DirectorFeatureRoleKind.Identity, "subscription_requests", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "transfer_operations", "SELECT, INSERT"),
        new(DirectorFeatureRoleKind.Identity, "transfer_steps", "INSERT"),
        new(DirectorFeatureRoleKind.Identity, "trial_destination_approvals", "SELECT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "trial_merge_operations", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "trial_merge_previews", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "trial_reviews", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "trial_workspaces", "SELECT, UPDATE"),
        new(DirectorFeatureRoleKind.Identity, "trials", "SELECT, INSERT, UPDATE"),

        // Owner (PENCIL2_OWNER_CS): platform-owner auth, school/subscription/
        // transfer decisions, archive lifecycle transitions and trial-review
        // decisions. History tables are INSERT-only (plus the licence ledger
        // read it checks before inserting); the owner can never modify them.
        new(DirectorFeatureRoleKind.Owner, "accounts", "SELECT"),
        new(DirectorFeatureRoleKind.Owner, "archive_claims", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "archive_events", "INSERT"),
        new(DirectorFeatureRoleKind.Owner, "archive_holds", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "archive_purge_items", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "archive_purge_records", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "archives", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "assignments", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "entitlement_sources", "SELECT"),
        new(DirectorFeatureRoleKind.Owner, "trial_destination_approvals", "SELECT, INSERT"),
        new(DirectorFeatureRoleKind.Owner, "events", "INSERT"),
        new(DirectorFeatureRoleKind.Owner, "license_ledger", "SELECT, INSERT"),
        new(DirectorFeatureRoleKind.Owner, "licenses", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "outbox", "INSERT"),
        new(DirectorFeatureRoleKind.Owner, "owner_accounts", "SELECT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "owner_auth_attempts", "SELECT, INSERT"),
        new(DirectorFeatureRoleKind.Owner, "owner_decision_challenges", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "owner_recovery_challenges", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "owner_sessions", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "school_profiles", "SELECT"),
        new(DirectorFeatureRoleKind.Owner, "school_requests", "SELECT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "subscription_request_events", "INSERT"),
        new(DirectorFeatureRoleKind.Owner, "subscription_requests", "SELECT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "transfer_operations", "SELECT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "transfer_steps", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "trial_reviews", "SELECT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "trial_workspaces", "SELECT, INSERT, UPDATE"),
        new(DirectorFeatureRoleKind.Owner, "trials", "SELECT, INSERT, UPDATE"),

        // Entitlement reader (PENCIL2_ENTITLEMENT_READER_CS): read-only
        // entitlement/assignment/licence/trial/profile/archive snapshots,
        new(DirectorFeatureRoleKind.Entitlements, "accounts", "SELECT"),
        new(DirectorFeatureRoleKind.Entitlements, "archives", "SELECT"),
        new(DirectorFeatureRoleKind.Entitlements, "assignments", "SELECT"),
        new(DirectorFeatureRoleKind.Entitlements, "entitlement_sources", "SELECT"),
        new(DirectorFeatureRoleKind.Entitlements, "licenses", "SELECT"),
        new(DirectorFeatureRoleKind.Entitlements, "school_profiles", "SELECT"),
        new(DirectorFeatureRoleKind.Entitlements, "school_session_bindings", "SELECT"),
        new(DirectorFeatureRoleKind.Identity, "school_session_bindings", "SELECT, INSERT, UPDATE, DELETE"),
        new(DirectorFeatureRoleKind.Identity, "archive_claims", "SELECT"),
        new(DirectorFeatureRoleKind.Entitlements, "trials", "SELECT"),

        // Reports (PENCIL2_REPORTS_CS): beneficiaries aggregates and the
        // owner archive read model (archive + open hold + active claim).
        // No accounts, ledger history beyond the beneficiaries read, or
        // any write privilege.
        new(DirectorFeatureRoleKind.Reports, "archive_claims", "SELECT"),
        new(DirectorFeatureRoleKind.Reports, "archive_holds", "SELECT"),
        new(DirectorFeatureRoleKind.Reports, "archives", "SELECT"),
        new(DirectorFeatureRoleKind.Reports, "assignments", "SELECT"),
        new(DirectorFeatureRoleKind.Reports, "license_ledger", "SELECT"),
        new(DirectorFeatureRoleKind.Reports, "licenses", "SELECT"),
        new(DirectorFeatureRoleKind.Reports, "school_profiles", "SELECT"),
        new(DirectorFeatureRoleKind.Reports, "school_requests", "SELECT"),
        new(DirectorFeatureRoleKind.Reports, "trials", "SELECT"),
    ];
}
